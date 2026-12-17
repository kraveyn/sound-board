using System;
using System.Collections.Generic;
using System.Linq;
using SoundBoard;

// Tiny console test runner (no test framework needed): build.ps1 compiles this with Planner.cs and runs it.
internal static partial class Tests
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

    // ---- short sounds: a chess move or a ping, against a song or a video ----
    private static BurstEvent Feed(Bursts b, ref double t, double onMs, double offMs, bool unsure = false)
    {
        var last = BurstEvent.None;
        for (double end = t + onMs; t < end; t += 50) { var e = b.Update(t, true, unsure); if (e != BurstEvent.None) last = e; }
        for (double end = t + offMs; t < end; t += 50) { var e = b.Update(t, false, unsure); if (e != BurstEvent.None) last = e; }
        return last;
    }

    private static void ShortSoundTests()
    {
        var b = new Bursts();
        double t = 0;
        Check(Feed(b, ref t, 200, 3000) == BurstEvent.Blip && b.Blips == 1, "short: a 0.2 s sound with quiet after it is a short one");
        Check(b.JustBlipped(t) && b.Young(t), "short: right after one, the next sound plays along");
        Check(Feed(b, ref t, 300, 2500) == BurstEvent.Blip && b.Blips == 2, "short: a second one makes two in a row");
        Feed(b, ref t, 150, 300);
        Feed(b, ref t, 150, 1000);
        Check(b.Blips == 3, "short: two sounds 0.3 s apart are one burst");

        b = new Bursts(); t = 0;
        Check(Feed(b, ref t, 5000, 0) == BurstEvent.Long && b.Blips == 0, "short: a 5 s sound is a long one, said at 4 s");
        Check(!b.Young(t), "short: a long sound never plays along");
        Check(Feed(b, ref t, 0, 1000) == BurstEvent.None && b.Blips == 0, "short: the end of a long sound is not a short one");

        b = new Bursts(); t = 0;
        Feed(b, ref t, 200, 2000);
        Feed(b, ref t, 2500, 2000);
        Check(b.Blips == 0, "short: a 2.5 s sound (neither) starts the count again");

        b = new Bursts(); t = 0;
        Check(Feed(b, ref t, 200, 2000, unsure: true) == BurstEvent.None && b.Blips == 0, "short: a sound made while held says nothing");
        Check(Feed(b, ref t, 6000, 0, unsure: true) == BurstEvent.None, "short: nor does a long one that can't be told apart");

        b = new Bursts(); t = 0;
        Feed(b, ref t, 200, 2000);
        t += Bursts.CountMs + 1000;
        Feed(b, ref t, 200, 2000);
        Check(b.Blips == 1, "short: two short sounds a long time apart don't add up");
        Check(!b.JustBlipped(t + Bursts.SoonMs), "short: a minute on, the next sound waits to be told again");
    }

    // ---- dips: short sounds turn what is below down part of the way, never pause it ----
    private static PlanItem Short(string key, bool sounding) { return new PlanItem { Key = key, Active = sounding, Short = true }; }

    private static void DipTests()
    {
        var r = DuckPlanner.Plan(new List<PlanItem> { Short("chess", true), Item("spotify", true) }, true);
        Check(!r.Duck["spotify"] && r.DippedBy.ContainsKey("spotify") && r.DippedBy["spotify"] == "chess" && r.Leader == null, "dip: a chess move dips the music below it, and pauses nothing");
        r = DuckPlanner.Plan(new List<PlanItem> { Short("chess", false), Item("spotify", true) }, true);
        Check(!r.Duck["spotify"] && r.DippedBy.Count == 0, "dip: between moves the music is left alone");
        r = DuckPlanner.Plan(new List<PlanItem> { Short("chess", true), Item("reel", true), Item("spotify", true) }, true);
        Check(r.DippedBy.ContainsKey("reel") && r.Duck["spotify"] && r.DuckedBy["spotify"] == "reel" && !r.DippedBy.ContainsKey("spotify"), "dip: a reel below the move dips, and still pauses the music below it");
        r = DuckPlanner.Plan(new List<PlanItem> { Item("reel", true), Short("chess", true), Item("spotify", true) }, true);
        Check(r.Duck["chess"] && r.Duck["spotify"] && r.DippedBy.Count == 0, "dip: a move under a playing reel waits like any deck");
        r = DuckPlanner.Plan(new List<PlanItem> { Short("chess", true), Item("discord", true, exempt: true), Short("ping", true), Item("spotify", true) }, true);
        Check(!r.DippedBy.ContainsKey("discord") && !r.DippedBy.ContainsKey("ping") && r.DippedBy["spotify"] == "chess", "dip: Bypass and other short-sound decks are not dipped; the highest move leads");
        r = DuckPlanner.Plan(new List<PlanItem> { Short("chess", true), Item("spotify", true) }, false);
        Check(r.DippedBy.Count == 0, "dip: nothing dips while Sound Board is off");

        double g = 1;
        int ticks = 0;
        while (g > Dip.Gain && ticks < 100) { g = Fade.Step(g, Dip.Gain, 7, Dip.DownMs, Dip.UpMs); ticks++; }
        Check(g == Dip.Gain && ticks * 7 <= 80, "dip: down to the dip in under 80 ms");
        ticks = 0;
        while (g < 1 && ticks < 1000) { g = Fade.Step(g, 1, 7, Dip.DownMs, Dip.UpMs); ticks++; }
        Check(ticks * 7 <= 330, "dip: back up in about a third of a second");

        // a tab, through a connector that can dip
        var h = new TabHold();
        var v = new TabView { Dip = true, CanDip = true, CanPage = true, Audible = true, Now = 0, FadeOutMs = 300, FadeInMs = 1000 };
        var s = TabHoldLogic.Next(h, v);
        Check(Op(s) == "dip" && Convert.ToDouble(s.Steps[0][1]) == Dip.Gain && Convert.ToDouble(s.Steps[0][2]) == Dip.DownMs, "dip: a tab is turned down inside its page, part of the way");
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true, TabKnown = true, Audible = true }, 0);
        Check(h.Dipped && h.Mode == TabMode.None && TabHoldLogic.Next(h, v) == null, "dip: and stays there, still playing, while the move sounds");
        v.Dip = false; v.Now = 400;
        s = TabHoldLogic.Next(h, v);
        Check(Op(s) == "release" && Convert.ToDouble(s.Steps[0][1]) == Dip.UpMs, "dip: back up after the move");
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true, TabKnown = true, Audible = true }, 400);
        Check(!h.Dipped && TabHoldLogic.Next(h, v) == null, "dip: and left alone after that");

        h = new TabHold();
        v = new TabView { Dip = true, CanDip = true, CanPage = true, Audible = true, Now = 0, FadeOutMs = 300, FadeInMs = 1000 };
        TabHoldLogic.Next(h, v);
        TabHoldLogic.Answer(h, new TabAnswer { Reached = true }, 0);
        v.Dip = false; v.Duck = true; v.Now = 300;
        s = TabHoldLogic.Next(h, v);
        Check(Op(s) == "hold" && !h.Dipped, "dip: a dipped tab that must wait is held from where it is");

        h = new TabHold();
        v = new TabView { Dip = true, CanDip = false, CanPage = true, Audible = true, Now = 0 };
        Check(TabHoldLogic.Next(h, v) == null && !h.Dipped, "dip: an older connector can't dip: the tab plays on as it is");
        v.CanDip = true; v.Muted = true;
        Check(TabHoldLogic.Next(h, v) == null, "dip: a muted tab is left alone");
    }

    // ---- rack templates ----
    private static void RackTests()
    {
        Check(Racks.KindOf(null, "instagram.com", "https://www.instagram.com/reels/abc/", false) == "reel", "rack: an Instagram reel");
        Check(Racks.KindOf(null, "youtube.com", "https://www.youtube.com/shorts/abc", false) == "reel", "rack: a YouTube short goes with reels");
        Check(Racks.KindOf(null, "youtube.com", "https://www.youtube.com/watch?v=1", false) == "video", "rack: a YouTube video");
        Check(Racks.KindOf(null, "music.youtube.com", "https://music.youtube.com/watch?v=1", true) == "music", "rack: YouTube Music is music");
        Check(Racks.KindOf(null, "open.spotify.com", "https://open.spotify.com/episode/x", true) == "show", "rack: a podcast episode is a show");
        Check(Racks.KindOf(null, "netflix.com", "https://www.netflix.com/watch/1", false) == "show", "rack: Netflix is a show");
        Check(Racks.KindOf(null, "meet.google.com", "https://meet.google.com/abc", false) == "call", "rack: Meet is a call");
        Check(Racks.KindOf(null, "chess.com", "https://www.chess.com/game/1", false) == "other", "rack: anything else");
        Check(Racks.KindOf("Discord.exe", null, null, false) == "call" && Racks.KindOf("spotify.exe", null, null, true) == "music" && Racks.KindOf("vlc.exe", null, null, false) == "video", "rack: apps by their exe");

        var own = Racks.Complete(new[] { "music", "video", "bogus", "video" });
        Check(own.Count == Racks.Kinds.Length && own.IndexOf("music") < own.IndexOf("video") && !own.Contains("bogus") && own.Distinct().Count() == own.Count, "rack: an own order keeps its order and gets every kind once");
        Check(Racks.OrderOf(Racks.Newest, null) == null && Racks.OrderOf(Racks.VideosFirst, null)[1] == "video", "rack: the ready orders");

        var kind = new Dictionary<string, string> { { "spotify", "music" }, { "yt", "video" }, { "reel", "reel" }, { "chess", "short" }, { "meet", "call" } };
        Func<string, string> of = k => kind.ContainsKey(k) ? kind[k] : "other";
        var order = new List<string> { "spotify", "gone", "chess", "yt", "reel", "meet" };
        var here = new HashSet<string> { "spotify", "chess", "yt", "reel", "meet" };
        var sorted = Racks.Sort(order, here, of, Racks.OrderOf(Racks.ReelsFirst, null));
        Check(string.Join(",", sorted) == "meet,gone,reel,yt,chess,spotify", "rack: reels first sorts the decks here; one not here keeps its slot");
        sorted = Racks.Sort(order, here, of, Racks.OrderOf(Racks.VideosFirst, null));
        Check(string.Join(",", sorted) == "meet,gone,yt,reel,chess,spotify", "rack: videos first");

        var rack = new List<string> { "meet", "reel", "yt", "spotify", "chess" };
        Func<string, bool> isHere = k => k != "chess";
        kind["yt2"] = "video";
        Check(Racks.InsertIndex(rack, isHere, of, Racks.OrderOf(Racks.ReelsFirst, null), "video") == 2, "rack: a new video goes on top of the videos");
        Check(Racks.InsertIndex(rack, isHere, of, Racks.OrderOf(Racks.ReelsFirst, null), "short") == 3, "rack: short sounds go just above the music, so their moves dip it");
        Check(Racks.InsertIndex(rack, isHere, of, Racks.OrderOf(Racks.ReelsFirst, null), "music") == 3, "rack: new music goes on top of the music");
        Check(Racks.InsertIndex(rack, isHere, of, Racks.OrderOf(Racks.ReelsFirst, null), "call") == 0, "rack: a call goes on top");
    }

    // ---- pairing a browser connector (Pairing.cs; the same steps are in browser-extension/pairing.js) ----
    private static byte[] Seq(int n, int start) { var b = new byte[n]; for (int i = 0; i < n; i++) b[i] = (byte)(start + i); return b; }
    private static byte[] Fill(int n, int value) { var b = new byte[n]; for (int i = 0; i < n; i++) b[i] = (byte)value; return b; }
    private static string Repeat(string s, int n) { return string.Concat(Enumerable.Repeat(s, n)); }

    private static bool ContainsBytes(byte[] hay, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= hay.Length; i++)
        {
            int j = 0;
            while (j < needle.Length && hay[i + j] == needle[j]) j++;
            if (j == needle.Length) return true;
        }
        return false;
    }

    private static void PairingTests()
    {
        // HKDF-SHA256 against RFC 5869, appendix A, cases 1 to 3
        Check(PairCrypto.Hex(PairCrypto.Hkdf(Fill(22, 0x0b), Seq(13, 0), Seq(10, 0xf0), 42))
              == "3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865", "pairing: HKDF matches RFC 5869 case 1");
        Check(PairCrypto.Hex(PairCrypto.Hkdf(Seq(80, 0), Seq(80, 0x60), Seq(80, 0xb0), 82))
              == "b11e398dc80327a1c8e7f78c596a49344f012eda2d4efad8a050cc4c19afa97c59045a99cac7827271cb41c65e590e09da3275600c2f09b8367793a9aca3db71cc30c58179ec3e87c14c01d5c1f3434f1d87", "pairing: HKDF matches RFC 5869 case 2");
        Check(PairCrypto.Hex(PairCrypto.Hkdf(Fill(22, 0x0b), new byte[0], new byte[0], 42))
              == "8da4e775a563c18f715f802a063c5a31b8a11f5c5ee1879ec3454e5f3c738d2d9d201395faa4b61a96c8", "pairing: HKDF matches RFC 5869 case 3");

        // the same proofs and key as the connector's own code (computed with browser-extension/pairing.js in Node)
        var code = Seq(16, 0);
        string id = "00112233445566778899aabbccddeeff", nS = Repeat("a1", 32), nC = Repeat("b2", 32);
        Check(PairCode.Format(code) == "000G4-0R40M-30E20-9185G-R38E1W", "pairing: the code is written as the connector reads it");
        Check(PairCrypto.MacText(PairCrypto.AuthC2S, 47731, id, nS, nC) == "AUTH-C2S|47731|" + id + "|" + nS + "|" + nC, "pairing: proof text is label|port|clientId|nonceS|nonceC");
        Check(PairCrypto.Hex(PairCrypto.Mac(code, PairCrypto.PairS2C, 47731, id, nS, nC)) == "9cf26ab756a174cee6362d642caf181dcef16ab6ee33e8fa9e8a6e8862edc8d8", "pairing: the app's proof of the code matches the connector's check");
        Check(PairCrypto.Hex(PairCrypto.Mac(code, PairCrypto.PairC2S, 47731, id, nS, nC)) == "ee953b7ad072c264d07cc38f81892a7cfe442235dfda0f1745cc655114cf4faa", "pairing: the connector's proof of the code matches the app's check");
        var key = PairCrypto.DeriveKey(code, nS, nC, id);
        Check(PairCrypto.Hex(key) == "c086eae379926ac889434ba3d5a228d100009b11ff693350bd0196e1f836d197", "pairing: both sides derive the same key");
        Check(PairCrypto.Hex(PairCrypto.Mac(key, PairCrypto.AuthC2S, 47731, id, nS, nC)) == "afc2694020110629d7af8bf8dd21e7f8ca367865cda50d1ea608c2f5c9fb4b14", "pairing: the connector's proof on connecting matches");
        Check(PairCrypto.Hex(PairCrypto.Mac(key, PairCrypto.AuthS2C, 47731, id, nS, nC)) == "aa0496e63d2299eeac39fd97a64d2323002ee576048bb5b9c838469457a6cff8", "pairing: the app's proof on connecting matches");
        Check(PairCrypto.Hex(PairCrypto.Mac(key, PairCrypto.AuthS2C, 47732, id, nS, nC)) != "aa0496e63d2299eeac39fd97a64d2323002ee576048bb5b9c838469457a6cff8", "pairing: the port is part of every proof (no relaying to another port)");
        Check(PairCrypto.Hex(PairCrypto.Mac(key, PairCrypto.AuthC2S, 47731, id, nS, nC)) != PairCrypto.Hex(PairCrypto.Mac(key, PairCrypto.AuthS2C, 47731, id, nS, nC)), "pairing: the two directions' proofs differ (no reflecting one back)");

        // constant-time compare
        Check(PairCrypto.FixedTimeEquals(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 3 }), "pairing: equal bytes compare equal");
        Check(!PairCrypto.FixedTimeEquals(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 4 }) && !PairCrypto.FixedTimeEquals(new byte[] { 9, 2, 3 }, new byte[] { 1, 2, 3 }), "pairing: a difference anywhere compares unequal");
        Check(!PairCrypto.FixedTimeEquals(new byte[] { 1, 2 }, new byte[] { 1, 2, 3 }) && !PairCrypto.FixedTimeEquals(null, new byte[0]), "pairing: other lengths and nothing compare unequal");
        Check(PairCrypto.FromHex("ABCD", 2) == null && PairCrypto.FromHex("abc", 2) == null && PairCrypto.FromHex("zz", 1) == null && PairCrypto.FromHex(null, 1) == null, "pairing: only exact lower-case hex is read");

        // codes
        bool roundTrips = true;
        for (int i = 0; i < 300; i++)
        {
            var c = PairCrypto.RandomBytes(16);
            string f = PairCode.Format(c);
            roundTrips &= f.Length == 30 && PairCrypto.FixedTimeEquals(PairCode.Parse(f), c) && PairCrypto.FixedTimeEquals(PairCode.Parse(f.Replace("-", "").ToLowerInvariant()), c);
        }
        Check(roundTrips, "pairing: 300 random codes read back, also in lower case without dashes");
        Check(PairCrypto.FixedTimeEquals(PairCode.Parse(" ooog4 or4om 3oe2o 9185g r38eiw "), code), "pairing: O reads as 0 and I as 1, spaces don't matter");
        Check(PairCode.Parse("000G4-0R40M-30E20-9185G-R38E1X") == null, "pairing: a code whose padding bits aren't 0 is refused");
        Check(PairCode.Parse("U00G4-0R40M-30E20-9185G-R38E1W") == null && PairCode.Parse("000G4-0R40M-30E20-9185G-R38E1") == null && PairCode.Parse(null) == null, "pairing: other letters and lengths are refused");

        // a code lives 60 s and allows 3 tries; one success ends it
        var now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sb-pair-test-" + Guid.NewGuid().ToString("N"));
        string file = System.IO.Path.Combine(dir, "paired-browsers.dat");
        try
        {
            var p = new Pairing(PairedStore.Load(file), () => now);
            Check(p.View() == null && p.BeginAttempt() == null, "pairing: no code, no tries, before Pair browser");
            p.Start();
            var v = p.View();
            Check(v != null && v.Status == "waiting" && v.TriesLeft == 3 && PairCode.Parse(v.Code) != null, "pairing: Pair browser shows a code with 3 tries");
            Check(v.ExpiresAt == PairedStore.ToUnixMs(now.AddSeconds(60)), "pairing: the code lasts 60 s");
            var first = PairCode.Parse(v.Code);
            var t1 = p.BeginAttempt(); p.Failed(t1);
            var t2 = p.BeginAttempt(); p.Failed(t2);
            Check(p.View().Status == "waiting" && p.View().TriesLeft == 1, "pairing: two failed tries leave one");
            var t3 = p.BeginAttempt();
            Check(t3 != null && p.BeginAttempt() == null, "pairing: no fourth try");
            p.Failed(t3);
            Check(p.View().Status == "used" && p.View().Code == null, "pairing: three failed tries end the code");
            Check(!p.Complete(t3, id, key, "Opera GX", null), "pairing: a code ended by failed tries pairs nothing");

            p.Start();
            var second = PairCode.Parse(p.View().Code);
            Check(!PairCrypto.FixedTimeEquals(first, second), "pairing: each Pair browser makes a new code");
            var t = p.BeginAttempt();
            Check(PairCrypto.FixedTimeEquals(t, second), "pairing: a try works with the code shown");
            var k1 = PairCrypto.DeriveKey(t, nS, nC, id);
            Check(p.Complete(t, id, k1, "Opera GX", null), "pairing: a proved try pairs");
            v = p.View();
            Check(v.Status == "paired" && v.Browser == "Opera GX" && v.Code == null, "pairing: the code ends once it paired");
            Check(p.BeginAttempt() == null && !p.Complete(t, "ffeeddccbbaa99887766554433221100", k1, null, null), "pairing: a used code pairs nothing else");
            Check(PairCrypto.FixedTimeEquals(p.KeyOf(id), k1) && p.KeyOf("ffeeddccbbaa99887766554433221100") == null, "pairing: the browser's key is kept, and only its");

            p.Start();
            now = now.AddMilliseconds(59999);
            p.Tick();
            Check(p.View().Status == "waiting", "pairing: still waiting just before the minute is up");
            now = now.AddMilliseconds(2);
            p.Tick();
            Check(p.View().Status == "expired" && p.View().Code == null && p.BeginAttempt() == null, "pairing: after 60 s the code is gone");

            p.Start();
            var late = p.BeginAttempt();
            now = now.AddSeconds(61);
            Check(!p.Complete(late, "1234567890abcdef1234567890abcdef", k1, null, null), "pairing: a code that ran out during its try pairs nothing");
            p.Start();
            var stale = p.BeginAttempt();
            p.Start();
            Check(!p.Complete(stale, "1234567890abcdef1234567890abcdef", k1, null, null), "pairing: a new code stops the one before");
            p.Cancel();
            Check(p.View() == null && p.BeginAttempt() == null, "pairing: Cancel ends the code");

            // kept encrypted for this Windows user
            var reloaded = PairedStore.Load(file);
            Check(reloaded.All.Count == 1 && reloaded.All[0].ClientId == id && PairCrypto.FixedTimeEquals(reloaded.All[0].Key, k1) && reloaded.All[0].Name == "Opera GX", "pairing: paired browsers survive a restart");
            var bytes = System.IO.File.ReadAllBytes(file);
            string latin = System.Text.Encoding.GetEncoding(28591).GetString(bytes);
            Check(!latin.Contains(id) && !latin.Contains(PairCrypto.Hex(k1)) && !ContainsBytes(bytes, k1) && !latin.Contains("Opera"), "pairing: the file is encrypted (no id, key or name readable in it)");

            // re-pairing a browser removes its old pairing; Forget removes one
            p.Start();
            var r = p.BeginAttempt();
            string id2 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            Check(p.Complete(r, id2, k1, "Firefox", id), "pairing: pairing again works");
            Check(p.KeyOf(id) == null && p.KeyOf(id2) != null && p.List().Count == 1, "pairing: pairing again replaces the browser's old pairing");
            Check(p.Forget(id2) && p.KeyOf(id2) == null && PairedStore.Load(file).All.Count == 0, "pairing: Forget removes a browser, also from the file");

            // at most 8
            for (int i = 0; i < Pairing.MaxBrowsers; i++)
            {
                p.Start();
                var ti = p.BeginAttempt();
                p.Complete(ti, i.ToString("x32"), k1, "Brave", null);
            }
            Check(p.List().Count == Pairing.MaxBrowsers, "pairing: 8 browsers can be paired");
            p.Start();
            Check(p.View().Status == "full" && p.View().Code == null && p.BeginAttempt() == null, "pairing: with 8 paired, Pair browser asks to forget one first");

            // names: only browsers the connector can report reach the widget
            Check(Pairing.KnownBrowser("Opera GX") == "Opera GX" && Pairing.KnownBrowser("Call 1-800 now") == null && Pairing.KnownBrowser(null) == null, "pairing: unknown browser names are dropped");

            // a damaged file (or another Windows user's) is set aside, and pairing starts over
            System.IO.File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4 });
            var broken = PairedStore.Load(file);
            Check(broken.All.Count == 0 && !System.IO.File.Exists(file) && System.IO.Directory.GetFiles(dir, "paired-browsers.dat.unreadable-*").Length == 1, "pairing: an unreadable file is set aside");
        }
        finally
        {
            try { System.IO.Directory.Delete(dir, true); } catch { }
        }

        // what of a tab's address reaches the app (the same cases as the connector's trimUrl)
        var trims = new[]
        {
            new[] { "https://www.youtube.com/shorts/abc123?feature=share", "https://www.youtube.com/shorts/" },
            new[] { "https://www.youtube.com/watch?v=q8Wn&t=10#x", "https://www.youtube.com/watch/" },
            new[] { "https://music.youtube.com/watch?v=1", "https://music.youtube.com/watch/" },
            new[] { "https://www.youtube.com/@chan/live", "https://www.youtube.com/live/" },
            new[] { "https://www.instagram.com/reels/C9xQ2/", "https://www.instagram.com/reels/" },
            new[] { "https://www.instagram.com/someone/live/", "https://www.instagram.com/live/" },
            new[] { "https://www.instagram.com/direct/t/123/", "https://www.instagram.com/direct/" },
            new[] { "https://www.instagram.com/p/xyz/", "https://www.instagram.com/" },
            new[] { "https://m.facebook.com/watch/?v=5", "https://m.facebook.com/watch/" },
            new[] { "https://www.facebook.com/page/videos/123/", "https://www.facebook.com/videos/" },
            new[] { "https://x.com/user/status/123", "https://x.com/status/" },
            new[] { "https://open.spotify.com/episode/abc", "https://open.spotify.com/episode/" },
            new[] { "https://open.spotify.com/track/abc", "https://open.spotify.com/" },
            new[] { "https://user:pw@example.com:8443/secret/path?q=1#f", "https://example.com/" },
            new[] { "file:///C:/Users/me/song.mp3", "file:///" },
            new[] { "chrome://newtab/", "chrome://newtab/" },
            new[] { "about:blank", "" },
            new[] { "not a url", "" },
            new[] { "https://notyoutube.com/shorts/x", "https://notyoutube.com/" },
            new[] { "https://evil.youtube.com.example.org/shorts/x", "https://evil.youtube.com.example.org/" },
        };
        foreach (var c in trims) Check(PageAddress.Trim(c[0]) == c[1], "address: " + c[0] + " -> " + c[1] + " (got " + PageAddress.Trim(c[0]) + ")");
        bool sameKind = true;
        foreach (var c in trims)
        {
            string host = Keys.HostOf(c[0]);
            if (host == null) continue;
            sameKind &= Racks.KindOf(null, host, c[0], false) == Racks.KindOf(null, Keys.HostOf(c[1]) ?? host, c[1], false);
            sameKind &= Keys.HostOf(c[1]) == null || Keys.HostOf(c[1]) == host;
        }
        Check(sameKind, "address: a trimmed address sorts into the same kind of deck, under the same site");
    }

    private static int Main()
    {
        PairingTests();
        UpdateTests();
        AppFilesTests();
        SpotlightTests();
        ShortSoundTests();
        DipTests();
        RackTests();
        StudioTests();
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
