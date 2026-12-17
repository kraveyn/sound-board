using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace SoundBoard
{
    internal static class ProcessUtil
    {
        public static string GetPath(uint pid)
        {
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return Native.QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { Native.CloseHandle(h); }
        }

        /// <summary>WebView2 audio plays from msedgewebview2.exe; walk up to the app that hosts it (WhatsApp, Teams, ...).</summary>
        public static uint HostOfWebView(uint pid)
        {
            var table = Native.ProcessTable();
            uint cur = pid;
            for (int i = 0; i < 24; i++)
            {
                KeyValuePair<uint, string> e;
                if (!table.TryGetValue(cur, out e)) return 0;
                if (!e.Value.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) return cur;
                if (e.Key == 0 || e.Key == cur) return 0;
                cur = e.Key;
            }
            return 0;
        }

        private static readonly Dictionary<string, string> KnownNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "spotify.exe", "Spotify" }, { "chrome.exe", "Google Chrome" }, { "msedge.exe", "Microsoft Edge" },
            { "brave.exe", "Brave" }, { "firefox.exe", "Firefox" }, { "vivaldi.exe", "Vivaldi" }, { "arc.exe", "Arc" },
            { "discord.exe", "Discord" }, { "whatsapp.exe", "WhatsApp" }, { "whatsapp.root.exe", "WhatsApp" },
            { "telegram.exe", "Telegram" }, { "vlc.exe", "VLC" }, { "zoom.exe", "Zoom" }, { "ms-teams.exe", "Microsoft Teams" },
            { "teams.exe", "Microsoft Teams" }, { "slack.exe", "Slack" }, { "steam.exe", "Steam" }, { "steamwebhelper.exe", "Steam" },
            { "claude.exe", "Claude" }, { "applemusic.exe", "Apple Music" }, { "itunes.exe", "iTunes" },
            { "microsoft.media.player.exe", "Media Player" }, { "wmplayer.exe", "Windows Media Player" },
            { "potplayermini64.exe", "PotPlayer" }, { "mpc-hc64.exe", "MPC-HC" }, { "obs64.exe", "OBS Studio" },
            { "code.exe", "VS Code" }, { "instagram.exe", "Instagram" }, { "netflix.exe", "Netflix" },
            { "powershell.exe", "Windows PowerShell" }, { "pwsh.exe", "PowerShell" },
            { "fl64.exe", "FL Studio" }, { "fl.exe", "FL Studio" }, { "omnisphere.exe", "Omnisphere" }, { "trilian.exe", "Trilian" },
            { "keyscape.exe", "Keyscape" }, { "reaper.exe", "REAPER" }, { "audacity.exe", "Audacity" }, { "vital.exe", "Vital" }
        };

        private static readonly HashSet<string> Browsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "chrome.exe", "msedge.exe", "brave.exe", "opera.exe", "vivaldi.exe", "firefox.exe", "arc.exe", "zen.exe",
            "waterfox.exe", "librewolf.exe", "floorp.exe", "thorium.exe", "yandex.exe", "browser.exe", "chromium.exe"
        };

        public static bool IsBrowser(string exe) { return exe != null && Browsers.Contains(exe); }

        public static string FriendlyName(string path, string exe)
        {
            if (path != null && path.IndexOf("Opera GX", StringComparison.OrdinalIgnoreCase) >= 0) return "Opera GX";
            if (string.Equals(exe, "opera.exe", StringComparison.OrdinalIgnoreCase)) return "Opera";
            string known;
            if (KnownNames.TryGetValue(exe, out known)) return known;

            string name = null;
            if (path != null)
            {
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(path);
                    name = Clean(vi.FileDescription);
                    if (string.IsNullOrEmpty(name) || name.Length > 40) name = Clean(vi.ProductName) ?? name;
                }
                catch { }
            }
            if (string.IsNullOrEmpty(name))
            {
                name = Path.GetFileNameWithoutExtension(exe);
                if (name.Length > 0) name = char.ToUpperInvariant(name[0]) + name.Substring(1);
            }
            foreach (var suffix in new[] { " Internet Browser", " Application", " Desktop App", " (64-bit)", " x64" })
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - suffix.Length);
            if (name.Length > 40) name = name.Substring(0, 40).Trim();
            return name;
        }

        private static string Clean(string s)
        {
            if (s == null) return null;
            s = s.Trim();
            return s.Length == 0 ? null : s;
        }

        public static bool SaveIconPng(string exePath, string file, int size)
        {
            var handles = new IntPtr[1];
            var ids = new uint[1];
            uint got = 0;
            try { got = Native.PrivateExtractIcons(exePath, 0, size, size, handles, ids, 1, 0); } catch { }
            Bitmap bmp = null;
            try
            {
                if (got != 0 && got != 0xFFFFFFFF && handles[0] != IntPtr.Zero)
                {
                    using (var ico = Icon.FromHandle(handles[0])) bmp = ico.ToBitmap();
                }
                else
                {
                    using (var ico = Icon.ExtractAssociatedIcon(exePath)) { if (ico != null) bmp = ico.ToBitmap(); }
                }
                if (bmp == null) return false;
                bmp.Save(file, ImageFormat.Png);
                return true;
            }
            finally
            {
                if (bmp != null) bmp.Dispose();
                if (handles[0] != IntPtr.Zero) Native.DestroyIcon(handles[0]);
            }
        }

        /// <summary>Brings an app's main window to the front.</summary>
        public static bool FocusApp(string exe)
        {
            Process[] procs = null;
            try
            {
                procs = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
                foreach (var p in procs)
                {
                    IntPtr h = IntPtr.Zero;
                    try { h = p.MainWindowHandle; } catch { }
                    if (h == IntPtr.Zero) continue;
                    if (Native.IsIconic(h)) Native.ShowWindow(h, 9 /* SW_RESTORE */);
                    Native.SetForegroundWindow(h);
                    return true;
                }
            }
            catch { }
            finally { if (procs != null) foreach (var p in procs) p.Dispose(); }
            return false;
        }

        public static string MainWindowTitle(string exe)
        {
            Process[] procs = null;
            try
            {
                procs = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
                foreach (var p in procs)
                {
                    string t = null;
                    try { t = p.MainWindowTitle; } catch { }
                    if (!string.IsNullOrWhiteSpace(t)) return t.Trim();
                }
            }
            catch { }
            finally { if (procs != null) foreach (var p in procs) p.Dispose(); }
            return null;
        }
    }
}
