using System;
using System.Collections.Generic;
using System.Linq;

namespace SoundBoard
{
    /// <summary>What Sound Board is doing to one browser tab. Used with connectors that speak protocol 2 (0.4 and
    /// later): the app decides every step, and the connector in the browser only carries the steps out.</summary>
    internal enum TabMode
    {
        None,      // untouched
        Fading,    // the page is turning its own players down, to pause them once they are silent
        Paused,    // what was playing in it is paused by Sound Board (the tab is muted as well if sound kept coming)
        Muted,     // nothing in it could be paused, so the whole tab is muted instead
        Left,      // it wasn't playing, the user muted it, or someone pressed play since: not ours to touch
    }

    internal sealed class TabHold
    {
        public TabMode Mode;
        public double ModeAt;                                   // when it got to Mode
        public double FadeUntil;                                // Fading: when the page's own fade reaches silence
        public double CheckedAt = double.NegativeInfinity;      // Paused: when we last asked the page what it is doing
        public string Waiting;                                  // the request still out: hold | pause | reset | check | mute | release | dip | undip; null = none
        public int WaitingId;
        public double SentAt;
        public string FollowUp;                                 // a request the last answer calls for: reset | mute
        public bool Dipped;                                     // the page is turned down a little for a short sound above it
    }

    /// <summary>What is known about one tab right now.</summary>
    internal struct TabView
    {
        public bool Duck;          // the planner wants it quiet
        public bool Dip;           // the planner wants it a little quieter for now (a short sound above it plays)
        public bool CanDip;        // the connector can turn a page down part of the way (0.7 and later)
        public bool Audible;       // the browser says the tab makes sound (this trails the sound by a couple of seconds)
        public bool Muted, MutedByUs;
        public bool CanPage;       // the connector may reach into pages (the person allowed it site access)
        public double Now, FadeOutMs, FadeInMs;
    }

    /// <summary>The connector's answer to one request: the first step's result (added up over the tab's frames) and the
    /// tab's state after all the steps ran.</summary>
    internal struct TabAnswer
    {
        public bool Reached;       // the page side answered in at least one frame
        public int Playing, Paused;
        public double Wait;        // how long the fade it started takes
        public bool AnyHeld;       // a frame that is still paused by Sound Board
        public bool AnyFree;       // a frame that plays on its own (someone pressed play)
        public bool TabKnown, Audible, Muted, MutedByUs;
    }

    /// <summary>Steps for the connector to run in order on one tab, such as ["release", 1000] then ["unmute"].</summary>
    internal sealed class TabSteps
    {
        public string Kind;
        public List<object[]> Steps;
    }

    internal static class TabLogic
    {
        private const int MaxIconChars = 60000;

        /// <summary>
        /// A tab's icon as the widget may show it: only a data: image (PNG, ICO, GIF, JPEG, WebP, BMP or SVG) that the
        /// connector made in the browser. A site's address is dropped, so the widget never fetches anything from a site.
        /// </summary>
        public static string DataIcon(string url)
        {
            if (string.IsNullOrEmpty(url) || url.Length > MaxIconChars) return "";
            string[] types = { "png", "x-icon", "vnd.microsoft.icon", "gif", "jpeg", "webp", "bmp", "svg+xml" };
            foreach (string t in types)
            {
                string head = "data:image/" + t + ";base64,";
                if (!url.StartsWith(head, StringComparison.Ordinal)) continue;
                for (int i = head.Length; i < url.Length; i++)
                {
                    char c = url[i];
                    bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '+' || c == '/' || c == '=';
                    if (!ok) return "";
                }
                return url.Length > head.Length ? url : "";
            }
            return "";
        }
    }

