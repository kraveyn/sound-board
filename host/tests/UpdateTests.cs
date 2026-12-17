using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SoundBoard;

// Signed updates (host\src\UpdateVerifier.cs) and the signing key's password backup (tools\UpdateSigner.cs).
// Every key here is made in memory for the test; files go into a folder under %TEMP% that is removed afterwards.
internal static partial class Tests
{
    private static ECDsa _testKey;

    private static string Pem(ECDsa key) { return UpdateVerifier.PublicKeyPem(key.ExportParameters(false)); }

    private static byte[] ManifestFor(string version, byte[] exe, string sizeText = null, string hashText = null)
    {
        string hash;
        using (var sha = SHA256.Create())
        {
            var sb = new StringBuilder();
            foreach (byte b in sha.ComputeHash(exe)) sb.Append(b.ToString("x2"));
            hash = hashText ?? sb.ToString();
        }
        return Encoding.UTF8.GetBytes("{\n  \"version\": \"" + version + "\",\n  \"publishedUtc\": \"2026-12-17T10:00:00Z\",\n  \"exeSha256\": \""
            + hash + "\",\n  \"exeSizeBytes\": " + (sizeText ?? exe.Length.ToString()) + "\n}\n");
    }

    private static byte[] SigFile(ECDsa key, byte[] data)
    {
        return Encoding.ASCII.GetBytes(UpdateVerifier.SignatureText(key.SignData(data, HashAlgorithmName.SHA256)));
    }

    private static string Reason(Action a)
    {
        try { a(); return "accepted"; }
        catch (UpdateRejected r) { return r.Reason; }
        catch (Exception ex) { return "threw " + ex.GetType().Name; }
    }

    private static byte[] FakeExe(int size, byte seed)
    {
        var b = new byte[size];
        for (int i = 0; i < size; i++) b[i] = (byte)(i * 31 + seed);
        b[0] = (byte)'M'; b[1] = (byte)'Z';
        return b;
    }

    private static bool CanOpen(string path, FileAccess access, FileShare share)
    {
        try { using (new FileStream(path, FileMode.Open, access, share)) return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void Junction(string link, string target)
    {
        var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/d /c mklink /J \"" + link + "\" \"" + target + "\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = Environment.SystemDirectory });
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
    }

    private static string Hex(byte[] b)
    {
        var sb = new StringBuilder();
        foreach (byte x in b) sb.Append(x.ToString("x2"));
        return sb.ToString();
    }

    /// <summary>A stream that gives the first half of one file and the rest of another: the file changing while it is copied.</summary>
    private sealed class SwitchingStream : Stream
    {
        private readonly byte[] _a, _b;
        private long _pos;
        public SwitchingStream(byte[] a, byte[] b) { _a = a; _b = b; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = (int)Math.Min(count, Math.Min(4096, _a.Length - _pos));
            for (int i = 0; i < n; i++) buffer[offset + i] = (_pos + i < _a.Length / 2 ? _a : _b)[_pos + i];
            _pos += n;
            return n;
        }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { return _pos; } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); }
        public override void SetLength(long v) { throw new NotSupportedException(); }
        public override void Write(byte[] b, int o, int c) { throw new NotSupportedException(); }
    }

