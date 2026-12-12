using System;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("Sound Board")]
[assembly: AssemblyProduct("Sound Board")]
[assembly: AssemblyDescription("Lets the right sound win: ducks background audio when something more important plays.")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace SoundBoard
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool created;
            using (var mutex = new Mutex(true, @"Local\SoundBoard.Instance", out created))
            {
                if (!created)
                {
                    // Already running: ask that copy to show itself instead of starting a second one.
                    try { using (var ev = EventWaitHandle.OpenExisting(@"Local\SoundBoard.Show")) ev.Set(); } catch { }
                    return 0;
                }
                using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SoundBoard.Show"))
                    return Run(args, showEvent);
            }
        }

        private static int Run(string[] args, EventWaitHandle showEvent)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var paths = AppPaths.Resolve();
            Log.Init(paths.LogFile);
            Log.Write("Sound Board " + AppInfo.Version + " starting");
            Application.ThreadException += (s, e) => Log.Write("UI error: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("fatal: " + e.ExceptionObject);

            var settings = Settings.Load(paths.SettingsFile);
            var engine = new AudioEngine(settings, paths);
            var server = new ExtensionServer();
            engine.AttachServer(server);
            engine.Start();
            server.Start();

            bool startHidden = Array.IndexOf(args, "--hidden") >= 0;
            using (var form = new MainForm(settings, engine, paths, startHidden))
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
                Application.Run(form);
            }

            engine.Stop();           // puts every ducked app back to its own volume and unmutes our tabs
            server.Stop();
            Log.Write("Sound Board stopped");
            return 0;
        }
    }
}