    /// <summary>
    /// Pause a tab where we can, mute it where we can't. A tab that plays when something higher starts has its own
    /// players faded out inside the page and then paused (through the site's own media controls where it has them, so
    /// its player stays in step). When the higher one stops it is played again and fades back in. Sound the page can't
    /// pause (some games and web players) gets the tab muted. Only what Sound Board paused is ever played again: a tab
    /// that was quiet, or that someone presses play on in the meantime, is left alone.
    /// </summary>
    internal static class TabHoldLogic
    {
        public const double SettleMs = 2600;        // the browser's "makes sound" flag trails the sound itself by about this much
        public const double CheckEveryMs = 1500;    // paused yet still "audible": ask the page this often
        public const double AnswerTimeoutMs = 4000; // no answer by then (the tab closed, the browser was busy): decide again
        public const double UnmutedGraceMs = 1500;  // a tab we muted that shows up unmuted after this long was unmuted by hand
        public const double StaleMuteMs = 3000;     // muted by us, yet nothing here holds it for this long: left over, undo it

        public static TabSteps Next(TabHold h, TabView v)
        {
            if (h.Waiting != null)
            {
                if (v.Now - h.SentAt < AnswerTimeoutMs) return null;
                h.Waiting = null;
            }
            if (h.FollowUp != null)
            {
                string f = h.FollowUp;
                h.FollowUp = null;
                if (v.Duck) return Ask(h, v, f, Steps(new object[] { f == "reset" ? "reset" : "mute" }));
                // let go before it ran: what to do now depends only on the mode below
            }

            switch (h.Mode)
            {
                case TabMode.None:
                    if (!v.Duck)
                    {
                        // muted by us, yet nothing holds it (an earlier run ended without letting go): unmute it
                        if (v.MutedByUs && v.Now - h.ModeAt >= StaleMuteMs) return Ask(h, v, "release", Steps(new object[] { "unmute" }));
                        // a short sound above it: turn the page down part of the way, and back up after (it never pauses)
                        bool dip = v.Dip && v.CanDip && v.CanPage && !v.Muted;
                        if (dip && !h.Dipped) return Ask(h, v, "dip", Steps(new object[] { "dip", Dip.Gain, Dip.DownMs }));
                        if (!dip && h.Dipped) return Ask(h, v, "undip", Steps(new object[] { "release", Dip.UpMs }));
                        return null;
                    }
                    h.Dipped = false;   // the hold fades it on down from the dip, and letting go brings it all the way back
                    if (v.Muted && !v.MutedByUs) { To(h, TabMode.Left, v.Now); return null; }   // muted by the user: quiet, and theirs
                    if (v.MutedByUs) { To(h, TabMode.Muted, v.Now); return null; }             // still muted from an earlier run
                    if (!v.CanPage)
                    {
                        // no way into the page: mute the tab if it makes sound
                        if (v.Audible) return Ask(h, v, "mute", Steps(new object[] { "mute" }));
                        To(h, TabMode.Left, v.Now);
                        return null;
                    }
                    return Ask(h, v, "hold", Steps(new object[] { "hold", v.FadeOutMs }));

                case TabMode.Fading:
                    if (!v.Duck) return Release(h, v);                           // back up from wherever the fade got to
                    if (v.Now >= h.FadeUntil) return Ask(h, v, "pause", Steps(new object[] { "pause" }));
                    return null;

                case TabMode.Paused:
                    if (!v.Duck) return Release(h, v);
                    // paused, yet the tab still makes sound once the flag had time to settle: ask the page what is going on
                    if (v.Audible && !v.Muted && v.Now - h.ModeAt >= SettleMs && v.Now - h.CheckedAt >= CheckEveryMs)
                    {
                        h.CheckedAt = v.Now;
                        return Ask(h, v, "check", Steps(new object[] { "state" }));
                    }
                    return null;

                case TabMode.Muted:
                    if (!v.Duck)
                    {
                        if (!v.MutedByUs) { To(h, TabMode.None, v.Now); return null; }
                        // the page starts from silence and fades up as the tab is heard again
                        return Ask(h, v, "release", v.CanPage
                            ? Steps(new object[] { "rise", v.FadeInMs }, new object[] { "unmute" })
                            : Steps(new object[] { "unmute" }));
                    }
                    if (!v.Muted && v.Now - h.ModeAt >= UnmutedGraceMs) To(h, TabMode.Left, v.Now);   // unmuted by hand: theirs now
                    return null;

                default: // Left
                    if (!v.Duck) To(h, TabMode.None, v.Now);
                    return null;
            }
        }

