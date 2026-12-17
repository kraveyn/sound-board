using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SoundBoard
{
    /// <summary>What a release says about its SoundBoard.exe, in update-manifest.json (checked against its signature first).</summary>
    internal sealed class UpdateManifest
    {
        public string Version;          // "0.7.1"
        public string PublishedUtc;     // "2026-12-15T10:00:00Z", for showing only
        public byte[] ExeSha256;        // 32 bytes
        public long ExeSize;
    }

    /// <summary>An update that was turned down, and why (a short word the widget turns into a sentence).</summary>
    internal sealed class UpdateRejected : Exception
    {
        public readonly string Reason;
        public UpdateRejected(string reason, string message) : base(message) { Reason = reason; }
    }

    /// <summary>
    /// The only way an installed Sound Board is replaced. In this order:
    ///   1. the signature over the exact bytes of update-manifest.json is checked with the public key built into this exe
    ///      (UpdateKey.cs), before the manifest is even parsed;
    ///   2. the signed version has to be newer than this exe's own version (never the new file's version info);
    ///   3. the new exe is written into a new folder with a random name under the install folder's staging\ (refused if the
    ///      folder exists or is a junction or other reparse point), through a handle nobody else can write through;
    ///   4. its exact size and SHA-256 are checked through that same handle;
    ///   5. the running exe is moved aside and the checked file is renamed into place through that handle, so the file that
    ///      was checked is the file that lands; any failure puts the old exe back.
    /// Nothing is ever hashed in Downloads or %TEMP% and then copied.
    /// </summary>
    internal static class UpdateVerifier
    {
        public const string ExeName = "SoundBoard.exe";
        public const int MaxManifestBytes = 4096;
        public const int MaxSignatureBytes = 256;
        public const long MaxExeBytes = 256L * 1024 * 1024;

        // SubjectPublicKeyInfo of a P-256 key with an uncompressed point: SEQUENCE { SEQUENCE { id-ecPublicKey, prime256v1 },
        // BIT STRING { 04 X Y } }. Only this exact form is accepted.
        private static readonly byte[] SpkiPrefix =
        {
            0x30, 0x59, 0x30, 0x13, 0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01, 0x06, 0x08, 0x2A,
            0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07, 0x03, 0x42, 0x00, 0x04,
        };

        // ------------------------------------------------------------------------------------------
        // Keys and signatures
        // ------------------------------------------------------------------------------------------

        /// <summary>The public key from its PEM text (-----BEGIN PUBLIC KEY-----). Throws on anything but a P-256 key.</summary>
        public static ECDsa PublicKey(string pem)
        {
            byte[] der = PemBody(pem, "PUBLIC KEY");
            if (der == null || der.Length != SpkiPrefix.Length + 64) throw new UpdateRejected("key", "the update key built into this copy isn't a P-256 key");
            for (int i = 0; i < SpkiPrefix.Length; i++)
                if (der[i] != SpkiPrefix[i]) throw new UpdateRejected("key", "the update key built into this copy isn't a P-256 key");
            var x = new byte[32];
            var y = new byte[32];
            Buffer.BlockCopy(der, SpkiPrefix.Length, x, 0, 32);
            Buffer.BlockCopy(der, SpkiPrefix.Length + 32, y, 0, 32);
            try
            {
                return ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = x, Y = y } });
            }
            catch (Exception) { throw new UpdateRejected("key", "the update key built into this copy isn't a valid point"); }
        }

        /// <summary>PEM text for a public key (for the build's key tool).</summary>
        public static string PublicKeyPem(ECParameters p)
        {
            var der = new byte[SpkiPrefix.Length + 64];
            Buffer.BlockCopy(SpkiPrefix, 0, der, 0, SpkiPrefix.Length);
            Buffer.BlockCopy(p.Q.X, 0, der, SpkiPrefix.Length, 32);
            Buffer.BlockCopy(p.Q.Y, 0, der, SpkiPrefix.Length + 32, 32);
            string b64 = Convert.ToBase64String(der);
            var sb = new StringBuilder("-----BEGIN PUBLIC KEY-----\n");
            for (int i = 0; i < b64.Length; i += 64) sb.Append(b64.Substring(i, Math.Min(64, b64.Length - i))).Append('\n');
            return sb.Append("-----END PUBLIC KEY-----\n").ToString();
        }

        private static byte[] PemBody(string pem, string label)
        {
            if (string.IsNullOrEmpty(pem)) return null;
            string begin = "-----BEGIN " + label + "-----", end = "-----END " + label + "-----";
            string text = pem.Replace("\r", "").Trim();
            if (!text.StartsWith(begin, StringComparison.Ordinal) || !text.EndsWith(end, StringComparison.Ordinal)) return null;
            string body = text.Substring(begin.Length, text.Length - begin.Length - end.Length).Replace("\n", "");
            foreach (char c in body)
                if (!(c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '+' || c == '/' || c == '=')) return null;
            try { return Convert.FromBase64String(body); } catch (FormatException) { return null; }
        }

        /// <summary>update-manifest.json.sig: the 64-byte signature (r then s) in base64, one line.</summary>
        public static byte[] ParseSignature(byte[] file)
        {
            if (file == null || file.Length > MaxSignatureBytes) return null;
            int n = file.Length;
            if (n > 0 && file[n - 1] == '\n') n--;
            if (n > 0 && file[n - 1] == '\r') n--;
            if (n != 88) return null;
            for (int i = 0; i < n; i++)
            {
                byte c = file[i];
                bool ok = c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '+' || c == '/' || (c == '=' && i >= 86);
                if (!ok) return null;
            }
            try
            {
                byte[] sig = Convert.FromBase64String(Encoding.ASCII.GetString(file, 0, n));
                return sig.Length == 64 ? sig : null;
            }
            catch (FormatException) { return null; }
        }

        public static string SignatureText(byte[] signature)
        {
            if (signature == null || signature.Length != 64) throw new ArgumentException("a P-256 signature is 64 bytes");
            return Convert.ToBase64String(signature) + "\n";
        }

        // ------------------------------------------------------------------------------------------
        // Steps 1 and 2: the signed manifest, and the version
        // ------------------------------------------------------------------------------------------

        /// <summary>
        /// Checks the signature over the manifest's exact bytes, then reads it, then makes sure its version is newer than
        /// <paramref name="currentVersion"/>. Throws UpdateRejected otherwise.
        /// </summary>
        public static UpdateManifest Check(byte[] manifestBytes, byte[] signatureFile, string publicKeyPem, string currentVersion)
        {
            if (manifestBytes == null || manifestBytes.Length == 0 || manifestBytes.Length > MaxManifestBytes)
                throw new UpdateRejected("manifest", "the update's manifest is missing or too large");
            byte[] sig = ParseSignature(signatureFile);
            if (sig == null) throw new UpdateRejected("signature", "the update's signature file isn't a signature");
            using (var key = PublicKey(publicKeyPem))
            {
                if (!key.VerifyData(manifestBytes, sig, HashAlgorithmName.SHA256))
                    throw new UpdateRejected("signature", "the update's manifest isn't signed with Sound Board's key");
            }

            var m = ParseManifest(manifestBytes);
            if (m == null) throw new UpdateRejected("manifest", "the update's manifest can't be read");
            if (CompareVersions(m.Version, currentVersion) <= 0)
                throw new UpdateRejected("older", "the update is version " + m.Version + ", not newer than " + currentVersion);
            return m;
        }

        /// <summary>Reads a manifest whose signature has been checked. Null if any field is missing or malformed.</summary>
        public static UpdateManifest ParseManifest(byte[] bytes)
        {
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (ArgumentException) { return null; }
            Dictionary<string, object> d;
            try { d = Json.ParseObject(text); } catch { return null; }
            if (d == null) return null;
            var m = new UpdateManifest
            {
                Version = Json.Get(d, "version") as string,
                PublishedUtc = Json.Get(d, "publishedUtc") as string,
            };
            int[] v;
            if (!TryParseVersion(m.Version, out v)) return null;
            string hash = Json.Get(d, "exeSha256") as string;
            if (hash == null || hash.Length != 64) return null;
            m.ExeSha256 = new byte[32];
            for (int i = 0; i < 32; i++)
            {
                int hi = HexValue(hash[2 * i]), lo = HexValue(hash[2 * i + 1]);
                if (hi < 0 || lo < 0) return null;
                m.ExeSha256[i] = (byte)(hi << 4 | lo);
            }
            object size = Json.Get(d, "exeSizeBytes");
            if (size is int) m.ExeSize = (int)size;
            else if (size is long) m.ExeSize = (long)size;
            else return null;
            if (m.ExeSize <= 0 || m.ExeSize > MaxExeBytes) return null;
            return m;
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return -1;                  // lower case only
        }

        /// <summary>"MAJOR.MINOR.PATCH", each 0 to 9999, digits only.</summary>
        public static bool TryParseVersion(string s, out int[] parts)
        {
            parts = null;
            if (s == null) return false;
            string[] bits = s.Split('.');
            if (bits.Length != 3) return false;
            var p = new int[3];
            for (int i = 0; i < 3; i++)
            {
                if (bits[i].Length == 0 || bits[i].Length > 4) return false;
                foreach (char c in bits[i]) if (c < '0' || c > '9') return false;
                p[i] = int.Parse(bits[i]);
            }
            parts = p;
            return true;
        }

        /// <summary>Negative when a is older than b, 0 when the same, positive when newer. Throws on a malformed version.</summary>
        public static int CompareVersions(string a, string b)
        {
            int[] x, y;
            if (!TryParseVersion(a, out x) || !TryParseVersion(b, out y)) throw new UpdateRejected("manifest", "a version isn't MAJOR.MINOR.PATCH");
            for (int i = 0; i < 3; i++) if (x[i] != y[i]) return x[i] < y[i] ? -1 : 1;
            return 0;
        }

        public static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        // ------------------------------------------------------------------------------------------
        // Steps 3 and 4: staging the new exe and checking it through one handle
        // ------------------------------------------------------------------------------------------

        /// <summary>
        /// Writes the update from <paramref name="source"/> into a new random folder under the install folder's staging\ and
        /// checks its size and SHA-256 through the handle it was written with. Other programs may read the file meanwhile, but
        /// none can write, rename or delete it. <paramref name="folderName"/> is for tests.
        /// </summary>
        public static StagedExe Stage(string installDir, Stream source, UpdateManifest m, Action<long> progress = null, Func<string> folderName = null)
        {
            string dir = Path.GetFullPath(installDir).TrimEnd('\\');
            RequirePlainFolder(dir, "the install folder");
            string staging = Path.Combine(dir, "staging");
            if (!Kernel.CreateDirectoryW(staging, IntPtr.Zero) && Marshal.GetLastWin32Error() != ErrorAlreadyExists)
                throw new UpdateRejected("staging", "couldn't make the staging folder");
            RequirePlainFolder(staging, "the staging folder");

            string name = folderName != null ? folderName() : RandomName();
            string folder = Path.Combine(staging, name);
            if (!Kernel.CreateDirectoryW(folder, IntPtr.Zero))
                throw new UpdateRejected("staging", Marshal.GetLastWin32Error() == ErrorAlreadyExists
                    ? "the staging folder for this update already exists" : "couldn't make the staging folder for this update");
            RequirePlainFolder(folder, "the update's staging folder");

            string path = Path.Combine(folder, ExeName);
            SafeFileHandle h = Kernel.CreateFileW(path, GenericRead | GenericWrite | DeleteAccess, FileShareRead, IntPtr.Zero, CreateNew,
                FileAttributeNormal, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                h.Dispose();
                TryRemoveFolder(folder);
                throw new UpdateRejected("staging", "couldn't create the staged file (" + new Win32Exception(err).Message + ")");
            }
            var staged = new StagedExe(new FileStream(h, FileAccess.ReadWrite, 1 << 16, false), folder, path);
            try
            {
                var buffer = new byte[1 << 16];
                long total = 0;
                int n;
                while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += n;
                    if (total > m.ExeSize) throw new UpdateRejected("size", "the update is larger than its manifest says");
                    staged.Stream.Write(buffer, 0, n);
                    if (progress != null) progress(total);
                }
                staged.Stream.Flush(true);
                Verify(staged, m);
                return staged;
            }
            catch
            {
                staged.Dispose();
                throw;
            }
        }

        /// <summary>Step 4 on its own: size and SHA-256 of the staged file, read back through its handle.</summary>
        public static void Verify(StagedExe staged, UpdateManifest m)
        {
            if (staged.Stream.Length != m.ExeSize) throw new UpdateRejected("size", "the update isn't the size its manifest says");
            staged.Stream.Position = 0;
            byte[] hash;
            using (var sha = SHA256.Create()) hash = sha.ComputeHash(staged.Stream);
            if (!FixedTimeEquals(hash, m.ExeSha256)) throw new UpdateRejected("hash", "the update isn't the file its manifest describes");
            staged.Verified = true;
        }

        // ------------------------------------------------------------------------------------------
        // Step 5: the swap
        // ------------------------------------------------------------------------------------------

        /// <summary>
        /// Moves the installed exe aside (a running exe can be renamed) and renames the checked file into its place through
        /// its handle. On any failure the old exe goes back. Returns where the old exe was set aside.
        /// <paramref name="afterSetAside"/> is for tests (it runs between the two renames).
        /// </summary>
        public static string Swap(StagedExe staged, string installDir, Action afterSetAside = null)
        {
            if (staged == null || !staged.Verified || staged.Swapped) throw new UpdateRejected("swap", "nothing checked to install");
            string dir = Path.GetFullPath(installDir).TrimEnd('\\');
            RequirePlainFolder(dir, "the install folder");
            string target = Path.Combine(dir, ExeName);
            string aside = null;
            if (File.Exists(target))
            {
                aside = target + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + RandomName().Substring(0, 6);
                if (!Kernel.MoveFileExW(target, aside, 0))
                    throw new UpdateRejected("swap", "couldn't move the installed exe aside (" + new Win32Exception(Marshal.GetLastWin32Error()).Message + ")");
            }
            try
            {
                if (afterSetAside != null) afterSetAside();
                RenameByHandle(staged.Stream.SafeFileHandle, target);
                staged.Swapped = true;
            }
            catch (Exception ex)
            {
                if (aside != null && !Kernel.MoveFileExW(aside, target, 0)) Kernel.MoveFileExW(aside, target, MoveFileReplaceExisting);
                throw ex as UpdateRejected ?? new UpdateRejected("swap", "couldn't put the update in place: " + ex.Message);
            }
            staged.Dispose();
            return aside;
        }

        private static void RenameByHandle(SafeFileHandle handle, string target)
        {
            // FILE_RENAME_INFO: BOOLEAN ReplaceIfExists; HANDLE RootDirectory; DWORD FileNameLength; WCHAR FileName[]
            byte[] name = Encoding.Unicode.GetBytes(target);
            int nameOffset = IntPtr.Size == 8 ? 20 : 12;
            int size = nameOffset + name.Length + 2;
            IntPtr info = Marshal.AllocHGlobal(size);
            try
            {
                for (int i = 0; i < size; i++) Marshal.WriteByte(info, i, 0);
                Marshal.WriteByte(info, 0, 0);                              // don't replace anything that is there
                Marshal.WriteIntPtr(info, IntPtr.Size == 8 ? 8 : 4, IntPtr.Zero);
                Marshal.WriteInt32(info, IntPtr.Size == 8 ? 16 : 8, name.Length);
                Marshal.Copy(name, 0, info + nameOffset, name.Length);
                if (!Kernel.SetFileInformationByHandle(handle, FileRenameInfoClass, info, (uint)size))
                    throw new UpdateRejected("swap", "couldn't rename the update into place (" + new Win32Exception(Marshal.GetLastWin32Error()).Message + ")");
            }
            finally { Marshal.FreeHGlobal(info); }
        }

        // ------------------------------------------------------------------------------------------

        /// <summary>The folder must exist and be a real folder: not a junction, symbolic link or other reparse point.</summary>
        private static void RequirePlainFolder(string path, string what)
        {
            uint a = Kernel.GetFileAttributesW(path);
            if (a == InvalidFileAttributes || (a & FileAttributeDirectory) == 0) throw new UpdateRejected("staging", what + " isn't a folder");
            if ((a & FileAttributeReparsePoint) != 0) throw new UpdateRejected("staging", what + " is a junction or link");
        }

        private static string RandomName()
        {
            var b = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            var sb = new StringBuilder(32);
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        internal static void TryRemoveFolder(string folder)
        {
            try
            {
                uint a = Kernel.GetFileAttributesW(folder);
                if (a == InvalidFileAttributes || (a & FileAttributeReparsePoint) != 0) return;    // never follow a link
                foreach (string f in Directory.GetFiles(folder)) try { File.Delete(f); } catch { }
                Directory.Delete(folder, false);
            }
            catch { }
        }

        /// <summary>
        /// Leftovers of an update that didn't finish: every folder under the install folder's staging\. Only ever called for
        /// the install folder itself; a junction is removed as a link, never followed.
        /// </summary>
        public static void CleanStaging(string installDir)
        {
            string staging = Path.Combine(Path.GetFullPath(installDir).TrimEnd('\\'), "staging");
            uint a = Kernel.GetFileAttributesW(staging);
            if (a == InvalidFileAttributes) return;
            if ((a & FileAttributeReparsePoint) != 0) { try { Directory.Delete(staging, false); } catch { } return; }
            try
            {
                foreach (string sub in Directory.GetDirectories(staging))
                {
                    uint s = Kernel.GetFileAttributesW(sub);
                    if ((s & FileAttributeReparsePoint) != 0) { try { Directory.Delete(sub, false); } catch { } continue; }
                    TryRemoveFolder(sub);
                }
                foreach (string f in Directory.GetFiles(staging)) try { File.Delete(f); } catch { }
            }
            catch { }
        }

        private const int ErrorAlreadyExists = 183;
        private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, DeleteAccess = 0x00010000;
        private const uint FileShareRead = 0x1;
        private const uint CreateNew = 1;
        private const uint FileAttributeNormal = 0x80, FileAttributeDirectory = 0x10, FileAttributeReparsePoint = 0x400;
        private const uint InvalidFileAttributes = 0xFFFFFFFF;
        private const uint MoveFileReplaceExisting = 0x1;
        private const int FileRenameInfoClass = 3;

        private static class Kernel
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool CreateDirectoryW(string path, IntPtr security);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern uint GetFileAttributesW(string path);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool MoveFileExW(string from, string to, uint flags);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, IntPtr info, uint size);
        }
    }

    /// <summary>The checked update, held open until it is renamed into place or thrown away.</summary>
    internal sealed class StagedExe : IDisposable
    {
        public readonly FileStream Stream;
        public readonly string Folder;
        public readonly string Path;
        public bool Verified;
        public bool Swapped;

        public StagedExe(FileStream stream, string folder, string path)
        {
            Stream = stream;
            Folder = folder;
            Path = path;
        }

        public void Dispose()
        {
            try { Stream.Dispose(); } catch { }
            if (!Swapped) try { File.Delete(Path); } catch { }
            UpdateVerifier.TryRemoveFolder(Folder);
        }
    }
}
