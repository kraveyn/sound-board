using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;

namespace SoundBoard
{
    /// <summary>One app's player, as Windows' media controls see it.</summary>
    internal sealed class MediaInfo
    {
        public string AppId;          // the id Windows gives it: "Spotify.exe", "SpotifyAB.SpotifyMusic_...!Spotify", ...
        public string Exe;            // the exe that id was traced to, or null
        public bool Playing, Paused, CanPause, CanPlay, CanNext, CanPrevious;
    }

    /// <summary>The buttons of a player.</summary>
    internal enum MediaCommand { Play, Pause, Next, Previous }

    /// <summary>
    /// Windows' media controls, the same ones the media keys and the volume flyout use: which apps have a player, whether
    /// it is playing, and pause or play for one of them. It runs on its own thread, so an app that is slow to answer never
    /// holds up the audio engine.
    /// </summary>
    internal sealed class MediaControls
    {
        private const int RefreshMs = 300, CallTimeoutMs = 3000;

        private readonly ConcurrentQueue<Action> _queue = new ConcurrentQueue<Action>();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Dictionary<string, string> _traced = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _untraced = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly uint _ourPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        private Thread _thread;
        private volatile bool _stop;
        private volatile MediaInfo[] _sessions = new MediaInfo[0];
        private GlobalSystemMediaTransportControlsSessionManager _mgr;

        /// <summary>The newest list of players. Safe to read from any thread.</summary>
        public MediaInfo[] Sessions { get { return _sessions; } }

        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "media-controls" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        /// <summary>Stops after carrying out what is still queued, such as the "play" for everything paused on the way out.</summary>
        public void Stop()
        {
            _stop = true;
            _wake.Set();
            if (_thread != null) _thread.Join(5000);
        }

        /// <summary>Pauses that app's player. <paramref name="done"/> runs on this class's thread with whether Windows took it.</summary>
        public void Pause(string appId, Action<bool> done) { Send(appId, MediaCommand.Pause, done); }

        public void Play(string appId, Action<bool> done) { Send(appId, MediaCommand.Play, done); }

        /// <summary>Presses one of the player's buttons. <paramref name="done"/> runs on this class's thread.</summary>
        public void Send(string appId, MediaCommand command, Action<bool> done)
        {
            _queue.Enqueue(() =>
            {
                bool ok = Call(appId, command);
                if (done != null) done(ok);
            });
            _wake.Set();
        }

        private void Run()
        {
            try { _mgr = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync()); }
            catch (Exception ex) { Log.Write("media controls: " + ex.Message); }
            if (_mgr == null)
            {
                Log.Write("media controls are not available: apps will be turned down instead of paused");
                return;
            }
            while (true)
            {
                Action a;
                while (_queue.TryDequeue(out a))
                {
                    try { a(); } catch (Exception ex) { Log.Write("media command failed: " + ex.Message); }
                }
                if (_stop) break;
                try { Refresh(); }
                catch (Exception ex) { Log.Write("media refresh: " + ex.Message); }   // keeps the last good list
                _wake.WaitOne(RefreshMs);
            }
        }

        private void Refresh()
        {
            var list = new List<MediaInfo>();
            foreach (var s in _mgr.GetSessions())
            {
                string id;
                GlobalSystemMediaTransportControlsSessionPlaybackInfo info;
                try
                {
                    id = s.SourceAppUserModelId;
                    info = s.GetPlaybackInfo();
                }
                catch { continue; }                  // a player that just went away
                if (string.IsNullOrEmpty(id) || info == null) continue;
                var c = info.Controls;
                var status = info.PlaybackStatus;
                list.Add(new MediaInfo
                {
                    AppId = id,
                    Exe = Trace(id),
                    Playing = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    Paused = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused,
                    CanPause = c != null && c.IsPauseEnabled,
                    CanPlay = c != null && c.IsPlayEnabled,
                    CanNext = c != null && c.IsNextEnabled,
                    CanPrevious = c != null && c.IsPreviousEnabled,
                });
            }
            _sessions = list.ToArray();
        }