        /// <summary>Reads the answer to the request that was out.</summary>
        public static void Answer(TabHold h, TabAnswer a, double now)
        {
            string what = h.Waiting;
            h.Waiting = null;
            switch (what)
            {
                case "hold":
                    if (a.Reached && a.AnyHeld) { To(h, TabMode.Paused, now); return; }    // the page still holds it from before
                    if (!a.Reached || a.Playing == 0)
                    {
                        // nothing in the page to pause: if the tab still makes sound (a game, a web player), mute it; if not, leave it be
                        if (a.Audible && !a.Muted) h.FollowUp = "mute";
                        else To(h, TabMode.Left, now);
                        return;
                    }
                    To(h, TabMode.Fading, now);
                    h.FadeUntil = now + Math.Max(0, a.Wait) + 30;
                    return;
                case "pause":
                    if (a.Reached && a.Paused > 0) { To(h, TabMode.Paused, now); return; }
                    h.FollowUp = "reset";                    // it went quiet by itself on the way down: give the page its volume back
                    return;
                case "reset":
                    if (a.Audible && !a.Muted) { To(h, TabMode.None, now); h.FollowUp = "mute"; }
                    else To(h, TabMode.Left, now);
                    return;
                case "check":
                    if (a.Reached && a.Playing > 0 && a.AnyFree) To(h, TabMode.Left, now);       // someone pressed play: theirs now
                    else if (a.Audible && !a.Muted) h.FollowUp = "mute";                      // sound the page can't pause: mute the tab too
                    return;
                case "mute":
                    if (h.Mode == TabMode.Paused) return;    // paused and muted: still counts as paused
                    To(h, a.TabKnown && !a.Muted ? TabMode.Left : TabMode.Muted, now);
                    return;
                case "release":
                    To(h, TabMode.None, now);
                    return;
                case "dip":
                    h.Dipped = true;     // even unanswered: letting go of it later does no harm
                    return;
                case "undip":
                    h.Dipped = false;
                    return;
            }
        }

        /// <summary>What the rack shows for a tab, and what the connector's older snapshots called it.</summary>
        public static string Name(TabMode mode)
        {
            switch (mode)
            {
                case TabMode.Fading: return "fading";
                case TabMode.Paused: return "paused";
                case TabMode.Muted: return "muted";
                case TabMode.Left: return "left";
                default: return null;
            }
        }

        private static TabSteps Release(TabHold h, TabView v)
        {
            var steps = new List<object[]>();
            if (v.CanPage) steps.Add(new object[] { "release", v.FadeInMs });     // plays what the page paused (if anything) and fades it up
            if (v.MutedByUs) steps.Add(new object[] { "unmute" });
            if (steps.Count == 0) { To(h, TabMode.None, v.Now); return null; }
            return Ask(h, v, "release", steps);
        }

        private static void To(TabHold h, TabMode mode, double now)
        {
            if (h.Mode == mode) return;
            h.Mode = mode;
            h.ModeAt = now;
            h.CheckedAt = double.NegativeInfinity;
        }

        private static TabSteps Ask(TabHold h, TabView v, string kind, List<object[]> steps)
        {
            h.Waiting = kind;
            h.SentAt = v.Now;
            return new TabSteps { Kind = kind, Steps = steps };
        }

        private static List<object[]> Steps(params object[][] steps)
        {
            return steps.ToList();
        }
    }

    /// <summary>
    /// Runs <see cref="TabHoldLogic"/> for every tab of every protocol 2 connector: sends each request as a "tab"
    /// message and reads the connector's "result" answers. One request per tab is out at a time.
    /// </summary>
    internal sealed class TabDriver
    {
        private readonly Dictionary<string, TabHold> _holds = new Dictionary<string, TabHold>();
        private readonly Action<int, string> _send;
        private int _seq;

        public TabDriver(Action<int, string> send)
        {
            _send = send;
        }

        public static string Key(int conn, int tab) { return conn + ":" + tab; }

        public TabHold Find(int conn, int tab)
        {
            TabHold h;
            return _holds.TryGetValue(Key(conn, tab), out h) ? h : null;
        }

