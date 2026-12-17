using System;

// Pure logic with no Windows dependencies, so it can be unit-tested on its own (see host/tests).
namespace SoundBoard
{
    /// <summary>
    /// One app that takes the speakers for itself: a music app on ASIO4ALL, or any app in Windows' exclusive mode.
    /// While it holds them nothing else can be heard, and Sound Board can't turn it down. What the rules know about it.
    /// </summary>
    internal sealed class StudioState
    {
        public string Key;
        public bool Holding;          // has the speakers right now
        public bool Front;            // its window is the one in use (Sound Board's own widget doesn't count as leaving it)
        public bool CanPause;         // there is a pause Sound Board can press: ASIO4ALL's own (2.20+), or Windows' media controls
        public bool PauseAllowed = true;
        public bool PauseKeepsHold;   // its pause leaves it holding the speakers (ASIO4ALL: the driver stays open, only paused)
        public bool PausedByUs;       // paused so that a sound on screen can be heard; plays on when you go back to its window
        public string PausedFor;      // the deck it was paused for
        public bool? LetsGo;          // lets go of the speakers by itself when its window is left (FL Studio's Auto close)
        public bool PlayedByPerson;   // paused by us, then played again in the app itself: not paused again while it holds

        // bookkeeping for the rules
        public double LeftAt = double.NegativeInfinity;      // when its window stopped being the one in use
        public bool HeldWhenLeft;
        public double FrontSince = double.NegativeInfinity;  // since when its window is the one in use
        public double PausedAt = double.NegativeInfinity;    // when Sound Board pressed its pause
        public bool WasFront;
    }

    internal struct StudioStep
    {
        public bool Takeover;   // it has the speakers and keeps them: every other deck is held, as in a spotlight on it
        public bool Pause;      // press its pause now
        public bool Resume;     // press its pause again (or play) now: it plays on
    }

    /// <summary>
    /// The person's rule for music apps: while one is the window in use, it wins and everything else goes quiet. Once it
    /// is left, what is on the screen wins. An app that lets go of the speakers by itself when left (FL Studio) is just
    /// followed. One that keeps them is paused when another deck wants to play, through a pause Sound Board can press,
    /// and stays paused until you go back to its window: playing it on by itself in the background would take the
    /// speakers from under the browser or player that was just heard (a browser that loses them mid-stream gives up,
    /// as in YouTube's "Audio renderer error"). One that keeps them and can't be paused keeps the rest held, since
    /// nothing else could be heard anyway.
    /// </summary>
    internal static class StudioRules
    {
        /// <summary>After its window is left: the time it has to let go by itself before Sound Board steps in.</summary>
        public const double GraceMs = 1500;
        /// <summary>Back in its window after Sound Board paused it: the rest are held at once, and it plays on once its
        /// window has stayed in use this long (a quick Alt+Tab past it takes nothing, and the rest are paused first).</summary>
        public const double ResumeFrontMs = 500;
        /// <summary>Paused through media controls, it has this long to let go; holding the speakers again after that
        /// means the person played it themselves.</summary>
        public const double PlayedBackMs = 3000;

        /// <param name="wanting">the first other deck, top of the rack first, that wants to play (or null)</param>
        public static StudioStep Next(StudioState s, string wanting, bool enabled, double now)
        {
            var r = new StudioStep();

            // its window: the moment it is left, and whether it let go of the speakers by itself in time
            if (s.Front) { if (!s.WasFront) s.FrontSince = now; s.WasFront = true; s.LeftAt = double.NegativeInfinity; }
            else if (s.WasFront) { s.WasFront = false; s.LeftAt = now; s.HeldWhenLeft = s.Holding && !s.PausedByUs; }
            bool inGrace = now - s.LeftAt < GraceMs;
            if (s.HeldWhenLeft && !s.Front)
            {
                if (!s.Holding && inGrace) { s.LetsGo = true; s.HeldWhenLeft = false; }
                else if (!inGrace) { s.LetsGo = !s.Holding; s.HeldWhenLeft = false; }
            }

            if (!s.Holding || s.Front) s.PlayedByPerson = false;

            if (!enabled)
            {
                if (s.PausedByUs) { r.Resume = true; Clear(s); }
                return r;
            }

            if (s.PausedByUs)
            {
                if (!s.Holding && s.PauseKeepsHold) { Clear(s); return r; }   // it let go or quit: its pause went with it
                if (s.Holding && !s.PauseKeepsHold && now - s.PausedAt >= PlayedBackMs) { Clear(s); s.PlayedByPerson = true; }   // played again in the app
                else if (!s.PauseAllowed) { r.Resume = true; Clear(s); }      // the person turned its pause off: it plays on
                else if (s.Front)
                {
                    r.Takeover = true;                                        // back in its window: the rest wait first,
                    if (now - s.FrontSince >= ResumeFrontMs) { r.Resume = true; Clear(s); }   // then it plays on
                    return r;
                }
                else
                {
                    if (wanting != null) s.PausedFor = wanting;               // left in the background: stays paused
                    return r;
                }
            }

            if (!s.Holding) return r;
            bool pausable = s.CanPause && s.PauseAllowed && !s.PlayedByPerson;
            // once it is known to keep the speakers, there's no need to wait and see whether it lets go
            if (s.Front || (inGrace && s.LetsGo != false) || !pausable) { r.Takeover = true; return r; }
            if (wanting != null)
            {
                r.Pause = true;
                s.PausedByUs = true;
                s.PausedFor = wanting;
                s.PausedAt = now;
            }
            return r;
        }

        private static void Clear(StudioState s)
        {
            s.PausedByUs = false;
            s.PausedFor = null;
            s.PausedAt = double.NegativeInfinity;
        }

        /// <summary>The fix to show on its deck, if any: "autoClose" (it keeps the speakers once left, and can't be
        /// paused) or "updateAsio4all" (an ASIO4ALL too old to have a pause).</summary>
        public static string Tip(StudioState s, bool asio4allTooOld, double now)
        {
            if (!s.Holding) return null;
            if (asio4allTooOld) return "updateAsio4all";
            bool pausable = s.CanPause && s.PauseAllowed;
            if (!s.Front && !pausable && now - s.LeftAt >= GraceMs && s.LetsGo == false) return "autoClose";
            return null;
        }

        /// <summary>How an ASIO driver reaches the speakers, by its name and dll. exclusive: takes them for itself
        /// (ASIO4ALL). shared: goes through Windows' mixer like any app (FL Studio ASIO, FlexASIO). interface: an audio
        /// interface's own driver, which lets Windows play alongside it.</summary>
        public static string DriverMode(string name, string file)
        {
            string n = (name ?? "").ToLowerInvariant(), f = (file ?? "").ToLowerInvariant();
            if (n.Contains("asio4all") || f.StartsWith("asio4all", StringComparison.Ordinal)) return "exclusive";
            if (n.Contains("fl studio asio") || f.StartsWith("ilwasapi2asio", StringComparison.Ordinal) ||
                n.Contains("flexasio") || f.StartsWith("flexasio", StringComparison.Ordinal)) return "shared";
            return "interface";
        }

        /// <summary>ASIO4ALL got its tray pause in 2.20.</summary>
        public static bool Asio4AllCanPause(Version v) { return v != null && v >= new Version(2, 20); }
    }
}
