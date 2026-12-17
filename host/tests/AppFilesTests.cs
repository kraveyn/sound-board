using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using SoundBoard;

// The app's own files (host\src\AppFiles.cs), the settings file (host\src\Settings.cs), tab icons, links and log names.
// Files go into folders under %TEMP% that are removed afterwards (links removed as links).
internal static partial class Tests
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);

    private static Dictionary<string, byte[]> FakeShipped()
    {
        var d = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        d["SoundBoard.exe.config"] = Encoding.UTF8.GetBytes("<configuration />");
        d["WebView2Loader.dll"] = Encoding.UTF8.GetBytes("loader bytes");
        d["SoundBoard.ico"] = new byte[] { 0, 0, 1, 0 };
        d[@"ui\index.html"] = Encoding.UTF8.GetBytes("<!doctype html><title>Sound Board</title>");
        d[@"browser-extension\manifest.json"] = Encoding.UTF8.GetBytes("{\"version\":\"0.7.1\"}");
        d[@"browser-extension\icons\icon16.png"] = new byte[] { 1, 2, 3 };
        d[@"browser-extension-firefox\manifest.json"] = Encoding.UTF8.GetBytes("{\"version\":\"0.7.1\",\"ff\":1}");
        return d;
    }

    private static string NewTemp(string what)
    {
        string dir = Path.Combine(Path.GetTempPath(), "sb-" + what + "-" + Guid.NewGuid().ToString("N").Substring(0, 12));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Put(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
    }

    private static bool Same(string path, byte[] bytes)
    {
        return File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes);
    }

    private static bool AllShipped(string root, Dictionary<string, byte[]> shipped)
    {
        return shipped.All(kv => Same(Path.Combine(root, kv.Key), kv.Value));
    }

    private static bool IsLink(string path)
    {
        return File.Exists(path) || Directory.Exists(path) ? (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 : false;
    }

    private static void AppFilesTests()
    {
        var shipped = FakeShipped();
        var made = new List<string>();
        try
        {
            // ---- paths from the payload ----
            Check(AppFiles.SafeRelative(@"ui\index.html") && AppFiles.SafeRelative("SoundBoard.ico"), "app files: plain paths are fine");
            Check(!AppFiles.SafeRelative(@"..\evil.dll") && !AppFiles.SafeRelative(@"ui\..\..\evil.dll") && !AppFiles.SafeRelative(@"C:\evil.dll")
                  && !AppFiles.SafeRelative(@"\evil.dll") && !AppFiles.SafeRelative("ui:stream") && !AppFiles.SafeRelative(@"ui\\x")
                  && !AppFiles.SafeRelative(@".\x") && !AppFiles.SafeRelative(""), "app files: a payload path out of the folder is refused");

            // ---- a folder that isn't the install folder: put back, never delete ----
            string dist = NewTemp("appfiles-dist"); made.Add(dist);
            var r = AppFiles.Sync(dist, false, shipped);
            Check(r.Restored == shipped.Count && r.Removed == 0 && AllShipped(dist, shipped), "app files: missing files are written");
            var stamp = File.GetLastWriteTimeUtc(Path.Combine(dist, @"ui\index.html"));
            r = AppFiles.Sync(dist, false, shipped);
            Check(!r.Any && File.GetLastWriteTimeUtc(Path.Combine(dist, @"ui\index.html")) == stamp, "app files: files that are right are left alone");

            Put(Path.Combine(dist, @"ui\index.html"), "<script>evil()</script>");
            File.Delete(Path.Combine(dist, "WebView2Loader.dll"));
            Put(Path.Combine(dist, "version.dll"), "planted");
            Put(Path.Combine(dist, @"ui\evil.js"), "planted");
            Put(Path.Combine(dist, @"en-US\SoundBoard.resources.dll"), "planted");
            Put(Path.Combine(dist, "notes.txt"), "the person's own file");
            r = AppFiles.Sync(dist, false, shipped);
            Check(r.Restored == 2 && r.Removed == 0 && AllShipped(dist, shipped), "app files: a changed and a missing file are put back");
            Check(File.Exists(Path.Combine(dist, "version.dll")) && File.Exists(Path.Combine(dist, @"ui\evil.js"))
                  && File.Exists(Path.Combine(dist, @"en-US\SoundBoard.resources.dll")) && File.Exists(Path.Combine(dist, "notes.txt")),
                  "app files: outside the install folder nothing is ever deleted");

            // a link where ui\ goes: not followed, nothing written into what it points to
            string distLinked = NewTemp("appfiles-dist2"); made.Add(distLinked);
            string elsewhere = NewTemp("appfiles-elsewhere"); made.Add(elsewhere);
            Put(Path.Combine(elsewhere, "index.html"), "someone else's file");
            Junction(Path.Combine(distLinked, "ui"), elsewhere);
            r = AppFiles.Sync(distLinked, false, shipped);
            Check(r.Skipped >= 1 && File.ReadAllText(Path.Combine(elsewhere, "index.html")) == "someone else's file"
                  && Directory.GetFileSystemEntries(elsewhere).Length == 1 && IsLink(Path.Combine(distLinked, "ui")),
                  "app files: outside the install folder a linked ui folder is left alone and never written through");
            Check(!AppFiles.IsPlainFolder(Path.Combine(distLinked, "ui")) && AppFiles.IsPlainFolder(Path.Combine(dist, "ui")),
                  "app files: a linked ui folder is told apart (the window refuses to load from it)");

            // a hard link where a shipped file goes: replaced, the other file keeps its bytes
            string victim = Path.Combine(elsewhere, "victim.txt");
            Put(victim, "keep me");
            File.Delete(Path.Combine(dist, "SoundBoard.ico"));
            bool hard = CreateHardLinkW(Path.Combine(dist, "SoundBoard.ico"), victim, IntPtr.Zero);
            r = AppFiles.Sync(dist, false, shipped);
            Check(hard && File.ReadAllText(victim) == "keep me" && Same(Path.Combine(dist, "SoundBoard.ico"), shipped["SoundBoard.ico"]),
                  "app files: a hard link in a file's place is replaced, not written through");

            // a folder where a file goes: only the install folder fixes it
            File.Delete(Path.Combine(dist, "WebView2Loader.dll"));
            Directory.CreateDirectory(Path.Combine(dist, @"WebView2Loader.dll\inner"));
            r = AppFiles.Sync(dist, false, shipped);
            Check(r.Skipped >= 1 && Directory.Exists(Path.Combine(dist, "WebView2Loader.dll")), "app files: outside the install folder a folder in a file's place is left");

            // ---- the install folder: also clears out what Sound Board doesn't ship ----
            string inst = NewTemp("appfiles-install"); made.Add(inst);
            AppFiles.Sync(inst, true, shipped);
            Put(Path.Combine(inst, "SoundBoard.exe"), "the exe");
            Put(Path.Combine(inst, @"data\settings.json"), "{}");
            Put(Path.Combine(inst, @"data\webview\x.dll"), "WebView2's own");
            Put(Path.Combine(inst, @"staging\abc\SoundBoard.exe"), "an update being checked");
            Put(Path.Combine(inst, "version.dll"), "planted");
            Put(Path.Combine(inst, "evil.exe"), "planted");
            Put(Path.Combine(inst, "SoundBoard.exe.local"), "planted");
            Put(Path.Combine(inst, @"en-US\SoundBoard.resources.dll"), "planted");
            Put(Path.Combine(inst, @"ui\evil.js"), "planted");
            Put(Path.Combine(inst, @"ui\assets\old.js"), "an older version's");
            Put(Path.Combine(inst, @"browser-extension\evil.js"), "planted");
            Put(Path.Combine(inst, @"browser-extension\icons\x.png"), "planted");
            Put(Path.Combine(inst, @"browser-extension-firefox\evil.js"), "planted");
            Put(Path.Combine(inst, @"ui\index.html"), "changed");
            File.SetAttributes(Path.Combine(inst, "version.dll"), FileAttributes.ReadOnly);
            string outside = NewTemp("appfiles-outside"); made.Add(outside);
            Put(Path.Combine(outside, "precious.txt"), "not Sound Board's");
            Junction(Path.Combine(inst, "linked"), outside);
            Junction(Path.Combine(inst, @"browser-extension\linked"), outside);
            r = AppFiles.Sync(inst, true, shipped);
            Check(AllShipped(inst, shipped) && r.Restored == 1, "install folder: the changed file is put back");
            Check(!File.Exists(Path.Combine(inst, "version.dll")) && !File.Exists(Path.Combine(inst, "evil.exe"))
                  && !File.Exists(Path.Combine(inst, "SoundBoard.exe.local")) && !Directory.Exists(Path.Combine(inst, "en-US")),
                  "install folder: planted DLLs, exes, a .local file and a culture folder are removed");
            Check(!File.Exists(Path.Combine(inst, @"ui\evil.js")) && !Directory.Exists(Path.Combine(inst, @"ui\assets"))
                  && !File.Exists(Path.Combine(inst, @"browser-extension\evil.js")) && !File.Exists(Path.Combine(inst, @"browser-extension\icons\x.png"))
                  && !File.Exists(Path.Combine(inst, @"browser-extension-firefox\evil.js")), "install folder: unknown files in ui and the connectors are removed");
            Check(!Directory.Exists(Path.Combine(inst, "linked")) && !Directory.Exists(Path.Combine(inst, @"browser-extension\linked"))
                  && File.ReadAllText(Path.Combine(outside, "precious.txt")) == "not Sound Board's", "install folder: links are removed as links, what they point to is untouched");
            Check(File.Exists(Path.Combine(inst, "SoundBoard.exe")) && File.Exists(Path.Combine(inst, @"data\settings.json"))
                  && File.Exists(Path.Combine(inst, @"data\webview\x.dll")) && File.Exists(Path.Combine(inst, @"staging\abc\SoundBoard.exe")),
                  "install folder: the exe, data and staging are never touched");
            r = AppFiles.Sync(inst, true, shipped);
            Check(!r.Any, "install folder: a second check finds nothing to do");

            // a link where ui\ goes, in the install folder: removed as a link, a real ui folder made
            AppFiles.DeleteTree(Path.Combine(inst, "ui"), new AppFiles.Result());
            Junction(Path.Combine(inst, "ui"), elsewhere);
            r = AppFiles.Sync(inst, true, shipped);
            Check(AppFiles.IsPlainFolder(Path.Combine(inst, "ui")) && AllShipped(inst, shipped)
                  && File.ReadAllText(Path.Combine(elsewhere, "index.html")) == "someone else's file" && File.Exists(victim),
                  "install folder: a linked ui folder is replaced by a real one, the linked folder untouched");
            // a folder in a file's place
            File.Delete(Path.Combine(inst, "WebView2Loader.dll"));
            Directory.CreateDirectory(Path.Combine(inst, @"WebView2Loader.dll\inner"));
            r = AppFiles.Sync(inst, true, shipped);
            Check(Same(Path.Combine(inst, "WebView2Loader.dll"), shipped["WebView2Loader.dll"]), "install folder: a folder in a file's place is replaced by the file");

            // the install folder itself a link: nothing done through it
            string instLink = Path.Combine(NewTemp("appfiles-holder"), "Sound Board"); made.Add(Path.GetDirectoryName(instLink));
            Junction(instLink, outside);
            r = AppFiles.Sync(instLink, true, shipped);
            Check(r.Skipped == 1 && r.Restored == 0 && Directory.GetFileSystemEntries(outside).Length == 1, "app files: an app folder that is a link is never written or cleaned through");

            // files set aside by an install or an update
            Put(Path.Combine(inst, "SoundBoard.exe.old-20261217-abc123"), "old exe");
            Put(Path.Combine(inst, "WebView2Loader.dll.old-20261217"), "old dll");
            Put(Path.Combine(inst, @"data\keep.old-1"), "data is the person's");
            Put(Path.Combine(outside, "far.old-1"), "not ours");
            Junction(Path.Combine(inst, "aside-link"), outside);
            AppFiles.RemoveSetAside(inst);
            Check(!File.Exists(Path.Combine(inst, "SoundBoard.exe.old-20261217-abc123")) && !File.Exists(Path.Combine(inst, "WebView2Loader.dll.old-20261217"))
                  && File.Exists(Path.Combine(inst, @"data\keep.old-1")) && File.Exists(Path.Combine(outside, "far.old-1")),
                  "set-aside files: removed in the install folder, never in data or through a link");
            AppFiles.DeleteTree(Path.Combine(inst, "aside-link"), new AppFiles.Result());

            // the watcher's check: a replaced exe is another file
            string exe = Path.Combine(inst, "SoundBoard.exe");
            var before = AppFiles.FileId(exe);
            var same = AppFiles.FileId(exe);
            File.WriteAllText(exe + ".new", "a newer exe");
            File.Move(exe, exe + ".old-x");
            File.Move(exe + ".new", exe);
            var after = AppFiles.FileId(exe);
            Check(before != null && same != null && before[0] == same[0] && before[1] == same[1] && after != null && after[1] != before[1],
                  "app files: the running exe is told apart from a newer one put in its place");
            Check(AppFiles.FileId(Path.Combine(inst, "missing.exe")) == null, "app files: a missing exe has no identity");
        }
        finally
        {
            foreach (string d in made) AppFiles.DeleteTree(d, new AppFiles.Result());
        }

        SettingsTests();
        SmallSafetyTests();
    }

    private static void SettingsTests()
    {
        string dir = NewTemp("settings");
        try
        {
            string path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, "{\"onboarded\":true,\"keepOpen\":true,\"enabled\":\"yes\",\"x\":1e300,\"y\":120,\"height\":\"tall\",\"backdrop\":\"<b>\","
                + "\"fadeOutMs\":\"slow\",\"fadeInMs\":900,\"order\":\"not a list\",\"exempt\":[\"app:a.exe\",5,{\"x\":1}],"
                + "\"savedVolumes\":{\"a.exe\":0.5,\"b.exe\":\"loud\",\"c.exe\":7},\"siteLevels\":{\"a.com\":0.4,\"b.com\":\"x\"},"
                + "\"shortSounds\":{\"site:a.com\":\"yes\",\"site:b.com\":\"maybe\"},\"rack\":\"bogus\",\"rackOrder\":7,\"placedSites\":[\"site:p.com\",\"app:x.exe\"]}");
            var s = Settings.Load(path);
            Check(s.Onboarded && s.Pinned && s.Y == 120 && s.FadeInMs == Fade.Clamp(900, Fade.MaxInMs, Fade.DefaultInMs), "settings: good values are kept next to bad ones");
            Check(s.Enabled && s.X == int.MinValue && s.Height == 0 && s.Backdrop == "auto" && s.FadeOutMs == Fade.DefaultOutMs
                  && s.Order.Count == 0 && s.Rack == Racks.Newest, "settings: each bad value falls back to its own default");
            Check(s.Exempt.Count == 1 && s.Exempt.Contains("app:a.exe") && s.SavedVolumes.Count == 1 && s.SavedVolumes["a.exe"] == 0.5
                  && s.SiteLevels.Count == 1 && s.SiteLevels["a.com"] == 0.4 && s.ShortSounds.Count == 1,
                  "settings: bad entries in a list or map are skipped, the good ones kept");
            Check(s.PlacedSites.Count == 1 && s.PlacedSites.Contains("site:p.com"), "settings: placed sites are only site keys");

            File.WriteAllText(path, "{ not json");
            s = Settings.Load(path);
            Check(s.Enabled && s.Order.Count == 0 && File.Exists(path + ".broken"), "settings: a file that isn't JSON starts fresh and is kept aside");

            // only sites the person set something for are written
            s = new Settings { FilePath = path };
            s.Order = new List<string> { "app:spotify.exe", "site:played.com", "tab:Opera GX#1", "site:exempt.com", "site:level.com",
                                         "site:auto.com", "site:no.com", "site:moved.com" };
            s.Exempt.Add("site:exempt.com");
            s.Exempt.Add("tab:Opera GX#1");
            s.Unacked.Add("site:played.com");
            s.SiteLevels["level.com"] = 0.5;
            s.ShortSounds["site:auto.com"] = "auto";
            s.ShortSounds["site:no.com"] = "no";
            s.ShortSounds["app:game.exe"] = "auto";
            s.PlacedSites.Add("site:moved.com");
            s.Save();
            string text = File.ReadAllText(path);
            Check(!text.Contains("played.com") && !text.Contains("auto.com"), "settings: a site that only played sound is not written to the file");
            var back = Settings.Load(path);
            Check(back.Order.SequenceEqual(new[] { "app:spotify.exe", "tab:Opera GX#1", "site:exempt.com", "site:level.com", "site:no.com", "site:moved.com" }),
                  "settings: sites the person set something for keep their place");
            Check(back.Exempt.Contains("site:exempt.com") && back.SiteLevels["level.com"] == 0.5 && back.ShortSounds["site:no.com"] == "no"
                  && back.ShortSounds["app:game.exe"] == "auto" && !back.ShortSounds.ContainsKey("site:auto.com") && back.PlacedSites.Contains("site:moved.com")
                  && back.Unacked.Count == 0, "settings: their settings come back; apps keep what was found for them");
        }
        finally { AppFiles.DeleteTree(dir, new AppFiles.Result()); }
    }

    private static void SmallSafetyTests()
    {
        // tab icons: only data: images go to the widget
        string png = "data:image/png;base64,iVBORw0KGgo=";
        Check(TabLogic.DataIcon(png) == png && TabLogic.DataIcon("data:image/svg+xml;base64,PHN2Zz4=") != "", "icons: a data: image is kept");
        Check(TabLogic.DataIcon("https://example.com/favicon.ico") == "" && TabLogic.DataIcon("http://192.168.1.1/x.png") == ""
              && TabLogic.DataIcon("data:text/html;base64,PHNjcmlwdD4=") == "" && TabLogic.DataIcon("data:image/png,<svg onload=x>") == ""
              && TabLogic.DataIcon("data:image/png;base64,AAA\" onerror=\"x") == "" && TabLogic.DataIcon("javascript:alert(1)") == ""
              && TabLogic.DataIcon("data:image/png;base64,") == "" && TabLogic.DataIcon(null) == ""
              && TabLogic.DataIcon("data:image/png;base64," + new string('A', 70000)) == "", "icons: a site address, another type, odd characters or a huge image is dropped");

        // links the widget may open
        Check(ExternalLinks.Allowed("https://github.com/kraveyn/sound-board") && ExternalLinks.Allowed("https://github.com/kraveyn/sound-board/releases/latest"),
              "links: Sound Board's own GitHub pages open");
        Check(!ExternalLinks.Allowed("http://github.com/kraveyn/sound-board") && !ExternalLinks.Allowed("https://github.com/kraveyn/sound-board-evil")
              && !ExternalLinks.Allowed("https://github.com.evil.com/kraveyn/sound-board") && !ExternalLinks.Allowed("https://evil.com/?https://github.com/kraveyn/sound-board")
              && !ExternalLinks.Allowed("https://user@github.com/kraveyn/sound-board") && !ExternalLinks.Allowed("https://github.com:444/kraveyn/sound-board")
              && !ExternalLinks.Allowed("file:///C:/Windows/System32/calc.exe") && !ExternalLinks.Allowed("ms-settings:") && !ExternalLinks.Allowed("https://github.com/attacker")
              && !ExternalLinks.Allowed("https://github.com/kraveyn/sound-board/../../attacker") && !ExternalLinks.Allowed("https://github.com/kraveyn/sound-board\" --x")
              && !ExternalLinks.Allowed(null), "links: anything else is never opened");

        // the log never names a site
        Check(Keys.ForLog("site:youtube.com") == "a site" && Keys.ForLog("tab:Opera GX#3") == "tab:Opera GX#3" && Keys.ForLog("app:spotify.exe") == "app:spotify.exe",
              "log: a site is never named");
    }
}
