using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace SoundBoard
{
    internal static class AppInfo
    {
        public const string Version = "0.6.0";
    }

    internal static class Json
    {
        private static readonly JavaScriptSerializer S = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };

        public static string Stringify(object value)
        {
            lock (S) return S.Serialize(value);
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            lock (S) return S.DeserializeObject(json) as Dictionary<string, object>;
        }

        public static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        public static string Str(Dictionary<string, object> d, string key)
        {
            object v = Get(d, key);
            return v == null ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool fallback = false)
        {
            object v = Get(d, key);
            if (v is bool) return (bool)v;
            return fallback;
        }

        public static double Num(Dictionary<string, object> d, string key, double fallback = 0)
        {
            object v = Get(d, key);
            if (v == null) return fallback;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return fallback; }
        }

        public static List<object> Arr(Dictionary<string, object> d, string key)
        {
            var list = new List<object>();
            var v = Get(d, key) as IEnumerable;
            if (v == null || v is string) return list;
            foreach (var o in v) list.Add(o);
            return list;
        }
    }

    internal static class Log
    {
        private static readonly object Gate = new object();
        private static string _file;

        public static void Init(string file)
        {
            _file = file;
            try
            {
                var fi = new FileInfo(file);
                if (fi.Exists && fi.Length > 512 * 1024)
                {
                    string old = file + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(file, old);
                }
            }
            catch { }
        }

        public static void Write(string message)
        {
            if (_file == null) return;
            lock (Gate)
            {
                try { File.AppendAllText(_file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ") + message + Environment.NewLine, Encoding.UTF8); }
                catch { }
            }
        }
    }

    internal sealed class AppPaths
    {
        public string BaseDir, DataDir, UiDir, IconsDir, ExtensionDir, FirefoxExtensionDir, SettingsFile, LogFile, WebViewDataDir, IconFile;

        public static AppPaths Resolve()
        {
            var p = new AppPaths();
            p.BaseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            string data = Path.Combine(p.BaseDir, "data");
            if (!CanWrite(data))
                data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SoundBoard");
            Directory.CreateDirectory(data);
            p.DataDir = data;
            p.IconsDir = Path.Combine(data, "icons");
            Directory.CreateDirectory(p.IconsDir);
            p.WebViewDataDir = Path.Combine(data, "webview");
            p.SettingsFile = Path.Combine(data, "settings.json");
            p.LogFile = Path.Combine(data, "soundboard.log");
            p.UiDir = Path.Combine(p.BaseDir, "ui");
            p.ExtensionDir = Path.Combine(p.BaseDir, "browser-extension");
            p.FirefoxExtensionDir = Path.Combine(p.BaseDir, "browser-extension-firefox");
            p.IconFile = Path.Combine(p.BaseDir, "SoundBoard.ico");
            return p;
        }

        private static bool CanWrite(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }
    }
}