        /// <summary>One tick for one tab. Returns what the rack shows for it.</summary>
        public string Tick(int conn, int tab, TabView v)
        {
            string k = Key(conn, tab);
            TabHold h;
            if (!_holds.TryGetValue(k, out h))
            {
                if (!v.Duck && !v.MutedByUs && !v.Dip) return null;   // nothing to do, and nothing to remember
                h = new TabHold { ModeAt = v.Now };
                _holds[k] = h;
            }
            var req = TabHoldLogic.Next(h, v);
            if (req != null) Send(conn, tab, h, req.Steps);
            if (h.Mode == TabMode.None && h.Waiting == null && h.FollowUp == null && !h.Dipped && !v.Duck && !v.MutedByUs && !v.Dip) _holds.Remove(k);
            return TabHoldLogic.Name(h.Mode);
        }

        /// <summary>A "result" message from a connector. False when nothing was waiting for it.</summary>
        public bool OnResult(int conn, Dictionary<string, object> msg, double now)
        {
            int tab = (int)Json.Num(msg, "tabId", -1);
            int id = (int)Json.Num(msg, "id", -1);
            var h = Find(conn, tab);
            if (h == null || h.Waiting == null || h.WaitingId != id) return false;   // an answer nobody waits for any more
            TabHoldLogic.Answer(h, ReadAnswer(msg), now);
            return true;
        }

        public static TabAnswer ReadAnswer(Dictionary<string, object> msg)
        {
            var a = new TabAnswer();
            var steps = Json.Arr(msg, "steps");
            var first = steps.Count > 0 ? steps[0] as Dictionary<string, object> : null;
            if (first != null && Json.Num(first, "frames") > 0)
            {
                a.Reached = true;
                a.Playing = (int)Json.Num(first, "playing");
                a.Paused = (int)Json.Num(first, "paused");
                a.Wait = Math.Max(0, Math.Min(10000, Json.Num(first, "wait")));
                foreach (var m in Json.Arr(first, "modes"))
                {
                    string s = m as string;
                    if (s == "paused") a.AnyHeld = true;
                    else if (s == "free") a.AnyFree = true;
                }
            }
            var tab = Json.Get(msg, "tab") as Dictionary<string, object>;
            if (tab != null)
            {
                a.TabKnown = true;
                a.Audible = Json.Bool(tab, "audible");
                a.Muted = Json.Bool(tab, "muted");
                a.MutedByUs = Json.Bool(tab, "mutedByUs");
            }
            return a;
        }

        /// <summary>Lets go of every tab at once (the power button, or the app quitting): plays again what we paused and
        /// unmutes what we muted. The connector does the same by itself when the app goes away.</summary>
        public void ReleaseAll(double fadeMs)
        {
            foreach (var kv in _holds.ToList())
            {
                var h = kv.Value;
                if (h.Mode == TabMode.None && h.Waiting == null && !h.Dipped) continue;
                if (h.Mode == TabMode.Left) continue;
                int colon = kv.Key.IndexOf(':');
                int conn = int.Parse(kv.Key.Substring(0, colon));
                int tab = int.Parse(kv.Key.Substring(colon + 1));
                Send(conn, tab, h, new List<object[]> { new object[] { "release", fadeMs }, new object[] { "unmute" } });
            }
            _holds.Clear();
        }

        /// <summary>A connector went away: it lets go of its tabs by itself.</summary>
        public void Forget(int conn)
        {
            string prefix = conn + ":";
            foreach (var k in _holds.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList()) _holds.Remove(k);
        }

        /// <summary>Drops tabs that are closed.</summary>
        public void Keep(HashSet<string> open)
        {
            foreach (var k in _holds.Keys.Where(k => !open.Contains(k)).ToList()) _holds.Remove(k);
        }

        public int Count { get { return _holds.Count; } }

        private void Send(int conn, int tab, TabHold h, List<object[]> steps)
        {
            h.WaitingId = ++_seq;
            _send(conn, Json.Stringify(new Dictionary<string, object>
            {
                { "type", "tab" }, { "id", h.WaitingId }, { "tabId", tab }, { "steps", steps },
            }));
        }
    }
}
