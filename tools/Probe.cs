using System;
using System.IO;
using System.Threading;
using SoundBoard;

// Listen-only diagnostic: runs the audio engine with ducking switched off for a few seconds and prints
// what it can see. Never changes any volume.   probe.exe [seconds] [work-dir]
internal static class Probe
{
    private static int Main(string[] args)
    {
        int seconds = args.Length > 0 ? int.Parse(args[0]) : 4;
        string dir = args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "soundboard-probe");
        Directory.CreateDirectory(dir);
        var paths = new AppPaths
        {
            BaseDir = dir, DataDir = dir, IconsDir = Path.Combine(dir, "icons"), SettingsFile = Path.Combine(dir, "settings.json"),
            LogFile = Path.Combine(dir, "probe.log"), UiDir = dir, ExtensionDir = dir, WebViewDataDir = dir, IconFile = "",
        };
        Directory.CreateDirectory(paths.IconsDir);
        if (File.Exists(paths.SettingsFile)) File.Delete(paths.SettingsFile);
        Log.Init(paths.LogFile);

        var settings = new Settings { FilePath = paths.SettingsFile, Enabled = false };
        var engine = new AudioEngine(settings, paths);
        string last = null;
        engine.StateReady += s => last = s;
        engine.UiActive = true;
        engine.Start();
        Thread.Sleep(seconds * 1000);
        Console.WriteLine(engine.Dump());
        Console.WriteLine("state: " + last);
        engine.Stop();
        return 0;
    }
}