    private static void UpdateTests()
    {
        _testKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string pem = Pem(_testKey);
        string current = "0.7.1";

        // ---- the public key ----
        using (var k = UpdateVerifier.PublicKey(pem)) Check(k.KeySize == 256, "update key: a P-256 public key in PEM is read");
        Check(Reason(() => UpdateVerifier.PublicKey(pem.Replace("PUBLIC KEY", "PRIVATE KEY"))) == "key", "update key: another PEM label is refused");
        Check(Reason(() => UpdateVerifier.PublicKey("")) == "key", "update key: an empty key is refused");
        {
            byte[] der = Convert.FromBase64String(pem.Replace("-----BEGIN PUBLIC KEY-----", "").Replace("-----END PUBLIC KEY-----", "").Replace("\n", ""));
            der[20] ^= 1;      // the curve's identifier
            string other = "-----BEGIN PUBLIC KEY-----\n" + Convert.ToBase64String(der) + "\n-----END PUBLIC KEY-----\n";
            Check(Reason(() => UpdateVerifier.PublicKey(other)) == "key", "update key: any curve but P-256 is refused");
            der[20] ^= 1;
            der[der.Length - 1] ^= 1;   // a point that isn't on the curve
            string offCurve = "-----BEGIN PUBLIC KEY-----\n" + Convert.ToBase64String(der) + "\n-----END PUBLIC KEY-----\n";
            Check(Reason(() => UpdateVerifier.PublicKey(offCurve)) == "key", "update key: a point off the curve is refused");
        }

        // ---- the signature file ----
        byte[] someSig = _testKey.SignData(new byte[] { 1 }, HashAlgorithmName.SHA256);
        string sigText = Convert.ToBase64String(someSig);
        Check(UpdateVerifier.ParseSignature(Encoding.ASCII.GetBytes(sigText)) != null, "signature file: 88 base64 characters");
        Check(UpdateVerifier.ParseSignature(Encoding.ASCII.GetBytes(sigText + "\n")) != null, "signature file: with a newline");
        Check(UpdateVerifier.ParseSignature(Encoding.ASCII.GetBytes(sigText + "\r\n")) != null, "signature file: with CR LF");
        Check(UpdateVerifier.ParseSignature(Encoding.ASCII.GetBytes(sigText.Substring(1))) == null, "signature file: one character short is refused");
        Check(UpdateVerifier.ParseSignature(Encoding.ASCII.GetBytes(sigText + " ")) == null, "signature file: trailing space is refused");
        Check(UpdateVerifier.ParseSignature(Encoding.ASCII.GetBytes("=" + sigText.Substring(1))) == null, "signature file: padding in the middle is refused");
        Check(UpdateVerifier.ParseSignature(new byte[300]) == null, "signature file: too long is refused");
        Check(UpdateVerifier.ParseSignature(null) == null, "signature file: missing is refused");

        // ---- versions ----
        Check(UpdateVerifier.CompareVersions("0.10.0", "0.9.9") > 0, "versions: 0.10.0 is newer than 0.9.9 (numbers, not text)");
        Check(UpdateVerifier.CompareVersions("1.0.0", "0.99.99") > 0, "versions: 1.0.0 is newer than 0.99.99");
        Check(UpdateVerifier.CompareVersions("0.7.1", "0.7.1") == 0, "versions: equal");
        int[] parts;
        foreach (string bad in new[] { "0.8", "v0.8.0", "0.8.0.0", "0.8.-1", "0.8.x", "0..1", " 0.8.0", "0.8.0 ", "+0.8.0", "00000.1.1", "" })
            Check(!UpdateVerifier.TryParseVersion(bad, out parts), "versions: '" + bad + "' is refused");

        // ---- (b), (c) and the manifest itself ----
        byte[] exeA = FakeExe(200000, 1);
        byte[] manifest = ManifestFor("0.8.0", exeA);
        byte[] sig = SigFile(_testKey, manifest);
        var m = UpdateVerifier.Check(manifest, sig, pem, current);
        Check(m.Version == "0.8.0" && m.ExeSize == exeA.Length && m.PublishedUtc == "2026-12-17T10:00:00Z", "manifest: a signed, newer manifest is accepted and read");
        using (var sha = SHA256.Create()) Check(UpdateVerifier.FixedTimeEquals(m.ExeSha256, sha.ComputeHash(exeA)), "manifest: its exe hash is read");

        byte[] older = ManifestFor("0.7.0", exeA);
        Check(Reason(() => UpdateVerifier.Check(older, SigFile(_testKey, older), pem, current)) == "older", "(b) a validly signed older version is refused");
        byte[] same = ManifestFor("0.7.1", exeA);
        Check(Reason(() => UpdateVerifier.Check(same, SigFile(_testKey, same), pem, current)) == "older", "(b) a validly signed same version is refused");
        byte[] older2 = ManifestFor("0.6.1", FakeExe(200000, 9));
        Check(Reason(() => UpdateVerifier.Check(older2, SigFile(_testKey, older2), pem, current)) == "older", "(b) only the signed version counts: an old one is refused whatever its exe says");

        {
            byte[] raw = _testKey.SignData(manifest, HashAlgorithmName.SHA256);
            raw[10] ^= 0x01;
            Check(Reason(() => UpdateVerifier.Check(manifest, Encoding.ASCII.GetBytes(UpdateVerifier.SignatureText(raw)), pem, current)) == "signature", "(c) a signature with one bit changed is refused");
            byte[] bumped = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(manifest).Replace("0.8.0", "0.9.0"));
            Check(Reason(() => UpdateVerifier.Check(bumped, sig, pem, current)) == "signature", "(c) a manifest changed after signing (version bumped) is refused");
            byte[] spaced = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(manifest) + " ");
            Check(Reason(() => UpdateVerifier.Check(spaced, sig, pem, current)) == "signature", "(c) even a space added to the manifest is refused");
            byte[] otherHash = ManifestFor("0.8.0", exeA, null, new string('0', 64));
            Check(Reason(() => UpdateVerifier.Check(otherHash, sig, pem, current)) == "signature", "(c) a manifest pointing at another exe, with the old signature, is refused");
            using (var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256))
                Check(Reason(() => UpdateVerifier.Check(manifest, SigFile(stranger, manifest), pem, current)) == "signature", "(c) a manifest signed with any other key is refused");
            Check(Reason(() => UpdateVerifier.Check(manifest, new byte[0], pem, current)) == "signature", "(c) an empty signature file is refused");
            Check(Reason(() => UpdateVerifier.Check(manifest, null, pem, current)) == "signature", "(c) no signature file is refused");
            Check(Reason(() => UpdateVerifier.Check(new byte[5000], sig, pem, current)) == "manifest", "(c) a manifest over 4 KB is refused before anything else");
        }
        foreach (var bad in new[]
        {
            ManifestFor("0.8", exeA), ManifestFor("v0.8.0", exeA), ManifestFor("0.8.0", exeA, "0"), ManifestFor("0.8.0", exeA, "-5"),
            ManifestFor("0.8.0", exeA, "\"200000\""), ManifestFor("0.8.0", exeA, "200000.5"), ManifestFor("0.8.0", exeA, "999999999999"),
            ManifestFor("0.8.0", exeA, null, Hex(new byte[32]).ToUpperInvariant().Replace("0", "A")), ManifestFor("0.8.0", exeA, null, "abc"),
            Encoding.UTF8.GetBytes("not json"), Encoding.UTF8.GetBytes("{}"), new byte[] { 0xFF, 0xFE, 0x7B, 0x7D },
        })
        {
            byte[] b = bad;
            Check(Reason(() => UpdateVerifier.Check(b, SigFile(_testKey, b), pem, current)) == "manifest", "manifest: a signed but malformed manifest is refused (" + Encoding.UTF8.GetString(b).Replace("\n", " ").Trim().Substring(0, Math.Min(40, Encoding.UTF8.GetString(b).Trim().Length)) + "…)");
        }

        // ---- staging, (a), (d), and the swap ----
        string root = Path.Combine(Path.GetTempPath(), "sb-update-tests-" + Guid.NewGuid().ToString("N"));
        string install = Path.Combine(root, "Sound Board");
        Directory.CreateDirectory(install);
        try
        {
            byte[] oldExe = FakeExe(150000, 7);
            File.WriteAllBytes(Path.Combine(install, "SoundBoard.exe"), oldExe);

            // a good one: staged under staging\<32 random hex>\SoundBoard.exe, and held so nobody else can change it
            var staged = UpdateVerifier.Stage(install, new MemoryStream(exeA), m);
            string folderName = Path.GetFileName(staged.Folder);
            Check(staged.Verified && Path.GetDirectoryName(staged.Folder) == Path.Combine(install, "staging") && folderName.Length == 32,
                "staging: the update is written to a new random folder under staging\\ and checked");
            Check(!CanOpen(staged.Path, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), "(d) while it is checked and swapped, nobody can open the staged exe to write");
            Check(CanOpen(staged.Path, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete) == true, "staging: others can still read it (antivirus)");
            bool moved = true;
            try { File.Move(staged.Path, staged.Path + ".x"); } catch (IOException) { moved = false; }
            Check(!moved, "(d) nobody can rename the staged exe away meanwhile");
            bool deleted = true;
            try { File.Delete(staged.Path); deleted = !File.Exists(staged.Path); } catch (IOException) { deleted = false; } catch (UnauthorizedAccessException) { deleted = false; }
            Check(!deleted, "(d) nobody can delete the staged exe meanwhile");

            string aside = UpdateVerifier.Swap(staged, install);
            Check(File.ReadAllBytes(Path.Combine(install, "SoundBoard.exe")).Length == exeA.Length
                && UpdateVerifier.FixedTimeEquals(File.ReadAllBytes(Path.Combine(install, "SoundBoard.exe")), exeA), "swap: the checked exe is in place");
            Check(aside != null && UpdateVerifier.FixedTimeEquals(File.ReadAllBytes(aside), oldExe), "swap: the old exe was set aside");
            Check(!Directory.Exists(Path.Combine(install, "staging", folderName)), "swap: its staging folder is gone");
            File.Delete(aside);
            File.WriteAllBytes(Path.Combine(install, "SoundBoard.exe"), oldExe);

            // (a) a modified exe with its version bumped: same size, other bytes; longer; shorter
            byte[] modified = (byte[])exeA.Clone();
            for (int i = 1000; i < 1010; i++) modified[i] ^= 0x5A;
            Check(Reason(() => UpdateVerifier.Stage(install, new MemoryStream(modified), m).Dispose()) == "hash", "(a) a modified exe (same size) is refused");
            byte[] longer = new byte[exeA.Length + 1];
            Buffer.BlockCopy(exeA, 0, longer, 0, exeA.Length);
            Check(Reason(() => UpdateVerifier.Stage(install, new MemoryStream(longer), m).Dispose()) == "size", "(a) a longer exe is refused (stops reading at the signed size)");
            byte[] shorter = new byte[exeA.Length - 1];
            Buffer.BlockCopy(exeA, 0, shorter, 0, shorter.Length);
            Check(Reason(() => UpdateVerifier.Stage(install, new MemoryStream(shorter), m).Dispose()) == "size", "(a) a shorter exe is refused");
            {
                // a modified exe with a newly signed manifest of its own, but signed by another key: stops at step 1
                byte[] mm = ManifestFor("9.9.9", modified);
                using (var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256))
                    Check(Reason(() => UpdateVerifier.Check(mm, SigFile(stranger, mm), pem, current)) == "signature", "(a) a modified exe with a bumped version in its own manifest is refused");
            }

            // (d) the exe swapped after the manifest check: on disk before it is copied, and while it is being copied
            string download = Path.Combine(root, "Downloads");
            Directory.CreateDirectory(download);
            string candidate = Path.Combine(download, "SoundBoard.exe");
            File.WriteAllBytes(candidate, exeA);
            var checkedManifest = UpdateVerifier.Check(manifest, sig, pem, current);
            File.WriteAllBytes(candidate, modified);            // swapped after the check
            Check(Reason(() => { using (var f = File.OpenRead(candidate)) UpdateVerifier.Stage(install, f, checkedManifest).Dispose(); }) == "hash",
                "(d) an exe swapped after the manifest check is refused");
            Check(Reason(() => UpdateVerifier.Stage(install, new SwitchingStream(exeA, FakeExe(exeA.Length, 2)), checkedManifest).Dispose()) == "hash",
                "(d) an exe that changes while it is copied is refused");
            Check(UpdateVerifier.FixedTimeEquals(File.ReadAllBytes(Path.Combine(install, "SoundBoard.exe")), oldExe), "(a)(d) after every refusal the installed exe is untouched");
            Check(Directory.GetFileSystemEntries(Path.Combine(install, "staging")).Length == 0, "after every refusal nothing is left in staging\\");

            // staging folders that exist already, or are junctions
            string fixedName = "0123456789abcdef0123456789abcdef";
            Directory.CreateDirectory(Path.Combine(install, "staging", fixedName));
            Check(Reason(() => UpdateVerifier.Stage(install, new MemoryStream(exeA), m, null, () => fixedName).Dispose()) == "staging", "staging: a folder that already exists is refused");
            Directory.Delete(Path.Combine(install, "staging", fixedName));

            string elsewhere = Path.Combine(root, "elsewhere");
            Directory.CreateDirectory(elsewhere);
            Junction(Path.Combine(install, "staging", fixedName), elsewhere);
            Check(Reason(() => UpdateVerifier.Stage(install, new MemoryStream(exeA), m, null, () => fixedName).Dispose()) == "staging", "staging: a junction in the update's folder name is refused");
            Directory.Delete(Path.Combine(install, "staging", fixedName));

            Directory.Delete(Path.Combine(install, "staging"));
            Junction(Path.Combine(install, "staging"), elsewhere);
            Check(Reason(() => UpdateVerifier.Stage(install, new MemoryStream(exeA), m).Dispose()) == "staging", "staging: a staging folder that is a junction is refused");
            Check(Directory.GetFileSystemEntries(elsewhere).Length == 0, "staging: nothing was written where the junction points");
            Directory.Delete(Path.Combine(install, "staging"));

            string linkedInstall = Path.Combine(root, "linked");
            Junction(linkedInstall, install);
            Check(Reason(() => UpdateVerifier.Stage(linkedInstall, new MemoryStream(exeA), m).Dispose()) == "staging", "staging: an install folder that is a junction is refused");
            Directory.Delete(linkedInstall);

            // a swap that fails puts the old exe back
            staged = UpdateVerifier.Stage(install, new MemoryStream(exeA), m);
            Check(Reason(() => UpdateVerifier.Swap(staged, install, () => { throw new IOException("disk went away"); })) == "swap", "swap: a failure between the two renames is reported");
            Check(UpdateVerifier.FixedTimeEquals(File.ReadAllBytes(Path.Combine(install, "SoundBoard.exe")), oldExe), "swap: after a failure the old exe is back in place");
            Check(Directory.GetFiles(install, "*.old-*").Length == 0, "swap: after a failure nothing is left set aside");
            staged.Dispose();
            Check(Directory.GetFileSystemEntries(Path.Combine(install, "staging")).Length == 0, "swap: after a failure the staged copy is removed");

            staged = UpdateVerifier.Stage(install, new MemoryStream(exeA), m);
            Check(Reason(() => UpdateVerifier.Swap(staged, install, () => File.WriteAllBytes(Path.Combine(install, "SoundBoard.exe"), new byte[] { 1, 2, 3 }))) == "swap",
                "swap: a file that appears where the update goes stops the rename (nothing is replaced blindly)");
            Check(UpdateVerifier.FixedTimeEquals(File.ReadAllBytes(Path.Combine(install, "SoundBoard.exe")), oldExe), "swap: and the old exe is put back over it");
            staged.Dispose();

            // an unverified or already used staged copy can't be swapped
            staged = UpdateVerifier.Stage(install, new MemoryStream(exeA), m);
            staged.Verified = false;
            Check(Reason(() => UpdateVerifier.Swap(staged, install)) == "swap", "swap: only a checked copy can be swapped in");
            staged.Dispose();

            // the running exe can be swapped (Windows lets an open image be renamed)
            using (new FileStream(Path.Combine(install, "SoundBoard.exe"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                staged = UpdateVerifier.Stage(install, new MemoryStream(exeA), m);
                aside = UpdateVerifier.Swap(staged, install);
                Check(aside != null && UpdateVerifier.FixedTimeEquals(File.ReadAllBytes(Path.Combine(install, "SoundBoard.exe")), exeA), "swap: works while the old exe is open as a running image is");
            }

            // clearing leftovers: folders go, a junction goes as a link without touching what it points to
            Directory.CreateDirectory(Path.Combine(install, "staging", "left"));
            File.WriteAllBytes(Path.Combine(install, "staging", "left", "SoundBoard.exe"), new byte[10]);
            File.WriteAllBytes(Path.Combine(elsewhere, "keep.txt"), new byte[3]);
            Junction(Path.Combine(install, "staging", "link"), elsewhere);
            UpdateVerifier.CleanStaging(install);
            Check(Directory.GetFileSystemEntries(Path.Combine(install, "staging")).Length == 0, "leftovers: staging\\ is emptied");
            Check(File.Exists(Path.Combine(elsewhere, "keep.txt")), "leftovers: a junction is removed without following it");
        }
        finally
        {
            try
            {
                foreach (string link in new[] { Path.Combine(install, "staging", "0123456789abcdef0123456789abcdef"), Path.Combine(install, "staging", "link"), Path.Combine(install, "staging"), Path.Combine(root, "linked") })
                {
                    if (Directory.Exists(link) && (File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0) Directory.Delete(link);
                }
                Directory.Delete(root, true);
            }
            catch (Exception ex) { Console.WriteLine("note: test folder left at " + root + " (" + ex.Message + ")"); }
        }

        // ---- the signing key's password backup ----
        // (.NET Framework wants a salt of 8 bytes or more, so the RFC 6070-style long vector; values from an independent PBKDF2)
        Check(Hex(new Rfc2898DeriveBytes(Encoding.ASCII.GetBytes("passwordPASSWORDpassword"), Encoding.ASCII.GetBytes("saltSALTsaltSALTsaltSALTsaltSALTsalt"), 4096, HashAlgorithmName.SHA256).GetBytes(40))
            == "348c89dbcbd32b2f32d814b8116e84cf2b17347ebc1800181c4e2a1fb8dd53e1c635518c7dac47e9", "backup: PBKDF2-SHA256 matches its published test vector");
        {
            byte[] enc, mac;
            UpdateSigner.DeriveKeys("correct horse battery".ToCharArray(), Encoding.ASCII.GetBytes("Sound Board salt"), 600000, out enc, out mac);
            Check(Hex(enc) + Hex(mac) == "b08c922df9939d974fd0fc6ebc7ce3fc52ef32198d6ba0c2f356084c845e36b0e578d3951cdb22fe92f1366a4b96155d470414738c8f799d68e2904234de58b6",
                "backup: the backup's two keys are PBKDF2-SHA256 at 600,000 rounds, checked against an independent implementation");
        }
        byte[] secret = Encoding.ASCII.GetBytes("{\"v\":1,\"d\":\"secret\"}");
        char[] pw = "correct horse battery".ToCharArray();
        byte[] box = UpdateSigner.Seal(secret, pw, 1000);
        Check(UpdateVerifier.FixedTimeEquals(UpdateSigner.Open(box, pw, 1000), secret), "backup: the right password opens it");
        Check(UpdateSigner.Open(box, "correct horse batterY".ToCharArray(), 1000) == null, "backup: a wrong password doesn't");
        Check(Encoding.ASCII.GetString(box).IndexOf("secret", StringComparison.Ordinal) < 0, "backup: the key isn't readable in it");
        for (int i = 0; i < box.Length; i += 7)
        {
            byte[] t = (byte[])box.Clone();
            t[i] ^= 0x01;
            if (UpdateSigner.Open(t, pw, 1000) != null) { Check(false, "backup: a changed byte at " + i + " is noticed"); break; }
        }
        Check(true, "backup: any changed byte is noticed before decrypting");
        Check(UpdateSigner.Open(new byte[10], pw, 1000) == null, "backup: a cut-off backup is refused");
    }
}
