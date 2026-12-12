using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SoundBoard.CoreAudio;

namespace SoundBoard
{
    internal sealed class Session
    {
        public string InstanceId, Key, Exe;
        public IAudioSessionControl2 Control;
        public ISimpleAudioVolume Volume;
        public IAudioMeterInformation Meter;
        public uint Pid;
        public bool Seen;
        public AudioSessionState State = AudioSessionState.Inactive;
        public float Saved = -1f;        // the app's own volume before we ducked it; -1 = we are not touching it
        public float LastApplied = -1f;
    }

    internal sealed class ProcInfo
    {
        public uint Pid;
        public bool Skip;
        public string Exe, Path, Name, Key;
    }

    internal sealed class TabInfo
    {
        public int Conn, Id, WindowId;
        public string Title, Url, Favicon, Browser, BrowserKey, Key;
        public bool Audible, Muted, MutedByUs, Active;
    }

    internal sealed class BrowserConn
    {
        public int Id;
        public string Name, Exe;
        public bool Hello;
        public List<TabInfo> Tabs = new List<TabInfo>();
    }

    /// <summary>One row of the rack: a desktop app (all of its audio sessions) or a website (all of its tabs).</summary>
    internal sealed class Identity
    {
        public string Key, Type, Name, Exe, ExePath, Host, IconUrl, Subtitle, DuckedBy;
        public bool Music, Present, Ducked, Playing, AnyActiveSession, IconTried;
        public int SessionCount;
        public float RawLevel, Level;
        public double Gain = 1.0;
        public readonly Activity Activity = new Activity();
        public readonly List<TabInfo> Tabs = new List<TabInfo>();
    }

    /// <summary>
    /// Owns every Core Audio object on one MTA thread. Every 50 ms it reads the peak meters, decides who is
    /// ducked (see <see cref="DuckPlanner"/>), fades app volumes and asks the browser connector to fade tabs.
    /// Everything else talks to it by posting actions onto its queue.
    /// </summary>
    internal sealed class AudioEngine
    {
        private const int TickMs = 50;
        private const double DevicesEveryMs = 4000, ScanEveryMs = 1000, TitlesEveryMs = 2000, PushEveryMs = 100;
        private const double PingEveryMs = 20000, SaveDelayMs = 800, IgnoredResetMs = 60000;
        private const float PeakThreshold = 0.0015f;                 // about -56 dBFS
        private const double AppAttackMs = 50, AppHoldMs = 1500, SiteHoldMs = 500;
        private const double TabRetryMs = 1500;                     // ask a tab again if it hasn't followed by then
        private const double LingerMs = 30 * 60 * 1000;             // a silent source stays in the rack this long
        private static Guid EventContext = new Guid("5d0b3a51-7f3e-4b8f-9d0e-1f6a2b9c7e41");

        private readonly Settings _settings;
        private readonly AppPaths _paths;
        private ExtensionServer _server;
        private readonly ConcurrentQueue<Action> _queue = new ConcurrentQueue<Action>();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private Thread _thread;
        private volatile bool _stop, _pushRequested, _settingsDirty;

        /// <summary>Set by the window: only build UI snapshots while someone can see them.</summary>
        public volatile bool UiActive;
        /// <summary>Raised on the engine thread with a JSON snapshot for the UI.</summary>
        public event Action<string> StateReady;

        private IMMDeviceEnumerator _enumerator;
        private readonly Dictionary<string, IAudioSessionManager2> _managers = new Dictionary<string, IAudioSessionManager2>();
        private readonly Dictionary<string, Session> _sessions = new Dictionary<string, Session>();
        private readonly HashSet<string> _ignored = new HashSet<string>();
        private readonly Dictionary<uint, ProcInfo> _procs = new Dictionary<uint, ProcInfo>();
        private readonly Dictionary<string, Identity> _ids = new Dictionary<string, Identity>();
        private readonly Dictionary<int, BrowserConn> _conns = new Dictionary<int, BrowserConn>();
        private sealed class TabRequest { public bool Duck; public double At; }
        /// <summary>"conn:tabId" -> what we last asked the browser to do with that tab, and when.</summary>
        private readonly Dictionary<string, TabRequest> _tabRequests = new Dictionary<string, TabRequest>();
        private HashSet<string> _hiddenApps = new HashSet<string>();
        private readonly uint _ourPid = (uint)Process.GetCurrentProcess().Id;
        private string _leader;
        private double _now;

        public AudioEngine(Settings settings, AppPaths paths)
        {
            _settings = settings;
            _paths = paths;
        }

        public bool Enabled { get { return _settings.Enabled; } }

