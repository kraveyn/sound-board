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
        public string DeviceId;          // the output device it plays on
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
        public string Hold;          // what the connector is doing to it: fading | paused | muted | left | null
        public bool Audible, Muted, MutedByUs, Active;
        public bool HasMedia, CanNext, CanPrevious;   // what the widget's play, next and previous can do in it (connector 0.6+)
        public double OwnLevel = -1; // its own volume, set on its row (connector 0.5+ remembers it); -1 = the site's

        /// <summary>Paused, muted or on its way there because of Sound Board, so it will play again once let go.</summary>
        public bool HeldByUs { get { return MutedByUs || Hold == "paused" || Hold == "muted" || Hold == "fading"; } }
    }

    internal sealed class BrowserConn
    {
        public int Id;
        public string ClientId;      // its pairing (Pairing.cs): set once it has proved itself
        public string Name, Exe, Version;
        public bool Hello;
        public bool Pauses;          // a connector new enough to pause tabs (0.3+); older ones can only mute
        public int Protocol = 1;     // 2 (connector 0.4+): a remote control, the app decides every step (see TabHoldLogic)
        public string Install;       // development (loaded from a folder) | normal (from a store) | ...
        public HashSet<string> Features = new HashSet<string>();
        public bool SiteAccess = true;   // protocol 2: the person allowed it into pages; without it tabs can only be muted
        public string Update;        // null | updating | moved (reloaded and still old: loaded from another folder)
        public List<TabInfo> Tabs = new List<TabInfo>();
    }

    /// <summary>One row of the rack: a desktop app (all of its audio sessions) or one browser tab (type "site").</summary>
    internal sealed class Identity
    {
        public string Key, Type, Name, Exe, ExePath, Host, IconUrl, Subtitle, DuckedBy, DippedBy;
        public string SiteKey;       // a tab's site ("site:youtube.com"): where the site's new tabs go, and what they start with
        public double OwnLevel = -1, OwnLevelAt = double.NegativeInfinity;   // a tab's volume just set on its row
        public bool Music, Present, Ducked, Playing, AnyActiveSession, IconTried;
        public bool Dipped;          // turned down part of the way for a short sound above it, or on its way back up from that
        public bool BlipNow;         // a short sound of its own is sounding (as near to the moment as can be told)
        public int SessionCount;
        public float RawLevel, Level;
        public double Gain = 1.0;
        public Hold Hold = Hold.None;
        public double HoldAt, PlaySentAt = double.NegativeInfinity, SoundingSince = -1;
        public string MediaAppId;    // the player we paused, so we can play the same one again
        public readonly Activity Activity = new Activity();
        public readonly Bursts Bursts = new Bursts();   // short sounds (chess moves, pings) or long ones
        public readonly Activity Blip = new Activity();  // BlipNow, with a short hold
        public readonly List<TabInfo> Tabs = new List<TabInfo>();
        /// <summary>How it reaches the speakers when not simply through Windows' mixer (an ASIO driver, exclusive mode).</summary>
        public OutputInfo Out;
    }

    /// <summary>
    /// Owns every Core Audio object on one MTA thread. Every 50 ms it reads the peak meters, decides which sources
    /// are held (see <see cref="DuckPlanner"/>), fades apps out and pauses them through Windows' media controls (or
    /// turns them down when they can't be paused, see <see cref="HoldLogic"/>), and asks the browser connector to do
    /// the same with tabs. Everything else talks to it by posting actions onto its queue.
    /// </summary>
    internal sealed class AudioEngine
    {
        private const int TickMs = 50;
        private const double DevicesEveryMs = 4000, ScanEveryMs = 1000, TitlesEveryMs = 2000, PushEveryMs = 100;
        private const double BarPushEveryMs = 400;                  // while the widget is only its bar: it shows one light
        private const double OwnLevelTrustMs = 3000;                // a tab's volume set here wins over older lists from the browser
        private const double PingEveryMs = 20000, SaveDelayMs = 800, IgnoredResetMs = 60000;
        private const float PeakThreshold = 0.0015f;                 // about -56 dBFS
        private const double AppAttackMs = 50, AppHoldMs = 1500, SiteHoldMs = 500;
        private const double TabRetryMs = 1500;                     // ask a tab again if it hasn't followed by then
        private const double HoldRetryMs = 4000;                    // a tab pause takes a moment longer: the connector checks it went quiet
        private const double PlayGraceMs = 2000;                    // after "play", count the player as playing until Windows catches up
        private const double LingerMs = 30 * 60 * 1000;             // a silent source stays in the rack this long
        private static Guid EventContext = new Guid("5d0b3a51-7f3e-4b8f-9d0e-1f6a2b9c7e41");

        private readonly Settings _settings;
        private readonly AppPaths _paths;
        private readonly MediaControls _media;
        private ExtensionServer _server;
        private Pairing _pairing;
        private Updater _updater;
        private double _unpairedAt = double.NegativeInfinity;        // a connector that isn't paired knocked (for the widget's notice)
        private string _unpairedBrowser;
        private bool _unpairedDismissed;                                // "Not now" on the notice: quiet until the app restarts
        private readonly HashSet<string> _forgotten = new HashSet<string>();   // forgotten this run: their knocking stays quiet
        private const double UnpairedShownMs = 60000;
        private IAudioEndpointVolume _endpoint;                     // the default output device's own volume
        private string _endpointId;
        private readonly ConcurrentQueue<Action> _queue = new ConcurrentQueue<Action>();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private Thread _thread;
        private volatile bool _stop, _pushRequested, _settingsDirty;

        /// <summary>Set by the window: only build UI snapshots while someone can see them.</summary>
        public volatile bool UiActive;
        /// <summary>Set by the window while it is only its bar: snapshots come less often.</summary>
        public volatile bool UiCollapsed;
        /// <summary>Watch only: plan as usual but never touch a volume, a player or a tab (the sandbox copy).</summary>
        public bool Passive;
        /// <summary>With Passive, for testing the connector: browser tabs are paused and muted for real, while apps are
        /// still only watched and take no part in deciding who plays.</summary>
        public bool TabsOnly;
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
        private readonly TabDriver _tabs;                            // tabs of protocol 2 connectors
        /// <summary>browser name -> the connector version we asked it to reload into, and when</summary>
        private readonly Dictionary<string, KeyValuePair<string, double>> _updateAsked = new Dictionary<string, KeyValuePair<string, double>>();
        private const double UpdateWindowMs = 2 * 60 * 1000;         // asked within this long and still old: the reload didn't bring the new files
        private const double UpdatingShownMs = 15000;                // a browser that is reloading its connector stays listed this long
        private readonly uint _ourPid = (uint)Process.GetCurrentProcess().Id;
        private string _leader;
        private double _now;
        /// <summary>The decks the person tapped: only these are heard until they are tapped off. Not saved.</summary>
        private readonly HashSet<string> _spotlight = new HashSet<string>();
        private int _commandSeq = 1000000000;
        /// <summary>Music apps and other apps that take the speakers for themselves (see <see cref="StudioRules"/>).</summary>
        private StudioWatcher _studio;
        private bool _outputTaken;                                  // some app holds the default output in Windows' exclusive mode
        private const double StudioEveryMs = 1000;                       // ids of one-off tab commands (play, pause, next, previous)

        public AudioEngine(Settings settings, AppPaths paths, MediaControls media)
        {
            _settings = settings;
            _paths = paths;
            _media = media;
            _tabs = new TabDriver((conn, json) => { if (_server != null) _server.Send(conn, json); });
        }

        public bool Enabled { get { return _settings.Enabled; } }

        public void AttachServer(ExtensionServer server, Pairing pairing)
        {
            _server = server;
            _pairing = pairing;
            pairing.Changed += () => { _pushRequested = true; _wake.Set(); };
            server.Refused += (clientId, browser) => Post(() =>
            {
                if (_unpairedDismissed || (clientId != null && _forgotten.Contains(clientId))) return;
                _unpairedAt = _now;
                _unpairedBrowser = browser;
                _pushRequested = true;
            });
            server.Connected += (id, clientId) => Post(() => OnConnected(id, clientId));
            server.Disconnected += id => Post(() => OnDisconnected(id));
            server.MessageReceived += (id, text) => Post(() => OnExtensionMessage(id, text));
        }

        public void AttachUpdater(Updater updater)
        {
            _updater = updater;
            updater.Changed += () => { _pushRequested = true; _wake.Set(); };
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
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0,-34} {1,-22} present={2} playing={3} heard={4} sessions={5} music={6} hold={7}",
                        id.Key, id.Name, id.Present, id.Playing, id.Activity.EverHeard, id.SessionCount, id.Music, id.Hold));
                sb.AppendLine("media players:");
                if (_media != null)
                    foreach (var m in _media.Sessions)
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0,-50} exe={1} playing={2} paused={3}", m.AppId, m.Exe ?? "?", m.Playing, m.Paused));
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

            _studio = new StudioWatcher(_ourPid);
            var clock = Stopwatch.StartNew();
            double lastStudio = -1e9;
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
                    _studio.UpdateFront();
                    if (now - lastStudio >= StudioEveryMs) { ScanStudio(now); lastStudio = now; }
                    if (now - lastIgnoredReset >= IgnoredResetMs) { _ignored.Clear(); lastIgnoredReset = now; }
                    MeterTick(now);
                    double dt = Math.Min(250, Math.Max(0, now - lastTick));
                    lastTick = now;
                    PlanTick(now, dt);
                    if (now - lastTitles >= TitlesEveryMs) { RefreshTitles(); lastTitles = now; }
                    if (now - lastPing >= PingEveryMs) { PingBrowsers(); lastPing = now; }
                    if (_pairing != null) _pairing.Tick();
                    if (_unpairedAt > double.NegativeInfinity && now - _unpairedAt >= UnpairedShownMs) { _unpairedAt = double.NegativeInfinity; _unpairedBrowser = null; _pushRequested = true; }
                    if (_pushRequested || (UiActive && now - lastPush >= (UiCollapsed ? BarPushEveryMs : PushEveryMs)))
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
            Release(_endpoint, true);
            _endpoint = null;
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
            RefreshEndpoint();
        }

        /// <summary>Keeps hold of the default output device's volume control, following it when the default changes.</summary>
        private void RefreshEndpoint()
        {
            IMMDevice dev = null;
            try
            {
                string id = null;
                if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out dev) == 0 && dev != null) dev.GetId(out id);
                if (id == _endpointId && (_endpoint != null || id == null)) return;
                Release(_endpoint, true);
                _endpoint = null;
                _endpointId = id;
                if (id == null) return;
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                object o;
                if (dev.Activate(ref iid, AudioConst.CLSCTX_ALL, IntPtr.Zero, out o) == 0 && o != null) _endpoint = (IAudioEndpointVolume)o;
                _pushRequested = true;
            }
            catch (Exception ex) { Log.Write("output volume: " + ex.Message); }
            finally { Release(dev, false); }
        }

        private Dictionary<string, object> DescribeMaster()
        {
            if (_endpoint == null) return null;
            float level;
            bool muted;
            try
            {
                if (_endpoint.GetMasterVolumeLevelScalar(out level) != 0) return null;
                if (_endpoint.GetMute(out muted) != 0) muted = false;
            }
            catch { return null; }
            return new Dictionary<string, object> { { "volume", Math.Round(level, 3) }, { "muted", muted } };
        }

        private void ScanSessions()
        {
            foreach (var s in _sessions.Values) s.Seen = false;
            foreach (var kv in _managers)
            {
                var mgr = kv.Value;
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
                        TrackSession(ctl, kv.Key);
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
            foreach (var id in _ids.Values) if (id.Out != null && id.Out.Alive) livePids.UnionWith(id.Out.Pids);
            foreach (var pid in _procs.Keys.Where(p => !livePids.Contains(p)).ToList()) _procs.Remove(pid);
        }

        private void TrackSession(IAudioSessionControl2 ctl, string deviceId)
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
                DeviceId = deviceId,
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
        // Music apps and apps that take the speakers for themselves (ASIO4ALL, Windows' exclusive mode)
        // ------------------------------------------------------------------------------------------
        private void ScanStudio(double now)
        {
            List<StudioFind> finds;
            try { finds = _studio.Scan(now); }
            catch (Exception ex) { Log.Write("music apps: " + ex.Message); return; }

            // Windows' exclusive mode: only asked while some stream runs on the default output (the holder's does)
            string defaultId = _endpointId;
            bool taken = defaultId != null && _sessions.Values.Any(x => x.State == AudioSessionState.Active && x.DeviceId == defaultId)
                         && StudioWatcher.DefaultOutputTaken(_enumerator);
            if (taken != _outputTaken)
            {
                _outputTaken = taken;
                Log.Write(taken ? "an app took the speakers in Windows' exclusive mode" : "the speakers are free again (exclusive mode ended)");
            }

            var groups = new Dictionary<string, List<KeyValuePair<ProcInfo, StudioFind>>>();
            foreach (var f in finds)
            {
                var pi = ResolveProc(f.Pid);
                if (pi.Skip || pi.Key == null) continue;
                List<KeyValuePair<ProcInfo, StudioFind>> g;
                if (!groups.TryGetValue(pi.Key, out g)) groups[pi.Key] = g = new List<KeyValuePair<ProcInfo, StudioFind>>();
                g.Add(new KeyValuePair<ProcInfo, StudioFind>(pi, f));
            }

            var found = new HashSet<string>();
            foreach (var kv in groups)
            {
                var id = GetOrCreateApp(kv.Value[0].Key);
                var o = id.Out ?? (id.Out = new OutputInfo());
                var main = kv.Value.Select(p => p.Value).OrderByDescending(f => f.Holding).ThenByDescending(f => f.Tray != IntPtr.Zero).First();
                bool wasHolding = o.State.Holding, wasAlive = o.Alive;
                o.State.Key = id.Key;
                o.Alive = true;
                o.Pids.Clear();
                foreach (var p in kv.Value) o.Pids.Add(p.Value.Pid);
                o.Driver = main.Driver;
                o.Mode = main.Mode;
                o.Tray = main.Tray;
                if (o.State.PausedByUs && o.PausedTray != IntPtr.Zero && o.Tray != o.PausedTray)
                {
                    // ASIO4ALL was closed and opened again in it (a new tray window): a fresh driver isn't paused, and a
                    // press meant as "play" would pause it instead
                    Log.Write(id.Exe + ": ASIO4ALL started again in it, so it is no longer paused");
                    o.State.PausedByUs = false;
                    o.State.PausedFor = null;
                    _pushRequested = true;
                }
                if (!o.State.PausedByUs) o.PausedTray = IntPtr.Zero;
                if (main.Asio4All != null) o.Asio4All = main.Asio4All;
                o.Exclusive = false;
                o.State.Holding = kv.Value.Any(p => p.Value.Holding);
                o.State.PauseKeepsHold = true;
                o.Method = o.Tray != IntPtr.Zero && StudioRules.Asio4AllCanPause(o.Asio4All) && !o.PressFailed ? "asio4all" : null;
                if (!wasAlive) Log.Write(id.Exe + ": uses " + o.Driver + " (" + o.Mode + ")");
                if (o.State.Holding != wasHolding) { Log.Write(id.Exe + (o.State.Holding ? ": has the speakers to itself (" + o.Driver + ")" : ": let go of the speakers")); _pushRequested = true; }
                found.Add(id.Key);
            }

            string holderKey = taken ? ExclusiveHolder(defaultId) : null;
            Identity h;
            if (holderKey != null && _ids.TryGetValue(holderKey, out h))
            {
                var o = h.Out ?? (h.Out = new OutputInfo());
                bool wasHolding = o.State.Holding && o.Exclusive;
                o.State.Key = h.Key;
                o.Alive = true;
                if (!found.Contains(h.Key))
                {
                    o.Pids.Clear();
                    foreach (var x in _sessions.Values) if (x.Key == h.Key) o.Pids.Add(x.Pid);
                    o.Driver = "Exclusive mode";
                    o.Mode = "exclusive";
                    o.Tray = IntPtr.Zero;
                    o.Method = null;
                }
                o.Exclusive = true;
                o.State.Holding = true;
                if (o.Method == null)
                {
                    var m = FindMedia(h);
                    if (m != null && m.CanPause) { o.Method = "media"; o.State.PauseKeepsHold = false; }
                }
                if (!wasHolding) { Log.Write(h.Exe + ": has the speakers to itself (Windows' exclusive mode)"); _pushRequested = true; }
                found.Add(h.Key);
            }

            foreach (var id in _ids.Values)
            {
                var o = id.Out;
                if (o == null || found.Contains(id.Key)) continue;
                if (o.State.PausedByUs && o.Method == "media") { o.State.Holding = false; o.Exclusive = false; continue; }   // paused by us: we owe it a play
                if (o.Alive) { Log.Write(id.Exe + ": no longer uses " + (o.Driver ?? "its driver")); _pushRequested = true; }
                o.Alive = false;
                o.Exclusive = false;
                o.Tray = IntPtr.Zero;
                o.State.Holding = false;
                o.State.PausedByUs = false;
                o.State.PausedFor = null;
            }
        }

        /// <summary>Which app holds the default output in exclusive mode: its stream is the one still running there.</summary>
        private string ExclusiveHolder(string deviceId)
        {
            var keys = _sessions.Values.Where(x => x.DeviceId == deviceId && x.State == AudioSessionState.Active && x.Key != null)
                                       .Select(x => x.Key).Distinct().ToList();
            if (keys.Count == 0) return null;
            Identity id;
            foreach (var k in keys) if (_ids.TryGetValue(k, out id) && id.Out != null && id.Out.Exclusive) return k;   // the one we already know
            if (keys.Count == 1) return keys[0];
            foreach (var k in keys) if (_ids.TryGetValue(k, out id) && (StudioWatcher.IsStudioExe(id.Exe) || id.Music)) return k;
            foreach (var k in keys)
            {
                if (!_ids.TryGetValue(k, out id)) continue;
                var m = FindMedia(id);
                if (m != null && m.Playing) return k;
            }
            return null;   // can't tell which: leave them all as they are
        }

        /// <summary>
        /// Runs the music-app rules for every deck that takes the speakers: presses pause or play where they say so,
        /// and returns the ones that keep the speakers now (the rest of the rack waits for them).
        /// </summary>
        private HashSet<string> StudioTick(List<PlanItem> items, double now)
        {
            var takeover = new HashSet<string>();
            var outs = _ids.Values.Where(i => i.Out != null && i.Out.Alive && i.Present).ToList();
            if (outs.Count == 0) return takeover;
            var holders = new HashSet<string>(outs.Where(i => i.Out.Holder).Select(i => i.Key));
            foreach (var id in _settings.Order.Select(k => { Identity i; return _ids.TryGetValue(k, out i) ? i : null; }).Where(i => i != null && outs.Contains(i)))
            {
                var o = id.Out;
                var s = o.State;
                s.Front = _studio.IsFront(o.Pids);
                s.CanPause = o.Method != null;
                s.PauseAllowed = !_settings.NoStudioPause.Contains(id.Key);
                bool wasFront = s.WasFront;
                bool? letsGo = s.LetsGo;
                var step = StudioRules.Next(s, o.Holder ? Wanting(items, id.Key, holders) : null, _settings.Enabled, now);
                if (s.LetsGo != letsGo && s.LetsGo.HasValue) Log.Write(id.Exe + (s.LetsGo.Value ? ": lets go of the speakers by itself when its window is left" : ": keeps the speakers when its window is left"));
                if (s.Front != wasFront) _pushRequested = true;
                if (step.Takeover) takeover.Add(id.Key);
                if (step.Pause) PressStudio(id, true);
                if (step.Resume) PressStudio(id, false);
                if (o.Holder) id.Playing = s.Holding && s.Front && !s.PausedByUs;
            }
            return takeover;
        }

        /// <summary>The first deck from the top, other than the music apps, that wants the speakers: playing, held by us
        /// and waiting to play again, or a player Windows says is playing (its meter can't show it while the speakers are
        /// taken). Short sounds (chess moves, pings) don't count: they would stop the music app for a moment each time.</summary>
        private string Wanting(List<PlanItem> items, string self, HashSet<string> holders)
        {
            foreach (var it in items)
            {
                if (it.Key == self || holders.Contains(it.Key) || it.Short) continue;
                if (it.Active || (it.CurrentlyDucked && it.MaybePlaying)) return it.Key;
                Identity id;
                if (_ids.TryGetValue(it.Key, out id) && id.Type == "app")
                {
                    var m = FindMedia(id);
                    if (m != null && m.Playing) return it.Key;
                }
            }
            return null;
        }

        /// <summary>Pauses a music app (or plays it on) the way it can be: ASIO4ALL's own pause, or Windows' media controls.</summary>
        private void PressStudio(Identity id, bool pause)
        {
            var o = id.Out;
            _pushRequested = true;
            Log.Write(id.Exe + (pause ? ": paused for " + Keys.ForLog(o.State.PausedFor) : ": plays on") + " (through " + (o.Method == "media" ? "Windows' media controls" : "ASIO4ALL") + ")");
            if (Passive) return;
            if (o.Method == "asio4all")
            {
                o.PausedTray = pause ? o.Tray : IntPtr.Zero;
                if (!StudioWatcher.PressAsio4AllPause(o.Tray))
                {
                    o.PausedTray = IntPtr.Zero;
                    o.PressFailed = true;
                    o.Method = null;
                    o.State.PausedByUs = false;
                    o.State.PausedFor = null;
                }
            }
            else if (o.Method == "media" && _media != null)
            {
                var m = FindMedia(id);
                string appId = m != null ? m.AppId : id.MediaAppId;
                if (appId == null) return;
                string exe = id.Exe;
                if (pause) { id.MediaAppId = appId; _media.Pause(appId, ok => { if (!ok) Log.Write(exe + ": Windows did not take the pause"); }); }
                else { _media.Play(appId, ok => { if (!ok) Log.Write(exe + ": Windows did not take the play"); }); id.PlaySentAt = _now; }
            }
        }

        /// <summary>A deck that takes the speakers: Sound Board never turns it down (it can't: its sound goes past
        /// Windows' mixer), it is only paused and played on by the music-app rules.</summary>
        private void ApplyStudio(Identity id, double now, double dt)
        {
            ApplyApp(id, false, false, now, dt);   // anything left from before it took the speakers goes back to normal
            id.Ducked = id.Out.State.PausedByUs;
            id.DuckedBy = id.Out.State.PausedFor;
            id.DippedBy = null;
        }

        private Dictionary<string, object> DescribeOutput(Identity id)
        {
            var o = id.Out;
            var s = o.State;
            return new Dictionary<string, object>
            {
                { "driver", o.Driver },
                { "mode", o.Mode },
                { "holding", s.Holding && !s.PausedByUs },   // paused by ASIO4ALL's own button: the speakers are free again
                { "front", s.Front && !s.PausedByUs },
                { "letsGo", s.LetsGo.HasValue ? (object)s.LetsGo.Value : null },
                { "canPause", o.Method != null },
                { "pauseAllowed", !_settings.NoStudioPause.Contains(id.Key) },
                { "metered", o.Metered },
                { "tip", StudioRules.Tip(s, o.Asio4AllTooOld, _now) },
            };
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

            // a tab's own sound can only be told on its browser's meter while no other tab of that browser makes sound
            var audibleIn = new Dictionary<string, int>();
            foreach (var id in _ids.Values)
                foreach (var t in id.Tabs)
                    if (t.Audible && t.BrowserKey != null) { int n; audibleIn.TryGetValue(t.BrowserKey, out n); audibleIn[t.BrowserKey] = n + 1; }

            foreach (var id in _ids.Values)
            {
                float shown;
                if (id.Type == "app")
                {
                    bool sounding = id.RawLevel > PeakThreshold;
                    id.Playing = id.Activity.Update(now, sounding, AppAttackMs, AppHoldMs);
                    id.BlipNow = id.Blip.Update(now, sounding, 0, Dip.HoldMs);
                    if (!sounding) id.SoundingSince = -1;
                    else if (id.SoundingSince < 0) id.SoundingSince = now;
                    shown = id.RawLevel;
                    TrackBursts(id, now, sounding, false);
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
                    bool alone = true;
                    foreach (var t in id.Tabs)
                    {
                        int n;
                        if (t.Audible && t.BrowserKey != null && audibleIn.TryGetValue(t.BrowserKey, out n) && n > 1) alone = false;
                    }
                    TrackBursts(id, now, audible && browserLevel > PeakThreshold, !alone);
                    // the browser's "makes sound" flag comes on at once but trails the end by a couple of seconds: the
                    // browser's meter says when it ends, as long as no other tab of that browser makes sound
                    id.BlipNow = id.Blip.Update(now, audible && (!alone || browserLevel > PeakThreshold), 0, Dip.HoldMs);
                }
                id.Level = shown >= id.Level ? shown : id.Level * 0.7f + shown * 0.3f;
            }
        }

        /// <summary>
        /// Short sounds: a deck whose sounds are all short (chess moves, pings) gets marked after its second one, and
        /// from then on its sounds only dip what is below them instead of pausing the music for each. The mark is kept for its
        /// site or app; a long sound from it takes the mark away again. Music is never marked by itself.
        /// </summary>
        private void TrackBursts(Identity id, double now, bool sound, bool unsure)
        {
            bool held = id.Ducked || (id.Gain < 0.999 && !id.Dipped) || id.Hold != Hold.None || id.Tabs.Any(t => t.HeldByUs);
            var e = id.Bursts.Update(now, sound, unsure || held);
            if (e == BurstEvent.None || id.Music) return;
            string key = SoundKey(id), mark = ShortMark(id);
            if (e == BurstEvent.Blip && mark == null && id.Bursts.Blips >= 2)
            {
                _settings.ShortSounds[key] = "auto";
                _settingsDirty = true;
                _pushRequested = true;
                Log.Write("short sounds: " + Keys.ForLog(key) + " only dips what is below it from now on");
            }
            else if (e == BurstEvent.Long && mark == "auto")
            {
                _settings.ShortSounds.Remove(key);
                _settingsDirty = true;
                _pushRequested = true;
                Log.Write("short sounds: " + Keys.ForLog(key) + " played a long sound, so it pauses what is below it again");
            }
        }

        /// <summary>Where a deck's short sounds are remembered: its site for a tab, else the app.</summary>
        private static string SoundKey(Identity id) { return id.SiteKey ?? id.Key; }

        private string ShortMark(Identity id)
        {
            string m;
            return _settings.ShortSounds.TryGetValue(SoundKey(id), out m) ? m : null;
        }

        /// <summary>Marked as making short sounds (shown on its deck).</summary>
        private bool ShortSounds(Identity id)
        {
            string mark = ShortMark(id);
            return mark == "yes" || (mark == "auto" && !id.Music);
        }

        /// <summary>
        /// Counts as short sounds right now: marked, or it made a short sound a moment ago (so a chess game's second move
        /// already only dips the music), and the sound it is making now is still short.
        /// </summary>
        private bool ShortNow(Identity id, double now)
        {
            string mark = ShortMark(id);
            if (mark == "yes") return true;
            if (mark == "no" || id.Music) return false;
            return (mark == "auto" || id.Bursts.JustBlipped(now)) && id.Bursts.Young(now);
        }

        private bool IsPresent(Identity id, double now)
        {
            if (id.Type == "site") return id.Tabs.Count > 0;
            if (_hiddenApps.Contains(id.Key)) return false;     // its tabs are listed one by one instead
            if (id.Out != null && id.Out.Alive) return true;   // an app with an ASIO driver open, or holding the speakers
            if (id.Hold == Hold.Paused || id.Hold == Hold.Pausing) return true;   // we owe it a "play", even if its audio stream closed
            if (id.SessionCount == 0) return false;
            if (_spotlight.Contains(id.Key)) return true;       // in the spotlight: its deck stays, so it can be tapped off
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

            // a spotlit deck that went away (its tab closed, its app quit) leaves the spotlight
            if (_spotlight.RemoveWhere(k => { Identity g; return !_ids.TryGetValue(k, out g) || !g.Present; }) > 0)
            {
                Log.Write(_spotlight.Count == 0 ? "spotlight: its deck went away, so it is off" : "spotlight: one of its decks went away");
                _pushRequested = true;
            }

            var items = PlanItems();
            // a music app that has the speakers to itself and is the window in use: only it can be heard, so the rest
            // wait (as in a spotlight on it) until it is left and lets go
            var takeover = StudioTick(items, now);
            var plan = DuckPlanner.Plan(items, _settings.Enabled, takeover.Count > 0 ? (ICollection<string>)takeover : _spotlight);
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
                string by = null, dipBy = null;
                if (id.Present)
                {
                    plan.Duck.TryGetValue(id.Key, out duck);
                    plan.DuckedBy.TryGetValue(id.Key, out by);
                    plan.DippedBy.TryGetValue(id.Key, out dipBy);
                }
                id.DuckedBy = duck ? by : null;
                id.DippedBy = duck ? null : dipBy;
                if (Passive && !(TabsOnly && id.Type == "site")) { id.Ducked = duck; continue; }
                if (id.Type == "app" && id.Out != null && id.Out.Holder) ApplyStudio(id, now, dt);
                else if (id.Type == "app") ApplyApp(id, duck, id.DippedBy != null, now, dt);
                else ApplySite(id, duck, id.DippedBy != null, now, dt);
            }
        }

        /// <summary>The decks in the rack, top first, as the planner sees them.</summary>
        private List<PlanItem> PlanItems()
        {
            var items = new List<PlanItem>();
            foreach (var key in _settings.Order)
            {
                Identity id;
                if (!_ids.TryGetValue(key, out id) || !id.Present) continue;
                if (TabsOnly && id.Type == "app") continue;
                bool shortNow = ShortNow(id, _now);
                bool holder = id.Out != null && id.Out.Holder;   // its sound can't be measured: the music-app rules decide for it
                items.Add(new PlanItem
                {
                    Key = id.Key,
                    Active = !holder && (shortNow ? id.BlipNow : id.Playing),
                    Short = shortNow,
                    Exempt = _settings.Exempt.Contains(id.Key),
                    CurrentlyDucked = !holder && id.Ducked,
                    // held by us and will play again once let go, so it keeps the ones below it down for now
                    MaybePlaying = !holder && (id.Type == "app" ? HoldLogic.WillPlayWhenReleased(id.Hold, id.AnyActiveSession) : id.Tabs.Any(t => t.HeldByUs)),
                });
            }
            return items;
        }

        private void OnBecamePresent(Identity id)
        {
            if (!_settings.Order.Contains(id.Key))
            {
                if (id.SiteKey != null) PlaceNewTab(id);
                else
                {
                    var kinds = Racks.OrderOf(_settings.Rack, _settings.RackOrder);
                    _settings.Order.Insert(kinds != null ? Racks.InsertIndex(_settings.Order, Here, KindOf, kinds, KindOf(id.Key)) : Keys.InsertIndex(_settings.Order, id.Music), id.Key);
                    _settings.Unacked.Add(id.Key);
                    Log.Write("new source " + id.Key + (kinds != null ? " (placed by the " + _settings.Rack + " rack, as " + KindOf(id.Key) + ")" : id.Music ? " (music, placed last)" : " (placed first)"));
                }
                _settingsDirty = true;
            }
            if (id.Type == "app" && !id.IconTried)
            {
                id.IconTried = true;
                id.IconUrl = ExtractIcon(id);
            }
            _pushRequested = true;
        }

        /// <summary>A tab seen for the first time, or one that went to another site: it goes on top of its site's other
        /// tabs, wherever the person put that site, and does what the site does (exempt or not). Only a new site counts as new.</summary>
        private void PlaceNewTab(Identity id)
        {
            var kinds = Racks.OrderOf(_settings.Rack, _settings.RackOrder);
            bool newSite;
            if (kinds == null) newSite = Keys.PlaceTab(_settings.Order, id.SiteKey, id.Key, id.Music);
            else
            {
                // a rack template: on top of the decks of its kind, wherever its site's other tabs are
                newSite = !_settings.Order.Contains(id.SiteKey);
                if (!_settings.Order.Contains(id.Key))
                {
                    int at = Racks.InsertIndex(_settings.Order, Here, KindOf, kinds, KindOf(id.Key));
                    _settings.Order.Insert(at, id.Key);
                    if (newSite) _settings.Order.Insert(at, id.SiteKey);
                    Keys.SettleAnchors(_settings.Order, SiteOf, new HashSet<string> { id.Key });
                }
            }
            if (newSite) _settings.Unacked.Add(id.Key);
            if (_settings.Exempt.Contains(id.SiteKey)) _settings.Exempt.Add(id.Key);
            _settingsDirty = true;
            Log.Write("new tab " + id.Key + (newSite ? " (a new site, " + (id.Music ? "placed last)" : "placed first)") : ""));
        }

        /// <summary>The app's player in Windows' media controls, if it has one. A playing one wins over a paused one.</summary>
        private MediaInfo FindMedia(Identity id)
        {
            if (_media == null || id.Exe == null) return null;
            MediaInfo best = null;
            foreach (var m in _media.Sessions)
            {
                if (!MediaMatch.Matches(m.AppId, m.Exe, id.Exe)) continue;
                if (best == null || (m.Playing && !best.Playing) || (id.MediaAppId != null && m.AppId == id.MediaAppId && !best.Playing)) best = m;
            }
            return best;
        }

        private void ApplyApp(Identity id, bool duck, bool dip, double now, double dt)
        {
            id.Ducked = duck;
            if (!duck && !dip && id.Hold == Hold.None && id.Gain >= 1.0) { id.Dipped = false; return; }   // steady state: leave the app alone

            var media = FindMedia(id);
            bool justPlayed = now - id.PlaySentAt < PlayGraceMs;   // Windows takes a moment to report that it plays again
            var step = HoldLogic.Next(id.Hold, new HoldInput
            {
                Duck = duck,
                CanPause = media != null && (!media.Playing || media.CanPause),
                MediaPlaying = justPlayed || (media != null && media.Playing),
                MediaPaused = !justPlayed && media != null && media.Paused,
                Gain = id.Gain,
                InModeMs = now - id.HoldAt,
                SoundingMs = id.SoundingSince < 0 ? 0 : now - id.SoundingSince,
            });
            if (step.Mode != id.Hold)
            {
                if (step.Mode == Hold.Paused || step.Mode == Hold.Lowered || step.Mode == Hold.Left || id.Hold == Hold.Paused)
                    Log.Write(id.Exe + ": " + id.Hold.ToString().ToLowerInvariant() + " -> " + step.Mode.ToString().ToLowerInvariant());
                id.Hold = step.Mode;
                id.HoldAt = now;
                _pushRequested = true;
            }

            var sessions = _sessions.Values.Where(s => s.Key == id.Key).ToList();
            if (step.Pause && media != null)
            {
                id.MediaAppId = media.AppId;
                string exe = id.Exe;
                _media.Pause(media.AppId, ok => { if (!ok) Log.Write(exe + ": Windows did not take the pause"); });
            }
            if (step.Restore)
            {
                // paused, so nobody hears this: give the app its own volume back while it waits
                foreach (var s in sessions)
                {
                    if (s.Saved < 0) continue;
                    SetVolume(s, s.Saved);
                    s.Saved = -1f;
                    s.LastApplied = -1f;
                }
                id.Gain = 1.0;
                ForgetSavedVolume(id.Exe);
            }
            if (step.FromSilence)
            {
                foreach (var s in sessions)
                {
                    Capture(s);
                    if (s.Saved < 0) continue;
                    SetVolume(s, 0f);
                    s.LastApplied = 0f;
                }
                id.Gain = 0.0;
            }
            if (step.Play)
            {
                string appId = media != null ? media.AppId : id.MediaAppId;
                if (appId != null)
                {
                    string exe = id.Exe;
                    _media.Play(appId, ok => { if (!ok) Log.Write(exe + ": Windows did not take the play"); });
                    id.PlaySentAt = now;
                }
                id.MediaAppId = null;
            }

            // a short sound above it: only part of the way down, quickly, and quickly back up after
            double target = step.Target;
            bool dipping = dip && !duck && step.Mode == Hold.None;
            if (dipping) { target = Math.Min(target, Dip.Gain); id.Dipped = true; }
            else if (duck || step.Mode != Hold.None) id.Dipped = false;

            bool down = target < 1.0;
            if (!down && id.Gain >= 1.0) { id.Dipped = false; return; }   // at its own volume (or paused at it): nothing to fade
            if (down) foreach (var s in sessions) Capture(s);

            if (id.Dipped) id.Gain = Fade.Step(id.Gain, target, dt, Dip.DownMs, Dip.UpMs);
            else id.Gain = Fade.Step(id.Gain, target, dt, _settings.FadeOutMs, _settings.FadeInMs);

            if (!down && id.Gain >= 1.0)
            {
                foreach (var s in sessions)
                {
                    if (s.Saved < 0) continue;
                    SetVolume(s, s.Saved);
                    s.Saved = -1f;
                    s.LastApplied = -1f;
                }
                id.Gain = 1.0;
                id.Dipped = false;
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
            if (Passive || id.Ducked || id.Gain < 1.0 || s.Exe == null || !_settings.SavedVolumes.TryGetValue(s.Exe, out saved)) return;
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
        /// The connector does the real work inside the browser (see browser-extension/background.js): it fades the tab
        /// out, pauses what was playing in it (or mutes it, when nothing in it can be paused), and plays it again later.
        /// Here we only say which way each tab should go, once, and ask again if it doesn't.
        /// </summary>
        private void ApplySite(Identity id, bool duck, bool dip, double now, double dt)
        {
            id.Ducked = duck;
            // mirrors the browser, for the rack (a dip only where the connector can do one)
            bool canDip = dip && id.Tabs.Any(t => { BrowserConn bc; return _conns.TryGetValue(t.Conn, out bc) && CanDip(bc); });
            if (duck) id.Dipped = false;
            else if (canDip) id.Dipped = true;
            else if (id.Gain >= 1.0) id.Dipped = false;
            double want = duck ? 0.0 : canDip ? Dip.Gain : 1.0;
            id.Gain = id.Dipped ? Fade.Step(id.Gain, want, dt, Dip.DownMs, Dip.UpMs) : Fade.Step(id.Gain, want, dt, _settings.FadeOutMs, _settings.FadeInMs);
            foreach (var t in id.Tabs)
            {
                string k = t.Conn + ":" + t.Id;
                BrowserConn c;
                if (_conns.TryGetValue(t.Conn, out c) && c.Protocol >= 2)
                {
                    t.Hold = _tabs.Tick(t.Conn, t.Id, new TabView
                    {
                        Duck = duck, Dip = dip, CanDip = CanDip(c), Audible = t.Audible, Muted = t.Muted, MutedByUs = t.MutedByUs, CanPage = c.SiteAccess,
                        Now = now, FadeOutMs = _settings.FadeOutMs, FadeInMs = _settings.FadeInMs,
                    });
                    continue;
                }
                TabRequest r;
                _tabRequests.TryGetValue(k, out r);
                if (c != null && c.Pauses)
                {
                    if (duck)
                    {
                        if (r == null || !r.Duck) RequestHold(t, k, true, now);
                        else if (t.Hold == null && now - r.At > _settings.FadeOutMs + HoldRetryMs) RequestHold(t, k, true, now);
                    }
                    else if (r != null && r.Duck)
                    {
                        RequestHold(t, k, false, now);              // let it go, even if it is still on its way down
                    }
                    else if (t.HeldByUs && (r == null || now - r.At > _settings.FadeInMs + HoldRetryMs))
                    {
                        RequestHold(t, k, false, now);              // left held by an earlier run, or the request was lost
                    }
                    continue;
                }

                // an older connector (0.2) can only fade and mute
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

        private void RequestHold(TabInfo t, string k, bool hold, double now)
        {
            if (_server == null) return;
            _tabRequests[k] = new TabRequest { Duck = hold, At = now };
            _server.Send(t.Conn, Json.Stringify(new Dictionary<string, object>
            {
                { "type", "hold" }, { "tabId", t.Id }, { "hold", hold }, { "fadeMs", hold ? _settings.FadeOutMs : _settings.FadeInMs },
            }));
        }

        /// <summary>On the way out: every app and tab back to how it was, and playing again if we paused it.</summary>
        private void RestoreAll()
        {
            foreach (var id in _ids.Values)
                if (id.Out != null && id.Out.State.PausedByUs) { PressStudio(id, false); id.Out.State.PausedByUs = false; id.Out.State.PausedFor = null; }
            foreach (var s in _sessions.Values)
            {
                if (s.Saved < 0) continue;
                SetVolume(s, s.Saved);
                s.Saved = -1f;
            }
            foreach (var id in _ids.Values)
            {
                if (id.Type == "app" && (id.Hold == Hold.Paused || id.Hold == Hold.Pausing) && _media != null)
                {
                    var media = FindMedia(id);
                    string appId = id.MediaAppId ?? (media != null ? media.AppId : null);
                    if (appId != null) _media.Play(appId, null);
                }
                id.Hold = Hold.None;
                id.MediaAppId = null;
                id.Gain = 1.0;
                id.Ducked = false;
            }
            _tabs.ReleaseAll(0);
            if (_server != null)
                foreach (var c in _conns.Values)
                    foreach (var t in c.Tabs)
                    {
                        if (c.Protocol >= 2) continue;
                        TabRequest r;
                        bool asked = _tabRequests.TryGetValue(c.Id + ":" + t.Id, out r) && r.Duck;
                        if (!t.HeldByUs && !asked) continue;
                        if (c.Pauses)
                            _server.Send(c.Id, Json.Stringify(new Dictionary<string, object> { { "type", "hold" }, { "tabId", t.Id }, { "hold", false }, { "fadeMs", 0 } }));
                        else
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
                .Select(c => (object)new Dictionary<string, object> { { "id", c.Id }, { "name", c.Name }, { "tabs", c.Tabs.Count }, { "status", StatusOf(c) } })
                .ToList();
            // one reloading its connector is gone for a moment: keep it listed, as updating
            foreach (var kv in _updateAsked)
                if (_now - kv.Value.Value < UpdatingShownMs && !_conns.Values.Any(c => c.Hello && c.Name == kv.Key))
                    browsers.Add(new Dictionary<string, object> { { "id", -1 }, { "name", kv.Key }, { "tabs", 0 }, { "status", "updating" } });
            var msg = new Dictionary<string, object>
            {
                { "type", "state" },
                { "enabled", _settings.Enabled },
                { "onboarded", _settings.Onboarded },
                { "leader", _leader },
                { "spotlight", _settings.Order.Where(_spotlight.Contains).Cast<object>().ToList() },
                { "sources", sources },
                { "browsers", browsers },
                { "paired", DescribePaired() },
                { "pairing", DescribePairing() },
                { "update", _updater != null ? _updater.Describe() : null },
                { "unpaired", _now - _unpairedAt < UnpairedShownMs ? new Dictionary<string, object> { { "browser", _unpairedBrowser } } : null },
                { "port", _server != null ? _server.Port : 0 },
                { "fadeOutMs", _settings.FadeOutMs },
                { "fadeInMs", _settings.FadeInMs },
                { "rack", _settings.Rack },
                { "rackOrder", _settings.RackOrder.Cast<object>().ToList() },
                { "master", DescribeMaster() },
            };
            handler(Json.Stringify(msg));
        }

        /// <summary>What we are doing to it, for the rack: fading | paused | muted, or null when it plays (or rests) as it likes.</summary>
        private static string HoldName(Identity id)
        {
            if (id.Type == "app" && id.Out != null && id.Out.Holder) return id.Out.State.PausedByUs ? "paused" : null;
            if (id.Type == "app")
            {
                switch (id.Hold)
                {
                    case Hold.Fading:
                    case Hold.Pausing: return "fading";
                    case Hold.Paused: return "paused";
                    case Hold.Lowered: return "muted";
                    default: return null;
                }
            }
            if (id.Tabs.Any(t => t.Hold == "paused")) return "paused";
            if (id.Tabs.Any(t => t.Hold == "muted" || t.MutedByUs)) return "muted";
            if (id.Tabs.Any(t => t.Hold == "fading")) return "fading";
            return null;
        }

        /// <summary>The level the user set for it: an app's own volume in Windows, or the widget's level for a site.</summary>
        private double VolumeOf(Identity id)
        {
            if (id.Type == "site")
            {
                if (id.OwnLevel >= 0 && _now - id.OwnLevelAt < OwnLevelTrustMs) return id.OwnLevel;   // just set: the browser's list catches up
                var tab = id.Tabs.FirstOrDefault();
                if (tab != null && tab.OwnLevel >= 0) return tab.OwnLevel;
                double lv;
                return id.Host != null && _settings.SiteLevels.TryGetValue(id.Host, out lv) ? lv : 1.0;
            }
            double best = -1;
            foreach (var s in _sessions.Values)
            {
                if (s.Key != id.Key) continue;
                float v = s.Saved;                          // while we are fading it, its own level is the one we saved
                if (v < 0)
                {
                    try { if (s.Volume == null || s.Volume.GetMasterVolume(out v) != 0) continue; } catch { continue; }
                }
                if (v > best) best = v;
            }
            return best < 0 ? 1.0 : best;
        }

        private Dictionary<string, object> Describe(Identity id)
        {
            var d = new Dictionary<string, object>
            {
                { "key", id.Key },
                { "type", id.Type },
                { "name", id.Name },
                { "level", id.Out != null && id.Out.Alive && !id.Out.Metered ? 0.0 : Math.Round(id.Level, 3) },
                { "playing", id.Playing },
                { "ducked", id.Ducked },
                { "duckedBy", id.DuckedBy },
                { "dipped", id.Dipped && !id.Ducked },
                { "gain", Math.Round(id.Gain, 3) },
                { "hold", HoldName(id) },
                { "volume", Math.Round(VolumeOf(id), 3) },
                { "exempt", _settings.Exempt.Contains(id.Key) },
                { "shortSounds", ShortSounds(id) },
                { "isNew", _settings.Unacked.Contains(id.Key) },
                { "music", id.Music },
                // still producing sound underneath, even while faded to zero
                { "active", id.Type == "app" ? id.AnyActiveSession : id.Tabs.Any(t => t.Audible) },
            };
            d["controls"] = ControlsOf(id);
            if (id.Out != null && id.Out.Alive) d["output"] = DescribeOutput(id);
            if (id.Type == "app")
            {
                d["exe"] = id.Exe;
                d["subtitle"] = id.Subtitle;
                d["icon"] = id.IconUrl;
                d["browser"] = ProcessUtil.IsBrowser(id.Exe);
            }
            else
            {
                d["levelSupported"] = id.Tabs.Count == 0 || id.Tabs.Any(t => { BrowserConn c; return _conns.TryGetValue(t.Conn, out c) && (c.Protocol >= 2 ? c.SiteAccess : c.Pauses); });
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
                        { "hold", t.Hold },
                        { "browser", t.Browser },
                    })
                    .ToList();
            }
            return d;
        }

        /// <summary>Which of the widget's play, next and previous buttons work for it.</summary>
        private Dictionary<string, object> ControlsOf(Identity id)
        {
            bool play = false, next = false, prev = false;
            if (id.Type == "app")
            {
                var m = FindMedia(id);
                if (m != null) { play = m.CanPlay || m.CanPause || m.Paused; next = m.CanNext; prev = m.CanPrevious; }
            }
            else
            {
                var t = TransportTab(id);
                if (t != null) { play = t.HasMedia; next = t.CanNext; prev = t.CanPrevious || t.HasMedia; }
            }
            return new Dictionary<string, object> { { "play", play }, { "next", next }, { "prev", prev } };
        }

        /// <summary>The tab the widget's buttons act on: one making sound, else the first, if its connector can.</summary>
        private TabInfo TransportTab(Identity id)
        {
            foreach (var t in id.Tabs.OrderByDescending(x => x.Audible))
            {
                BrowserConn c;
                if (_conns.TryGetValue(t.Conn, out c) && c.SiteAccess && c.Features.Contains("transport")) return t;
            }
            return null;
        }

        /// <summary>A deck's play, pause, next or previous button in the widget.</summary>
        private void Transport(string key, string action)
        {
            Identity id;
            if (key == null || !_ids.TryGetValue(key, out id) || !id.Present) return;
            if (action == "play")
            {
                if (_spotlight.Count > 0)
                {
                    // a spotlight is on: playing another deck adds it, so the two play together
                    if (_spotlight.Add(key)) Log.Write("spotlight: " + key + " joined, played from the widget");
                }
                else if (_settings.Enabled && Keys.ShouldPromote(PlanItems(), key))
                {
                    Keys.Promote(_settings.Order, key);
                    Keys.SettleAnchors(_settings.Order, SiteOf, new HashSet<string> { key });
                    _settings.Unacked.Remove(key);
                    _settingsDirty = true;
                    Log.Write(key + ": played from the widget under one that plays, so it goes to the top");
                }
                // one we hold plays again by itself once nothing above holds it (the next tick); only press play on the rest
                bool ours = id.Type == "app"
                    ? id.Hold == Hold.Fading || id.Hold == Hold.Pausing || id.Hold == Hold.Paused || id.Hold == Hold.Lowered
                    : id.Tabs.Any(t => t.HeldByUs);
                if (ours) return;
            }
            if (Passive && !(TabsOnly && id.Type == "site")) return;   // a test copy only presses its test tabs' buttons

            if (id.Type == "app")
            {
                var m = FindMedia(id);
                string appId = m != null ? m.AppId : id.MediaAppId;
                if (appId == null) return;
                var cmd = action == "play" ? MediaCommand.Play : action == "pause" ? MediaCommand.Pause : action == "next" ? MediaCommand.Next : MediaCommand.Previous;
                if (cmd == MediaCommand.Play) id.PlaySentAt = _now;
                string exe = id.Exe;
                _media.Send(appId, cmd, ok => { if (!ok) Log.Write(exe + ": Windows did not take " + action); });
                return;
            }
            var tab = TransportTab(id);
            if (tab == null || _server == null) return;
            string step = action == "pause" ? "stop" : action;   // "pause" is the connector's own step at the end of a fade
            var targets = action == "play" || action == "pause" ? id.Tabs.Where(t => t.Conn == tab.Conn).ToList() : new List<TabInfo> { tab };
            foreach (var t in targets)
                _server.Send(t.Conn, Json.Stringify(new Dictionary<string, object>
                {
                    { "type", "tab" }, { "id", ++_commandSeq }, { "tabId", t.Id }, { "steps", new List<object> { new object[] { step } } },
                }));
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
                    var shown = new HashSet<string>(keys);
                    var before = _settings.Order.Where(shown.Contains).ToList();
                    _settings.Order = Keys.MergeOrder(_settings.Order, keys);
                    // a site whose top tab was moved: its next tab goes where that tab was put
                    var moved = new HashSet<string>(keys.Where((k, i) => before.IndexOf(k) != i));
                    Keys.SettleAnchors(_settings.Order, SiteOf, moved);
                    // the person placed these sites, so their place is kept in the file (Settings.SitesToKeep)
                    foreach (var m in moved) { string site = SiteOf(m); if (site != null) _settings.PlacedSites.Add(site); }
                    foreach (var k in keys) _settings.Unacked.Remove(k);
                    _settingsDirty = true;
                    break;
                case "setEnabled":
                    _settings.Enabled = Json.Bool(msg, "value", true);
                    if (!_settings.Enabled) _spotlight.Clear();     // off means nothing is held, a spotlight included
                    _settingsDirty = true;
                    break;
                case "spotlight":
                    if (key == null) break;
                    Identity lit;
                    if (Json.Bool(msg, "value"))
                    {
                        if (_ids.TryGetValue(key, out lit) && lit.Present && _spotlight.Add(key)) Log.Write("spotlight: " + key + " on (" + _spotlight.Count + " in it)");
                    }
                    else if (_spotlight.Remove(key)) Log.Write("spotlight: " + key + " off" + (_spotlight.Count == 0 ? ", so everything plays as usual again" : ""));
                    break;
                case "transport":
                    Transport(key, Json.Str(msg, "action"));
                    break;
                case "setExempt":
                    if (key == null) break;
                    bool exempt = Json.Bool(msg, "value");
                    var keysToSet = new List<string> { key };
                    Identity ex;
                    if (_ids.TryGetValue(key, out ex) && ex.SiteKey != null) keysToSet.Add(ex.SiteKey);   // the site's new tabs follow
                    foreach (var k in keysToSet) { if (exempt) _settings.Exempt.Add(k); else _settings.Exempt.Remove(k); }
                    _settingsDirty = true;
                    break;
                case "setStudioPause":                              // a music app's "Let Sound Board pause it"
                    if (key == null || !key.StartsWith("app:", StringComparison.Ordinal)) break;
                    if (Json.Bool(msg, "value")) _settings.NoStudioPause.Remove(key); else _settings.NoStudioPause.Add(key);
                    Log.Write(Keys.ForLog(key) + (Json.Bool(msg, "value") ? ": Sound Board may pause it" : ": Sound Board won't pause it"));
                    _settingsDirty = true;
                    _pushRequested = true;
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
                case "askAccess":
                    AskAccess((int)Json.Num(msg, "browser", -1));
                    break;
                case "setShortSounds":
                    {
                        Identity sh;
                        if (key == null || !_ids.TryGetValue(key, out sh)) break;
                        string sk = SoundKey(sh);
                        _settings.ShortSounds[sk] = Json.Bool(msg, "value") ? "yes" : "no";
                        foreach (var other in _ids.Values) if (SoundKey(other) == sk) other.Bursts.Forget();
                        _settingsDirty = true;
                        Log.Write("short sounds: " + Keys.ForLog(sk) + " set to " + _settings.ShortSounds[sk]);
                        break;
                    }
                case "setRack":
                    {
                        string rack = Json.Str(msg, "rack");
                        if (!Racks.Known(rack)) break;
                        var own = Json.Get(msg, "order") != null ? Racks.Complete(Json.Arr(msg, "order").Select(o => Convert.ToString(o, CultureInfo.InvariantCulture))) : _settings.RackOrder;
                        _settings.Rack = rack;
                        _settings.RackOrder = own;
                        var kinds = Racks.OrderOf(rack, own);
                        if (kinds != null)
                        {
                            // sorted by it now: the decks here, by kind; the ones not here keep their slots
                            var here = new HashSet<string>(_ids.Keys.Where(Here));
                            _settings.Order = Racks.Sort(_settings.Order, here, KindOf, kinds);
                            Keys.SettleAnchors(_settings.Order, SiteOf);
                        }
                        _settingsDirty = true;
                        Log.Write("rack: " + rack + (kinds != null ? " (" + string.Join(", ", kinds) + ")" : ""));
                        break;
                    }
                case "setFades":
                    int fadeOut = Fade.Clamp(Json.Num(msg, "fadeOutMs", _settings.FadeOutMs), Fade.MaxOutMs, _settings.FadeOutMs);
                    int fadeIn = Fade.Clamp(Json.Num(msg, "fadeInMs", _settings.FadeInMs), Fade.MaxInMs, _settings.FadeInMs);
                    if (fadeOut == _settings.FadeOutMs && fadeIn == _settings.FadeInMs) break;
                    _settings.FadeOutMs = fadeOut;
                    _settings.FadeInMs = fadeIn;
                    _settingsDirty = true;
                    Log.Write("fades: out " + fadeOut + " ms, in " + fadeIn + " ms");
                    break;
                case "setVolume":
                    SetSourceVolume(key, Level.Clamp(Json.Num(msg, "value", double.NaN), -1));
                    break;
                case "setMaster":
                    SetMaster(Level.Clamp(Json.Num(msg, "value", double.NaN), -1), Get(msg, "muted"));
                    break;
                case "pairStart":                                   // Pair browser: a new one-time code
                    if (_pairing != null) _pairing.Start();
                    break;
                case "pairCancel":
                    if (_pairing != null) _pairing.Cancel();
                    break;
                case "forgetBrowser":
                    string forget = Json.Get(msg, "id") as string;
                    if (_pairing != null && forget != null && _pairing.Forget(forget))
                    {
                        _forgotten.Add(forget);                     // its connector keeps knocking: that is expected, no notice
                        if (_server != null) _server.Drop(forget);
                        Log.Write("forgot a paired browser");
                    }
                    break;
                case "checkUpdate":                                 // Check for updates (the only time it goes online)
                    if (_updater != null) _updater.Check();
                    break;
                case "installUpdate":
                    if (_updater != null) _updater.Install();
                    break;
                case "dismissUnpaired":                             // the notice's "Not now"
                    _unpairedDismissed = true;
                    _unpairedAt = double.NegativeInfinity;
                    _unpairedBrowser = null;
                    break;
            }
            _pushRequested = true;
        }

        private static bool? Get(Dictionary<string, object> msg, string key)
        {
            object v = Json.Get(msg, key);
            return v is bool ? (bool?)(bool)v : null;
        }

        /// <summary>A source's own volume bar: an app's volume in Windows, or a site's level inside the browser.</summary>
        private void SetSourceVolume(string key, double v)
        {
            Identity id;
            if (v < 0 || key == null || !_ids.TryGetValue(key, out id)) return;
            if (Passive && !(TabsOnly && id.Type == "site")) return;   // a test copy only turns its test tabs up and down
            if (id.Type == "app")
            {
                foreach (var s in _sessions.Values)
                {
                    if (s.Key != id.Key) continue;
                    if (s.Saved >= 0)
                    {
                        s.Saved = (float)v;                 // mid-fade: the fade carries on from the new level
                        s.LastApplied = -1f;
                        if (s.Exe != null && _settings.SavedVolumes.ContainsKey(s.Exe)) { _settings.SavedVolumes[s.Exe] = v; _settingsDirty = true; }
                    }
                    else SetVolume(s, (float)v);
                }
                return;
            }
            if (id.Host == null) return;
            // The site remembers it: its next tabs and pages start at this level.
            if (v >= 1) _settings.SiteLevels.Remove(id.Host); else _settings.SiteLevels[id.Host] = v;
            _settingsDirty = true;
            var tab = id.Tabs.FirstOrDefault();
            BrowserConn c = null;
            if (tab != null) _conns.TryGetValue(tab.Conn, out c);
            if (c != null && TabLevels(c))
            {
                // This tab only: the site's other open tabs keep the level they have.
                SendLevels(null, true);
                id.OwnLevel = v;
                id.OwnLevelAt = _now;
                tab.OwnLevel = v;
                _server.Send(c.Id, Json.Stringify(new Dictionary<string, object>
                {
                    { "type", "tab" }, { "id", 0 }, { "tabId", tab.Id }, { "steps", new List<object[]> { new object[] { "tabLevel", v } } },
                }));
            }
            else SendLevels(null, false);   // a connector from before 0.5 has one level for a whole site
        }

        /// <summary>The connector keeps a volume for each tab (0.5 and later).</summary>
        /// <summary>The connector can turn a page down part of the way, for a short sound above it (0.7 and later).</summary>
        private static bool CanDip(BrowserConn c) { return c.Protocol >= 2 && c.Features.Contains("dip") && c.SiteAccess; }

        private static bool TabLevels(BrowserConn c) { return c.Protocol >= 2 && c.Features.Contains("tabLevels") && c.SiteAccess; }

        /// <summary>The site an open tab's row belongs to, or null.</summary>
        /// <summary>A deck's kind, for the rack templates (see <see cref="Racks"/>): short sounds, else from its app or tab.</summary>
        private string KindOf(string key)
        {
            Identity id;
            if (!_ids.TryGetValue(key, out id)) return "other";
            if (ShortSounds(id)) return "short";
            var tab = id.Tabs.FirstOrDefault(t => t.Audible) ?? id.Tabs.FirstOrDefault();
            return Racks.KindOf(id.Exe, id.Type == "site" ? id.Host : null, tab != null ? tab.Url : null, id.Music);
        }

        /// <summary>A deck in the rack now.</summary>
        private bool Here(string key)
        {
            Identity id;
            return _ids.TryGetValue(key, out id) && id.Present && !(TabsOnly && id.Type == "app");
        }

        private string SiteOf(string key)
        {
            Identity id;
            return _ids.TryGetValue(key, out id) ? id.SiteKey : null;
        }

        private void SetMaster(double v, bool? muted)
        {
            if (_endpoint == null || Passive) return;
            try
            {
                if (v >= 0)
                {
                    _endpoint.SetMasterVolumeLevelScalar((float)v, ref EventContext);
                    if (v > 0 && muted == null) _endpoint.SetMute(false, ref EventContext);   // dragging the bar up unmutes, like Windows' own
                }
                if (muted != null) _endpoint.SetMute(muted.Value, ref EventContext);
            }
            catch (Exception ex) { Log.Write("output volume: " + ex.Message); }
        }

        /// <summary>Tells connectors (one, or all) the levels set for sites. Each page applies its own as it loads. keep: the
        /// tabs already open keep the level they have (a tab's own volume was just set); otherwise every open tab of a site
        /// takes the site's level, except one with a volume of its own.</summary>
        private void SendLevels(BrowserConn only, bool keep = false)
        {
            if (_server == null) return;
            var levels = _settings.SiteLevels.ToDictionary(kv => kv.Key, kv => (object)kv.Value);
            var body = new Dictionary<string, object> { { "type", "levels" }, { "levels", levels } };
            if (keep) body["keep"] = true;
            string json = Json.Stringify(body);
            foreach (var c in _conns.Values)
                if (c.Hello && (c.Pauses || c.Protocol >= 2) && (only == null || c == only)) _server.Send(c.Id, json);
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
        private void OnConnected(int connId, string clientId)
        {
            _conns[connId] = new BrowserConn { Id = connId, ClientId = clientId };
            _unpairedAt = double.NegativeInfinity;                  // a paired one got in: whatever knocked before is likely it
        }

        /// <summary>The paired browsers, for the widget's list (with Forget).</summary>
        private List<object> DescribePaired()
        {
            if (_pairing == null) return new List<object>();
            return _pairing.List().Select(b => (object)new Dictionary<string, object>
            {
                { "id", b.ClientId },
                { "name", b.Name },
                { "connected", _conns.Values.Any(c => c.ClientId == b.ClientId) },
                { "pairedAt", PairedStore.ToUnixMs(b.PairedUtc) },
                { "lastSeen", PairedStore.ToUnixMs(b.LastSeenUtc) },
            }).ToList();
        }

        /// <summary>The code being shown and how pairing went, or null.</summary>
        private Dictionary<string, object> DescribePairing()
        {
            var v = _pairing != null ? _pairing.View() : null;
            if (v == null) return null;
            return new Dictionary<string, object>
            {
                { "status", v.Status }, { "code", v.Code }, { "expiresAt", v.ExpiresAt }, { "triesLeft", v.TriesLeft }, { "browser", v.Browser },
                { "lifetimeMs", Pairing.CodeLifetimeMs },
            };
        }

        private void OnDisconnected(int connId)
        {
            BrowserConn c;
            if (_conns.TryGetValue(connId, out c)) Log.Write("browser disconnected: " + (c.Name ?? "?"));
            _conns.Remove(connId);
            _tabs.Forget(connId);    // the connector lets go of its tabs by itself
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
                    c.Version = Json.Str(msg, "version");
                    c.Protocol = Math.Max(1, (int)Json.Num(msg, "protocol", 1));
                    c.Features = new HashSet<string>(Json.Arr(msg, "features").OfType<string>());
                    c.Install = Json.Str(msg, "install");
                    c.SiteAccess = c.Protocol < 2 || Json.Bool(Json.Get(msg, "access") as Dictionary<string, object>, "sites");
                    c.Pauses = c.Protocol >= 2 || VersionAtLeast(c.Version, 0, 3);
                    c.Hello = true;
                    if (_pairing != null && c.ClientId != null) _pairing.Seen(c.ClientId, c.Name);
                    Log.Write("browser connected: " + c.Name + " (" + (c.Exe ?? "unknown exe") + "), connector " + (c.Version ?? "?")
                              + (c.Protocol >= 2 ? ", " + (c.Install ?? "?") + (c.SiteAccess ? "" : ", no site access yet") : c.Pauses ? ", 0.3" : ", can only mute"));
                    _server.Send(connId, Json.Stringify(new Dictionary<string, object> { { "type", "welcome" }, { "app", "Sound Board" }, { "version", AppInfo.Version } }));
                    SendLevels(c);
                    MaybeUpdate(c);
                    RebuildTabs();
                    break;
                case "tabs":
                    c.Tabs = ParseTabs(c, Json.Arr(msg, "tabs"));
                    RebuildTabs();
                    break;
                case "result":
                    if (_tabs.OnResult(connId, msg, _now))
                    {
                        var answer = TabDriver.ReadAnswer(msg);
                        int tabId = (int)Json.Num(msg, "tabId", -1);
                        var hold = _tabs.Find(connId, tabId);
                        foreach (var tab in c.Tabs.Where(x => x.Id == tabId))
                        {
                            if (answer.TabKnown) { tab.Audible = answer.Audible; tab.Muted = answer.Muted; tab.MutedByUs = answer.MutedByUs; }
                            tab.Hold = hold == null ? null : TabHoldLogic.Name(hold.Mode);
                        }
                    }
                    break;
                case "access":
                    c.SiteAccess = Json.Bool(msg, "sites");
                    Log.Write("site access in " + c.Name + ": " + (c.SiteAccess ? "allowed" : "not allowed"));
                    if (c.SiteAccess) SendLevels(c);
                    break;
                case "updating":
                    c.Update = "updating";
                    Log.Write("connector in " + c.Name + " reloads itself: " + Json.Str(msg, "version") + " -> " + Json.Str(msg, "wanted"));
                    break;
                case "updateFailed":
                    string why = Json.Str(msg, "reason");
                    c.Update = why == "files" ? "moved" : null;
                    Log.Write("connector in " + c.Name + " couldn't update itself (" + why + ")");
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
                    Url = PageAddress.Trim(Json.Get(d, "url") as string),
                    Favicon = TabLogic.DataIcon(Json.Str(d, "favIconUrl")),
                    Audible = Json.Bool(d, "audible"),
                    Muted = Json.Bool(d, "muted"),
                    MutedByUs = Json.Bool(d, "mutedByUs"),
                    Active = Json.Bool(d, "active"),
                    Hold = HoldOf(Json.Str(d, "hold")),
                    Browser = c.Name,
                    OwnLevel = Json.Get(d, "level") != null ? Level.Clamp(Json.Num(d, "level", -1), -1) : -1,
                    HasMedia = Json.Bool(Json.Get(d, "controls") as Dictionary<string, object>, "media"),
                    CanNext = Json.Bool(Json.Get(d, "controls") as Dictionary<string, object>, "next"),
                    CanPrevious = Json.Bool(Json.Get(d, "controls") as Dictionary<string, object>, "prev"),
                });
            }
            return list;
        }

        private static string HoldOf(string s)
        {
            switch (s)
            {
                case "fading":
                case "paused":
                case "muted":
                case "left":
                    return s;
                default:
                    return null;
            }
        }

        private static bool VersionAtLeast(string version, int major, int minor)
        {
            Version v;
            if (string.IsNullOrEmpty(version) || !Version.TryParse(version, out v)) return false;
            return v.Major > major || (v.Major == major && v.Minor >= minor);
        }

        /// <summary>Every tab the connectors list gets a row of its own. A tab that closes (or stays quiet for long, so its
        /// browser stops listing it) leaves the rack and its slot; the site's marker keeps the place for its next tab.</summary>
        private void RebuildTabs()
        {
            foreach (var id in _ids.Values) if (id.Type == "site") id.Tabs.Clear();
            var live = new HashSet<string>();
            foreach (var c in _conns.Values)
            {
                if (!c.Hello) continue;
                string browserKey = c.Exe != null ? Keys.ForApp(c.Exe) : null;
                foreach (var t in c.Tabs)
                {
                    string host = Keys.HostOf(t.Url) ?? "page";
                    string key = Keys.ForTab(c.Name, t.Id);
                    if (live.Contains(key)) key += "@" + c.Id;      // two connectors that call themselves the same (rare)
                    live.Add(key);
                    Identity id;
                    if (!_ids.TryGetValue(key, out id))
                    {
                        id = new Identity { Key = key, Type = "site" };
                        _ids[key] = id;
                    }
                    if (id.Host != host)
                    {
                        bool wentElsewhere = id.Host != null;
                        id.Host = host;
                        id.Name = host;
                        id.Music = Keys.IsMusicSite(host);
                        id.SiteKey = Keys.ForSite(host);
                        if (wentElsewhere)
                        {
                            // the tab went to another site: it is that site's newest tab now, wherever that site is
                            id.OwnLevel = -1;
                            _settings.Exempt.Remove(key);
                            _settings.Unacked.Remove(key);
                            if (_settings.Order.Remove(key)) PlaceNewTab(id);
                        }
                    }
                    t.Key = key;
                    t.BrowserKey = browserKey;
                    id.Tabs.Add(t);
                }
            }
            foreach (var gone in _ids.Values.Where(i => i.Type == "site" && i.Tabs.Count == 0).Select(i => i.Key).ToList()) _ids.Remove(gone);
            // forget the slots of tabs a connected browser no longer lists; a browser that is away keeps its own for now
            bool dirty = false;
            foreach (var name in _conns.Values.Where(c => c.Hello).Select(c => c.Name).Distinct().ToList())
            {
                if (Keys.DropGoneTabs(_settings.Order, name, live) > 0) dirty = true;
                if (_settings.Exempt.RemoveWhere(k => Keys.IsTab(k) && Keys.TabBrowser(k) == name && !live.Contains(k)) > 0) dirty = true;
                if (_settings.Unacked.RemoveWhere(k => Keys.IsTab(k) && Keys.TabBrowser(k) == name && !live.Contains(k)) > 0) dirty = true;
            }
            if (dirty) _settingsDirty = true;

            _hiddenApps = new HashSet<string>(_conns.Values.Where(c => c.Hello && c.Exe != null).Select(c => Keys.ForApp(c.Exe)));
            var open = new HashSet<string>(_conns.Values.SelectMany(c => c.Tabs.Select(t => c.Id + ":" + t.Id)));
            foreach (var gone in _tabRequests.Keys.Where(k => !open.Contains(k)).ToList()) _tabRequests.Remove(gone);
            _tabs.Keep(open);
            // what the app is doing with a tab lives here for protocol 2 connectors, not in their snapshots
            foreach (var c in _conns.Values)
            {
                if (c.Protocol < 2) continue;
                foreach (var t in c.Tabs)
                {
                    var h = _tabs.Find(c.Id, t.Id);
                    t.Hold = h == null ? null : TabHoldLogic.Name(h.Mode);
                }
            }
        }

        /// <summary>What the widget shows for a connected browser.</summary>
        private static string StatusOf(BrowserConn c)
        {
            if (c.Protocol < 2) return "reload";                 // 0.3 and older can't update themselves: one last reload by hand
            if (c.Update != null) return c.Update;               // updating | moved
            if (!c.SiteAccess) return "access";
            return "ok";
        }

        /// <summary>The connector version that ships with this app, read from its folder (the files a reload would load).</summary>
        private string BundledConnectorVersion()
        {
            try
            {
                string file = Path.Combine(_paths.ExtensionDir, "manifest.json");
                if (!File.Exists(file)) return null;
                return Json.Str(Json.ParseObject(File.ReadAllText(file)), "version");
            }
            catch (Exception ex)
            {
                Log.Write("connector manifest: " + ex.Message);
                return null;
            }
        }

        /// <summary>A connector loaded from a folder whose version differs from the one in the app's folder is asked to
        /// reload itself from disk. If it comes back unchanged it was loaded from some other folder: the widget says so.</summary>
        private void MaybeUpdate(BrowserConn c)
        {
            c.Update = null;
            if (c.Protocol < 2 || !c.Features.Contains("update") || c.Install != "development") return;
            string bundled = BundledConnectorVersion();
            if (bundled == null) return;
            KeyValuePair<string, double> asked;
            bool askedBefore = _updateAsked.TryGetValue(c.Name, out asked);
            if (c.Version == bundled)
            {
                if (askedBefore) { _updateAsked.Remove(c.Name); Log.Write("connector in " + c.Name + " is now " + bundled); }
                return;
            }
            if (askedBefore && asked.Key == bundled && _now - asked.Value < UpdateWindowMs)
            {
                c.Update = "moved";
                Log.Write("connector in " + c.Name + " is still " + c.Version + " after reloading: it was loaded from another folder");
                return;
            }
            _updateAsked[c.Name] = new KeyValuePair<string, double>(bundled, _now);
            c.Update = "updating";
            Log.Write("asking the connector in " + c.Name + " to reload itself: " + c.Version + " -> " + bundled);
            _server.Send(c.Id, Json.Stringify(new Dictionary<string, object> { { "type", "update" }, { "version", bundled } }));
        }

        /// <summary>The widget's Allow button: the connector opens its small page that asks the browser for site access.</summary>
        private void AskAccess(int connId)
        {
            BrowserConn c;
            if (_server == null || !_conns.TryGetValue(connId, out c) || c.Protocol < 2) return;
            _server.Send(connId, "{\"type\":\"askAccess\"}");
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
