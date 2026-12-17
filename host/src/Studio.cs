using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using SoundBoard.CoreAudio;

namespace SoundBoard
{
    /// <summary>How a deck's app reaches the speakers, when that isn't simply through Windows' mixer.</summary>
    internal sealed class OutputInfo
    {
        public string Driver;        // as Windows names it: "ASIO4ALL v2", "FL Studio ASIO", or "Exclusive mode"
        public string Mode;          // exclusive (takes the speakers for itself) | interface (its own audio interface) | shared
        public bool Alive;           // still found this scan
        public bool Exclusive;       // holds the speakers in Windows' exclusive mode
        public IntPtr Tray;          // ASIO4ALL's tray window in it, while ASIO4ALL is open there
        public IntPtr PausedTray;    // the tray window whose pause Sound Board pressed (ASIO4ALL's pause is one button: press again to play)
        public Version Asio4All;     // the ASIO4ALL it loaded
        public bool PressFailed;     // Windows refused our press (it runs as administrator)
        public string Method;        // how it can be paused: asio4all | media | null
        public readonly HashSet<uint> Pids = new HashSet<uint>();
        public readonly StudioState State = new StudioState();

        public bool Metered { get { return Mode == "shared"; } }
        /// <summary>Handled by the music-app rules rather than as an ordinary deck: it holds the speakers, or we paused it.</summary>
        public bool Holder { get { return Alive && (State.Holding || State.PausedByUs); } }
        public bool Asio4AllTooOld { get { return Driver != null && Driver.IndexOf("asio4all", StringComparison.OrdinalIgnoreCase) >= 0 && Asio4All != null && !StudioRules.Asio4AllCanPause(Asio4All); } }
    }

    /// <summary>What a scan found in one process.</summary>
    internal sealed class StudioFind
    {
        public uint Pid;
        public string Driver, Mode;
        public bool Holding;
        public IntPtr Tray;
        public Version Asio4All;
    }

    /// <summary>
    /// Finds apps that reach the speakers past Windows' mixer: any app with ASIO4ALL open (by ASIO4ALL's own tray
    /// window in it), and the music apps we know (FL Studio, Ableton Live, Omnisphere, ...) with the ASIO driver they
    /// loaded. Also tells which app's window is the one in use, and presses ASIO4ALL's own pause.
    /// Nothing here touches anyone's sound: it only looks at windows and loaded files, and posts the same message
    /// ASIO4ALL's tray icon gets from a right-click.
    /// </summary>
    internal sealed class StudioWatcher
    {
        private sealed class AsioDriver { public string Name, Mode; }

        // ASIO4ALL's tray icon (2.20 and later): a right-click on it pauses the app's sound and lets go of the speakers,
        // the next one plays on. Found in ASIO4ALL 2.22 (icon id 1357, callback message 0x54D, classic notify version).
        private const uint A4ATrayMessage = 0x54D;
        private const int A4ATrayId = 1357;
        private const uint WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205;

        private static readonly string[] StudioExes =
        {
            "fl64.exe", "fl.exe", "fl studio.exe", "reaper.exe", "studio one.exe", "bitwig studio.exe", "reason.exe",
            "protools.exe", "cakewalk.exe", "audacity.exe", "omnisphere.exe", "trilian.exe", "keyscape.exe", "vital.exe",
            "renoise.exe", "lmms.exe", "maschine 2.exe", "komplete kontrol.exe", "kontakt.exe", "kontakt 7.exe",
            "kontakt 8.exe", "mixcraft.exe", "mixcraft9.exe", "mixcraft10.exe", "foobar2000.exe", "tidal.exe", "qobuz.exe",
            "roon.exe", "musicbee.exe", "aimp.exe", "jriver media center 32.exe", "audirvana.exe",
        };
        private static readonly string[] StudioPrefixes = { "ableton live", "cubase", "nuendo", "waveform", "bitwigaudioengine", "dorico", "studio one" };

        private readonly uint _ourPid;
        private Dictionary<string, AsioDriver> _drivers;      // lower-case dll file name -> driver
        private double _driversAt = double.NegativeInfinity;
        private readonly Dictionary<long, string> _moduleOf = new Dictionary<long, string>();          // (pid, hinstance) -> dll file name
        private readonly Dictionary<uint, KeyValuePair<double, List<string>>> _asioOf = new Dictionary<uint, KeyValuePair<double, List<string>>>();  // pid -> loaded ASIO dlls, when read
        private readonly Dictionary<string, Version> _versions = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<uint, KeyValuePair<uint, string>> _table = new Dictionary<uint, KeyValuePair<uint, string>>();

        /// <summary>The process whose window is the one in use. Sound Board's own windows don't count: the last other one stays.</summary>
        public uint FrontPid { get; private set; }

        public StudioWatcher(uint ourPid) { _ourPid = ourPid; }

        public static bool IsStudioExe(string exe)
        {
            if (exe == null) return false;
            exe = exe.ToLowerInvariant();
            return StudioExes.Contains(exe) || StudioPrefixes.Any(p => exe.StartsWith(p, StringComparison.Ordinal));
        }

