using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace SoundBoard
{
    /// <summary>
    /// Ticks once per refresh of the screen the window is on (144 times a second on a 144 Hz screen), on a thread of its
    /// own, for as long as something animates. It waits for the screen's vertical blank, so each step of the window lands
    /// on its own frame: a timer can't do that (Windows' timers tick every 15.6 ms, about 64 times a second). If the
    /// graphics driver won't say when the blank comes, it waits for the desktop to draw a frame instead.
    /// </summary>
    internal sealed class FrameClock : IDisposable
    {
        private readonly Action _tick;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Dictionary<string, Adapter> _adapters = new Dictionary<string, Adapter>(StringComparer.OrdinalIgnoreCase);
        private Thread _thread;
        private volatile bool _running, _disposed;
        private volatile string _screen;                       // the device name of the screen to follow, such as \\.\DISPLAY1

        private struct Adapter { public uint Handle, Source; public bool Ok; }

        /// <param name="tick">runs on the clock's own thread, once per frame</param>
        public FrameClock(Action tick)
        {
            _tick = tick;
        }

        /// <summary>Starts ticking with the frames of that screen (by its device name).</summary>
        public void Start(string screen)
        {
            _screen = screen;
            _running = true;
            if (_thread == null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "frame-clock", Priority = ThreadPriority.AboveNormal };
                _thread.Start();
            }
            _wake.Set();
        }

        public void Stop() { _running = false; }

        private void Run()
        {
            while (!_disposed)
            {
                if (!_running) { _wake.WaitOne(); continue; }
                WaitForFrame(_screen);
                if (_running && !_disposed)
                {
                    try { _tick(); } catch (Exception ex) { Log.Write("frame clock: " + ex.Message); }
                }
            }
        }

        private readonly Stopwatch _since = Stopwatch.StartNew();

        private void WaitForFrame(string screen)
        {
            var a = AdapterFor(screen);
            if (a.Ok)
            {
                var w = new D3DKMT_WAITFORVERTICALBLANKEVENT { hAdapter = a.Handle, hDevice = 0, VidPnSourceId = a.Source };
                _since.Restart();
                if (D3DKMTWaitForVerticalBlankEvent(ref w) == 0 && _since.Elapsed.TotalMilliseconds > 0.5) return;
            }
            _since.Restart();
            if (DwmFlush() == 0 && _since.Elapsed.TotalMilliseconds > 0.5) return;
            Thread.Sleep(4);                                    // nothing to wait on: about 200 steps a second
        }

        private Adapter AdapterFor(string screen)
        {
            if (string.IsNullOrEmpty(screen)) screen = "DISPLAY";
            Adapter a;
            if (_adapters.TryGetValue(screen, out a)) return a;
            a = new Adapter();
            IntPtr dc = IntPtr.Zero;
            try
            {
                dc = screen == "DISPLAY" ? CreateDC("DISPLAY", null, null, IntPtr.Zero) : CreateDC(null, screen, null, IntPtr.Zero);
                if (dc != IntPtr.Zero)
                {
                    var open = new D3DKMT_OPENADAPTERFROMHDC { hDc = dc };
                    if (D3DKMTOpenAdapterFromHdc(ref open) == 0)
                    {
                        a.Handle = open.hAdapter;
                        a.Source = open.VidPnSourceId;
                        a.Ok = true;
                    }
                }
            }
            catch (Exception ex) { Log.Write("frame clock, screen " + screen + ": " + ex.Message); }
            finally { if (dc != IntPtr.Zero) DeleteDC(dc); }
            if (!a.Ok) Log.Write("frame clock: no vertical blank for " + screen + ", following the desktop's frames instead");
            _adapters[screen] = a;
            return a;
        }

        public void Dispose()
        {
            _disposed = true;
            _running = false;
            _wake.Set();
            if (_thread != null) _thread.Join(500);
            foreach (var a in _adapters.Values)
            {
                if (!a.Ok) continue;
                var close = new D3DKMT_CLOSEADAPTER { hAdapter = a.Handle };
                try { D3DKMTCloseAdapter(ref close); } catch { }
            }
            _adapters.Clear();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_OPENADAPTERFROMHDC { public IntPtr hDc; public uint hAdapter; public LUID AdapterLuid; public uint VidPnSourceId; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_WAITFORVERTICALBLANKEVENT { public uint hAdapter; public uint hDevice; public uint VidPnSourceId; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_CLOSEADAPTER { public uint hAdapter; }

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTOpenAdapterFromHdc(ref D3DKMT_OPENADAPTERFROMHDC p);

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTWaitForVerticalBlankEvent(ref D3DKMT_WAITFORVERTICALBLANKEVENT p);

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER p);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateDC(string driver, string device, string output, IntPtr init);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr dc);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();
    }
}
