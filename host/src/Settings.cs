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
        public bool TrayHintShown;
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

        public static Settings Load(string path)
        {
            var s = new Settings { FilePath = path };
            if (!File.Exists(path)) return s;
            try
            {
                var d = Json.ParseObject(File.ReadAllText(path, Encoding.UTF8));
                if (d == null) return s;
                s.Onboarded = Json.Bool(d, "onboarded");
                s.Enabled = Json.Bool(d, "enabled", true);
                s.Pinned = Json.Bool(d, "keepOpen");
                s.TrayHintShown = Json.Bool(d, "trayHintShown");
                if (Json.Get(d, "x") != null) s.X = (int)Json.Num(d, "x");
                if (Json.Get(d, "y") != null) s.Y = (int)Json.Num(d, "y");
                s.Height = (int)Json.Num(d, "height");
                s.Backdrop = Json.Str(d, "backdrop") ?? "auto";
                s.FadeOutMs = Fade.Clamp(Json.Num(d, "fadeOutMs", Fade.DefaultOutMs), Fade.MaxOutMs, Fade.DefaultOutMs);
                s.FadeInMs = Fade.Clamp(Json.Num(d, "fadeInMs", Fade.DefaultInMs), Fade.MaxInMs, Fade.DefaultInMs);
                s.Order = Json.Arr(d, "order").Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)).Where(k => !string.IsNullOrEmpty(k)).Distinct().ToList();
                s.Exempt = new HashSet<string>(Json.Arr(d, "exempt").Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)));
                s.Unacked = new HashSet<string>(Json.Arr(d, "unacked").Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)));
                var saved = Json.Get(d, "savedVolumes") as Dictionary<string, object>;
                if (saved != null)
                    foreach (var kv in saved)
                        s.SavedVolumes[kv.Key] = Convert.ToDouble(kv.Value, CultureInfo.InvariantCulture);
                var levels = Json.Get(d, "siteLevels") as Dictionary<string, object>;
                if (levels != null)
                    foreach (var kv in levels)
                    {
                        double v = Level.Clamp(Convert.ToDouble(kv.Value, CultureInfo.InvariantCulture), 1);
                        if (v < 1) s.SiteLevels[kv.Key] = v;
                    }
            }
            catch (Exception ex)
            {
                Log.Write("settings unreadable, starting fresh: " + ex.Message);
                try { File.Copy(path, path + ".broken", true); } catch { }
            }
            return s;
        }

        public void Save()
        {
            lock (Sync)
            {
                try
                {
                    var d = new Dictionary<string, object>
                    {
                        { "onboarded", Onboarded },
                        { "enabled", Enabled },
                        { "keepOpen", Pinned },
                        { "trayHintShown", TrayHintShown },
                        { "height", Height },
                        { "backdrop", Backdrop },
                        { "fadeOutMs", FadeOutMs },
                        { "fadeInMs", FadeInMs },
                        { "order", Order.ToList() },
                        { "exempt", Exempt.ToList() },
                        { "unacked", Unacked.ToList() },
                        { "savedVolumes", SavedVolumes.ToDictionary(kv => kv.Key, kv => (object)Math.Round(kv.Value, 4)) },
                        { "siteLevels", SiteLevels.ToDictionary(kv => kv.Key, kv => (object)kv.Value) },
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