        public void UpdateFront()
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return;
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid != 0 && pid != _ourPid) FrontPid = pid;
        }

        /// <summary>Whether one of these processes is the one in use: itself, its parent (an audio engine run by the app's
        /// window, as Bitwig does), or a child of it (a plugin window in a helper process).</summary>
        public bool IsFront(ICollection<uint> pids)
        {
            uint f = FrontPid;
            if (f == 0) return false;
            if (pids.Contains(f)) return true;
            KeyValuePair<uint, string> e;
            if (_table.TryGetValue(f, out e) && pids.Contains(e.Key)) return true;
            foreach (var p in pids) if (_table.TryGetValue(p, out e) && e.Key == f) return true;
            return false;
        }

        public List<StudioFind> Scan(double now)
        {
            if (_drivers == null || now - _driversAt > 5 * 60 * 1000) { _drivers = ReadDrivers(); _driversAt = now; }
            _table = Native.ProcessTable();

            // ASIO4ALL open in any app: its tray window, a hidden top-level window made by asio4all64.dll in that app
            var trays = new Dictionary<uint, IntPtr>();
            var seen = new HashSet<long>();
            EnumWindows((h, l) =>
            {
                if (IsWindowVisible(h)) return true;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == 0 || pid == _ourPid || trays.ContainsKey(pid)) return true;
                IntPtr inst = GetWindowLongPtr(h, GWLP_HINSTANCE);
                if (inst == IntPtr.Zero) return true;
                long cacheKey = ((long)pid << 32) ^ inst.ToInt64();
                seen.Add(cacheKey);
                string dll;
                if (!_moduleOf.TryGetValue(cacheKey, out dll)) { dll = ModuleFile(pid, inst); _moduleOf[cacheKey] = dll; }
                if (dll == "asio4all64.dll" || dll == "asio4all.dll") trays[pid] = h;
                return true;
            }, IntPtr.Zero);
            foreach (var k in _moduleOf.Keys.Where(k => !seen.Contains(k) && !_table.ContainsKey((uint)(k >> 32))).ToList()) _moduleOf.Remove(k);

            // which processes to look into: every app with ASIO4ALL open, and the music apps we know
            var pids = new HashSet<uint>(trays.Keys);
            foreach (var kv in _table) if (kv.Key != _ourPid && IsStudioExe(kv.Value.Value)) pids.Add(kv.Key);
            foreach (var gone in _asioOf.Keys.Where(p => !_table.ContainsKey(p)).ToList()) _asioOf.Remove(gone);

            var finds = new List<StudioFind>();
            foreach (var pid in pids)
            {
                KeyValuePair<double, List<string>> mods;
                if (!_asioOf.TryGetValue(pid, out mods) || now - mods.Key > 5000)
                {
                    mods = new KeyValuePair<double, List<string>>(now, AsioDlls(pid));
                    _asioOf[pid] = mods;
                }
                IntPtr tray;
                bool open = trays.TryGetValue(pid, out tray);
                string dll = open ? mods.Value.FirstOrDefault(d => d.StartsWith("asio4all", StringComparison.Ordinal)) ?? "asio4all64.dll"
                                  : mods.Value.FirstOrDefault(d => !d.StartsWith("asio4all", StringComparison.Ordinal)) ?? mods.Value.FirstOrDefault();
                if (dll == null) continue;   // a music app with no ASIO driver loaded: Windows' own sound, an ordinary deck
                AsioDriver drv;
                if (!_drivers.TryGetValue(dll, out drv)) drv = new AsioDriver { Name = open ? "ASIO4ALL v2" : dll, Mode = StudioRules.DriverMode(dll, dll) };
                var f = new StudioFind { Pid = pid, Driver = drv.Name, Mode = drv.Mode, Holding = open && drv.Mode == "exclusive", Tray = open ? tray : IntPtr.Zero };
                if (dll.StartsWith("asio4all", StringComparison.Ordinal)) f.Asio4All = VersionOf(pid, dll);
                finds.Add(f);
            }
            return finds;
        }

        /// <summary>Right-click on ASIO4ALL's tray icon in that app: pauses it and lets go of the speakers, or plays on.</summary>
        public static bool PressAsio4AllPause(IntPtr tray)
        {
            if (tray == IntPtr.Zero) return false;
            bool ok = PostMessageW(tray, A4ATrayMessage, (IntPtr)A4ATrayId, (IntPtr)WM_RBUTTONDOWN)
                   && PostMessageW(tray, A4ATrayMessage, (IntPtr)A4ATrayId, (IntPtr)WM_RBUTTONUP);
            if (!ok) Log.Write("ASIO4ALL pause: Windows refused the message (" + Marshal.GetLastWin32Error() + ")");
            return ok;
        }

        /// <summary>
        /// Whether some app holds the default output in Windows' exclusive mode: a shared stream can't even be set up
        /// then. The stream is never started (nothing plays) and is hidden from the volume mixer.
        /// </summary>
        public static bool DefaultOutputTaken(IMMDeviceEnumerator en)
        {
            IMMDevice dev = null;
            object o = null;
            IntPtr fmt = IntPtr.Zero;
            try
            {
                if (en.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out dev) != 0 || dev == null) return false;
                Guid iid = typeof(IAudioClient).GUID;
                if (dev.Activate(ref iid, AudioConst.CLSCTX_ALL, IntPtr.Zero, out o) != 0 || o == null) return false;
                var client = (IAudioClient)o;
                if (client.GetMixFormat(out fmt) != 0 || fmt == IntPtr.Zero) return false;
                int hr = client.Initialize(0, AudioConst.AUDCLNT_SESSIONFLAGS_EXPIREWHENUNOWNED | AudioConst.AUDCLNT_SESSIONFLAGS_DISPLAY_HIDE,
                                           2000000, 0, fmt, IntPtr.Zero);
                return hr == AudioConst.AUDCLNT_E_DEVICE_IN_USE;
            }
            catch { return false; }
            finally
            {
                if (fmt != IntPtr.Zero) Marshal.FreeCoTaskMem(fmt);
                if (o != null) Marshal.ReleaseComObject(o);
                if (dev != null) Marshal.ReleaseComObject(dev);
            }
        }

        // ------------------------------------------------------------------------------------------

        /// <summary>Every ASIO driver Windows knows (64- and 32-bit): its dll's file name and its name.</summary>
        private static Dictionary<string, AsioDriver> ReadDrivers()
        {
            var map = new Dictionary<string, AsioDriver>(StringComparer.OrdinalIgnoreCase);
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var asio = hklm.OpenSubKey(@"SOFTWARE\ASIO"))
                    {
                        if (asio == null) continue;
                        foreach (var name in asio.GetSubKeyNames())
                        {
                            using (var drv = asio.OpenSubKey(name))
                            {
                                string clsid = drv != null ? drv.GetValue("CLSID") as string : null;
                                if (clsid == null) continue;
                                using (var inproc = hklm.OpenSubKey(@"SOFTWARE\Classes\CLSID\" + clsid + @"\InprocServer32"))
                                {
                                    string path = inproc != null ? inproc.GetValue("") as string : null;
                                    if (string.IsNullOrEmpty(path)) continue;
                                    string file = Path.GetFileName(path.Trim('"')).ToLowerInvariant();
                                    if (!map.ContainsKey(file)) map[file] = new AsioDriver { Name = name, Mode = StudioRules.DriverMode(name, file) };
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { Log.Write("ASIO drivers: " + ex.Message); }
            }
            return map;
        }

        /// <summary>The ASIO driver dlls loaded in a process (file names, lower case).</summary>
        private List<string> AsioDlls(uint pid)
        {
            var list = new List<string>();
            IntPtr snap = Native.CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
            try
            {
                var e = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(MODULEENTRY32W)) };
                for (bool ok = Module32FirstW(snap, ref e); ok; ok = Module32NextW(snap, ref e))
                {
                    string file = (e.szModule ?? "").ToLowerInvariant();
                    if (_drivers.ContainsKey(file) || file.StartsWith("asio4all", StringComparison.Ordinal))
                    {
                        list.Add(file);
                        if (!_versions.ContainsKey(pid + "|" + file)) _versions[pid + "|" + file] = FileVersion(e.szExePath);
                    }
                }
            }
            finally { Native.CloseHandle(snap); }
            return list;
        }

        private Version VersionOf(uint pid, string dll)
        {
            Version v;
            return _versions.TryGetValue(pid + "|" + dll, out v) ? v : null;
        }

        private static Version FileVersion(string path)
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(path);
                return new Version(vi.FileMajorPart, vi.FileMinorPart, Math.Max(0, vi.FileBuildPart));
            }
            catch { return null; }
        }

        /// <summary>The file name (lower case) of the module at that address in that process, or "" if it can't be read.</summary>
        private static string ModuleFile(uint pid, IntPtr module)
        {
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ, false, pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(520);
                return GetModuleFileNameExW(h, module, sb, sb.Capacity) > 0 ? Path.GetFileName(sb.ToString()).ToLowerInvariant() : "";
            }
            catch { return ""; }
            finally { Native.CloseHandle(h); }
        }

        private const uint PROCESS_VM_READ = 0x0010, TH32CS_SNAPMODULE = 0x8, TH32CS_SNAPMODULE32 = 0x10;
        private const int GWLP_HINSTANCE = -6;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MODULEENTRY32W
        {
            public uint dwSize, th32ModuleID, th32ProcessID, GlblcntUsage, ProccntUsage;
            public IntPtr modBaseAddr;
            public uint modBaseSize;
            public IntPtr hModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExePath;
        }

        private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("psapi.dll", CharSet = CharSet.Unicode)] private static extern int GetModuleFileNameExW(IntPtr process, IntPtr module, StringBuilder name, int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Module32FirstW(IntPtr snap, ref MODULEENTRY32W e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Module32NextW(IntPtr snap, ref MODULEENTRY32W e);
    }
}
