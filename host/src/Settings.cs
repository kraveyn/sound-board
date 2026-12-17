using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace SoundBoard
{
    /// <summary>
    /// Everything the widget remembers between runs. The audio engine owns the rack fields and saves
    /// from its own thread; the window only touches the window fields, under <see cref="Sync"/>.
    /// </summary>
    internal sealed class Settings
    {
        public readonly object Sync = new object();
        public string FilePath;

        public bool Onboarded;
        public bool Enabled = true;
        public bool Pinned;                     // "keep open": never shrinks to the chip (0.2's "pinned" meant always on top, so it is a new key)
        public bool TrayHintShown;              // the tray's "still here" note was shown, the first time it was hidden
        public bool Hidden;                     // hidden to the tray: off the screen, still working, until opened from the tray
        public int X = int.MinValue, Y = int.MinValue;
        public int Height;                      // logical (96 dpi) pixels; 0 = default
        public string Backdrop = "auto";        // auto | acrylic | mica | blur | none
        public int FadeOutMs = Fade.DefaultOutMs;  // how long the sources below take to go quiet
        public int FadeInMs = Fade.DefaultInMs;    // and to come back

        /// <summary>Priority order of every source ever seen, highest first. Sources that are not playing keep their slot.</summary>
        public List<string> Order = new List<string>();
        public HashSet<string> Exempt = new HashSet<string>();
        public HashSet<string> Unacked = new HashSet<string>();
        /// <summary>exe -> volume to put back if the app quit (or crashed) while it was ducked.</summary>
        public Dictionary<string, double> SavedVolumes = new Dictionary<string, double>();
        /// <summary>site host -> the level the user set for it in the widget (missing = full). Apps keep theirs in Windows.</summary>
        public Dictionary<string, double> SiteLevels = new Dictionary<string, double>();
        /// <summary>app or site key -> its short sounds: auto (found: it plays along), yes (the person said so), no (never).</summary>
        public Dictionary<string, string> ShortSounds = new Dictionary<string, string>();
        /// <summary>The rack template (see <see cref="Racks"/>), and the person's own order of kinds for "own".</summary>
        public string Rack = Racks.Newest;
        public List<string> RackOrder = Racks.Complete(null);
        /// <summary>Sites ("site:youtube.com") the person moved a deck of: their place is a choice, so it is kept.</summary>
        public HashSet<string> PlacedSites = new HashSet<string>();
        /// <summary>Music apps (app keys) the person doesn't let Sound Board pause through their audio driver (ASIO4ALL's pause).</summary>
        public HashSet<string> NoStudioPause = new HashSet<string>();

        private const int MaxKeys = 5000;

        public static Settings Load(string path)
        {
            var s = new Settings { FilePath = path };
            if (!File.Exists(path)) return s;
            Dictionary<string, object> d;
            try { d = Json.ParseObject(File.ReadAllText(path, Encoding.UTF8)); }
            catch (Exception ex)
            {
                Log.Write("settings unreadable, starting fresh: " + ex.GetType().Name);
                try { File.Copy(path, path + ".broken", true); } catch { }
                return s;
            }
            if (d == null) return s;

            // Each value is read on its own: a bad one falls back to its default and the rest is kept.
            var bad = new List<string>();
            Action<string, Action> field = (name, read) =>
            {
                if (Json.Get(d, name) == null) return;
                try { read(); } catch { bad.Add(name); }
            };
            field("onboarded", () => s.Onboarded = Flag(d, "onboarded"));
            field("enabled", () => s.Enabled = Flag(d, "enabled"));
            field("keepOpen", () => s.Pinned = Flag(d, "keepOpen"));
            field("trayHintShown", () => s.TrayHintShown = Flag(d, "trayHintShown"));
            field("hidden", () => s.Hidden = Flag(d, "hidden"));
            field("x", () => s.X = Whole(d, "x", -100000, 100000));
            field("y", () => s.Y = Whole(d, "y", -100000, 100000));
            field("height", () => s.Height = Whole(d, "height", 0, 20000));
            field("backdrop", () =>
            {
                string b = Json.Get(d, "backdrop") as string;
                if (b != "auto" && b != "acrylic" && b != "mica" && b != "blur" && b != "none") throw new FormatException();
                s.Backdrop = b;
            });
            field("fadeOutMs", () => s.FadeOutMs = Fade.Clamp(Number(d, "fadeOutMs"), Fade.MaxOutMs, Fade.DefaultOutMs));
            field("fadeInMs", () => s.FadeInMs = Fade.Clamp(Number(d, "fadeInMs"), Fade.MaxInMs, Fade.DefaultInMs));
            field("order", () => s.Order = KeyList(d, "order").Distinct().ToList());
            field("exempt", () => s.Exempt = new HashSet<string>(KeyList(d, "exempt")));
            field("unacked", () => s.Unacked = new HashSet<string>(KeyList(d, "unacked")));
            field("placedSites", () => s.PlacedSites = new HashSet<string>(KeyList(d, "placedSites").Where(IsSite)));
            field("noStudioPause", () => s.NoStudioPause = new HashSet<string>(KeyList(d, "noStudioPause").Where(k => k.StartsWith("app:", StringComparison.Ordinal))));
            field("savedVolumes", () =>
            {
                foreach (var kv in Map(d, "savedVolumes"))
                {
                    if (!(kv.Value is int || kv.Value is long || kv.Value is decimal || kv.Value is double)) continue;
                    double v = Convert.ToDouble(kv.Value, CultureInfo.InvariantCulture);
                    if (v >= 0 && v <= 1 && Fits(kv.Key)) s.SavedVolumes[kv.Key] = v;
                }
            });
            field("shortSounds", () =>
            {
                foreach (var kv in Map(d, "shortSounds"))
                {
                    string m = kv.Value as string;
                    if ((m == "auto" || m == "yes" || m == "no") && Fits(kv.Key)) s.ShortSounds[kv.Key] = m;
                }
            });
            field("rack", () =>
            {
                string rack = Json.Get(d, "rack") as string;
                if (!Racks.Known(rack)) throw new FormatException();
                s.Rack = rack;
            });
            field("rackOrder", () => s.RackOrder = Racks.Complete(KeyList(d, "rackOrder")));
            field("siteLevels", () =>
            {
                foreach (var kv in Map(d, "siteLevels"))
                {
                    if (!(kv.Value is int || kv.Value is long || kv.Value is decimal || kv.Value is double) || !Fits(kv.Key)) continue;
                    double v = Level.Clamp(Convert.ToDouble(kv.Value, CultureInfo.InvariantCulture), 1);
                    if (v < 1) s.SiteLevels[kv.Key] = v;
                }
            });
            if (bad.Count > 0) Log.Write("settings: a bad value for " + string.Join(", ", bad) + " was left at its default, the rest kept");
            return s;
        }

        private static bool IsSite(string key) { return key.StartsWith("site:", StringComparison.Ordinal); }
        private static bool Fits(string key) { return !string.IsNullOrEmpty(key) && key.Length <= 300; }

        private static bool Flag(Dictionary<string, object> d, string key)
        {
            object v = Json.Get(d, key);
            if (!(v is bool)) throw new FormatException();
            return (bool)v;
        }

        private static double Number(Dictionary<string, object> d, string key)
        {
            object v = Json.Get(d, key);
            if (!(v is int || v is long || v is decimal || v is double)) throw new FormatException();
            return Convert.ToDouble(v, CultureInfo.InvariantCulture);
        }

        private static int Whole(Dictionary<string, object> d, string key, int min, int max)
        {
            double v = Number(d, key);
            if (double.IsNaN(v) || v < min || v > max) throw new FormatException();
            return (int)Math.Round(v);
        }

        /// <summary>A list of keys: the strings in it (anything else in it is skipped), at most a few thousand.</summary>
        private static IEnumerable<string> KeyList(Dictionary<string, object> d, string key)
        {
            object v = Json.Get(d, key);
            if (!(v is System.Collections.ArrayList) && !(v is object[])) throw new FormatException();
            return Json.Arr(d, key).OfType<string>().Where(Fits).Take(MaxKeys).ToList();
        }

        private static Dictionary<string, object> Map(Dictionary<string, object> d, string key)
        {
            var m = Json.Get(d, key) as Dictionary<string, object>;
            if (m == null) throw new FormatException();
            return m;
        }

        /// <summary>
        /// A site is written to the file only when the person set something for it: moved one of its decks, set its
        /// level, kept it from pausing, or chose its short sounds. Every other site is known only while the app runs,
        /// so the file never becomes a list of the sites that played sound.
        /// </summary>
        public HashSet<string> SitesToKeep()
        {
            var keep = new HashSet<string>(PlacedSites);
            foreach (string k in Exempt) if (IsSite(k)) keep.Add(k);
            foreach (string host in SiteLevels.Keys) keep.Add("site:" + host);
            foreach (var kv in ShortSounds) if (IsSite(kv.Key) && kv.Value != "auto") keep.Add(kv.Key);
            return keep;
        }

        public void Save()
        {
            lock (Sync)
            {
                try
                {
                    var keep = SitesToKeep();
                    Func<string, bool> kept = k => !IsSite(k) || keep.Contains(k);
                    var d = new Dictionary<string, object>
                    {
                        { "onboarded", Onboarded },
                        { "enabled", Enabled },
                        { "keepOpen", Pinned },
                        { "trayHintShown", TrayHintShown },
                        { "hidden", Hidden },
                        { "height", Height },
                        { "backdrop", Backdrop },
                        { "fadeOutMs", FadeOutMs },
                        { "fadeInMs", FadeInMs },
                        { "order", Order.Where(kept).ToList() },
                        { "exempt", Exempt.Where(kept).ToList() },
                        { "unacked", Unacked.Where(kept).ToList() },
                        { "placedSites", PlacedSites.Where(keep.Contains).ToList() },
                        { "noStudioPause", NoStudioPause.ToList() },
                        { "savedVolumes", SavedVolumes.ToDictionary(kv => kv.Key, kv => (object)Math.Round(kv.Value, 4)) },
                        { "siteLevels", SiteLevels.ToDictionary(kv => kv.Key, kv => (object)kv.Value) },
                        { "shortSounds", ShortSounds.Where(kv => kept(kv.Key)).ToDictionary(kv => kv.Key, kv => (object)kv.Value) },
                        { "rack", Rack },
                        { "rackOrder", RackOrder.ToList() },
                    };
                    if (X != int.MinValue) d["x"] = X;
                    if (Y != int.MinValue) d["y"] = Y;
                    string tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, Json.Stringify(d), new UTF8Encoding(false));
                    if (File.Exists(FilePath)) File.Delete(FilePath);
                    File.Move(tmp, FilePath);
                }
                catch (Exception ex) { Log.Write("settings save failed: " + ex.Message); }
            }
        }
    }
}
