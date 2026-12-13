using System;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("Sound Board")]
[assembly: AssemblyProduct("Sound Board")]
[assembly: AssemblyDescription("Pauses what is playing underneath when something higher in your list starts, and plays it again after.")]
[assembly: AssemblyVersion("0.6.1.0")]
[assembly: AssemblyFileVersion("0.6.1.0")]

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

        private static int ParseTestPort(string value)
        {
            int port;
            if (!int.TryParse(value, out port) || port < 1024 || port > 65535 || Array.IndexOf(ExtensionServer.Ports, port) >= 0) return 0;
            return port;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            string suffix = Sandbox ? ".Sandbox" : "";
            // Apps & features runs this to remove the installed copy
            if (Array.IndexOf(args, "--uninstall") >= 0) return Setup.Uninstall(suffix);
            // Downloaded on its own: install, then start the installed copy
            if (Setup.ShouldInstall()) return Setup.Install(args, suffix);

            bool created;
            using (var mutex = new Mutex(true, @"Local\SoundBoard.Instance" + suffix, out created))
            {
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

        private static int Run(string[] args, EventWaitHandle showEvent, EventWaitHandle quitEvent)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var paths = AppPaths.Resolve();
            Log.Init(paths.LogFile);
            Log.Write("Sound Board " + AppInfo.Version + " starting" + (Sandbox ? (TestPort > 0 ? " (sandbox: tabs on test port " + TestPort + ", apps only watched)" : " (sandbox: watching only)") : ""));
            Application.ThreadException += (s, e) => Log.Write("UI error: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("fatal: " + e.ExceptionObject);

            var settings = Settings.Load(paths.SettingsFile);
            var media = Sandbox ? null : new MediaControls();
            var engine = new AudioEngine(settings, paths, media) { Passive = Sandbox, TabsOnly = TestPort > 0 };
            var server = new ExtensionServer();
            if (media != null) media.Start();
            engine.AttachServer(server);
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
