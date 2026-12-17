using System;
using System.Collections.Generic;
using System.Linq;

// Pure logic with no Windows dependencies, so it can be unit-tested on its own (see host/tests).
namespace SoundBoard
{
    internal sealed class PlanItem
    {
        public string Key;
        public bool Active;           // heard recently (attack/hold applied)
        public bool Exempt;           // "never duck": neither ducks nor gets ducked
        public bool Short;            // makes short sounds (chess moves, pings): never pauses anything, only dips what is below
        public bool CurrentlyDucked;  // ducked right now
        public bool MaybePlaying;     // a ducked source we cannot hear (its volume is 0) but whose stream is still running
    }

    internal sealed class PlanResult
    {
        public readonly Dictionary<string, bool> Duck = new Dictionary<string, bool>();
        public readonly Dictionary<string, string> DuckedBy = new Dictionary<string, string>();
        /// <summary>Turned down for a moment (not paused) while a short sound above it sounds: key -> that deck.</summary>
        public readonly Dictionary<string, string> DippedBy = new Dictionary<string, string>();
        public readonly HashSet<string> AssumedActive = new HashSet<string>();
        /// <summary>The source that is currently pushing others down, or null.</summary>
        public string Leader;
        /// <summary>A spotlight is on: only its decks are heard.</summary>
        public bool Spotlit;
    }

    /// <summary>
    /// The rule: walk the rack from the top. The first source that is playing wins; every non-exempt
    /// source below it is ducked. A source that comes back from being ducked while its stream is still
    /// running is treated as playing until it can be measured again, so the ones below it do not pop up
    /// for a moment and then drop again.
    /// A deck that makes short sounds (chess moves, pings) never wins: while one of its sounds plays, the decks below it
    /// that would play are only turned down a little (a dip), and come straight back after.
    /// A spotlight (decks the person tapped) overrides all of that: only the decks in it are heard, every other one is
    /// held, Bypass or not, playing or not, until the spotlight is turned off.
    /// </summary>
    internal static class DuckPlanner
    {
        public static PlanResult Plan(IList<PlanItem> ordered, bool enabled, ICollection<string> spotlight = null)
        {
            var r = new PlanResult();
            if (enabled && spotlight != null && spotlight.Count > 0)
            {
                string lit = ordered.Where(it => spotlight.Contains(it.Key)).Select(it => it.Key).FirstOrDefault();
                if (lit != null)
                {
                    r.Spotlit = true;
                    foreach (var it in ordered)
                    {
                        bool on = spotlight.Contains(it.Key);
                        r.Duck[it.Key] = !on;
                        if (!on) r.DuckedBy[it.Key] = lit;
                    }
                    if (r.DuckedBy.Count > 0) r.Leader = lit;
                    return r;
                }
            }
            string winner = null, dipper = null;
            foreach (var it in ordered)
            {
                if (!enabled || it.Exempt) { r.Duck[it.Key] = false; continue; }
                if (winner != null)
                {
                    r.Duck[it.Key] = true;
                    r.DuckedBy[it.Key] = winner;
                    continue;
                }
                r.Duck[it.Key] = false;
                if (it.Short)
                {
                    if (it.Active && dipper == null) dipper = it.Key;
                    continue;
                }
                if (dipper != null) r.DippedBy[it.Key] = dipper;
                bool active = it.Active;
                if (!active && it.CurrentlyDucked && it.MaybePlaying)
                {
                    active = true;
                    r.AssumedActive.Add(it.Key);
                }
                if (active) winner = it.Key;
            }
            if (winner != null && r.DuckedBy.Count > 0) r.Leader = winner;
            return r;
        }
    }

    /// <summary>Turns a raw "is there signal right now" reading into a steady playing/not-playing state.</summary>
    internal sealed class Activity
    {
        public double LastHeard = double.NegativeInfinity;
        public double RawSince = -1;
        public bool EverHeard;

