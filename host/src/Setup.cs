using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SoundBoard
{
    /// <summary>
    /// SoundBoard.exe carries the rest of the app inside it (the WebView2 files, the page and both connector folders).
    /// Started on its own, as when it has just been downloaded, it installs itself for this Windows user, adds a Start menu
    /// shortcut and an Apps &amp; features entry, and starts the installed copy. A newer exe started later updates that copy
    /// in place, so a browser that loaded the connector from its folder keeps it and the connector reloads itself.
    /// Nothing here may touch WebView2: next to a downloaded exe there are no WebView2 files to load.
    /// </summary>
    internal static class Setup
    {
        private const string PayloadName = "SoundBoard.payload.zip";
        private const string ExeName = "SoundBoard.exe";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        /// <summary>
        /// For tests: SOUNDBOARD_INSTALL_DIR installs into that folder instead, under test names for the shortcut and the
        /// Apps &amp; features entry; SOUNDBOARD_INSTALL_ONLY=1 installs without starting the installed copy.
        /// </summary>
        private static readonly string TestDir = Environment.GetEnvironmentVariable("SOUNDBOARD_INSTALL_DIR");
        private static bool Test { get { return !string.IsNullOrEmpty(TestDir); } }
        private static string AppKeyName { get { return Test ? "SoundBoard.Test" : "SoundBoard"; } }
        private static string ShortcutName { get { return Test ? "Sound Board (test).lnk" : "Sound Board.lnk"; } }

        public static string InstallDir
        {
            get
            {
                if (Test) return Path.GetFullPath(TestDir);
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Sound Board");
            }
        }

        /// <summary>True when this exe has nothing next to it to run with, but carries the app inside.</summary>
        public static bool ShouldInstall()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (File.Exists(Path.Combine(baseDir, "ui", "index.html"))) return false;
            using (var payload = OpenPayload()) return payload != null;
        }

        private static Stream OpenPayload()
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadName);
        }

        public static int Install(string[] args, string suffix)
        {
            string dir = InstallDir;
            string self = Assembly.GetExecutingAssembly().Location;
            string target = Path.Combine(dir, ExeName);
            try
            {
                byte[] exe = File.ReadAllBytes(self);
                bool current = File.Exists(target) && SameBytes(target, exe);
                if (!current)
                {
                    // An older copy that is running keeps its files open: ask it to quit, the way its tray menu would.
                    StopRunningCopy(target, suffix);
                    Directory.CreateDirectory(dir);
                    RemoveSetAside(dir);
                    WriteFile(target, exe);
                }
                Extract(dir);
                if (!Test || Environment.GetEnvironmentVariable("SOUNDBOARD_INSTALL_REGISTER") == "1") Register(dir, target);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Sound Board couldn't install itself into " + dir + ".\n\n" + ex.Message, "Sound Board",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }

            if (Environment.GetEnvironmentVariable("SOUNDBOARD_INSTALL_ONLY") == "1") return 0;
            // If the installed copy is already running, this start just asks it to open.
            try { Native.AllowSetForegroundWindow(-1); } catch { }
            var start = new ProcessStartInfo(target, JoinArgs(args)) { WorkingDirectory = dir, UseShellExecute = false };
            using (Process.Start(start)) { }
            return 0;
        }

        /// <summary>Apps &amp; features runs this. Quits the installed copy, then removes it with its settings.</summary>
        public static int Uninstall(string suffix)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            // Only the installed copy uninstalls: a copy anywhere else (a build folder, an unzipped release) is left alone.
            if (!string.Equals(Path.GetFullPath(dir), Path.GetFullPath(InstallDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return 1;
            string self = Assembly.GetExecutingAssembly().Location;
            StopRunningCopy(self, suffix);

            try
            {
                using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    string value = run == null ? null : run.GetValue("SoundBoard") as string;
                    if (value != null && value.IndexOf(dir, StringComparison.OrdinalIgnoreCase) >= 0) run.DeleteValue("SoundBoard", false);
                }
            }
            catch { }
            try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), ShortcutName)); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey + AppKeyName, false); } catch { }

            // This exe can't delete its own folder while it runs: a hidden command line does it once this has quit
            // (and once WebView2 has let go of the settings folder).
            {
                string quoted = "\"" + dir + "\"";
                var rd = new ProcessStartInfo("cmd.exe",
                    "/d /s /c \"for /l %i in (1,1,20) do @if exist " + quoted + " (rd /s /q " + quoted + " 2>nul & ping -n 2 127.0.0.1 >nul)\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetTempPath(),
                };
                try { using (Process.Start(rd)) { } } catch { }
            }
            return 0;
        }

        // ------------------------------------------------------------------------------------------

        /// <summary>Writes every file the exe carries, skipping the ones that are already the same.</summary>
        private static void Extract(string dir)
        {
            string root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var payload = OpenPayload())
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\")) continue;
                    string path = Path.GetFullPath(Path.Combine(root, entry.FullName.Replace('/', '\\')));
                    if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    wanted.Add(path);
                    byte[] bytes;
                    using (var s = entry.Open())
                    using (var m = new MemoryStream())
                    {
                        s.CopyTo(m);
                        bytes = m.ToArray();
                    }
                    if (File.Exists(path) && SameBytes(path, bytes)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    WriteFile(path, bytes);
                }
            }
            // The connector folders and the page hold only this version's files: a file an older version had is removed.
            foreach (string folder in new[] { "ui", "browser-extension", "browser-extension-firefox" })
            {
                string full = Path.Combine(root, folder);
                if (!Directory.Exists(full)) continue;
                foreach (string file in Directory.GetFiles(full, "*", SearchOption.AllDirectories))
                    if (!wanted.Contains(Path.GetFullPath(file))) try { File.Delete(file); } catch { }
            }
        }

        /// <summary>
        /// A file a running program has open can't be overwritten, but Windows lets it be renamed: move it aside and
        /// write the new one. The next install removes what was set aside.
        /// </summary>
        private static void WriteFile(string path, byte[] bytes)
        {
            try
            {
                File.WriteAllBytes(path, bytes);
            }
            catch (IOException)
            {
                File.Move(path, path + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                File.WriteAllBytes(path, bytes);
            }
            catch (UnauthorizedAccessException)
            {
                File.Move(path, path + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                File.WriteAllBytes(path, bytes);
            }
        }

        private static void RemoveSetAside(string dir)
        {
            try
            {
                foreach (string file in Directory.GetFiles(dir, "*.old-*", SearchOption.AllDirectories))
                    try { File.Delete(file); } catch { }
            }
            catch { }
        }

        private static bool SameBytes(string path, byte[] bytes)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Length != bytes.Length) return false;
                using (var sha = SHA256.Create())
                {
                    byte[] a = sha.ComputeHash(bytes);
                    byte[] b;
                    using (var f = File.OpenRead(path)) b = sha.ComputeHash(f);
                    for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>Asks the copy running from <paramref name="exe"/> to quit, and waits up to 10 s for it to go.</summary>
        private static void StopRunningCopy(string exe, string suffix)
        {
            var running = new List<Process>();
            int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
            {
                try
                {
                    if (p.Id != me && string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) { running.Add(p); continue; }
                }
                catch { }
                p.Dispose();
            }
            if (running.Count == 0) return;
            try { using (var ev = EventWaitHandle.OpenExisting(@"Local\SoundBoard.Quit" + suffix)) ev.Set(); } catch { }
            foreach (var p in running)
            {
                try { p.WaitForExit(10000); } catch { }
                p.Dispose();
            }
        }

        /// <summary>The Start menu shortcut and the Apps &amp; features entry.</summary>
        private static void Register(string dir, string exe)
        {
            try
            {
                string link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), ShortcutName);
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(shellType);
                try
                {
                    object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
                    try
                    {
                        Type t = shortcut.GetType();
                        t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { exe });
                        t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { dir });
                        t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { exe + ",0" });
                        t.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { "One sound at a time" });
                        t.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
                    }
                    finally { Marshal.FinalReleaseComObject(shortcut); }
                }
                finally { Marshal.FinalReleaseComObject(shell); }
            }
            catch { }

            try
            {
                long kb = 0;
                foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    if (file.IndexOf("\\data\\", dir.Length, StringComparison.OrdinalIgnoreCase) < 0) kb += new FileInfo(file).Length / 1024;
                using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey + AppKeyName))
                {
                    k.SetValue("DisplayName", Test ? "Sound Board (test)" : "Sound Board");
                    k.SetValue("DisplayVersion", AppInfo.Version);
                    k.SetValue("DisplayIcon", exe + ",0");
                    k.SetValue("InstallLocation", dir);
                    k.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    k.SetValue("EstimatedSize", (int)Math.Min(kb, int.MaxValue), RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        private static string JoinArgs(string[] args)
        {
            var parts = new List<string>();
            foreach (string a in args) parts.Add(a.IndexOf(' ') >= 0 ? "\"" + a + "\"" : a);
            return string.Join(" ", parts);
        }
    }
}
