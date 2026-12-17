using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("Sound Board")]
[assembly: AssemblyProduct("Sound Board")]
[assembly: AssemblyDescription("Pauses what is playing underneath when something higher in your list starts, and plays it again after.")]
[assembly: AssemblyVersion("0.8.0.0")]
[assembly: AssemblyFileVersion("0.8.0.0")]
// Every DllImport in this exe names a Windows DLL: look for it in System32 only (see Hardening.cs for the rest).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace SoundBoard
{
    internal static class Program
    {
        /// <summary>
        /// For trying the window out next to a running copy: SOUNDBOARD_SANDBOX=1 runs a separate instance that only
        /// watches (it never pauses, mutes or turns anything down) and doesn't open the browser connector's port.
        /// </summary>
        public static readonly bool Sandbox = Environment.GetEnvironmentVariable("SOUNDBOARD_SANDBOX") == "1";

        /// <summary>
        /// Sandbox only, to test the browser connector end to end: SOUNDBOARD_TEST_PORT=47791 opens the connector's port
        /// on that port alone (never one of the real ones, so no browser's own connector finds it) and lets the sandbox
        /// pause and mute tabs of the browsers that connect there. Desktop apps are still only watched, and left out.
        /// </summary>
        public static readonly int TestPort = Sandbox ? ParseTestPort(Environment.GetEnvironmentVariable("SOUNDBOARD_TEST_PORT")) : 0;

        /// <summary>
        /// Sandbox only: extra WebView2 arguments for a test (a debugging port), from WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS
        /// as it was at start. MainForm adds them to its own and clears the variable; a copy started after an update gets
        /// them again. A normal copy never uses them (see ClearWebViewOverrides).
        /// </summary>
        public static readonly string SandboxBrowserArgs = Sandbox ? Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS") : null;

        private static int ParseTestPort(string value)
        {
            int port;
            if (!int.TryParse(value, out port) || port < 1024 || port > 65535 || Array.IndexOf(ExtensionServer.Ports, port) >= 0) return 0;
            return port;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            string suffix = Sandbox ? ".Sandbox" + SandboxName() : "";
            // Apps & features runs this to remove the installed copy
            if (Array.IndexOf(args, "--uninstall") >= 0) return Setup.Uninstall(suffix);
            // Downloaded on its own: install, then start the installed copy
            if (Setup.ShouldInstall()) return Setup.Install(args, suffix);
            // Started by an update that just replaced the exe: let the copy that installed it finish quitting first
            WaitForUpdater(args);

            bool created;
            using (var mutex = new Mutex(true, @"Local\SoundBoard.Instance" + suffix, out created))
            {
                if (!created && Array.IndexOf(args, "--after") >= 0)
                {
                    // the copy that started this one after an update is still closing: wait for it rather than open it
                    try { created = mutex.WaitOne(30000); } catch (AbandonedMutexException) { created = true; }
                }
                if (!created)
                {
                    // Already running: ask that copy to open instead of starting a second one. This copy was just started
                    // by the person, so it may bring a window to the front; it hands that over to the running copy.
                    try { Native.AllowSetForegroundWindow(-1); } catch { }
                    try { using (var ev = EventWaitHandle.OpenExisting(@"Local\SoundBoard.Show" + suffix)) ev.Set(); } catch { }
                    return 0;
                }
                using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SoundBoard.Show" + suffix))
                using (var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SoundBoard.Quit" + suffix))
                    return Run(args, showEvent, quitEvent);
            }
        }

        private static void ClearWebViewOverrides()
        {
            foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            {
                string name = e.Key as string;
                if (name == null || !name.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase)) continue;
                Environment.SetEnvironmentVariable(name, null);
                Log.Write("ignored the " + name + " environment variable (it changes how WebView2 starts)");
            }
        }

        /// <summary>
        /// Sandbox only: SOUNDBOARD_SANDBOX_NAME=x (letters and digits) gives a test copy its own instance, so two test copies
        /// (from separate tests) don't open each other instead of starting.
        /// </summary>
        private static string SandboxName()
        {
            string name = Environment.GetEnvironmentVariable("SOUNDBOARD_SANDBOX_NAME");
            if (string.IsNullOrEmpty(name) || name.Length > 16) return "";
            foreach (char c in name) if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9')) return "";
            return "." + name;
        }

        /// <summary>--after PID: waits up to 20 s for that process (the copy that just updated this exe) to exit.</summary>
        private static void WaitForUpdater(string[] args)
        {
            int i = Array.IndexOf(args, "--after");
            int pid;
            if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out pid) || pid <= 0) return;
            try
            {
                using (var p = Process.GetProcessById(pid))
                    if (string.Equals(p.ProcessName, "SoundBoard", StringComparison.OrdinalIgnoreCase)) p.WaitForExit(20000);
            }
            catch { }   // already gone
        }

        private static int Run(string[] args, EventWaitHandle showEvent, EventWaitHandle quitEvent)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var paths = AppPaths.Resolve();
            Log.Init(paths.LogFile);
            Log.Write("Sound Board " + AppInfo.Version + " starting" + (Sandbox ? (TestPort > 0 ? " (sandbox: tabs on test port " + TestPort + ", apps only watched)" : " (sandbox: watching only)") : ""));
            Application.ThreadException += (s, e) => Log.Write("UI error: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("fatal: " + e.ExceptionObject);

            // WebView2 reads WEBVIEW2_* variables to load another browser, keep its data elsewhere or start with other
            // arguments: none of that is for Sound Board. (Sandbox test copies keep them; see MainForm.)
            if (!Sandbox) ClearWebViewOverrides();

            // The app's own files are put back as this exe shipped them, before anything loads them. Unknown files are
            // removed only in the install folder (AppFiles). Then an update that was just put in place finishes (also when
            // the copy it started didn't run: its old exe is still set aside), and an unfinished one is cleared away.
            bool installed = Setup.RunningInstalled();
            bool updated = installed && (Array.IndexOf(args, "--updated") >= 0 || Setup.UpdateLeftOver());
            bool keepFiles = Sandbox && Environment.GetEnvironmentVariable("SOUNDBOARD_KEEP_FILES") == "1";   // tests only
            if (!keepFiles)
            {
                var files = AppFiles.Sync(paths.BaseDir, installed);
                if (files.Any) Log.Write("app files at start: " + files);
            }
            if (installed)
            {
                AppFiles.RemoveSetAside(paths.BaseDir);
                if (updated) Setup.AfterUpdate();
                UpdateVerifier.CleanStaging(Setup.InstallDir);
            }
            var updater = new Updater(paths.BaseDir) { FromDownload = Array.IndexOf(args, "--from-download") >= 0 };

            var settings = Settings.Load(paths.SettingsFile);
            var media = Sandbox ? null : new MediaControls();
            var engine = new AudioEngine(settings, paths, media) { Passive = Sandbox, TabsOnly = TestPort > 0 };
            // paired browsers: one file for every copy in the install folder's data\ (test copies keep their own)
            string pairedFile = Path.Combine(Sandbox ? paths.DataDir : Path.Combine(Setup.InstallDir, "data"), "paired-browsers.dat");
            var pairing = new Pairing(PairedStore.Load(pairedFile));
            var server = new ExtensionServer(pairing);
            if (media != null) media.Start();
            engine.AttachServer(server, pairing);
            engine.AttachUpdater(updater);
            engine.Start();
            if (!Sandbox) server.Start();
            else if (TestPort > 0) server.Start(new[] { TestPort });

            // started with Windows: just the bar, without taking the focus from whatever the person opens first
            bool startAsBar = Array.IndexOf(args, "--hidden") >= 0;
            using (var form = new MainForm(settings, engine, paths, startAsBar))
            {
                var waiter = new Thread(() =>
                {
                    while (true)
                    {
                        showEvent.WaitOne();
                        try { if (form.IsDisposed) return; form.BeginInvoke(new Action(form.ShowWidget)); }
                        catch { return; }
                    }
                }) { IsBackground = true, Name = "show-signal" };
                waiter.Start();
                // A newer SoundBoard.exe that is installing itself asks this copy to quit, as its tray menu would
                var quitter = new Thread(() =>
                {
                    quitEvent.WaitOne();
                    try { if (!form.IsDisposed) form.BeginInvoke(new Action(form.Quit)); }
                    catch { }
                }) { IsBackground = true, Name = "quit-signal" };
                quitter.Start();
                if (!keepFiles) AppFiles.Watch(paths.BaseDir, installed);
                // after an update is in place: start the new exe, which waits for this copy to quit
                updater.Restart = exe =>
                {
                    var start = new ProcessStartInfo(exe, "--after " + Process.GetCurrentProcess().Id + " --updated")
                    {
                        WorkingDirectory = Path.GetDirectoryName(exe),
                        UseShellExecute = false,
                    };
                    if (Sandbox && SandboxBrowserArgs != null) start.EnvironmentVariables["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = SandboxBrowserArgs;
                    using (Process.Start(start)) { }
                    form.BeginInvoke(new Action(form.Quit));
                };
                Application.Run(form);
            }

            engine.Stop();           // puts every held app back to its own volume, plays what it paused, lets our tabs go
            if (media != null) media.Stop();
            server.Stop();
            Log.Write("Sound Board stopped");
            return 0;
        }
    }
}