        /// <param name="attackMs">signal must last this long before it counts (filters clicks)</param>
        /// <param name="holdMs">keeps counting as playing this long after the signal stops (covers gaps)</param>
        public bool Update(double now, bool raw, double attackMs, double holdMs)
        {
            if (raw)
            {
                if (RawSince < 0) RawSince = now;
                if (now - RawSince >= attackMs)
                {
                    LastHeard = now;
                    EverHeard = true;
                }
            }
            else
            {
                RawSince = -1;
            }
            return now - LastHeard < holdMs;
        }

        public void Assume(double now)
        {
            LastHeard = now;
        }
    }

    /// <summary>
    /// Fade timing, which the user chooses. A source's gain runs from 1 (as loud as its owner set it) to 0
    /// (silent); the volume applied is gain², which sounds even. A time is how long a whole fade takes, so
    /// turning back halfway through takes half as long.
    /// </summary>
    /// <summary>How far and how fast a deck is turned down while a short sound above it plays.</summary>
    internal static class Dip
    {
        public const double Gain = 0.55;      // as a fade's gain: the sound is at gain² = 30% (about -10 dB)
        public const double DownMs = 150;     // a whole fade's time, as with Fade: from full to the dip takes a third of it
        public const double UpMs = 700;
        public const double HoldMs = 300;     // the dip stays this long after the short sound ends (covers gaps)
    }

    internal static class Fade
    {
        public const int DefaultOutMs = 300, DefaultInMs = 1000;
        public const int MaxOutMs = 3000, MaxInMs = 5000;

        /// <summary>Moves gain one tick toward target. A time of 0 jumps straight there.</summary>
        public static double Step(double gain, double target, double dtMs, double outMs, double inMs)
        {
            if (gain == target) return gain;
            double ms = gain > target ? outMs : inMs;
            if (ms <= 0) return target;
            double delta = dtMs / ms;
            if (Math.Abs(target - gain) <= delta + 1e-9) return target;
            return gain > target ? gain - delta : gain + delta;
        }

        /// <summary>Keeps a stored or requested time between 0 and max.</summary>
        public static int Clamp(double ms, int max, int fallback)
        {
            if (double.IsNaN(ms) || double.IsInfinity(ms)) return fallback;
            return (int)Math.Round(Math.Max(0, Math.Min(max, ms)));
        }
    }

    /// <summary>What Sound Board is doing to one app that sits below the one playing.</summary>
    internal enum Hold
    {
        None,      // nothing: plays at its own volume (or is fading back up to it)
        Fading,    // turning down, about to be paused
        Pausing,   // asked to pause, waiting to see it stop
        Paused,    // paused by Sound Board; its own volume is already back where it was
        Lowered,   // it can't be paused, so it is turned all the way down instead
        Left,      // it wasn't playing when this started, or someone pressed play on it since: not ours to touch
    }

    internal struct HoldInput
    {
        public bool Duck;          // the planner wants it quiet
        public bool CanPause;      // a media control that can pause it is there
        public bool MediaPlaying;  // ...and says it is playing
        public bool MediaPaused;   // ...and says it is paused
        public double Gain;        // how far its fade has gone: 1 = untouched, 0 = silent
        public double InModeMs;    // how long it has been in its current state
        public double SoundingMs;  // how long it has been making sound without a break; 0 = silent right now
    }

    internal struct HoldStep
    {
        public Hold Mode;
        public double Target;      // where its fade should head: 0 or 1
        public bool Pause, Play;   // send these to its media control
        public bool Restore;       // put its own volume straight back (it is paused, so nobody hears it)
        public bool FromSilence;   // it was paused at full volume: drop to 0 before playing, then fade up

        public static HoldStep To(Hold mode, double target) { return new HoldStep { Mode = mode, Target = target }; }
    }

    /// <summary>
    /// Pause whatever can be paused, turn down whatever can't. An app that is playing when something higher starts
    /// fades out, then gets paused through Windows' media controls, and its volume goes back to where it was. When the
    /// higher one stops it is played again and fades back in. Only what Sound Board paused is ever resumed: an app that
    /// was already quiet, or that someone presses play on in the meantime, is left alone.
    /// </summary>
    internal static class HoldLogic
    {
        public const double PauseTimeoutMs = 2500;  // a pause that hasn't happened by now isn't going to: turn it down instead
        public const double LeakMs = 800;           // "paused" yet still making sound this long: turn it down instead

