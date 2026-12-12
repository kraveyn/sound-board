using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace SoundBoard
{
    /// <summary>Finds the browsers on this PC (Chromium ones and Firefox) so the setup sheet can name them and open their extensions page.</summary>
    internal static class BrowserInfo
    {
        internal sealed class Entry
        {
            public string Name, Exe, Path, ExtensionsUrl;
            public string Kind = "chromium";   // chromium | firefox
        }

        public static List<Entry> Installed()
        {
            var list = new List<Entry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                foreach (var sub in new[] { @"SOFTWARE\Clients\StartMenuInternet", @"SOFTWARE\WOW6432Node\Clients\StartMenuInternet" })
                {
                    try
                    {
                        using (var root = hive.OpenSubKey(sub))
                        {
                            if (root == null) continue;
                            foreach (var name in root.GetSubKeyNames())
                            {
                                using (var cmd = root.OpenSubKey(name + @"\shell\open\command"))
                                {
                                    if (cmd == null) continue;
                                    string path = ExePathFromCommand(cmd.GetValue(null) as string);
                                    if (path == null || !File.Exists(path)) continue;
                                    var e = Classify(path);
                                    if (e != null && seen.Add(e.Name)) list.Add(e);
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            return list;
        }

        private static string ExePathFromCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            command = command.Trim();
            if (command.StartsWith("\""))
            {
                int end = command.IndexOf('"', 1);
                return end > 1 ? command.Substring(1, end - 1) : null;
            }
            int exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? command.Substring(0, exe + 4) : command;
        }

        private static Entry Classify(string path)
        {
            string lower = path.ToLowerInvariant();
            string file = System.IO.Path.GetFileName(lower);
            if (lower.Contains("opera gx")) return new Entry { Name = "Opera GX", Exe = "opera.exe", Path = path, ExtensionsUrl = "opera://extensions" };
            if (lower.Contains("\\opera")) return new Entry { Name = "Opera", Exe = "opera.exe", Path = path, ExtensionsUrl = "opera://extensions" };
            if (file == "brave.exe") return new Entry { Name = "Brave", Exe = "brave.exe", Path = path, ExtensionsUrl = "brave://extensions" };
            if (file == "chrome.exe") return new Entry { Name = "Google Chrome", Exe = "chrome.exe", Path = path, ExtensionsUrl = "chrome://extensions" };
            if (file == "msedge.exe") return new Entry { Name = "Microsoft Edge", Exe = "msedge.exe", Path = path, ExtensionsUrl = "edge://extensions" };
            if (file == "vivaldi.exe") return new Entry { Name = "Vivaldi", Exe = "vivaldi.exe", Path = path, ExtensionsUrl = "vivaldi://extensions" };
            if (file == "firefox.exe") return new Entry { Name = "Firefox", Exe = "firefox.exe", Path = path, ExtensionsUrl = "about:debugging#/runtime/this-firefox", Kind = "firefox" };
            return null;
        }

        public static string DefaultBrowserName()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice"))
                {
                    string progId = k == null ? null : k.GetValue("ProgId") as string;
                    if (string.IsNullOrEmpty(progId)) return null;
                    string p = progId.ToLowerInvariant();
                    if (p.Contains("opera gx")) return "Opera GX";
                    if (p.Contains("opera")) return "Opera";
                    if (p.Contains("brave")) return "Brave";
                    if (p.Contains("chrome")) return "Google Chrome";
                    if (p.Contains("msedge")) return "Microsoft Edge";
                    if (p.Contains("vivaldi")) return "Vivaldi";
                    if (p.Contains("firefox")) return "Firefox";
                    return null;
                }
            }
            catch { return null; }
        }
    }
}