        public void AttachServer(ExtensionServer server)
        {
            _server = server;
            server.Connected += id => Post(() => OnConnected(id));
            server.Disconnected += id => Post(() => OnDisconnected(id));
            server.MessageReceived += (id, text) => Post(() => OnExtensionMessage(id, text));
        }

        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "audio-engine" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        public void Stop()
        {
            _stop = true;
            _wake.Set();
            if (_thread != null && !_thread.Join(4000)) Log.Write("engine did not stop in time");
        }

        public void Post(Action a)
        {
            _queue.Enqueue(a);
            _wake.Set();
        }

        public void RequestPush()
        {
            _pushRequested = true;
            _wake.Set();
        }

        public void MarkSettingsDirty() { _settingsDirty = true; }

        /// <summary>Diagnostics: every audio session the engine can see right now, and what it made of them.</summary>
        public string Dump(int timeoutMs = 3000)
        {
            string result = null;
            var done = new ManualResetEvent(false);
            Post(() =>
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("sessions:");
                foreach (var s in _sessions.Values.OrderBy(x => x.Exe))
                {
                    float vol = -1f, peak = -1f;
                    try { if (s.Volume != null) s.Volume.GetMasterVolume(out vol); } catch { }
                    try { if (s.Meter != null) s.Meter.GetPeakValue(out peak); } catch { }
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0,-28} pid {1,-6} {2,-8} volume {3:0.00}  peak {4:0.0000}", s.Exe, s.Pid, s.State, vol, peak));
                }
                sb.AppendLine("sources:");
                foreach (var id in _ids.Values.OrderBy(x => x.Key))
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0,-34} {1,-22} present={2} playing={3} heard={4} sessions={5} music={6}",
                        id.Key, id.Name, id.Present, id.Playing, id.Activity.EverHeard, id.SessionCount, id.Music));
                result = sb.ToString();
                done.Set();
            });
            done.WaitOne(timeoutMs);
            return result ?? "(engine busy)";
        }

        // ------------------------------------------------------------------------------------------
        // Main loop
        // ------------------------------------------------------------------------------------------
        private void Run()
        {
            try
            {
                _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            }
            catch (Exception ex)
            {
                Log.Write("Core Audio is not available: " + ex);
                return;
            }

            var clock = Stopwatch.StartNew();
            double lastDevices = -1e9, lastScan = -1e9, lastTitles = -1e9, lastPush = -1e9, lastPing = 0, lastTick = 0, lastIgnoredReset = 0;
            double dirtySince = -1;

            while (!_stop)
            {
                double now = clock.Elapsed.TotalMilliseconds;
                _now = now;
                Action a;
                while (_queue.TryDequeue(out a))
                {
                    try { a(); } catch (Exception ex) { Log.Write("command failed: " + ex); }
                }

                try
                {
                    if (now - lastDevices >= DevicesEveryMs) { ScanDevices(); lastDevices = now; }
                    if (now - lastScan >= ScanEveryMs) { ScanSessions(); lastScan = now; }
                    if (now - lastIgnoredReset >= IgnoredResetMs) { _ignored.Clear(); lastIgnoredReset = now; }
                    MeterTick(now);
                    double dt = Math.Min(250, Math.Max(0, now - lastTick));
                    lastTick = now;
                    PlanTick(now, dt);
                    if (now - lastTitles >= TitlesEveryMs) { RefreshTitles(); lastTitles = now; }
                    if (now - lastPing >= PingEveryMs) { PingBrowsers(); lastPing = now; }
                    if (_pushRequested || (UiActive && now - lastPush >= PushEveryMs))
                    {
                        _pushRequested = false;
                        Push();
                        lastPush = now;
                    }
                    if (_settingsDirty)
                    {
                        if (dirtySince < 0) dirtySince = now;
                        if (now - dirtySince >= SaveDelayMs) { _settingsDirty = false; dirtySince = -1; _settings.Save(); }
                    }
                }
                catch (Exception ex) { Log.Write("tick failed: " + ex); }

                double spent = clock.Elapsed.TotalMilliseconds - now;
                _wake.WaitOne((int)Math.Max(1, TickMs - spent));
            }

            try { RestoreAll(); } catch (Exception ex) { Log.Write("restore on exit failed: " + ex); }
            foreach (var s in _sessions.Values) Release(s.Control, true);
            _sessions.Clear();
            foreach (var m in _managers.Values) Release(m, true);
            _managers.Clear();
            Release(_enumerator, true);
            _settings.Save();
        }

        // ------------------------------------------------------------------------------------------
        // Discovery
        // ------------------------------------------------------------------------------------------
        private void ScanDevices()
        {
            IMMDeviceCollection col;
            if (_enumerator.EnumAudioEndpoints(EDataFlow.Render, AudioConst.DEVICE_STATE_ACTIVE, out col) != 0 || col == null) return;
            var seen = new HashSet<string>();
            try
            {
                uint n;
                col.GetCount(out n);
                for (uint i = 0; i < n; i++)
                {
                    IMMDevice dev;
                    if (col.Item(i, out dev) != 0 || dev == null) continue;
                    try
                    {
                        string id;
                        if (dev.GetId(out id) != 0 || id == null) continue;
                        seen.Add(id);
                        if (_managers.ContainsKey(id)) continue;
                        Guid iid = typeof(IAudioSessionManager2).GUID;
                        object o;
                        if (dev.Activate(ref iid, AudioConst.CLSCTX_ALL, IntPtr.Zero, out o) == 0 && o != null)
                            _managers[id] = (IAudioSessionManager2)o;
                    }
                    finally { Release(dev, false); }
                }
            }
            finally { Release(col, false); }

            foreach (var gone in _managers.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                Release(_managers[gone], true);
                _managers.Remove(gone);
            }
        }

        private void ScanSessions()
        {
            foreach (var s in _sessions.Values) s.Seen = false;
            foreach (var mgr in _managers.Values)
            {
                IAudioSessionEnumerator en = null;
                try
                {
                    if (mgr.GetSessionEnumerator(out en) != 0 || en == null) continue;
                    int count;
                    if (en.GetCount(out count) != 0) continue;
                    for (int i = 0; i < count; i++)
                    {
                        IAudioSessionControl2 ctl;
                        if (en.GetSession(i, out ctl) != 0 || ctl == null) continue;
                        TrackSession(ctl);
                    }
                }
                catch (Exception ex) { Log.Write("session scan: " + ex.Message); }
                finally { if (en != null) Release(en, false); }
            }

            foreach (var s in _sessions.Values.ToList())
            {
                AudioSessionState st = AudioSessionState.Expired;
                if (s.Seen)
                {
                    try { if (s.Control.GetState(out st) != 0) st = AudioSessionState.Expired; }
                    catch { st = AudioSessionState.Expired; }
                }
                s.State = st;
                if (st == AudioSessionState.Expired) RemoveSession(s);
            }

            var livePids = new HashSet<uint>(_sessions.Values.Select(s => s.Pid));
            foreach (var pid in _procs.Keys.Where(p => !livePids.Contains(p)).ToList()) _procs.Remove(pid);
        }

        private void TrackSession(IAudioSessionControl2 ctl)
        {
            string iid = null;
            try { ctl.GetSessionInstanceIdentifier(out iid); } catch { }
            if (iid == null) { Release(ctl, false); return; }

            Session existing;
            if (_sessions.TryGetValue(iid, out existing))
            {
                existing.Seen = true;
                // Same COM object comes back as the same wrapper; only let go of a genuinely new one.
                if (!ReferenceEquals(existing.Control, ctl)) Release(ctl, false);
                return;
            }
            if (_ignored.Contains(iid)) { Release(ctl, false); return; }

            uint pid = 0;
            bool system = false;
            try
            {
                system = ctl.IsSystemSoundsSession() == 0;
                ctl.GetProcessId(out pid);
            }
            catch { }
            if (system || pid == 0) { _ignored.Add(iid); Release(ctl, false); return; }

            var pi = ResolveProc(pid);
            if (pi.Skip) { _ignored.Add(iid); Release(ctl, false); return; }

            var s = new Session
            {
                InstanceId = iid,
                Control = ctl,
                Volume = ctl as ISimpleAudioVolume,
                Meter = ctl as IAudioMeterInformation,
                Pid = pid,
                Key = pi.Key,
                Exe = pi.Exe,
                Seen = true,
            };
            _sessions[iid] = s;
            var id = GetOrCreateApp(pi);
            FixStaleSavedVolume(s, id);
        }

        private void RemoveSession(Session s)
        {
            if (s.Saved >= 0) SetVolume(s, s.Saved);
            _sessions.Remove(s.InstanceId);
            Release(s.Control, true);
        }

        private ProcInfo ResolveProc(uint pid)
        {
            ProcInfo pi;
            if (_procs.TryGetValue(pid, out pi)) return pi;
            pi = new ProcInfo { Pid = pid };
            _procs[pid] = pi;
            if (pid == _ourPid) { pi.Skip = true; return pi; }

            string path = ProcessUtil.GetPath(pid);
            string exe = path != null ? Path.GetFileName(path).ToLowerInvariant() : null;
            if (exe == null)
            {
                try { using (var p = Process.GetProcessById((int)pid)) exe = p.ProcessName.ToLowerInvariant() + ".exe"; }
                catch { pi.Skip = true; return pi; }
            }
            if (exe == "msedgewebview2.exe")
            {
                uint host = ProcessUtil.HostOfWebView(pid);
                if (host == 0 || host == _ourPid) { pi.Skip = true; return pi; }
                string hostPath = ProcessUtil.GetPath(host);
                if (hostPath == null) { pi.Skip = true; return pi; }
                path = hostPath;
                exe = Path.GetFileName(hostPath).ToLowerInvariant();
            }
            pi.Exe = exe;
            pi.Path = path;
            pi.Key = Keys.ForApp(exe);
            pi.Name = ProcessUtil.FriendlyName(path, exe);
            return pi;
        }

        private Identity GetOrCreateApp(ProcInfo pi)
        {
            Identity id;
            if (_ids.TryGetValue(pi.Key, out id))
            {
                if (id.ExePath == null) id.ExePath = pi.Path;
                return id;
            }
            id = new Identity { Key = pi.Key, Type = "app", Name = pi.Name, Exe = pi.Exe, ExePath = pi.Path, Music = Keys.IsMusicApp(pi.Exe) };
            _ids[pi.Key] = id;
            return id;
        }

        // ------------------------------------------------------------------------------------------
        // Metering and the ducking decision
        // ------------------------------------------------------------------------------------------
        private void MeterTick(double now)
        {
            foreach (var id in _ids.Values) { id.RawLevel = 0f; id.AnyActiveSession = false; id.SessionCount = 0; }
            foreach (var s in _sessions.Values)
            {
                Identity id;
                if (s.Key == null || !_ids.TryGetValue(s.Key, out id)) continue;
                id.SessionCount++;
                if (s.State == AudioSessionState.Active) id.AnyActiveSession = true;
                if (s.Meter == null) continue;
                float peak = 0f;
                try { if (s.Meter.GetPeakValue(out peak) != 0) peak = 0f; } catch { peak = 0f; }
                if (peak > id.RawLevel) id.RawLevel = peak;
            }

            foreach (var id in _ids.Values)
            {
                float shown;
                if (id.Type == "app")
                {
                    id.Playing = id.Activity.Update(now, id.RawLevel > PeakThreshold, AppAttackMs, AppHoldMs);
                    shown = id.RawLevel;
                }
                else
                {
                    bool audible = false;
                    float browserLevel = 0f;
                    foreach (var t in id.Tabs)
                    {
                        if (!t.Audible) continue;
                        audible = true;
                        Identity b;
                        if (!t.Muted && t.BrowserKey != null && _ids.TryGetValue(t.BrowserKey, out b)) browserLevel = Math.Max(browserLevel, b.RawLevel);
                    }
                    id.Playing = id.Activity.Update(now, audible, 0, SiteHoldMs);
                    shown = browserLevel;
                }
                id.Level = shown >= id.Level ? shown : id.Level * 0.7f + shown * 0.3f;
            }
        }

        private bool IsPresent(Identity id, double now)
        {
            if (id.Type == "site") return id.Tabs.Count > 0;
            if (id.SessionCount == 0) return false;
            if (_hiddenApps.Contains(id.Key)) return false;     // its tabs are listed one by one instead
            if (id.Ducked || id.Gain < 0.999) return true;
            return id.Activity.EverHeard && now - id.Activity.LastHeard < LingerMs;
        }

        private void PlanTick(double now, double dt)
        {
            foreach (var id in _ids.Values)
            {
                bool present = IsPresent(id, now);
                if (present && !id.Present) OnBecamePresent(id);
                id.Present = present;
            }

            var items = new List<PlanItem>();
            foreach (var key in _settings.Order)
            {
                Identity id;
                if (!_ids.TryGetValue(key, out id) || !id.Present) continue;
                items.Add(new PlanItem
                {
                    Key = id.Key,
                    Active = id.Playing,
                    Exempt = _settings.Exempt.Contains(id.Key),
                    CurrentlyDucked = id.Ducked,
                    MaybePlaying = id.Type == "app" ? id.AnyActiveSession : id.Tabs.Any(t => t.MutedByUs),
                });
            }

            var plan = DuckPlanner.Plan(items, _settings.Enabled);
            foreach (var key in plan.AssumedActive)
            {
                var id = _ids[key];
                id.Activity.Assume(now);
                id.Playing = true;
            }
            _leader = plan.Leader;

            foreach (var id in _ids.Values)
            {
                bool duck = false;
                string by = null;
                if (id.Present)
                {
                    plan.Duck.TryGetValue(id.Key, out duck);
                    plan.DuckedBy.TryGetValue(id.Key, out by);
                }
                id.DuckedBy = duck ? by : null;
                if (id.Type == "app") ApplyApp(id, duck, dt);
                else ApplySite(id, duck, now, dt);
            }
        }

        private void OnBecamePresent(Identity id)
        {
            if (!_settings.Order.Contains(id.Key))
            {
                _settings.Order.Insert(Keys.InsertIndex(_settings.Order, id.Music), id.Key);
                _settings.Unacked.Add(id.Key);
                _settingsDirty = true;
                Log.Write("new source " + id.Key + (id.Music ? " (music, placed last)" : " (placed first)"));
            }
            if (id.Type == "app" && !id.IconTried)
            {
                id.IconTried = true;
                id.IconUrl = ExtractIcon(id);
            }
            _pushRequested = true;
        }

        private void ApplyApp(Identity id, bool duck, double dt)
        {
            id.Ducked = duck;
            if (!duck && id.Gain >= 1.0) return;          // steady state: leave the app's volume alone

            var sessions = _sessions.Values.Where(s => s.Key == id.Key).ToList();
            if (duck) foreach (var s in sessions) Capture(s);

            id.Gain = Fade.Step(id.Gain, duck ? 0.0 : 1.0, dt, _settings.FadeOutMs, _settings.FadeInMs);

            if (!duck && id.Gain >= 1.0)
            {
                foreach (var s in sessions)
                {
                    if (s.Saved < 0) continue;
                    SetVolume(s, s.Saved);
                    s.Saved = -1f;
                    s.LastApplied = -1f;
                }
                id.Gain = 1.0;
                ForgetSavedVolume(id.Exe);
                return;
            }

            double curve = id.Gain * id.Gain;              // eases the fade so it sounds even
            foreach (var s in sessions)
            {
                if (s.Saved < 0) continue;
                float want = (float)(s.Saved * curve);
                if (s.LastApplied < 0 || Math.Abs(want - s.LastApplied) > 0.0005f)
                {
                    SetVolume(s, want);
                    s.LastApplied = want;
                }
            }
        }

        private void Capture(Session s)
        {
            if (s.Saved >= 0 || s.Volume == null) return;
            float v;
            try { if (s.Volume.GetMasterVolume(out v) != 0) return; } catch { return; }
            s.Saved = v;
            s.LastApplied = v;
            double prev;
            if (!_settings.SavedVolumes.TryGetValue(s.Exe, out prev) || prev < v)
            {
                _settings.SavedVolumes[s.Exe] = v;
                _settings.Save();                           // written straight away: this is what saves us after a crash
            }
        }

        private void ForgetSavedVolume(string exe)
        {
            if (exe == null || !_settings.SavedVolumes.ContainsKey(exe)) return;
            if (_sessions.Values.Any(s => s.Exe == exe && s.Saved >= 0)) return;
            _settings.SavedVolumes.Remove(exe);
            _settingsDirty = true;
        }

        /// <summary>If we went away while an app was ducked, Windows remembers it at 0. Put it back when it shows up again.</summary>
        private void FixStaleSavedVolume(Session s, Identity id)
        {
            double saved;
            if (id.Ducked || id.Gain < 1.0 || s.Exe == null || !_settings.SavedVolumes.TryGetValue(s.Exe, out saved)) return;
            float cur;
            try { if (s.Volume == null || s.Volume.GetMasterVolume(out cur) != 0) return; } catch { return; }
            if (cur < 0.02f && saved > cur)
            {
                SetVolume(s, (float)saved);
                Log.Write("put " + s.Exe + " back to " + saved.ToString("0.00", CultureInfo.InvariantCulture) + " after an unclean exit");
            }
            _settings.SavedVolumes.Remove(s.Exe);
            _settingsDirty = true;
        }

        private static void SetVolume(Session s, float v)
        {
            if (s.Volume == null) return;
            if (v < 0f) v = 0f;
            if (v > 1f) v = 1f;
            try { s.Volume.SetMasterVolume(v, ref EventContext); } catch { }
        }

        /// <summary>
        /// The connector does the real fade inside the browser (see browser-extension/background.js) and then mutes
        /// the tab while it waits. Here we only say which way each tab should go, once, and ask again if it doesn't.
        /// </summary>
        private void ApplySite(Identity id, bool duck, double now, double dt)
        {
            id.Ducked = duck;
            id.Gain = Fade.Step(id.Gain, duck ? 0.0 : 1.0, dt, _settings.FadeOutMs, _settings.FadeInMs);   // mirrors the browser, for the rack
            foreach (var t in id.Tabs)
            {
                string k = t.Conn + ":" + t.Id;
                TabRequest r;
                _tabRequests.TryGetValue(k, out r);
                if (duck)
                {
                    if (t.Muted && !t.MutedByUs) continue;          // muted by the user: already quiet, and theirs
                    if (r == null || !r.Duck) RequestTab(t, k, true, now);
                    else if (!t.Muted && now - r.At > _settings.FadeOutMs + TabRetryMs) RequestTab(t, k, true, now);
                }
                else if (r != null && r.Duck)
                {
                    RequestTab(t, k, false, now);                   // bring it back, even if it is still on its way down
                }
                else if (t.MutedByUs && (r == null || now - r.At > _settings.FadeInMs + TabRetryMs))
                {
                    RequestTab(t, k, false, now);                   // left muted by an earlier run, or the request was lost
                }
            }
        }

        private void RequestTab(TabInfo t, string k, bool duck, double now)
        {
            if (_server == null) return;
            _tabRequests[k] = new TabRequest { Duck = duck, At = now };
            _server.Send(t.Conn, Json.Stringify(new Dictionary<string, object>
            {
                { "type", "mute" }, { "tabId", t.Id }, { "muted", duck }, { "fadeMs", duck ? _settings.FadeOutMs : _settings.FadeInMs },
            }));
        }

        private void RestoreAll()
        {
            foreach (var s in _sessions.Values)
            {
                if (s.Saved < 0) continue;
                SetVolume(s, s.Saved);
                s.Saved = -1f;
            }
            foreach (var id in _ids.Values) { id.Gain = 1.0; id.Ducked = false; }
            if (_server != null)
                foreach (var c in _conns.Values)
                    foreach (var t in c.Tabs)
                    {
                        TabRequest r;
                        bool fading = _tabRequests.TryGetValue(c.Id + ":" + t.Id, out r) && r.Duck;
                        if (t.MutedByUs || fading)
                            _server.Send(c.Id, Json.Stringify(new Dictionary<string, object> { { "type", "mute" }, { "tabId", t.Id }, { "muted", false }, { "fadeMs", 0 } }));
                    }
            _tabRequests.Clear();
            _settings.SavedVolumes.Clear();
        }

        // ------------------------------------------------------------------------------------------
        // Presentation
        // ------------------------------------------------------------------------------------------
        private void RefreshTitles()
        {
            foreach (var id in _ids.Values)
            {
                if (id.Type != "app" || !id.Present) continue;
                if (ProcessUtil.IsBrowser(id.Exe)) { id.Subtitle = null; continue; }
                id.Subtitle = CleanWindowTitle(ProcessUtil.MainWindowTitle(id.Exe), id.Name);
            }
        }

        private static string CleanWindowTitle(string title, string name)
        {
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(name)) return null;
            if (title.Equals(name, StringComparison.OrdinalIgnoreCase)) return null;
            if (title.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase)) return null;   // "Spotify Premium" while paused
            foreach (var sep in new[] { " - ", " — ", " | " })
                if (title.EndsWith(sep + name, StringComparison.OrdinalIgnoreCase))
                    title = title.Substring(0, title.Length - sep.Length - name.Length);
            if (title.Length > 100) title = title.Substring(0, 99) + "…";
            return title;
        }

        private string ExtractIcon(Identity id)
        {
            if (string.IsNullOrEmpty(id.ExePath)) return null;
            string file = new string(id.Exe.Select(ch => char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' ? ch : '_').ToArray()) + ".png";
            string full = Path.Combine(_paths.IconsDir, file);
            try
            {
                if (!File.Exists(full) && !ProcessUtil.SaveIconPng(id.ExePath, full, 64)) return null;
                return "https://icons.soundboard.example/" + Uri.EscapeDataString(file);
            }
            catch (Exception ex)
            {
                Log.Write("icon for " + id.Exe + ": " + ex.Message);
                return null;
            }
        }

        private void Push()
        {
            var handler = StateReady;
            if (handler == null) return;
            var sources = new List<object>();
            foreach (var key in _settings.Order)
            {
                Identity id;
                if (_ids.TryGetValue(key, out id) && id.Present) sources.Add(Describe(id));
            }
            var browsers = _conns.Values.Where(c => c.Hello)
                .Select(c => (object)new Dictionary<string, object> { { "id", c.Id }, { "name", c.Name }, { "tabs", c.Tabs.Count } })
                .ToList();
            var msg = new Dictionary<string, object>
            {
                { "type", "state" },
                { "enabled", _settings.Enabled },
                { "onboarded", _settings.Onboarded },
                { "leader", _leader },
                { "sources", sources },
                { "browsers", browsers },
                { "port", _server != null ? _server.Port : 0 },
                { "fadeOutMs", _settings.FadeOutMs },
                { "fadeInMs", _settings.FadeInMs },
            };
            handler(Json.Stringify(msg));
        }

        private Dictionary<string, object> Describe(Identity id)
        {
            var d = new Dictionary<string, object>
            {
                { "key", id.Key },
                { "type", id.Type },
                { "name", id.Name },
                { "level", Math.Round(id.Level, 3) },
                { "playing", id.Playing },
                { "ducked", id.Ducked },
                { "duckedBy", id.DuckedBy },
                { "gain", Math.Round(id.Gain, 3) },
                { "exempt", _settings.Exempt.Contains(id.Key) },
                { "isNew", _settings.Unacked.Contains(id.Key) },
                { "music", id.Music },
                // still producing sound underneath, even while faded to zero
                { "active", id.Type == "app" ? id.AnyActiveSession : id.Tabs.Any(t => t.Audible) },
            };
            if (id.Type == "app")
            {
                d["exe"] = id.Exe;
                d["subtitle"] = id.Subtitle;
                d["icon"] = id.IconUrl;
                d["browser"] = ProcessUtil.IsBrowser(id.Exe);
            }
            else
            {
                d["host"] = id.Host;
                d["tabs"] = id.Tabs
                    .OrderByDescending(t => t.Audible)
                    .Select(t => (object)new Dictionary<string, object>
                    {
                        { "id", t.Conn + ":" + t.Id },
                        { "title", t.Title },
                        { "url", t.Url },
                        { "favicon", t.Favicon },
                        { "audible", t.Audible },
                        { "muted", t.Muted },
                        { "mutedByUs", t.MutedByUs },
                        { "browser", t.Browser },
                    })
                    .ToList();
            }
            return d;
        }

        // ------------------------------------------------------------------------------------------
        // Commands from the widget UI
        // ------------------------------------------------------------------------------------------
        public void HandleUiCommand(Dictionary<string, object> msg)
        {
            Post(() => ApplyUiCommand(msg));
        }

        private void ApplyUiCommand(Dictionary<string, object> msg)
        {
            string key = Json.Str(msg, "key");
            switch (Json.Str(msg, "type"))
            {
                case "reorder":
                    var keys = Json.Arr(msg, "keys").Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)).Where(k => k != null && _ids.ContainsKey(k)).ToList();
                    if (keys.Count == 0) break;
                    _settings.Order = Keys.MergeOrder(_settings.Order, keys);
                    foreach (var k in keys) _settings.Unacked.Remove(k);
                    _settingsDirty = true;
                    break;
                case "setEnabled":
                    _settings.Enabled = Json.Bool(msg, "value", true);
                    _settingsDirty = true;
                    break;
                case "setExempt":
                    if (key == null) break;
                    if (Json.Bool(msg, "value")) _settings.Exempt.Add(key); else _settings.Exempt.Remove(key);
                    _settingsDirty = true;
                    break;
                case "ack":
                    if (key != null && _settings.Unacked.Remove(key)) _settingsDirty = true;
                    break;
                case "ackAll":
                    if (_settings.Unacked.Count > 0) { _settings.Unacked.Clear(); _settingsDirty = true; }
                    break;
                case "onboarded":
                    _settings.Onboarded = Json.Bool(msg, "value", true);
                    _settingsDirty = true;
                    break;
                case "focus":
                    FocusSource(key, Json.Str(msg, "tab"));
                    break;
                case "setFades":
                    int fadeOut = Fade.Clamp(Json.Num(msg, "fadeOutMs", _settings.FadeOutMs), Fade.MaxOutMs, _settings.FadeOutMs);
                    int fadeIn = Fade.Clamp(Json.Num(msg, "fadeInMs", _settings.FadeInMs), Fade.MaxInMs, _settings.FadeInMs);
                    if (fadeOut == _settings.FadeOutMs && fadeIn == _settings.FadeInMs) break;
                    _settings.FadeOutMs = fadeOut;
                    _settings.FadeInMs = fadeIn;
                    _settingsDirty = true;
                    Log.Write("fades: out " + fadeOut + " ms, in " + fadeIn + " ms");
                    break;
            }
            _pushRequested = true;
        }

        private void FocusSource(string key, string tabRef)
        {
            Identity id;
            if (key == null || !_ids.TryGetValue(key, out id)) return;
            if (id.Type == "app") { ProcessUtil.FocusApp(id.Exe); return; }
            var tab = id.Tabs.FirstOrDefault(t => (t.Conn + ":" + t.Id) == tabRef)
                      ?? id.Tabs.FirstOrDefault(t => t.Audible)
                      ?? id.Tabs.FirstOrDefault();
            if (tab != null && _server != null)
                _server.Send(tab.Conn, Json.Stringify(new Dictionary<string, object> { { "type", "focus" }, { "tabId", tab.Id } }));
        }

        // ------------------------------------------------------------------------------------------
        // Browser extension
        // ------------------------------------------------------------------------------------------
        private void OnConnected(int connId)
        {
            _conns[connId] = new BrowserConn { Id = connId };
        }

        private void OnDisconnected(int connId)
        {
            BrowserConn c;
            if (_conns.TryGetValue(connId, out c)) Log.Write("browser disconnected: " + (c.Name ?? "?"));
            _conns.Remove(connId);
            RebuildTabs();
            _pushRequested = true;
        }

        private void OnExtensionMessage(int connId, string text)
        {
            BrowserConn c;
            if (!_conns.TryGetValue(connId, out c)) return;
            Dictionary<string, object> msg;
            try { msg = Json.ParseObject(text); } catch { return; }
            if (msg == null) return;
            switch (Json.Str(msg, "type"))
            {
                case "hello":
                    c.Name = Json.Str(msg, "browser") ?? "Browser";
                    c.Exe = BrowserExe(c.Name);
                    c.Hello = true;
                    Log.Write("browser connected: " + c.Name + " (" + (c.Exe ?? "unknown exe") + ")");
                    _server.Send(connId, Json.Stringify(new Dictionary<string, object> { { "type", "welcome" }, { "app", "Sound Board" }, { "version", AppInfo.Version } }));
                    RebuildTabs();
                    break;
                case "tabs":
                    c.Tabs = ParseTabs(c, Json.Arr(msg, "tabs"));
                    RebuildTabs();
                    break;
            }
            _pushRequested = true;
        }

        private static List<TabInfo> ParseTabs(BrowserConn c, List<object> raw)
        {
            var list = new List<TabInfo>();
            foreach (var o in raw)
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                list.Add(new TabInfo
                {
                    Conn = c.Id,
                    Id = (int)Json.Num(d, "id", -1),
                    WindowId = (int)Json.Num(d, "windowId", -1),
                    Title = Json.Str(d, "title") ?? "",
                    Url = Json.Str(d, "url") ?? "",
                    Favicon = Json.Str(d, "favIconUrl") ?? "",
                    Audible = Json.Bool(d, "audible"),
                    Muted = Json.Bool(d, "muted"),
                    MutedByUs = Json.Bool(d, "mutedByUs"),
                    Active = Json.Bool(d, "active"),
                    Browser = c.Name,
                });
            }
            return list;
        }

        private void RebuildTabs()
        {
            foreach (var id in _ids.Values) if (id.Type == "site") id.Tabs.Clear();
            foreach (var c in _conns.Values)
            {
                if (!c.Hello) continue;
                string browserKey = c.Exe != null ? Keys.ForApp(c.Exe) : null;
                foreach (var t in c.Tabs)
                {
                    string host = Keys.HostOf(t.Url) ?? "page";
                    string key = Keys.ForSite(host);
                    Identity id;
                    if (!_ids.TryGetValue(key, out id))
                    {
                        id = new Identity { Key = key, Type = "site", Host = host, Name = host, Music = Keys.IsMusicSite(host) };
                        _ids[key] = id;
                    }
                    t.Key = key;
                    t.BrowserKey = browserKey;
                    id.Tabs.Add(t);
                }
            }
            _hiddenApps = new HashSet<string>(_conns.Values.Where(c => c.Hello && c.Exe != null).Select(c => Keys.ForApp(c.Exe)));
            var open = new HashSet<string>(_conns.Values.SelectMany(c => c.Tabs.Select(t => c.Id + ":" + t.Id)));
            foreach (var gone in _tabRequests.Keys.Where(k => !open.Contains(k)).ToList()) _tabRequests.Remove(gone);
        }

        private void PingBrowsers()
        {
            if (_server == null) return;
            foreach (var c in _conns.Values) _server.Send(c.Id, "{\"type\":\"ping\"}");
        }

        private static string BrowserExe(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("opera")) return "opera.exe";
            if (n.Contains("brave")) return "brave.exe";
            if (n.Contains("edge")) return "msedge.exe";
            if (n.Contains("vivaldi")) return "vivaldi.exe";
            if (n.Contains("arc")) return "arc.exe";
            if (n.Contains("chrome") || n.Contains("chromium")) return "chrome.exe";
            if (n.Contains("firefox")) return "firefox.exe";
            return null;
        }

        private static void Release(object o, bool final)
        {
            if (o == null || !Marshal.IsComObject(o)) return;
            try
            {
                if (final) Marshal.FinalReleaseComObject(o);
                else Marshal.ReleaseComObject(o);
            }
            catch { }
        }
    }
}
