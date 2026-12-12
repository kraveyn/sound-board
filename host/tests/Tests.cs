using System;
using System.Collections.Generic;
using System.Linq;
using SoundBoard;

// Tiny console test runner (no test framework needed): build.ps1 compiles this with Planner.cs and runs it.
internal static class Tests
{
    private static int _failed, _passed;

    private static void Check(bool condition, string name)
    {
        if (condition) { _passed++; }
        else { _failed++; Console.WriteLine("FAIL  " + name); }
    }

    private static PlanItem Item(string key, bool active, bool exempt = false, bool ducked = false, bool maybe = false)
    {
        return new PlanItem { Key = key, Active = active, Exempt = exempt, CurrentlyDucked = ducked, MaybePlaying = maybe };
    }

    private static int TicksToReach(double gain, double target, double outMs, double inMs)
    {
        int ticks = 0;
        while (gain != target && ticks < 10000) { gain = Fade.Step(gain, target, 50, outMs, inMs); ticks++; }
        return ticks;
    }

    private static int Main()
    {
        // ---- planner ----
        var r = DuckPlanner.Plan(new[] { Item("reel", false), Item("spotify", true) }, true);
        Check(!r.Duck["spotify"] && !r.Duck["reel"], "music alone is never ducked");
        Check(r.Leader == null, "no leader when nothing is ducked");

        r = DuckPlanner.Plan(new[] { Item("reel", true), Item("spotify", true) }, true);
        Check(r.Duck["spotify"] && !r.Duck["reel"], "a reel above music ducks the music");
        Check(r.DuckedBy["spotify"] == "reel" && r.Leader == "reel", "music is ducked by the reel");

        r = DuckPlanner.Plan(new[] { Item("spotify", true), Item("reel", true) }, true);
        Check(r.Duck["reel"] && !r.Duck["spotify"], "order decides: higher source wins even if it is music");

        r = DuckPlanner.Plan(new[] { Item("a", false), Item("b", true), Item("c", true) }, true);
        Check(!r.Duck["a"] && !r.Duck["b"] && r.Duck["c"], "a silent source on top does not duck anything");
        Check(r.DuckedBy["c"] == "b", "the highest playing source is the one that ducks");

        r = DuckPlanner.Plan(new[] { Item("reel", true), Item("call", true, exempt: true), Item("spotify", true) }, true);
        Check(!r.Duck["call"] && r.Duck["spotify"], "an exempt source is never ducked");
        r = DuckPlanner.Plan(new[] { Item("call", true, exempt: true), Item("spotify", true) }, true);
        Check(!r.Duck["spotify"], "an exempt source never ducks others");

        r = DuckPlanner.Plan(new[] { Item("reel", true), Item("spotify", true) }, false);
        Check(!r.Duck["spotify"], "nothing is ducked when auto-duck is off");

        // reel stops: video (ducked, stream still running) comes back first and keeps music down
        r = DuckPlanner.Plan(new[] { Item("reel", false), Item("video", false, ducked: true, maybe: true), Item("spotify", false, ducked: true, maybe: true) }, true);
        Check(!r.Duck["video"] && r.Duck["spotify"], "cascade: restored source holds the ones below it");
        Check(r.AssumedActive.Contains("video") && !r.AssumedActive.Contains("spotify"), "only the restored source is assumed active");

        r = DuckPlanner.Plan(new[] { Item("reel", false), Item("video", false, ducked: true, maybe: false), Item("spotify", false, ducked: true, maybe: true) }, true);
        Check(!r.Duck["video"] && !r.Duck["spotify"], "a stopped stream does not hold others down");

        // ---- activity (attack + hold) ----
        var a = new Activity();
        Check(!a.Update(0, true, 50, 1500), "sound shorter than attack does not count yet");
        Check(a.Update(60, true, 50, 1500), "sustained sound counts as playing");
        Check(a.Update(1000, false, 50, 1500), "still playing during hold");
        Check(!a.Update(1700, false, 50, 1500), "stops after hold");
        var b = new Activity();
        b.Update(0, true, 50, 1500); b.Update(20, false, 50, 1500); b.Update(40, true, 50, 1500);
        Check(!b.Update(80, true, 50, 1500), "a broken-up click does not count");
        var c = new Activity();
        Check(c.Update(0, true, 0, 600), "zero attack counts immediately (tabs)");
        Check(c.EverHeard, "ever heard is recorded");

        // ---- fade timing ----
        Check(Math.Abs(Fade.Step(1, 0, 50, 300, 1000) - (1 - 50.0 / 300)) < 1e-9, "fading out moves by tick / fade-out time");
        Check(Math.Abs(Fade.Step(0.5, 1, 50, 300, 1000) - 0.55) < 1e-9, "fading in moves by tick / fade-in time");
        Check(Fade.Step(1, 0, 50, 0, 1000) == 0 && Fade.Step(0, 1, 50, 300, 0) == 1, "a fade time of 0 is instant");
        Check(Fade.Step(0.01, 0, 50, 300, 1000) == 0 && Fade.Step(0.99, 1, 50, 300, 1000) == 1, "a fade stops exactly at its target");
        Check(TicksToReach(1, 0, 2000, 1000) == 40, "a 2 s fade out takes 2 s at 50 ms a tick");
        Check(TicksToReach(0, 1, 300, 5000) == 100, "a 5 s fade in takes 5 s");
        Check(TicksToReach(0.5, 1, 300, 2000) == 20, "turning back halfway takes half the time");
        Check(Fade.Clamp(99999, Fade.MaxOutMs, 300) == 3000 && Fade.Clamp(-20, Fade.MaxInMs, 1000) == 0, "fade times stay in range");
        Check(Fade.Clamp(double.NaN, Fade.MaxInMs, 1000) == 1000 && Fade.Clamp(1234.4, Fade.MaxInMs, 1000) == 1234, "bad fade times fall back");

        // ---- keys ----
        Check(Keys.HostOf("https://www.instagram.com/reels/abc/") == "instagram.com", "www. stripped");
        Check(Keys.HostOf("https://m.youtube.com/watch?v=1") == "youtube.com", "m. stripped");
        Check(Keys.HostOf("https://music.youtube.com/watch?v=1") == "music.youtube.com", "music subdomain kept apart from youtube");
        Check(Keys.HostOf("file:///C:/a.mp3") == "local-file", "local files grouped");
        Check(Keys.HostOf("not a url") == null, "bad url");
        Check(Keys.IsMusicSite("open.spotify.com") && Keys.IsMusicSite("music.youtube.com") && !Keys.IsMusicSite("youtube.com"), "music sites");
        Check(Keys.IsMusicApp("Spotify.exe") && !Keys.IsMusicApp("discord.exe"), "music apps");
        Check(Keys.ForApp("Spotify.exe") == "app:spotify.exe", "app key lower-cased");

        var order = new List<string> { "app:discord.exe" };
        order.Insert(Keys.InsertIndex(order, true), "app:spotify.exe");
        order.Insert(Keys.InsertIndex(order, false), "site:instagram.com");
        Check(order.SequenceEqual(new[] { "site:instagram.com", "app:discord.exe", "app:spotify.exe" }), "new music goes to the bottom, anything else to the top");

        var merged = Keys.MergeOrder(new[] { "a", "hidden1", "b", "c", "hidden2" }, new[] { "c", "a", "b" });
        Check(merged.SequenceEqual(new[] { "c", "hidden1", "a", "b", "hidden2" }), "reorder keeps hidden sources in their slots");

        Console.WriteLine(_failed == 0 ? "All " + _passed + " checks passed." : _failed + " failed, " + _passed + " passed.");
        return _failed == 0 ? 0 : 1;
    }
}