        private bool Call(string appId, MediaCommand command)
        {
            if (_mgr == null || string.IsNullOrEmpty(appId)) return false;
            foreach (var s in _mgr.GetSessions())
            {
                string id;
                try { id = s.SourceAppUserModelId; } catch { continue; }
                if (!string.Equals(id, appId, StringComparison.OrdinalIgnoreCase)) continue;
                IAsyncOperation<bool> op;
                switch (command)
                {
                    case MediaCommand.Play: op = s.TryPlayAsync(); break;
                    case MediaCommand.Pause: op = s.TryPauseAsync(); break;
                    case MediaCommand.Next: op = s.TrySkipNextAsync(); break;
                    default: op = s.TrySkipPreviousAsync(); break;
                }
                bool ok = Wait(op);
                try { Refresh(); } catch { }        // so the engine sees the change on its next tick
                return ok;
            }
            return false;
        }

        private static T Wait<T>(IAsyncOperation<T> op)
        {
            var done = new ManualResetEvent(false);
            op.Completed = (a, s) => { try { done.Set(); } catch (ObjectDisposedException) { } };
            bool finished = done.WaitOne(CallTimeoutMs);
            done.Dispose();
            if (!finished)
            {
                try { op.Cancel(); } catch { }
                return default(T);
            }
            return op.Status == AsyncStatus.Completed ? op.GetResults() : default(T);
        }

        // ------------------------------------------------------------------------------------------
        // Which exe a player belongs to
        // ------------------------------------------------------------------------------------------
        private string Trace(string appId)
        {
            string exe;
            if (_traced.TryGetValue(appId, out exe)) return exe;
            DateTime retry;
            if (_untraced.TryGetValue(appId, out retry) && DateTime.UtcNow < retry) return null;
            try { exe = MediaMatch.ExeIn(appId) ?? FromWindows(appId) ?? FromPackages(appId); }
            catch (Exception ex) { Log.Write("media trace " + appId + ": " + ex.Message); exe = null; }
            if (exe != null)
            {
                _traced[appId] = exe;
                _untraced.Remove(appId);
                Log.Write("media player " + appId + " belongs to " + exe);
            }
            else _untraced[appId] = DateTime.UtcNow.AddSeconds(15);   // its window may not be there yet
            return exe;
        }

        /// <summary>Browsers and many other apps label their windows with the id they use for their player.</summary>
        private string FromWindows(string appId)
        {
            string found = null;
            EnumWindowsProc cb = (hwnd, l) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0 || pid == _ourPid) return true;
                if (!string.Equals(WindowAppId(hwnd), appId, StringComparison.OrdinalIgnoreCase)) return true;
                found = ExeOf(pid);
                return found == null;
            };
            EnumWindows(cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return found;
        }

        /// <summary>Store apps: the id is the package's own app id.</summary>
        private string FromPackages(string appId)
        {
            if (appId.IndexOf('!') < 0) return null;
            foreach (var kv in Native.ProcessTable())
            {
                uint pid = kv.Key;
                if (pid == 0 || pid == _ourPid) continue;
                IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) continue;
                try
                {
                    uint len = 512;
                    var sb = new StringBuilder((int)len);
                    if (GetApplicationUserModelId(h, ref len, sb) == 0 && string.Equals(sb.ToString(), appId, StringComparison.OrdinalIgnoreCase))
                        return kv.Value.Value.ToLowerInvariant();
                }
                finally { Native.CloseHandle(h); }
            }
            return null;
        }

        private static string ExeOf(uint pid)
        {
            string path = ProcessUtil.GetPath(pid);
            return path != null ? Path.GetFileName(path).ToLowerInvariant() : null;
        }

        private static string WindowAppId(IntPtr hwnd)
        {
            IPropertyStore store = null;
            try
            {
                Guid iid = typeof(IPropertyStore).GUID;
                if (SHGetPropertyStoreForWindow(hwnd, ref iid, out store) != 0 || store == null) return null;
                var key = new PropertyKey { Fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Pid = 5 };   // PKEY_AppUserModel_ID
                PropVariant pv;
                if (store.GetValue(ref key, out pv) != 0) return null;
                try { return pv.Vt == 31 /* VT_LPWSTR */ && pv.Ptr != IntPtr.Zero ? Marshal.PtrToStringUni(pv.Ptr) : null; }
                finally { PropVariantClear(ref pv); }
            }
            catch { return null; }
            finally { if (store != null) Marshal.ReleaseComObject(store); }
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder id);

        [DllImport("shell32.dll")]
        private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant pv);

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
            [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
            [PreserveSig] int Commit();
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PropertyKey { public Guid Fmtid; public uint Pid; }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariant
        {
            [FieldOffset(0)] public ushort Vt;
            [FieldOffset(8)] public IntPtr Ptr;
        }
    }
}
