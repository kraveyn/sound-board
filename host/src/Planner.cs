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
        public bool CurrentlyDucked;  // ducked right now
        public bool MaybePlaying;     // a ducked source we cannot hear (its volume is 0) but whose stream is still running
    }

    internal sealed class PlanResult
    {
        public readonly Dictionary<string, bool> Duck = new Dictionary<string, bool>();
        public readonly Dictionary<string, string> DuckedBy = new Dictionary<string, string>();
        public readonly HashSet<string> AssumedActive = new HashSet<string>();
        /// <summary>The source that is currently pushing others down, or null.</summary>
        public string Leader;
    }

    /// <summary>
    /// The rule: walk the rack from the top. The first source that is playing wins; every non-exempt
    /// source below it is ducked. A source that comes back from being ducked while its stream is still
    /// running is treated as playing until it can be measured again, so the ones below it do not pop up
    /// for a moment and then drop again.
    /// </summary>
    internal static class DuckPlanner
    {
        public static PlanResult Plan(IList<PlanItem> ordered, bool enabled)
        {
            var r = new PlanResult();
            string winner = null;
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

    internal static class Keys
    {
        public static string ForApp(string exe) { return "app:" + (exe ?? "").ToLowerInvariant(); }
        public static string ForSite(string host) { return "site:" + host; }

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
}