        public static HoldStep Next(Hold mode, HoldInput i)
        {
            switch (mode)
            {
                case Hold.None:
                    if (!i.Duck) return HoldStep.To(Hold.None, 1);
                    if (i.CanPause && i.MediaPlaying) return HoldStep.To(Hold.Fading, 0);
                    if (i.CanPause && i.SoundingMs <= 0) return HoldStep.To(Hold.Left, 1);   // a player that is quiet: leave it be
                    return HoldStep.To(Hold.Lowered, 0);                                    // no way to pause it

                case Hold.Fading:
                    if (!i.Duck) return HoldStep.To(Hold.None, 1);                           // back up from wherever it got to
                    if (i.MediaPaused) { var left = HoldStep.To(Hold.Left, 1); left.Restore = true; return left; }  // paused by hand on the way down
                    if (!i.CanPause) return HoldStep.To(Hold.Lowered, 0);
                    if (i.Gain <= 0) { var p = HoldStep.To(Hold.Pausing, 0); p.Pause = true; return p; }
                    return HoldStep.To(Hold.Fading, 0);

                case Hold.Pausing:
                    if (!i.Duck) { var back = HoldStep.To(Hold.None, 1); back.Play = true; return back; }   // in case the pause lands late
                    if (i.MediaPaused) { var paused = HoldStep.To(Hold.Paused, 1); paused.Restore = true; return paused; }
                    if (i.InModeMs >= PauseTimeoutMs) return HoldStep.To(Hold.Lowered, 0);
                    return HoldStep.To(Hold.Pausing, 0);

                case Hold.Paused:
                    if (!i.Duck)
                    {
                        var resume = HoldStep.To(Hold.None, 1);
                        if (!i.MediaPlaying) { resume.Play = true; resume.FromSilence = true; }   // a player that went away just ignores it
                        return resume;
                    }
                    if (i.MediaPlaying) return HoldStep.To(Hold.Left, 1);                    // someone pressed play: theirs now
                    if (i.SoundingMs >= LeakMs) return HoldStep.To(Hold.Lowered, 0);         // says paused, still plays
                    return HoldStep.To(Hold.Paused, 1);

                case Hold.Lowered:
                    return !i.Duck ? HoldStep.To(Hold.None, 1) : HoldStep.To(Hold.Lowered, 0);

                default: // Left
                    return !i.Duck ? HoldStep.To(Hold.None, 1) : HoldStep.To(Hold.Left, 1);
            }
        }

        /// <summary>Whether a held app should be counted as playing once it is let go (so the ones below it stay down).</summary>
        public static bool WillPlayWhenReleased(Hold mode, bool streamRunning)
        {
            switch (mode)
            {
                case Hold.Fading:
                case Hold.Pausing:
                case Hold.Paused:
                    return true;
                case Hold.Lowered:
                    return streamRunning;
                default:
                    return false;
            }
        }
    }

