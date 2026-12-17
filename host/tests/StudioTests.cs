using System;
using System.Collections.Generic;
using SoundBoard;

// Music apps that take the speakers for themselves (ASIO4ALL, Windows' exclusive mode): see host/src/StudioRules.cs.
internal static partial class Tests
{
    private static StudioState Fl(bool front = true, bool holding = true, bool canPause = true)
    {
        return new StudioState { Key = "app:fl64.exe", Front = front, Holding = holding, CanPause = canPause, PauseKeepsHold = true };
    }

    private static void StudioTests()
    {
        // in front with the speakers: it wins, the rest wait
        var s = Fl();
        var st = StudioRules.Next(s, "app:spotify.exe", true, 0);
        Check(st.Takeover && !st.Pause && !st.Resume, "studio: in front with the speakers, it keeps them and the rest wait");

        // left, and it lets go by itself in time (FL Studio's Auto close): just followed, never pressed
        s.Front = false;
        st = StudioRules.Next(s, "app:spotify.exe", true, 100);
        Check(st.Takeover && !st.Pause, "studio: just left, it gets a moment to let go by itself");
        s.Holding = false;
        st = StudioRules.Next(s, "app:spotify.exe", true, 600);
        Check(!st.Takeover && !st.Pause && s.LetsGo == true, "studio: let go by itself, so the rest play and nothing is pressed");
        Check(StudioRules.Tip(s, false, 5000) == null, "studio: no tip once it has let go");

        // left, and it keeps the speakers: paused for the deck that wants them, and stays paused until its window is used again
        s = Fl();
        StudioRules.Next(s, null, true, 0);
        s.Front = false;
        StudioRules.Next(s, "site:youtube.com", true, 100);
        st = StudioRules.Next(s, "site:youtube.com", true, 100 + StudioRules.GraceMs);
        Check(st.Pause && s.PausedByUs && s.PausedFor == "site:youtube.com" && s.LetsGo == false, "studio: keeps the speakers once left, so it is paused for the deck that wants them");
        st = StudioRules.Next(s, "site:youtube.com", true, 3000);
        Check(!st.Pause && !st.Resume && !st.Takeover, "studio: stays paused while that deck plays");
        st = StudioRules.Next(s, null, true, 4000);
        Check(!st.Resume && s.PausedByUs, "studio: not played on the moment the other sound stops");
        st = StudioRules.Next(s, null, true, 60000);
        Check(!st.Resume && !st.Takeover && s.PausedByUs && s.PausedFor == "site:youtube.com",
              "studio: left in the background it stays paused (playing on would take the speakers from under the browser)");

        // a quick Alt+Tab past its window takes nothing
        s.Front = true;
        st = StudioRules.Next(s, null, true, 61000);
        Check(st.Takeover && !st.Resume && s.PausedByUs, "studio: back in its window, the rest are held first");
        s.Front = false;
        st = StudioRules.Next(s, null, true, 61000 + StudioRules.ResumeFrontMs / 2);
        Check(!st.Resume && !st.Takeover && s.PausedByUs, "studio: passed over in an Alt+Tab, it stays paused");

        // back in its window and staying there: the rest are held, then it plays on
        s.Front = true;
        st = StudioRules.Next(s, "app:spotify.exe", true, 62000);
        Check(st.Takeover && !st.Resume && s.PausedByUs, "studio: back in its window, the rest wait before it takes the speakers");
        st = StudioRules.Next(s, "app:spotify.exe", true, 62000 + StudioRules.ResumeFrontMs);
        Check(st.Resume && st.Takeover && !s.PausedByUs && s.PausedFor == null, "studio: then it plays on and keeps the speakers");

        // known to keep the speakers: left again, it is paused at once for what wants to play
        s.Front = false;
        st = StudioRules.Next(s, "app:spotify.exe", true, 63000);
        Check(st.Pause && !st.Takeover && s.PausedFor == "app:spotify.exe", "studio: known to keep the speakers, it is paused the moment it is left");

        // the person turns its pause off while it is paused: it plays on, and the rest wait for it
        st = StudioRules.Next(s, "app:spotify.exe", true, 64000);
        s.PauseAllowed = false;
        st = StudioRules.Next(s, "app:spotify.exe", true, 64100);
        Check(st.Resume && st.Takeover && !s.PausedByUs, "studio: its pause turned off while paused, it plays on and the rest wait");

        // left with nothing wanting the speakers: it just plays on in the background
        s = Fl();
        StudioRules.Next(s, null, true, 0);
        s.Front = false;
        st = StudioRules.Next(s, null, true, 100);
        Check(st.Takeover, "studio: just left, it keeps the speakers for a moment");
        st = StudioRules.Next(s, null, true, 5000);
        Check(!st.Takeover && !st.Pause && s.LetsGo == false, "studio: left with nothing else playing, it plays on in the background");

        // can't be paused (an older ASIO4ALL, or the person said no): it keeps the speakers, so the rest keep waiting
        s = Fl(canPause: false);
        StudioRules.Next(s, null, true, 0);
        s.Front = false;
        StudioRules.Next(s, "app:spotify.exe", true, 100);
        st = StudioRules.Next(s, "app:spotify.exe", true, 100 + StudioRules.GraceMs);
        Check(st.Takeover && !st.Pause, "studio: can't be paused, so the rest keep waiting while it has the speakers");
        Check(StudioRules.Tip(s, false, 100 + StudioRules.GraceMs) == "autoClose", "studio: tip to turn on its own Auto close");
        s = Fl();
        s.PauseAllowed = false;
        StudioRules.Next(s, null, true, 0);
        s.Front = false;
        st = StudioRules.Next(s, "app:spotify.exe", true, 100 + StudioRules.GraceMs);
        Check(st.Takeover && !st.Pause, "studio: the person turned its pause off, so it is never pressed");

        // ASIO4ALL's pause keeps the driver open: if it lets go or quits while paused, there's nothing to play on
        s = Fl(front: false);
        StudioRules.Next(s, "site:youtube.com", true, 0);
        Check(s.PausedByUs, "studio: never in front, paused for an on-screen sound");
        s.Holding = false;
        st = StudioRules.Next(s, null, true, 5000);
        Check(!st.Resume && !s.PausedByUs, "studio: it let go while paused, so its pause went with it");

        // Windows' exclusive mode, paused through media controls: it lets go once paused, and waits for its window too
        s = new StudioState { Key = "app:tidal.exe", Holding = true, CanPause = true, PauseKeepsHold = false };
        st = StudioRules.Next(s, "site:youtube.com", true, 0);
        Check(st.Pause, "exclusive: a player holding the speakers in the background is paused for an on-screen sound");
        st = StudioRules.Next(s, "site:youtube.com", true, 500);
        Check(!st.Pause && !st.Takeover && s.PausedByUs, "exclusive: still letting go just after the pause, that is not a play");
        s.Holding = false;
        StudioRules.Next(s, null, true, 1000);
        st = StudioRules.Next(s, null, true, 30000);
        Check(!st.Resume && s.PausedByUs, "exclusive: let go when paused, and stays paused in the background");
        s.Holding = true;
        st = StudioRules.Next(s, "site:youtube.com", true, 31000);
        Check(!st.Pause && st.Takeover && !s.PausedByUs && s.PlayedByPerson, "exclusive: played again in the app itself, it is not paused again");
        st = StudioRules.Next(s, "site:youtube.com", true, 32000);
        Check(!st.Pause && st.Takeover, "exclusive: and stays played while it holds the speakers");
        s.Holding = false;
        StudioRules.Next(s, null, true, 33000);
        s.Holding = true;
        st = StudioRules.Next(s, "site:youtube.com", true, 34000);
        Check(st.Pause && !s.PlayedByPerson, "exclusive: once it let go, the person's play is forgotten");

        // power off: whatever we paused plays on, nothing waits
        s = Fl(front: false);
        StudioRules.Next(s, "site:youtube.com", true, 0);
        st = StudioRules.Next(s, "site:youtube.com", false, 10);
        Check(st.Resume && !st.Takeover && !s.PausedByUs, "studio: power off plays it on and holds nothing");
        s = Fl();
        st = StudioRules.Next(s, "app:spotify.exe", false, 0);
        Check(!st.Takeover, "studio: power off, it never holds the rest");

        // not holding the speakers: an ordinary deck
        s = Fl(holding: false);
        st = StudioRules.Next(s, "app:spotify.exe", true, 0);
        Check(!st.Takeover && !st.Pause && !st.Resume, "studio: not holding the speakers, the rules leave it alone");

        // ASIO4ALL versions and driver kinds
        Check(!StudioRules.Asio4AllCanPause(new Version(2, 19)) && StudioRules.Asio4AllCanPause(new Version(2, 20)) &&
              StudioRules.Asio4AllCanPause(new Version(2, 22, 0)) && !StudioRules.Asio4AllCanPause(null), "studio: ASIO4ALL's pause came in 2.20");
        s = Fl();
        Check(StudioRules.Tip(s, true, 0) == "updateAsio4all", "studio: an ASIO4ALL too old to pause gets the update tip");
        Check(StudioRules.DriverMode("ASIO4ALL v2", "asio4all64.dll") == "exclusive", "driver: ASIO4ALL takes the speakers");
        Check(StudioRules.DriverMode("FL Studio ASIO", "ilwasapi2asio_x64.dll") == "shared", "driver: FL Studio ASIO shares them");
        Check(StudioRules.DriverMode("FlexASIO", "flexasio_x64.dll") == "shared", "driver: FlexASIO shares them");
        Check(StudioRules.DriverMode("Focusrite USB ASIO", "focusriteusbasio_64.dll") == "interface", "driver: an interface's own driver");

        // the takeover is a spotlight on the music app: every other deck waits, Bypass or not, playing or not
        var r = DuckPlanner.Plan(new[] { Item("spotify", true), Item("call", true, exempt: true), Item("fl", false), Item("tab", false) }, true,
                                 new HashSet<string> { "fl" });
        Check(r.Duck["spotify"] && r.Duck["call"] && r.Duck["tab"] && !r.Duck["fl"] && r.DuckedBy["spotify"] == "fl" && r.Leader == "fl",
              "studio: in front with the speakers, every other deck waits for it");
    }
}
