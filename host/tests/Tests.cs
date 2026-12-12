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
        Check(!r.Duck["spotify"], "nothing is held while the power is off");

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

        // ---- pausing (pause what can be paused, turn down the rest) ----
        var playing = new HoldInput { Duck = true, CanPause = true, MediaPlaying = true, Gain = 1, SoundingMs = 500 };
        var st = HoldLogic.Next(Hold.None, playing);
        Check(st.Mode == Hold.Fading && st.Target == 0 && !st.Pause, "a playing player fades out first, before any pause");
        var faded = playing; faded.Gain = 0;
        st = HoldLogic.Next(Hold.Fading, faded);
        Check(st.Mode == Hold.Pausing && st.Pause && st.Target == 0, "once silent, it gets paused and stays silent");
        var notYet = faded; notYet.InModeMs = 400;
        st = HoldLogic.Next(Hold.Pausing, notYet);
        Check(st.Mode == Hold.Pausing && !st.Pause, "the pause is asked for once, not every tick");
        var nowPaused = new HoldInput { Duck = true, CanPause = true, MediaPaused = true, Gain = 0, InModeMs = 300 };
        st = HoldLogic.Next(Hold.Pausing, nowPaused);
        Check(st.Mode == Hold.Paused && st.Restore && st.Target == 1, "paused: its own volume goes straight back");
        var stuck = faded; stuck.InModeMs = HoldLogic.PauseTimeoutMs;
        st = HoldLogic.Next(Hold.Pausing, stuck);
        Check(st.Mode == Hold.Lowered && st.Target == 0, "a pause that never happens falls back to turning it down");

        var release = new HoldInput { Duck = false, CanPause = true, MediaPaused = true, Gain = 1 };
        st = HoldLogic.Next(Hold.Paused, release);
        Check(st.Mode == Hold.None && st.Play && st.FromSilence && st.Target == 1, "let go: played again from silence, then faded up");
        var gone = new HoldInput { Duck = false, Gain = 1 };
        st = HoldLogic.Next(Hold.Paused, gone);
        Check(st.Play && st.FromSilence, "let go while its player is out of sight: still asked to play");
        var resumedByHand = new HoldInput { Duck = false, CanPause = true, MediaPlaying = true, Gain = 1 };
        st = HoldLogic.Next(Hold.Paused, resumedByHand);
        Check(!st.Play && !st.FromSilence, "never played twice, nor dropped to silence, when it already plays");
        st = HoldLogic.Next(Hold.Pausing, new HoldInput { Duck = false, CanPause = true, MediaPlaying = true, Gain = 0 });
        Check(st.Mode == Hold.None && st.Play && st.Target == 1, "let go mid-pause: asked to play in case the pause lands late");
        st = HoldLogic.Next(Hold.Fading, new HoldInput { Duck = false, CanPause = true, MediaPlaying = true, Gain = 0.4 });
        Check(st.Mode == Hold.None && !st.Play && st.Target == 1, "let go mid-fade: just turned back up");

        st = HoldLogic.Next(Hold.Paused, new HoldInput { Duck = true, CanPause = true, MediaPlaying = true, Gain = 1, SoundingMs = 100 });
        Check(st.Mode == Hold.Left && st.Target == 1, "pressed play by hand while paused: left alone");
        st = HoldLogic.Next(Hold.Left, new HoldInput { Duck = false, CanPause = true, MediaPlaying = true, Gain = 1 });
        Check(st.Mode == Hold.None && !st.Play, "something left alone is never resumed");
        st = HoldLogic.Next(Hold.Paused, new HoldInput { Duck = true, CanPause = true, MediaPaused = true, Gain = 1, SoundingMs = HoldLogic.LeakMs });
        Check(st.Mode == Hold.Lowered && st.Target == 0, "paused yet still sounding: turned down instead");
        st = HoldLogic.Next(Hold.Fading, new HoldInput { Duck = true, CanPause = true, MediaPaused = true, Gain = 0.5 });
        Check(st.Mode == Hold.Left && st.Restore, "paused by hand on the way down: theirs, and its volume goes back");

        st = HoldLogic.Next(Hold.None, new HoldInput { Duck = true, CanPause = true, MediaPaused = true, Gain = 1 });
        Check(st.Mode == Hold.Left && st.Target == 1, "a player that is already quiet is left alone");
        st = HoldLogic.Next(Hold.None, new HoldInput { Duck = true, CanPause = false, Gain = 1, SoundingMs = 300 });
        Check(st.Mode == Hold.Lowered && st.Target == 0, "no media control: turned down, like before");
        st = HoldLogic.Next(Hold.None, new HoldInput { Duck = true, CanPause = false, Gain = 1 });
        Check(st.Mode == Hold.Lowered, "a quiet app with no media control is still held down");
        st = HoldLogic.Next(Hold.Lowered, new HoldInput { Duck = false, Gain = 0 });
        Check(st.Mode == Hold.None && st.Target == 1 && !st.Play, "turned-down apps just fade back up");

        Check(HoldLogic.WillPlayWhenReleased(Hold.Paused, false), "a paused app counts as playing once let go");
        Check(!HoldLogic.WillPlayWhenReleased(Hold.Left, true), "an app left alone does not hold the others down");
        Check(HoldLogic.WillPlayWhenReleased(Hold.Lowered, true) && !HoldLogic.WillPlayWhenReleased(Hold.Lowered, false), "a turned-down app counts only while its stream runs");

        // whole run: playing -> fade -> pause -> let go -> play again
        var mode = Hold.None;
        double gain = 1;
        int pauses = 0, plays = 0;
        bool mediaPaused = false;
        for (int t = 0; t < 200; t++)
        {
            bool duck = t < 120;
            var inp = new HoldInput { Duck = duck, CanPause = true, MediaPlaying = !mediaPaused, MediaPaused = mediaPaused, Gain = gain, InModeMs = 0, SoundingMs = mediaPaused ? 0 : 100 };
            var step = HoldLogic.Next(mode, inp);
            if (step.Pause) { pauses++; mediaPaused = true; }
            if (step.Restore) gain = 1;
            if (step.FromSilence) gain = 0;
            if (step.Play) { plays++; mediaPaused = false; }
            mode = step.Mode;
            gain = Fade.Step(gain, step.Target, 50, 300, 1000);
        }
        Check(pauses == 1 && plays == 1 && mode == Hold.None && gain == 1, "a whole run pauses once, plays once and ends at full volume");

        // ---- media sessions ----
        Check(MediaMatch.Matches("Spotify.exe", MediaMatch.ExeIn("Spotify.exe"), "spotify.exe"), "an app id that is an exe name");
        Check(MediaMatch.Matches("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", null, "spotify.exe"), "a store app's id names it");
        Check(MediaMatch.Matches("OperaSoftware.OperaGXWebBrowser.1785410450", "opera.exe", "opera.exe"), "a traced id matches its exe");
        Check(!MediaMatch.Matches("OperaSoftware.OperaGXWebBrowser.1785410450", "opera.exe", "spotify.exe"), "a traced id matches nothing else");
        Check(!MediaMatch.Matches("308046B0AF4A39CB", null, "vlc.exe"), "short exe names are never guessed");
        Check(MediaMatch.ExeIn(@"C:\Apps\foo\Foobar2000.exe") == "foobar2000.exe" && MediaMatch.ExeIn("Chrome") == null, "exe from an app id");
        Check(Level.Clamp(1.7, 1) == 1 && Level.Clamp(-1, 1) == 0 && Level.Clamp(double.NaN, 0.5) == 0.5 && Level.Clamp(0.333, 1) == 0.33, "levels stay in range");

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