    /// <summary>Matches a Windows media session (by the app id Windows gives it) to an app in the rack.</summary>
    internal static class MediaMatch
    {
        /// <param name="appId">the session's app id: "Spotify.exe", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", ...</param>
        /// <param name="resolvedExe">the exe that app id was traced to, or null when it couldn't be</param>
        /// <param name="exe">the rack app's exe, such as "spotify.exe"</param>
        public static bool Matches(string appId, string resolvedExe, string exe)
        {
            if (string.IsNullOrEmpty(exe) || string.IsNullOrEmpty(appId)) return false;
            if (!string.IsNullOrEmpty(resolvedExe)) return string.Equals(resolvedExe, exe, StringComparison.OrdinalIgnoreCase);
            string stem = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe.Substring(0, exe.Length - 4) : exe;
            if (stem.Length < 4) return false;                       // too short to tell apart safely
            return appId.IndexOf(stem, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>The exe an app id names outright, such as "Spotify.exe", or null.</summary>
        public static string ExeIn(string appId)
        {
            if (string.IsNullOrEmpty(appId) || !appId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            int slash = Math.Max(appId.LastIndexOf('\\'), appId.LastIndexOf('/'));
            return appId.Substring(slash + 1).ToLowerInvariant();
        }
    }

    /// <summary>Volume levels the user sets: 0..1, kept to two decimals.</summary>
    internal static class Level
    {
        public static double Clamp(double v, double fallback)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return fallback;
            return Math.Round(Math.Max(0, Math.Min(1, v)), 2);
        }
    }

    internal static class Keys
    {
        public static string ForApp(string exe) { return "app:" + (exe ?? "").ToLowerInvariant(); }

        /// <summary>A site's place in the rack ("site:youtube.com"). Never a row of its own: each of its tabs is one,
        /// and this marks where the site's next new tab goes (see <see cref="PlaceTab"/>).</summary>
        public static string ForSite(string host) { return "site:" + host; }

        /// <summary>A key as the log may name it: an app or a tab as it is, a site never by its name.</summary>
        public static string ForLog(string key)
        {
            return key != null && key.StartsWith("site:", StringComparison.Ordinal) ? "a site" : key;
        }

        /// <summary>One browser tab's row: "tab:Opera GX#123". A tab keeps its id for as long as the browser runs.</summary>
        public static string ForTab(string browser, int tabId)
        {
            return "tab:" + (string.IsNullOrEmpty(browser) ? "Browser" : browser) + "#" + tabId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public static bool IsTab(string key) { return key != null && key.StartsWith("tab:", StringComparison.Ordinal); }

        /// <summary>The browser a tab's key names ("Opera GX" for "tab:Opera GX#123"), or null.</summary>
        public static string TabBrowser(string key)
        {
            if (!IsTab(key)) return null;
            int hash = key.LastIndexOf('#');
            return hash > 4 ? key.Substring(4, hash - 4) : null;
        }

        /// <summary>
        /// Where a tab seen for the first time lands: right below its site's marker, which sits just above the site's
        /// other tabs, so the newest tab of a site goes on top of them and pauses them while it plays. A site never seen
        /// before gets its marker where any new source goes (<see cref="InsertIndex"/>). True when the site was new.
        /// </summary>
        public static bool PlaceTab(List<string> order, string siteKey, string tabKey, bool music)
        {
            if (order.Contains(tabKey)) return false;
            bool newSite = !order.Contains(siteKey);
            if (newSite) order.Insert(InsertIndex(order, music), siteKey);
            order.Insert(order.IndexOf(siteKey) + 1, tabKey);
            return newSite;
        }

        /// <summary>
        /// Moves a site's marker to just above the highest of its tabs, so the site's next tab goes where its tabs were
        /// last put. Only for the sites whose highest tab is in moved (the rows the person just moved), or every site when
        /// moved is null: a marker left behind by a tab that closed stays where the person had put that site.
        /// siteOf gives an open tab's site key (null for anything else). True when a marker moved.
        /// </summary>
        public static bool SettleAnchors(List<string> order, Func<string, string> siteOf, ICollection<string> moved = null)
        {
            var highest = new Dictionary<string, string>();          // site -> its highest tab
            foreach (var k in order)
            {
                if (!IsTab(k)) continue;
                string site = siteOf(k);
                if (site != null && !highest.ContainsKey(site)) highest[site] = k;
            }
            bool changed = false;
            foreach (var kv in highest)
            {
                if (moved != null && !moved.Contains(kv.Value)) continue;
                int anchor = order.IndexOf(kv.Key);
                int tab = order.IndexOf(kv.Value);
                if (anchor >= 0 && anchor == tab - 1) continue;
                if (anchor >= 0)
                {
                    order.RemoveAt(anchor);
                    if (anchor < tab) tab--;
                }
                order.Insert(tab, kv.Key);
                changed = true;
            }
            return changed;
        }

        /// <summary>
        /// Play was pressed on this deck in the widget. When a deck above it is playing (so the one pressed would only be
        /// held again), or it is held right now, it takes the top of the rack: the person wants this one now. A deck with
        /// nothing playing above it stays where it is, so playing music at the bottom never puts it above the reels.
        /// </summary>
        public static bool ShouldPromote(IList<PlanItem> ordered, string key)
        {
            foreach (var it in ordered)
            {
                if (it.Key == key) return it.CurrentlyDucked;
                if (it.Active && !it.Exempt) return true;
            }
            return false;
        }

        /// <summary>Moves a deck to the very top of the rack. True when it moved.</summary>
        public static bool Promote(List<string> order, string key)
        {
            int at = order.IndexOf(key);
            if (at == 0) return false;
            if (at > 0) order.RemoveAt(at);
            order.Insert(0, key);
            return true;
        }

        /// <summary>Drops the tabs of one browser that it doesn't list any more (closed, or quiet for a long time).</summary>
        public static int DropGoneTabs(List<string> keys, string browser, ICollection<string> open)
        {
            return keys.RemoveAll(k => IsTab(k) && TabBrowser(k) == browser && !open.Contains(k));
        }

        /// <summary>Host used to group tabs: lower-case, without www./m./mobile. so www.instagram.com and instagram.com are one source.</summary>
        public static string HostOf(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return null;
            if (u.Scheme == "file") return "local-file";
            if (u.Scheme != "http" && u.Scheme != "https") return u.Scheme;
            string h = u.Host.ToLowerInvariant();
            foreach (var prefix in new[] { "www.", "m.", "mobile." })
                if (h.StartsWith(prefix) && h.Length > prefix.Length + 3) { h = h.Substring(prefix.Length); break; }
            return h;
        }

        private static readonly HashSet<string> MusicApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "spotify.exe", "applemusic.exe", "itunes.exe", "foobar2000.exe", "aimp.exe", "musicbee.exe", "winamp.exe",
            "tidal.exe", "deezer.exe", "amazon music.exe", "amazonmusic.exe", "youtube music.exe", "ytmdesktop.exe",
            "youtube-music.exe", "cider.exe", "dopamine.exe", "mediamonkey.exe", "jiosaavn.exe", "soundcloud.exe",
            "pandora.exe", "tidalplayer.exe", "qobuz.exe", "plexamp.exe", "nuclear.exe", "audacious.exe"
        };

        private static readonly string[] MusicHosts =
        {
            "open.spotify.com", "music.youtube.com", "soundcloud.com", "music.apple.com", "deezer.com", "listen.tidal.com",
            "tidal.com", "pandora.com", "music.amazon.com", "music.amazon.in", "music.amazon.co.uk", "jiosaavn.com",
            "gaana.com", "wynk.in", "audible.com", "audible.in", "lofi.cafe", "radio.garden", "bandcamp.com",
            "mixcloud.com", "qobuz.com", "anghami.com", "napster.com", "iheart.com", "tunein.com"
        };

        public static bool IsMusicApp(string exe) { return exe != null && MusicApps.Contains(exe); }

        public static bool IsMusicSite(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            return MusicHosts.Any(m => host == m || host.EndsWith("." + m));
        }

        /// <summary>
        /// Where a never-seen source lands: background music goes to the bottom so everything else can talk
        /// over it; anything else goes to the top. The user can drag it anywhere afterwards.
        /// </summary>
        public static int InsertIndex(IList<string> order, bool music)
        {
            return music ? order.Count : 0;
        }

        /// <summary>Applies a new order for the visible sources while keeping hidden sources in their old slots.</summary>
        public static List<string> MergeOrder(IList<string> fullOrder, IList<string> visibleNewOrder)
        {
            var visible = new HashSet<string>(visibleNewOrder);
            var result = new List<string>(fullOrder.Count + visibleNewOrder.Count);
            var queue = new Queue<string>(visibleNewOrder);
            foreach (var k in fullOrder)
            {
                if (visible.Contains(k)) { if (queue.Count > 0) result.Add(queue.Dequeue()); }
                else result.Add(k);
            }
            while (queue.Count > 0) result.Add(queue.Dequeue());   // keys the full order did not know yet
            return result.Distinct().ToList();
        }
    }

    internal enum BurstEvent { None, Blip, Long }

    /// <summary>
    /// Tells a deck that only makes short sounds (chess moves, pings) from one that plays on (music, a video, a call), by
    /// how long each burst of its sound lasts on the meter. A burst made while the deck was held (paused or turned down
    /// by Sound Board), or that can't be told apart from another tab's, says nothing either way.
    /// </summary>
    internal sealed class Bursts
    {
        public const double MergeMs = 600;            // quiet shorter than this is part of the same burst (between words, notes)
        public const double BlipMs = 1500;            // a burst this short is a short sound
        public const double LongMs = 4000;            // one this long is not: music, a video, someone talking
        public const double CountMs = 15 * 60000;     // short sounds further apart than this start the count again
        public const double SoonMs = 60000;           // after a short sound, the next sound plays along for this long

        public double OnSince = -1;                   // the burst going on now started then; -1: quiet
        public int Blips;                             // short bursts in a row
        public double LastBlip = double.NegativeInfinity;
        private double _offSince = -1;
        private bool _long, _unsure;

        public BurstEvent Update(double now, bool sound, bool unsure)
        {
            if (OnSince >= 0 && unsure) _unsure = true;
            if (sound)
            {
                _offSince = -1;
                if (OnSince < 0) { OnSince = now; _long = false; _unsure = unsure; }
                if (!_long && !_unsure && now - OnSince >= LongMs)
                {
                    _long = true;
                    Blips = 0;
                    return BurstEvent.Long;
                }
                return BurstEvent.None;
            }
            if (OnSince < 0) return BurstEvent.None;
            if (_offSince < 0) _offSince = now;
            if (now - _offSince < MergeMs) return BurstEvent.None;
            double length = _offSince - OnSince;
            OnSince = -1;
            _offSince = -1;
            if (_unsure) return BurstEvent.None;
            if (_long || length > BlipMs) { Blips = 0; return BurstEvent.None; }
            if (now - LastBlip > CountMs) Blips = 0;
            Blips++;
            LastBlip = now;
            return BurstEvent.Blip;
        }

        /// <summary>Quiet, or sounding no longer than a short sound could (or than can be told): it may play along now.</summary>
        public bool Young(double now) { return OnSince < 0 || _unsure || now - OnSince < LongMs; }

        /// <summary>Made a short sound a moment ago: its next one plays along already, before it is known for sure.</summary>
        public bool JustBlipped(double now) { return Blips >= 1 && now - LastBlip < SoonMs; }

        public void Forget() { Blips = 0; LastBlip = double.NegativeInfinity; }
    }

    /// <summary>
    /// Rack templates: ready orders of the kinds of deck, highest first. "newest" is none: a new deck goes on top and
    /// music to the bottom, as before. With one, a new deck goes on top of its kind, and picking one sorts the rack.
    /// Short sounds go just above music in both, so a chess move dips the music under it instead of being held by it.
    /// </summary>
    internal static class Racks
    {
        public const string Newest = "newest", ReelsFirst = "reels", VideosFirst = "videos", Own = "own";
        public static readonly string[] Kinds = { "call", "reel", "video", "show", "other", "short", "music" };
        private static readonly string[] Reels = { "call", "reel", "video", "show", "other", "short", "music" };
        private static readonly string[] Videos = { "call", "video", "reel", "show", "other", "short", "music" };

        public static bool Known(string rack) { return rack == Newest || rack == ReelsFirst || rack == VideosFirst || rack == Own; }

        /// <summary>The kinds in the template's order, or null for "newest".</summary>
        public static IList<string> OrderOf(string rack, IEnumerable<string> own)
        {
            if (rack == ReelsFirst) return Reels;
            if (rack == VideosFirst) return Videos;
            if (rack == Own) return Complete(own);
            return null;
        }

        /// <summary>Every kind once: the person's order, with any it lacks put back where "Reels first" has them.</summary>
        public static List<string> Complete(IEnumerable<string> own)
        {
            var list = (own ?? Enumerable.Empty<string>()).Where(k => Kinds.Contains(k)).Distinct().ToList();
            for (int i = 0; i < Reels.Length; i++)
            {
                if (list.Contains(Reels[i])) continue;
                int at = 0;   // after the kind that comes before it in "Reels first", if the list has it
                for (int j = i - 1; j >= 0; j--) { int p = list.IndexOf(Reels[j]); if (p >= 0) { at = p + 1; break; } }
                list.Insert(at, Reels[i]);
            }
            return list;
        }

        private static readonly string[] CallApps = { "discord.exe", "ms-teams.exe", "teams.exe", "zoom.exe", "skype.exe", "slack.exe" };
        private static readonly string[] VideoApps = { "vlc.exe", "mpc-hc64.exe", "mpc-hc.exe", "mpc-be64.exe", "potplayermini64.exe", "potplayermini.exe", "mpv.exe", "wmplayer.exe", "video.ui.exe", "microsoft.media.player.exe", "stremio.exe" };
        private static readonly string[] CallHosts = { "meet.google.com", "teams.microsoft.com", "teams.live.com", "zoom.us", "app.zoom.us", "discord.com" };
        private static readonly string[] ShowHosts = { "netflix.com", "primevideo.com", "hotstar.com", "jiohotstar.com", "jiocinema.com", "sonyliv.com", "zee5.com", "disneyplus.com", "crunchyroll.com", "hulu.com", "max.com", "tv.apple.com" };
        private static readonly string[] VideoHosts = { "youtube.com", "twitch.tv", "kick.com", "vimeo.com", "dailymotion.com", "coursera.org", "udemy.com", "rumble.com" };
        private static readonly string[] ReelHosts = { "tiktok.com", "instagram.com", "facebook.com", "snapchat.com" };

        private static bool On(string host, string[] hosts) { return host != null && hosts.Any(h => host == h || host.EndsWith("." + h)); }

        /// <summary>What kind of deck this is, from its app or from its tab's address (as the widget names them).</summary>
        public static string KindOf(string exe, string host, string url, bool music)
        {
            if (host == null)
            {
                string e = (exe ?? "").ToLowerInvariant();
                if (CallApps.Contains(e)) return "call";
                if (music) return "music";
                if (VideoApps.Contains(e)) return "video";
                return "other";
            }
            string path = "";
            Uri u;
            if (url != null && Uri.TryCreate(url, UriKind.Absolute, out u)) path = u.AbsolutePath.ToLowerInvariant();
            if (On(host, new[] { "spotify.com" }) && path.StartsWith("/episode/")) return "show";
            if (music) return "music";
            if (On(host, CallHosts)) return "call";
            if (On(host, ShowHosts)) return "show";
            if (On(host, new[] { "youtube.com" })) return path.StartsWith("/shorts/") ? "reel" : "video";
            if (On(host, new[] { "instagram.com" }))
            {
                if (path.Contains("/live")) return "video";
                if (path.StartsWith("/direct/")) return "other";
                return "reel";      // reels, stories, and the feed's videos
            }
            if (On(host, new[] { "facebook.com" })) return path.StartsWith("/watch") || path.Contains("/videos/") ? "video" : "reel";
            if (On(host, new[] { "x.com", "twitter.com" })) return path.Contains("/status/") ? "video" : "other";
            if (On(host, ReelHosts)) return "reel";
            if (On(host, VideoHosts)) return "video";
            return "other";
        }

        private static int Rank(IList<string> kinds, string kind) { int i = kinds.IndexOf(kind); return i < 0 ? kinds.Count : i; }

        /// <summary>Sorts the decks here now (here) by kind, each kind keeping its own order; the other keys keep their slots.</summary>
        public static List<string> Sort(IList<string> order, ICollection<string> here, Func<string, string> kindOf, IList<string> kinds)
        {
            var shown = order.Where(here.Contains).ToList();
            var sorted = shown.Select((k, i) => new { k, i, r = Rank(kinds, kindOf(k)) }).OrderBy(x => x.r).ThenBy(x => x.i).Select(x => x.k).ToList();
            return Keys.MergeOrder(order, sorted);
        }

        /// <summary>Where a new deck of this kind goes: on top of the first deck here of its kind or a lower one.</summary>
        public static int InsertIndex(IList<string> order, Func<string, bool> here, Func<string, string> kindOf, IList<string> kinds, string kind)
        {
            int rank = Rank(kinds, kind);
            for (int i = 0; i < order.Count; i++)
                if (here(order[i]) && Rank(kinds, kindOf(order[i])) >= rank) return i;
            return order.Count;
        }
    }
}
