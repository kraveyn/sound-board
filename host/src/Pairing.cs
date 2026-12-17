using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace SoundBoard
{
    /// <summary>
    /// The browser connector and the app trust each other only through a key K that each browser gets once, by pairing
    /// with a one-time code P shown in the widget. The same steps are in browser-extension/pairing.js.
    ///
    /// Pairing, on a fresh socket:   app -> {auth, nonce: nonceS}
    ///                               connector -> {pair_init, clientId, nonce: nonceC}
    ///                               app -> {pair_challenge, mac: HMAC(P, "PAIR-S2C|port|clientId|nonceS|nonceC")}
    ///                               connector checks that mac, and only then -> {pair_confirm, mac: HMAC(P, "PAIR-C2S|...")}
    ///                               app -> {pair_ok}; both keep K = HKDF-SHA256(P, nonceS+nonceC, "SoundBoard pair|" + clientId)
    /// Every connection after that:  app -> {auth, nonce: nonceS}
    ///                               connector -> {auth, clientId, nonce: nonceC, mac: HMAC(K, "AUTH-C2S|port|clientId|nonceS|nonceC")}
    ///                               app -> {auth_ok, mac: HMAC(K, "AUTH-S2C|port|clientId|nonceS|nonceC")}
    /// P never crosses the wire, the app proves itself first, and the port in every MAC stops a fake server on one port
    /// from relaying to the real app on another. Nonces, ids and MACs are lower-case hex.
    /// </summary>
    internal static class PairCrypto
    {
        public const string PairS2C = "PAIR-S2C", PairC2S = "PAIR-C2S", AuthC2S = "AUTH-C2S", AuthS2C = "AUTH-S2C";
        public const int ClientIdBytes = 16, NonceBytes = 32, MacBytes = 32, KeyBytes = 32;

        public static string MacText(string label, int port, string clientId, string nonceS, string nonceC)
        {
            return label + "|" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + clientId + "|" + nonceS + "|" + nonceC;
        }

        public static byte[] Mac(byte[] key, string label, int port, string clientId, string nonceS, string nonceC)
        {
            using (var h = new HMACSHA256(key)) return h.ComputeHash(Encoding.UTF8.GetBytes(MacText(label, port, clientId, nonceS, nonceC)));
        }

        /// <summary>K for a pairing: HKDF-SHA256 with P as the input key, nonceS+nonceC as the salt.</summary>
        public static byte[] DeriveKey(byte[] code, string nonceS, string nonceC, string clientId)
        {
            var salt = Concat(FromHex(nonceS, NonceBytes), FromHex(nonceC, NonceBytes));
            return Hkdf(code, salt, Encoding.UTF8.GetBytes("SoundBoard pair|" + clientId), KeyBytes);
        }

        /// <summary>HKDF with HMAC-SHA256 (RFC 5869); .NET Framework has none of its own.</summary>
        public static byte[] Hkdf(byte[] ikm, byte[] salt, byte[] info, int length)
        {
            if (length < 1 || length > 255 * 32) throw new ArgumentOutOfRangeException("length");
            byte[] prk;
            using (var extract = new HMACSHA256(salt == null || salt.Length == 0 ? new byte[32] : salt)) prk = extract.ComputeHash(ikm);
            var okm = new byte[length];
            var t = new byte[0];
            int done = 0;
            using (var expand = new HMACSHA256(prk))
            {
                for (int i = 1; done < length; i++)
                {
                    var input = new byte[t.Length + info.Length + 1];
                    Buffer.BlockCopy(t, 0, input, 0, t.Length);
                    Buffer.BlockCopy(info, 0, input, t.Length, info.Length);
                    input[input.Length - 1] = (byte)i;
                    Array.Clear(t, 0, t.Length);
                    t = expand.ComputeHash(input);
                    int n = Math.Min(t.Length, length - done);
                    Buffer.BlockCopy(t, 0, okm, done, n);
                    done += n;
                }
            }
            Array.Clear(prk, 0, prk.Length);
            Array.Clear(t, 0, t.Length);
            return okm;
        }

        /// <summary>Compares in a time that depends only on the length (.NET Framework has no FixedTimeEquals).</summary>
        public static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        public static byte[] RandomBytes(int count)
        {
            var b = new byte[count];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return b;
        }

        public static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) sb.Append("0123456789abcdef"[b >> 4]).Append("0123456789abcdef"[b & 15]);
            return sb.ToString();
        }

        /// <summary>The bytes of exactly 2 × count lower-case hex digits, or null.</summary>
        public static byte[] FromHex(string s, int count)
        {
            if (s == null || s.Length != count * 2) return null;
            var b = new byte[count];
            for (int i = 0; i < count; i++)
            {
                int hi = HexDigit(s[2 * i]), lo = HexDigit(s[2 * i + 1]);
                if (hi < 0 || lo < 0) return null;
                b[i] = (byte)((hi << 4) | lo);
            }
            return b;
        }

        public static bool IsHex(string s, int count) { return FromHex(s, count) != null; }

        private static int HexDigit(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return -1;
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            var r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }
    }

    /// <summary>The one-time code: 128 random bits as 26 Crockford base32 characters (no I, L, O or U), in groups.</summary>
    internal static class PairCode
    {
        public const int Bytes = 16;
        private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

        public static string Format(byte[] code)
        {
            if (code == null || code.Length != Bytes) throw new ArgumentException("code");
            var chars = new StringBuilder(32);
            int value = 0, bits = 0;
            foreach (var b in code)
            {
                value = (value << 8) | b;
                bits += 8;
                while (bits >= 5) { chars.Append(Alphabet[(value >> (bits - 5)) & 31]); bits -= 5; }
                value &= (1 << bits) - 1;
            }
            if (bits > 0) chars.Append(Alphabet[(value << (5 - bits)) & 31]);
            string s = chars.ToString();   // 26 characters
            return s.Substring(0, 5) + "-" + s.Substring(5, 5) + "-" + s.Substring(10, 5) + "-" + s.Substring(15, 5) + "-" + s.Substring(20);
        }

        /// <summary>The code's 16 bytes, or null. Case, spaces and dashes don't matter; O reads as 0, I and L as 1.</summary>
        public static byte[] Parse(string text)
        {
            if (text == null) return null;
            var s = new StringBuilder();
            foreach (char ch in text.ToUpperInvariant())
            {
                if (ch == ' ' || ch == '-' || ch == '\t') continue;
                s.Append(ch == 'O' ? '0' : ch == 'I' || ch == 'L' ? '1' : ch);
            }
            if (s.Length != 26) return null;
            var output = new List<byte>(Bytes);
            int value = 0, bits = 0;
            for (int i = 0; i < s.Length; i++)
            {
                int d = Alphabet.IndexOf(s[i]);
                if (d < 0) return null;
                value = (value << 5) | d;
                bits += 5;
                if (bits >= 8) { output.Add((byte)(value >> (bits - 8))); bits -= 8; value &= (1 << bits) - 1; }
            }
            if (value != 0 || output.Count != Bytes) return null;   // the last two bits are padding and must be 0
            return output.ToArray();
        }
    }

    internal sealed class PairedBrowser
    {
        public string ClientId, Name;
        public byte[] Key;
        public DateTime PairedUtc, LastSeenUtc;
    }

    /// <summary>
    /// The paired browsers and their keys, encrypted with DPAPI for this Windows user. Every copy of Sound Board that
    /// isn't a test copy shares one file in the install folder's data\ (never a connector folder or the Desktop).
    /// </summary>
    internal sealed class PairedStore
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Sound Board paired browsers v1");
        private readonly string _file;
        private readonly List<PairedBrowser> _list = new List<PairedBrowser>();

        private PairedStore(string file) { _file = file; }

        public string File { get { return _file; } }
        public List<PairedBrowser> All { get { return _list; } }

        public static PairedStore Load(string file)
        {
            var store = new PairedStore(file);
            if (file == null || !System.IO.File.Exists(file)) return store;
            try
            {
                byte[] clear = ProtectedData.Unprotect(System.IO.File.ReadAllBytes(file), Entropy, DataProtectionScope.CurrentUser);
                var root = Json.ParseObject(Encoding.UTF8.GetString(clear));
                Array.Clear(clear, 0, clear.Length);
                foreach (var o in Json.Arr(root, "browsers"))
                {
                    var d = o as Dictionary<string, object>;
                    string id = Json.Get(d, "id") as string;
                    byte[] key = PairCrypto.FromHex(Json.Get(d, "key") as string, PairCrypto.KeyBytes);
                    if (!PairCrypto.IsHex(id, PairCrypto.ClientIdBytes) || key == null || store._list.Any(b => b.ClientId == id)) continue;
                    store._list.Add(new PairedBrowser
                    {
                        ClientId = id,
                        Key = key,
                        Name = Pairing.KnownBrowser(Json.Get(d, "name") as string),
                        PairedUtc = FromUnixMs(Json.Num(d, "paired", 0)),
                        LastSeenUtc = FromUnixMs(Json.Num(d, "seen", 0)),
                    });
                    if (store._list.Count >= Pairing.MaxBrowsers) break;
                }
            }
            catch (Exception ex)
            {
                // another Windows user's file, or a damaged one: start empty, and keep it aside
                Log.Write("paired browsers: couldn't read the file (" + ex.GetType().Name + "), starting with none");
                try { System.IO.File.Move(file, file + ".unreadable-" + DateTime.Now.ToString("yyyyMMddHHmmss")); } catch { }
                store._list.Clear();
            }
            return store;
        }

        public void Save()
        {
            if (_file == null) return;
            var list = _list.Select(b => (object)new Dictionary<string, object>
            {
                { "id", b.ClientId }, { "key", PairCrypto.Hex(b.Key) }, { "name", b.Name },
                { "paired", ToUnixMs(b.PairedUtc) }, { "seen", ToUnixMs(b.LastSeenUtc) },
            }).ToList();
            byte[] clear = Encoding.UTF8.GetBytes(Json.Stringify(new Dictionary<string, object> { { "v", 1 }, { "browsers", list } }));
            byte[] sealedBytes = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser);
            Array.Clear(clear, 0, clear.Length);
            Directory.CreateDirectory(Path.GetDirectoryName(_file));
            string tmp = _file + ".tmp";
            System.IO.File.WriteAllBytes(tmp, sealedBytes);
            if (System.IO.File.Exists(_file)) System.IO.File.Replace(tmp, _file, null);
            else System.IO.File.Move(tmp, _file);
        }

        public static double ToUnixMs(DateTime utc)
        {
            return utc == DateTime.MinValue ? 0 : Math.Round((utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds);
        }

        private static DateTime FromUnixMs(double ms)
        {
            if (!(ms > 0) || ms > 32503680000000) return DateTime.MinValue;
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms);
        }
    }

    /// <summary>What the widget shows about pairing.</summary>
    internal sealed class PairingView
    {
        public string Code;          // while waiting
        public double ExpiresAt;     // Unix ms
        public int TriesLeft;
        public string Status;        // waiting | paired | expired | used | full
        public string Browser;       // the browser that just paired
    }

    /// <summary>
    /// The code being shown, if any (60 s, 3 tries, one success), and the paired browsers. Used from the socket threads
    /// and the engine, so everything here takes the lock.
    /// </summary>
    internal sealed class Pairing
    {
        public const int MaxBrowsers = 8;
        public const int CodeLifetimeMs = 60000;
        public const int MaxTries = 3;
        private const int StatusShownMs = 60000;

        private static readonly HashSet<string> Browsers = new HashSet<string>(StringComparer.Ordinal)
        {
            "Firefox", "Opera GX", "Opera", "Brave", "Microsoft Edge", "Vivaldi", "Google Chrome", "Chromium",
        };

        private readonly object _gate = new object();
        private readonly PairedStore _store;
        private readonly Func<DateTime> _clock;
        private byte[] _code;
        private DateTime _expires, _statusAt;
        private int _triesLeft;
        private string _status, _statusBrowser;

        /// <summary>Raised (outside the lock) when what the widget shows changes.</summary>
        public event Action Changed;

        public Pairing(PairedStore store, Func<DateTime> clock = null)
        {
            _store = store;
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <summary>One of the names the connector can report, or null: nothing else from a socket reaches the widget.</summary>
        public static string KnownBrowser(string name)
        {
            return name != null && Browsers.Contains(name) ? name : null;
        }

        // ---- the widget ----

        /// <summary>A new code (the one before stops working), or status "full" when 8 browsers are paired already.</summary>
        public void Start()
        {
            lock (_gate)
            {
                ClearCode();
                _statusBrowser = null;
                _statusAt = _clock();
                if (_store.All.Count >= MaxBrowsers) { _status = "full"; }
                else
                {
                    _code = PairCrypto.RandomBytes(PairCode.Bytes);
                    _expires = _clock().AddMilliseconds(CodeLifetimeMs);
                    _triesLeft = MaxTries;
                    _status = "waiting";
                }
            }
            Raise();
        }

        public void Cancel()
        {
            lock (_gate)
            {
                ClearCode();
                _status = null;
                _statusBrowser = null;
            }
            Raise();
        }

        public bool Forget(string clientId)
        {
            bool removed;
            lock (_gate)
            {
                removed = _store.All.RemoveAll(b => b.ClientId == clientId) > 0;
                if (removed) SaveLocked();
            }
            if (removed) Raise();
            return removed;
        }

        /// <summary>Ends a code whose minute is up, and forgets an old result. True when that changed anything.</summary>
        public bool Tick()
        {
            bool changed = false;
            lock (_gate)
            {
                var now = _clock();
                if (_code != null && now >= _expires) { ClearCode(); _status = "expired"; _statusAt = now; changed = true; }
                else if (_code == null && _status != null && (now - _statusAt).TotalMilliseconds > StatusShownMs) { _status = null; _statusBrowser = null; changed = true; }
            }
            if (changed) Raise();
            return changed;
        }

        public PairingView View()
        {
            lock (_gate)
            {
                if (_status == null) return null;
                return new PairingView
                {
                    Code = _code != null ? PairCode.Format(_code) : null,
                    ExpiresAt = _code != null ? PairedStore.ToUnixMs(_expires) : 0,
                    TriesLeft = _code != null ? _triesLeft : 0,
                    Status = _status,
                    Browser = _statusBrowser,
                };
            }
        }

        public List<PairedBrowser> List()
        {
            lock (_gate) return _store.All.Select(b => new PairedBrowser { ClientId = b.ClientId, Name = b.Name, PairedUtc = b.PairedUtc, LastSeenUtc = b.LastSeenUtc }).ToList();
        }

        /// <summary>A paired connector said hello: keep its browser's name, and when it was last seen (saved at most hourly).</summary>
        public void Seen(string clientId, string name)
        {
            lock (_gate)
            {
                var b = _store.All.FirstOrDefault(x => x.ClientId == clientId);
                if (b == null) return;
                var now = _clock();
                string known = KnownBrowser(name) ?? b.Name;
                bool save = known != b.Name || (now - b.LastSeenUtc).TotalHours >= 1;
                b.Name = known;
                b.LastSeenUtc = now;
                if (save) SaveLocked();
            }
        }

        // ---- the sockets ----

        /// <summary>K for a paired browser (a copy), or null.</summary>
        public byte[] KeyOf(string clientId)
        {
            lock (_gate)
            {
                var b = _store.All.FirstOrDefault(x => x.ClientId == clientId);
                return b == null ? null : (byte[])b.Key.Clone();
            }
        }

        /// <summary>A connector starts pairing: a copy of P while the code lives and has tries left (this uses one), else null.</summary>
        public byte[] BeginAttempt()
        {
            byte[] copy = null;
            bool changed = false;
            lock (_gate)
            {
                if (_code != null && _clock() >= _expires) { ClearCode(); _status = "expired"; _statusAt = _clock(); changed = true; }
                else if (_code != null && _triesLeft > 0)
                {
                    _triesLeft--;
                    copy = (byte[])_code.Clone();
                    changed = true;
                }
            }
            if (changed) Raise();
            return copy;
        }

        /// <summary>
        /// The connector proved it has P: keep its key, end the code. False when that code ended meanwhile (another
        /// try won, the widget made a new one, or its minute ran out) or the file couldn't be written.
        /// replaces: the pairing this connector had before, removed now that it proved it holds P.
        /// </summary>
        public bool Complete(byte[] codeUsed, string clientId, byte[] key, string browser, string replaces)
        {
            bool ok = false;
            lock (_gate)
            {
                var now = _clock();
                if (_code == null || now >= _expires || !PairCrypto.FixedTimeEquals(_code, codeUsed)) return false;
                if (!PairCrypto.IsHex(clientId, PairCrypto.ClientIdBytes) || key == null || key.Length != PairCrypto.KeyBytes) return false;
                var before = _store.All.ToList();
                _store.All.RemoveAll(b => b.ClientId == clientId || (replaces != null && b.ClientId == replaces));
                if (_store.All.Count < MaxBrowsers)
                {
                    _store.All.Add(new PairedBrowser { ClientId = clientId, Key = (byte[])key.Clone(), Name = KnownBrowser(browser), PairedUtc = now, LastSeenUtc = now });
                    try { _store.Save(); ok = true; }
                    catch (Exception ex) { Log.Write("paired browsers: couldn't save (" + ex.GetType().Name + ")"); }
                }
                if (!ok) { _store.All.Clear(); _store.All.AddRange(before); }
                else
                {
                    ClearCode();
                    _status = "paired";
                    _statusBrowser = KnownBrowser(browser);
                    _statusAt = now;
                }
            }
            if (ok) Raise();
            return ok;
        }

        /// <summary>A try that didn't end in pairing: the code dies once its tries are used up.</summary>
        public void Failed(byte[] codeUsed)
        {
            bool changed = false;
            lock (_gate)
            {
                if (_code != null && PairCrypto.FixedTimeEquals(_code, codeUsed) && _triesLeft <= 0)
                {
                    ClearCode();
                    _status = "used";
                    _statusAt = _clock();
                    changed = true;
                }
            }
            if (changed) Raise();
        }

        private void ClearCode()
        {
            if (_code != null) Array.Clear(_code, 0, _code.Length);
            _code = null;
            _triesLeft = 0;
        }

        private void SaveLocked()
        {
            try { _store.Save(); }
            catch (Exception ex) { Log.Write("paired browsers: couldn't save (" + ex.GetType().Name + ")"); }
        }

        private void Raise()
        {
            var h = Changed;
            if (h != null) h();
        }
    }

    /// <summary>
    /// What of a tab's address reaches the app: scheme://host/ and, for a few sites, one word that says what kind of
    /// page it is (a YouTube short, an Instagram DM, a Spotify episode). Paths, queries and fragments never do. The same
    /// rules are in browser-extension/pairing.js (trimUrl); the app applies them again to whatever arrives.
    /// </summary>
    internal static class PageAddress
    {
        private sealed class Rule { public string Word, Where; public string[] Sites; }

        private static readonly Rule[] Rules =
        {
            new Rule { Sites = new[] { "youtube.com" }, Word = "shorts", Where = "first" },
            new Rule { Sites = new[] { "youtube.com" }, Word = "live", Where = "first" },
            new Rule { Sites = new[] { "youtube.com" }, Word = "live", Where = "last" },
            new Rule { Sites = new[] { "youtube.com" }, Word = "watch", Where = "first" },
            new Rule { Sites = new[] { "youtube.com" }, Word = "embed", Where = "first" },
            new Rule { Sites = new[] { "instagram.com" }, Word = "reel", Where = "first" },
            new Rule { Sites = new[] { "instagram.com" }, Word = "reels", Where = "first" },
            new Rule { Sites = new[] { "instagram.com" }, Word = "stories", Where = "first" },
            new Rule { Sites = new[] { "instagram.com" }, Word = "direct", Where = "first" },
            new Rule { Sites = new[] { "instagram.com" }, Word = "live", Where = "any" },
            new Rule { Sites = new[] { "facebook.com" }, Word = "reel", Where = "first" },
            new Rule { Sites = new[] { "facebook.com" }, Word = "reels", Where = "first" },
            new Rule { Sites = new[] { "facebook.com" }, Word = "stories", Where = "first" },
            new Rule { Sites = new[] { "facebook.com" }, Word = "watch", Where = "first" },
            new Rule { Sites = new[] { "facebook.com" }, Word = "videos", Where = "any" },
            new Rule { Sites = new[] { "x.com", "twitter.com" }, Word = "status", Where = "any" },
            new Rule { Sites = new[] { "spotify.com" }, Word = "episode", Where = "first" },
        };

        public static string Trim(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return "";
            string scheme = u.Scheme.ToLowerInvariant();
            if (scheme == "file") return "file:///";
            string host = u.Host.ToLowerInvariant();
            if (host.Length == 0) return "";
            string origin = scheme + "://" + host + "/";
            if (scheme != "http" && scheme != "https") return origin;
            var segments = u.AbsolutePath.ToLowerInvariant().Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var r in Rules)
            {
                if (!r.Sites.Any(s => host == s || host.EndsWith("." + s, StringComparison.Ordinal))) continue;
                bool hit = segments.Length > 0 && (r.Where == "first" ? segments[0] == r.Word
                    : r.Where == "last" ? segments[segments.Length - 1] == r.Word
                    : segments.Contains(r.Word));
                if (hit) return origin + r.Word + "/";
            }
            return origin;
        }
    }
}
