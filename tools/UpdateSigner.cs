// The release side of Sound Board's signed updates (host\src\UpdateVerifier.cs is the other side). build.ps1 runs it:
//   new-key  <keyDir> <publicKey.pem>          makes the signing key once (refuses if one exists)
//   check-key <publicKey.pem>                  the public key parses as a P-256 key
//   sign     <keyDir> <publicKey.pem> <exe> <version> <outDir>
//                                              writes update-manifest.json and update-manifest.json.sig, then checks them
//   backup   <keyDir> <file>                   a copy of the key locked with a password you choose (asked twice)
//   restore  <file> <keyDir> <publicKey.pem>   puts a backed-up key back on this account
// The private key lives only in <keyDir>\update-signing-key.dat, encrypted with Windows DPAPI for the current user, outside
// the repository. A backup is encrypted with AES-256 under a key made from the password with PBKDF2-SHA256.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SoundBoard
{
    internal static class UpdateSigner
    {
        private const string KeyFile = "update-signing-key.dat";
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Sound Board update signing key v1");
        private const string BackupHeader = "Sound Board signing key backup v1";
        private const int BackupIterations = 600000;

        private static int Main(string[] args)
        {
            try
            {
                string cmd = args.Length > 0 ? args[0] : "";
                if (cmd == "new-key" && args.Length == 3) return NewKey(args[1], args[2]);
                if (cmd == "check-key" && args.Length == 2) return CheckKey(args[1]);
                if (cmd == "sign" && args.Length == 6) return Sign(args[1], args[2], args[3], args[4], args[5]);
                if (cmd == "backup" && args.Length == 3) return Backup(args[1], args[2]);
                if (cmd == "restore" && args.Length == 4) return Restore(args[1], args[2], args[3]);
                Console.Error.WriteLine("usage: UpdateSigner new-key|check-key|sign|backup|restore ... (see tools\\UpdateSigner.cs)");
                return 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("UpdateSigner: " + ex.Message);
                return 1;
            }
        }

        // ------------------------------------------------------------------------------------------

        private static int NewKey(string keyDir, string pemPath)
        {
            string keyPath = Path.Combine(keyDir, KeyFile);
            if (File.Exists(keyPath)) throw new Exception("a signing key already exists in " + keyDir + ": it is never replaced (installed copies trust only it)");
            if (File.Exists(pemPath)) throw new Exception(pemPath + " already exists: a new key would stop installed copies from updating");
            using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            {
                var p = key.ExportParameters(true);
                try
                {
                    Directory.CreateDirectory(keyDir);
                    SaveKey(keyPath, p);
                    WriteNew(pemPath, Encoding.ASCII.GetBytes(UpdateVerifier.PublicKeyPem(p)));
                }
                finally { Array.Clear(p.D, 0, p.D.Length); }
            }
            Console.WriteLine("signing key: " + keyPath + " (locked to this Windows account)");
            Console.WriteLine("public key:  " + pemPath + ", fingerprint " + Fingerprint(File.ReadAllText(pemPath)));
            Console.WriteLine("Back it up now: pwsh -File build.ps1 -BackupSigningKey <file on a USB stick or other drive>");
            return 0;
        }

        private static int CheckKey(string pemPath)
        {
            using (UpdateVerifier.PublicKey(File.ReadAllText(pemPath))) { }
            Console.WriteLine("update key " + Fingerprint(File.ReadAllText(pemPath)));
            return 0;
        }

        private static int Sign(string keyDir, string pemPath, string exe, string version, string outDir)
        {
            int[] parts;
            if (!UpdateVerifier.TryParseVersion(version, out parts)) throw new Exception("version must be MAJOR.MINOR.PATCH");
            string pem = File.ReadAllText(pemPath);
            byte[] exeBytes = File.ReadAllBytes(exe);
            byte[] hash;
            using (var sha = SHA256.Create()) hash = sha.ComputeHash(exeBytes);
            var hex = new StringBuilder(64);
            foreach (byte b in hash) hex.Append(b.ToString("x2"));
            // fixed field order and layout: these exact bytes are what gets signed
            string json = "{\n"
                + "  \"version\": \"" + version + "\",\n"
                + "  \"publishedUtc\": \"" + DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") + "\",\n"
                + "  \"exeSha256\": \"" + hex + "\",\n"
                + "  \"exeSizeBytes\": " + exeBytes.Length + "\n"
                + "}\n";
            byte[] manifest = Encoding.UTF8.GetBytes(json);
            byte[] sig;
            var p = LoadKey(Path.Combine(keyDir, KeyFile));
            try
            {
                using (var pub = UpdateVerifier.PublicKey(pem))
                {
                    var q = pub.ExportParameters(false);
                    if (!UpdateVerifier.FixedTimeEquals(q.Q.X, p.Q.X) || !UpdateVerifier.FixedTimeEquals(q.Q.Y, p.Q.Y))
                        throw new Exception("the signing key on this account doesn't match " + pemPath + ": installed copies wouldn't accept this release");
                }
                using (var key = ECDsa.Create(p)) sig = key.SignData(manifest, HashAlgorithmName.SHA256);
            }
            finally { Array.Clear(p.D, 0, p.D.Length); }
            byte[] sigFile = Encoding.ASCII.GetBytes(UpdateVerifier.SignatureText(sig));

            string manifestPath = Path.Combine(outDir, "update-manifest.json");
            string sigPath = manifestPath + ".sig";
            File.WriteAllBytes(manifestPath, manifest);
            File.WriteAllBytes(sigPath, sigFile);

            // read back exactly what an installed copy will read, and check it the way it will
            var m = UpdateVerifier.Check(File.ReadAllBytes(manifestPath), File.ReadAllBytes(sigPath), pem, "0.0.0");
            byte[] again;
            using (var sha = SHA256.Create()) again = sha.ComputeHash(File.ReadAllBytes(exe));
            if (m.Version != version || m.ExeSize != exeBytes.Length || !UpdateVerifier.FixedTimeEquals(m.ExeSha256, again))
                throw new Exception("the written manifest doesn't check out");
            Console.WriteLine("signed " + version + ": " + manifestPath + " and " + sigPath + " (exe " + exeBytes.Length + " bytes, sha256 " + hex + ")");
            return 0;
        }

        // ------------------------------------------------------------------------------------------
        // Backup with a password

        private static int Backup(string keyDir, string file)
        {
            if (File.Exists(file)) throw new Exception(file + " already exists");
            var p = LoadKey(Path.Combine(keyDir, KeyFile));
            byte[] plain = KeyJson(p);
            char[] pw = null;
            try
            {
                pw = AskPassword("Password for the backup (12 characters or more): ");
                if (pw.Length < 12) throw new Exception("the password is shorter than 12 characters");
                char[] pw2 = AskPassword("The same password again: ");
                bool same = pw2.Length == pw.Length;
                for (int i = 0; i < pw.Length && same; i++) same = pw[i] == pw2[i];
                Array.Clear(pw2, 0, pw2.Length);
                if (!same) throw new Exception("the two passwords differ");
                byte[] sealedKey = Seal(plain, pw, BackupIterations);
                WriteNew(file, Encoding.ASCII.GetBytes(BackupHeader + "\n" + BackupIterations + "\n" + Convert.ToBase64String(sealedKey) + "\n"));
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
                Array.Clear(p.D, 0, p.D.Length);
                if (pw != null) Array.Clear(pw, 0, pw.Length);
            }
            Console.WriteLine("backup written: " + file + ". Keep it and its password apart, somewhere other than this laptop.");
            return 0;
        }

        private static int Restore(string file, string keyDir, string pemPath)
        {
            string keyPath = Path.Combine(keyDir, KeyFile);
            if (File.Exists(keyPath)) throw new Exception("a signing key already exists in " + keyDir);
            string[] lines = File.ReadAllText(file).Replace("\r", "").Split('\n');
            int iterations;
            if (lines.Length < 3 || lines[0] != BackupHeader || !int.TryParse(lines[1], out iterations) || iterations < 100000)
                throw new Exception(file + " isn't a Sound Board signing key backup");
            char[] pw = AskPassword("Password of the backup: ");
            byte[] plain;
            try { plain = Open(Convert.FromBase64String(lines[2]), pw, iterations); }
            finally { Array.Clear(pw, 0, pw.Length); }
            if (plain == null) throw new Exception("wrong password, or the backup was changed");
            var p = ParseKeyJson(plain);
            Array.Clear(plain, 0, plain.Length);
            try
            {
                if (File.Exists(pemPath))
                {
                    using (var pub = UpdateVerifier.PublicKey(File.ReadAllText(pemPath)))
                    {
                        var q = pub.ExportParameters(false);
                        if (!UpdateVerifier.FixedTimeEquals(q.Q.X, p.Q.X) || !UpdateVerifier.FixedTimeEquals(q.Q.Y, p.Q.Y))
                            throw new Exception("this backup isn't the key in " + pemPath);
                    }
                }
                Directory.CreateDirectory(keyDir);
                SaveKey(keyPath, p);
                if (!File.Exists(pemPath)) WriteNew(pemPath, Encoding.ASCII.GetBytes(UpdateVerifier.PublicKeyPem(p)));
            }
            finally { Array.Clear(p.D, 0, p.D.Length); }
            Console.WriteLine("signing key restored to " + keyPath);
            return 0;
        }

        /// <summary>salt(16) | iv(16) | AES-256-CBC ciphertext | HMAC-SHA256 over everything before it.</summary>
        internal static byte[] Seal(byte[] plain, char[] password, int iterations)
        {
            var salt = Random(16);
            var iv = Random(16);
            byte[] enc, mac;
            DeriveKeys(password, salt, iterations, out enc, out mac);
            try
            {
                byte[] ct;
                using (var aes = Aes.Create())
                {
                    aes.KeySize = 256; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7; aes.Key = enc; aes.IV = iv;
                    using (var e = aes.CreateEncryptor()) ct = e.TransformFinalBlock(plain, 0, plain.Length);
                }
                var body = new byte[32 + ct.Length];
                Buffer.BlockCopy(salt, 0, body, 0, 16);
                Buffer.BlockCopy(iv, 0, body, 16, 16);
                Buffer.BlockCopy(ct, 0, body, 32, ct.Length);
                byte[] tag;
                using (var h = new HMACSHA256(mac)) tag = h.ComputeHash(body);
                var all = new byte[body.Length + 32];
                Buffer.BlockCopy(body, 0, all, 0, body.Length);
                Buffer.BlockCopy(tag, 0, all, body.Length, 32);
                return all;
            }
            finally { Array.Clear(enc, 0, enc.Length); Array.Clear(mac, 0, mac.Length); }
        }

        /// <summary>The plain text, or null when the password is wrong or the data was changed (checked before decrypting).</summary>
        internal static byte[] Open(byte[] all, char[] password, int iterations)
        {
            if (all == null || all.Length < 32 + 16 + 32 || (all.Length - 64) % 16 != 0) return null;
            var salt = new byte[16];
            Buffer.BlockCopy(all, 0, salt, 0, 16);
            byte[] enc, mac;
            DeriveKeys(password, salt, iterations, out enc, out mac);
            try
            {
                byte[] tag;
                using (var h = new HMACSHA256(mac)) tag = h.ComputeHash(all, 0, all.Length - 32);
                var given = new byte[32];
                Buffer.BlockCopy(all, all.Length - 32, given, 0, 32);
                if (!UpdateVerifier.FixedTimeEquals(tag, given)) return null;
                var iv = new byte[16];
                Buffer.BlockCopy(all, 16, iv, 0, 16);
                using (var aes = Aes.Create())
                {
                    aes.KeySize = 256; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7; aes.Key = enc; aes.IV = iv;
                    using (var d = aes.CreateDecryptor()) return d.TransformFinalBlock(all, 32, all.Length - 64);
                }
            }
            finally { Array.Clear(enc, 0, enc.Length); Array.Clear(mac, 0, mac.Length); }
        }

        internal static void DeriveKeys(char[] password, byte[] salt, int iterations, out byte[] enc, out byte[] mac)
        {
            byte[] pw = Encoding.UTF8.GetBytes(password);
            try
            {
                using (var kdf = new Rfc2898DeriveBytes(pw, salt, iterations, HashAlgorithmName.SHA256))
                {
                    enc = kdf.GetBytes(32);
                    mac = kdf.GetBytes(32);
                }
            }
            finally { Array.Clear(pw, 0, pw.Length); }
        }

        private static char[] AskPassword(string prompt)
        {
            if (Console.IsInputRedirected) throw new Exception("a password can only be typed in a console window");
            Console.Write(prompt);
            var chars = new List<char>();
            while (true)
            {
                var k = Console.ReadKey(true);
                if (k.Key == ConsoleKey.Enter) break;
                if (k.Key == ConsoleKey.Backspace) { if (chars.Count > 0) chars.RemoveAt(chars.Count - 1); continue; }
                if (k.KeyChar != '\0') chars.Add(k.KeyChar);
            }
            Console.WriteLine();
            var result = chars.ToArray();
            for (int i = 0; i < chars.Count; i++) chars[i] = '\0';
            return result;
        }

        // ------------------------------------------------------------------------------------------
        // The key file: {"v":1,"d":"..","x":"..","y":".."} encrypted with DPAPI for this Windows account

        private static void SaveKey(string path, ECParameters p)
        {
            byte[] plain = KeyJson(p);
            try { WriteNew(path, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser)); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        private static ECParameters LoadKey(string path)
        {
            if (!File.Exists(path)) throw new Exception("no signing key at " + path + " (make one with build.ps1 -NewSigningKey, or restore a backup)");
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            try { return ParseKeyJson(plain); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        private static byte[] KeyJson(ECParameters p)
        {
            return Encoding.ASCII.GetBytes("{\"v\":1,\"d\":\"" + Hex(p.D) + "\",\"x\":\"" + Hex(p.Q.X) + "\",\"y\":\"" + Hex(p.Q.Y) + "\"}");
        }

        private static ECParameters ParseKeyJson(byte[] plain)
        {
            var d = Json.ParseObject(Encoding.ASCII.GetString(plain));
            var p = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                D = Unhex(Json.Get(d, "d") as string),
                Q = new ECPoint { X = Unhex(Json.Get(d, "x") as string), Y = Unhex(Json.Get(d, "y") as string) },
            };
            if (p.D == null || p.Q.X == null || p.Q.Y == null) throw new Exception("the signing key file is damaged");
            using (var k = ECDsa.Create(p)) { }     // throws if D and Q don't belong together
            return p;
        }

        // ------------------------------------------------------------------------------------------

        private static string Fingerprint(string pem)
        {
            using (var pub = UpdateVerifier.PublicKey(pem))
            {
                var q = pub.ExportParameters(false);
                var der = new byte[65];
                der[0] = 4;
                Buffer.BlockCopy(q.Q.X, 0, der, 1, 32);
                Buffer.BlockCopy(q.Q.Y, 0, der, 33, 32);
                using (var sha = SHA256.Create()) return "SHA256:" + Hex(sha.ComputeHash(der)).Substring(0, 32);
            }
        }

        private static void WriteNew(string path, byte[] bytes)
        {
            using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) f.Write(bytes, 0, bytes.Length);
        }

        private static byte[] Random(int n)
        {
            var b = new byte[n];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return b;
        }

        private static string Hex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        private static byte[] Unhex(string s)
        {
            if (s == null || s.Length != 64) return null;
            var b = new byte[32];
            for (int i = 0; i < 32; i++) b[i] = Convert.ToByte(s.Substring(2 * i, 2), 16);
            return b;
        }
    }
}
