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

    private static string Op(TabSteps s, int i = 0) { return s == null || s.Steps.Count <= i ? null : (string)s.Steps[i][0]; }
    private static string Ops(TabSteps s) { return s == null ? "" : string.Join(",", s.Steps.Select(x => (string)x[0])); }

    // ---- browser tabs, decided in the app (connector protocol 2) ----
    private static void TabTests()
    {
        var h = new TabHold();
        var v = new TabView { Duck = true, Audible = true, CanPage = true, Now = 0, FadeOutMs = 300, FadeInMs = 1000 };
        var s = TabHoldLogic.Next(h, v);
        Check(Op(s) == "hold" && Convert.ToDouble(s.Steps[0][1]) == 300, "tab: a playing tab is faded out inside the page first");
        Check(TabHoldLogic.Next(h, v) == null, "tab: one request at a time");
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true, Playing = 1, Wait = 300, TabKnown = true, Audible = true }, 0);
        Check(h.Mode == TabMode.Fading, "tab: fading while the page turns it down");
        v.Now = 100;
        Check(TabHoldLogic.Next(h, v) == null, "tab: waits for the fade to finish");
        v.Now = 340;
        s = TabHoldLogic.Next(h, v);
        Check(Op(s) == "pause", "tab: paused at the bottom of the fade");
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true, Paused = 1, TabKnown = true, Audible = true }, 340);
        Check(h.Mode == TabMode.Paused, "tab: paused");
        v.Now = 1500;
        Check(TabHoldLogic.Next(h, v) == null, "tab: the audible flag is given time to settle after a pause");
        v.Now = 340 + TabHoldLogic.SettleMs + 10;
        s = TabHoldLogic.Next(h, v);
        Check(Op(s) == "state", "tab: still audible after settling: the page is asked what plays");
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true, Playing = 0, AnyHeld = true, TabKnown = true, Audible = true }, v.Now);
        s = TabHoldLogic.Next(h, v);
        Check(Op(s) == "mute", "tab: sound the page can't pause gets the tab muted too");
        TabHoldLogic.Answer(h, new TabAnswer { TabKnown = true, Audible = true, Muted = true, MutedByUs = true }, v.Now);
        Check(h.Mode == TabMode.Paused, "tab: paused and muted still counts as paused");
        v.Duck = false; v.Muted = true; v.MutedByUs = true; v.Now += 5000;
        s = TabHoldLogic.Next(h, v);
        Check(Ops(s) == "release,unmute" && Convert.ToDouble(s.Steps[0][1]) == 1000, "tab: let go: played again, faded up and unmuted");
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true, TabKnown = true }, v.Now);
        Check(h.Mode == TabMode.None, "tab: untouched again");

        // someone presses play on a tab we paused
        h = new TabHold { Mode = TabMode.Paused, ModeAt = 0 };
        v = new TabView { Duck = true, Audible = true, CanPage = true, Now = 5000, FadeOutMs = 300, FadeInMs = 1000 };
        s = TabHoldLogic.Next(h, v);
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true, Playing = 1, AnyFree = true, TabKnown = true, Audible = true }, 5000);
        Check(Op(s) == "state" && h.Mode == TabMode.Left, "tab: pressed play by hand while paused: theirs now");
        v.Duck = false;
        Check(TabHoldLogic.Next(h, v) == null && h.Mode == TabMode.None, "tab: something left alone is never played again");

        // muted by the user, or quiet: left alone
        h = new TabHold();
        v = new TabView { Duck = true, Audible = false, Muted = true, CanPage = true };
        Check(TabHoldLogic.Next(h, v) == null && h.Mode == TabMode.Left, "tab: muted by the user: left alone");
        h = new TabHold();
        v = new TabView { Duck = true, Audible = false, CanPage = true };
        s = TabHoldLogic.Next(h, v);
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true, Playing = 0, TabKnown = true }, 0);
        Check(Op(s) == "hold" && h.Mode == TabMode.Left, "tab: nothing playing and quiet: left alone");

        // nothing in the page to pause, yet it makes sound (a game): muted, and on release turned up from silence
        h = new TabHold();
        v = new TabView { Duck = true, Audible = true, CanPage = true, FadeInMs = 800 };
        TabHoldLogic.Next(h, v);
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true, Playing = 0, TabKnown = true, Audible = true }, 0);
        s = TabHoldLogic.Next(h, v);
        TabHoldLogic.Answer(h, new TabAnswer { TabKnown = true, Audible = true, Muted = true, MutedByUs = true }, 0);
        Check(Op(s) == "mute" && h.Mode == TabMode.Muted, "tab: sound that can't be paused is muted");
        v.Duck = false; v.Muted = true; v.MutedByUs = true; v.Now = 100;
        s = TabHoldLogic.Next(h, v);
        Check(Ops(s) == "rise,unmute", "tab: a muted tab comes back up from silence as it is unmuted");

        // the person hasn't allowed site access: mute only
        h = new TabHold();
        v = new TabView { Duck = true, Audible = true, CanPage = false };
        s = TabHoldLogic.Next(h, v);
        TabHoldLogic.Answer(h, new TabAnswer { TabKnown = true, Audible = true, Muted = true, MutedByUs = true }, 0);
        Check(Op(s) == "mute" && h.Mode == TabMode.Muted, "tab: without site access it is muted");
        v.Duck = false; v.Muted = true; v.MutedByUs = true;
        Check(Ops(TabHoldLogic.Next(h, v)) == "unmute", "tab: ...and only unmuted later");

        // let go on the way down, and paused by hand on the way down
        h = new TabHold { Mode = TabMode.Fading, FadeUntil = 1000 };
        v = new TabView { Duck = false, Audible = true, CanPage = true, Now = 500, FadeInMs = 1000 };
        Check(Ops(TabHoldLogic.Next(h, v)) == "release", "tab: let go halfway down: back up from there");
        h = new TabHold { Mode = TabMode.Fading, FadeUntil = 0 };
        v = new TabView { Duck = true, Audible = true, CanPage = true, Now = 400 };
        TabHoldLogic.Next(h, v);
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true, Paused = 0, TabKnown = true }, 400);
        s = TabHoldLogic.Next(h, v);
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true, TabKnown = true, Audible = false }, 450);
        Check(Op(s) == "reset" && h.Mode == TabMode.Left, "tab: paused by hand on the way down: its volume goes back, and it is theirs");

        // lost answers, leftovers, and the driver
        h = new TabHold();
        v = new TabView { Duck = true, Audible = true, CanPage = true, Now = 0 };
        TabHoldLogic.Next(h, v);
        v.Now = TabHoldLogic.AnswerTimeoutMs + 1;
        Check(Op(TabHoldLogic.Next(h, v)) == "hold", "tab: a request that got no answer is sent again");
        h = new TabHold();
        v = new TabView { Duck = false, Muted = true, MutedByUs = true, Now = 1000 };
        Check(TabHoldLogic.Next(h, v) == null, "tab: a mute of ours is given a moment before it counts as left over");
        v.Now = TabHoldLogic.StaleMuteMs + 1;
        Check(Ops(TabHoldLogic.Next(h, v)) == "unmute", "tab: a left-over mute of ours is undone");

        var sent = new List<string>();
        var driver = new TabDriver((conn, json) => sent.Add(json));
        string shown = driver.Tick(3, 42, new TabView { Duck = true, Audible = true, CanPage = true, FadeOutMs = 300 });
        Check(sent.Count == 1 && sent[0].Contains("\"type\":\"tab\"") && sent[0].Contains("\"tabId\":42") && sent[0].Contains("[\"hold\",300]"), "driver: sends the steps as a tab message");
        var answer = Json.ParseObject("{\"type\":\"result\",\"id\":999,\"tabId\":42,\"steps\":[{\"frames\":1,\"playing\":1,\"wait\":300,\"modes\":[\"fading\"]}],\"tab\":{\"audible\":true}}");
        Check(!driver.OnResult(3, answer, 10), "driver: an answer to another request is ignored");
        answer["id"] = driver.Find(3, 42).WaitingId;
        Check(driver.OnResult(3, answer, 10) && driver.Find(3, 42).Mode == TabMode.Fading, "driver: reads the answer");
        driver.Forget(3);
        Check(driver.Find(3, 42) == null && shown == null, "driver: forgets a browser that went away");
        var a = TabDriver.ReadAnswer(Json.ParseObject("{\"steps\":[{\"frames\":2,\"playing\":1,\"paused\":0,\"modes\":[\"paused\",\"free\"]}],\"tab\":{\"audible\":true,\"muted\":false,\"mutedByUs\":false}}"));
        Check(a.Reached && a.Playing == 1 && a.AnyHeld && a.AnyFree && a.TabKnown && a.Audible, "driver: answers are read across frames");
        a = TabDriver.ReadAnswer(Json.ParseObject("{\"steps\":[null],\"tab\":null}"));
        Check(!a.Reached && !a.TabKnown, "driver: a page it couldn't reach");
    }

    // ---- each browser tab its own row, placed by its site ----
    private static void TabRowTests()
    {
        string a = Keys.ForTab("Opera GX", 12), b = Keys.ForTab("Opera GX", 34), y = Keys.ForSite("youtube.com");
        Check(a == "tab:Opera GX#12" && Keys.IsTab(a) && !Keys.IsTab(y) && !Keys.IsTab("app:spotify.exe"), "tab rows: a key for each tab");
        Check(Keys.TabBrowser(a) == "Opera GX" && Keys.TabBrowser("tab:Chrome#5@3") == "Chrome" && Keys.TabBrowser(y) == null, "tab rows: the browser a tab belongs to");

        var order = new List<string> { "app:discord.exe", "app:spotify.exe" };
        Check(Keys.PlaceTab(order, y, a, false), "tab rows: the first tab of a site is a new site");
        Check(order.SequenceEqual(new[] { y, a, "app:discord.exe", "app:spotify.exe" }), "tab rows: a new site goes on top, its tab right below its marker");
        Check(!Keys.PlaceTab(order, y, b, false), "tab rows: a second tab of the site is not a new site");
        Check(order.SequenceEqual(new[] { y, b, a, "app:discord.exe", "app:spotify.exe" }), "tab rows: the newest tab of a site goes above its other tabs, so it pauses them");
        Check(!Keys.PlaceTab(order, y, b, false) && order.Count(k => k == b) == 1, "tab rows: placing a tab twice changes nothing");

        string m = Keys.ForTab("Opera GX", 7), music = Keys.ForSite("radio.garden");
        Keys.PlaceTab(order, music, m, true);
        Check(order.Skip(order.Count - 2).SequenceEqual(new[] { music, m }), "tab rows: a new music site goes last");

        // the site was put below Spotify before: its next tab goes there too
        order = new List<string> { "app:spotify.exe", y, a };
        Keys.PlaceTab(order, y, b, false);
        Check(order.SequenceEqual(new[] { "app:spotify.exe", y, b, a }), "tab rows: a site's next tab goes where the person put the site");

        Func<string, string> siteOf = k => k == a || k == b ? y : k == m ? music : null;
        // dragged the only YouTube tab below Spotify: the site's marker follows it
        order = Keys.MergeOrder(new List<string> { y, a, "app:spotify.exe" }, new[] { "app:spotify.exe", a });
        Check(Keys.SettleAnchors(order, siteOf, new[] { "app:spotify.exe", a }), "tab rows: moving a site's top tab moves its marker");
        Check(order.SequenceEqual(new[] { "app:spotify.exe", y, a }), "tab rows: the marker sits right above the site's top tab");
        Check(!Keys.SettleAnchors(order, siteOf), "tab rows: a settled marker stays put");

        // the top YouTube tab closed: the marker keeps the site's place until the person moves the site's tabs
        order = new List<string> { y, "app:spotify.exe", b };
        Check(!Keys.SettleAnchors(order, siteOf, new[] { "app:discord.exe" }) && order[0] == y, "tab rows: a marker left by a closed tab stays when other rows move");
        Keys.SettleAnchors(order, siteOf, new[] { b });
        Check(order.SequenceEqual(new[] { "app:spotify.exe", y, b }), "tab rows: ...and follows the site's tab once that is moved");

        var keys = new List<string> { y, a, "tab:Firefox#3", b, "app:spotify.exe" };
        Check(Keys.DropGoneTabs(keys, "Opera GX", new HashSet<string> { b }) == 1, "tab rows: a closed tab leaves the rack");
        Check(keys.SequenceEqual(new[] { y, "tab:Firefox#3", b, "app:spotify.exe" }), "tab rows: other browsers' tabs, the site markers and apps stay");

        // two tabs of one site playing at once: the higher one pauses the lower one
        var r = DuckPlanner.Plan(new[] { Item(b, true), Item(a, true), Item("app:spotify.exe", true) }, true);
        Check(r.Duck[a] && r.Duck["app:spotify.exe"] && !r.Duck[b] && r.DuckedBy[a] == b, "tab rows: the newer tab of a site pauses the older one");
    }

    // ---- the spotlight, and play pressed in the widget ----
    private static void SpotlightTests()
    {
        var lit = new HashSet<string> { "video" };
        var r = DuckPlanner.Plan(new[] { Item("reel", true), Item("video", true), Item("spotify", true) }, true, lit);
        Check(r.Spotlit && !r.Duck["video"] && r.Duck["reel"] && r.Duck["spotify"], "spotlight: only the spotlit deck is heard, above or below it");
        Check(r.DuckedBy["reel"] == "video" && r.Leader == "video", "spotlight: the others wait for it");
        r = DuckPlanner.Plan(new[] { Item("call", true, exempt: true), Item("video", false) }, true, lit);
        Check(r.Duck["call"], "spotlight: it holds a Bypassed deck too");
        Check(r.Duck.Count == 2 && r.Duck["call"], "spotlight: the others stay held while the spotlit deck is quiet");
        r = DuckPlanner.Plan(new[] { Item("reel", true), Item("video", true), Item("spotify", true) }, true, new HashSet<string> { "video", "spotify" });
        Check(!r.Duck["video"] && !r.Duck["spotify"] && r.Duck["reel"], "spotlight: two decks in it play together");
        r = DuckPlanner.Plan(new[] { Item("reel", true), Item("spotify", true) }, true, new HashSet<string> { "gone" });
        Check(!r.Spotlit && r.Duck["spotify"] && !r.Duck["reel"], "spotlight: one whose deck is gone changes nothing");
        r = DuckPlanner.Plan(new[] { Item("reel", true), Item("spotify", true) }, false, lit);
        Check(!r.Duck["reel"] && !r.Duck["spotify"], "spotlight: nothing is held while the power is off");

        var items = new[] { Item("reel", true), Item("video", false), Item("spotify", false, ducked: true) };
        Check(Keys.ShouldPromote(items, "spotify"), "play: a deck held under one that plays goes to the top");
        Check(Keys.ShouldPromote(new[] { Item("reel", true), Item("spotify", false) }, "spotify"), "play: a deck paused by hand under one that plays goes to the top");
        Check(!Keys.ShouldPromote(new[] { Item("reel", false), Item("spotify", false) }, "spotify"), "play: nothing plays above: it stays where it is");
        Check(!Keys.ShouldPromote(new[] { Item("call", true, exempt: true), Item("spotify", false) }, "spotify"), "play: a Bypassed deck above doesn't count");
        var order = new List<string> { "site:youtube.com", "tab:B#1", "reel", "spotify" };
        Check(Keys.Promote(order, "spotify") && order[0] == "spotify" && order[1] == "site:youtube.com" && order.Count == 4, "play: the deck takes the top and the rest move down one");
        Check(!Keys.Promote(order, "spotify"), "play: already on top");
    }

    // ---- the widget opens from its bar, its title in place ----
    private static void PlacementTests()
    {
        var work = new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var widget = new System.Drawing.Size(352, 560);
        var bar = new System.Drawing.Size(159, 48);
        Func<int, int, System.Drawing.Rectangle> fit = (x, yy) => Placement.Fit(new System.Drawing.Point(x, yy), widget, work);
        Check(fit(766, 300) == new System.Drawing.Rectangle(766, 300, 352, 560), "placement: room to open: the title doesn't move");
        Check(fit(1800, 300).X == 1920 - 352 && fit(1800, 300).Y == 300, "placement: near the right edge it moves left just enough");
        Check(fit(-40, 300).X == 0, "placement: past the left edge it moves right just enough");
        Check(fit(766, 900).Y == 1080 - 560 && fit(766, 900).X == 766, "placement: near the bottom it moves up just enough");
        Check(fit(1900, 1070) == new System.Drawing.Rectangle(1920 - 352, 1080 - 560, 352, 560), "placement: in the corner it moves both ways");
        Check(Placement.Fit(new System.Drawing.Point(10, 10), new System.Drawing.Size(352, 1400), work).Height == 1080, "placement: taller than the screen, it gets as tall as the screen");
        var right = new System.Drawing.Rectangle(1920, 0, 1280, 1024);   // a second screen to the right
        Check(Placement.Fit(new System.Drawing.Point(3150, 100), widget, right).X == 1920 + 1280 - 352, "placement: on a second screen too");
        Check(Placement.KeepOn(new System.Drawing.Point(1850, 1060), bar, work) == new System.Drawing.Point(1920 - 159, 1080 - 48), "placement: the bar stays whole on screen");
        Check(Placement.KeepOn(new System.Drawing.Point(500, 500), bar, work) == new System.Drawing.Point(500, 500), "placement: a bar on screen stays put");
    }

    private static int Main()
    {
        SpotlightTests();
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

        TabTests();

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

        TabRowTests();
        PlacementTests();

        Console.WriteLine(_failed == 0 ? "All " + _passed + " checks passed." : _failed + " failed, " + _passed + " passed.");
        return _failed == 0 ? 0 : 1;
    }
}
