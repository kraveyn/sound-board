using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SoundBoard
{
    /// <summary>
    /// Keeps the files next to SoundBoard.exe the ones it shipped with (the copies it carries inside, see Payload).
    /// At every start, before WebView2 loads, and again whenever something in the folder changes while it runs:
    ///   - a shipped file that is changed or missing is put back. A file is replaced, never written through, so a link
    ///     planted in its place is replaced, not followed;
    ///   - only in the install folder (%LOCALAPPDATA%\Programs\Sound Board), anything unknown is removed: other files and
    ///     folders in ui\ and both connector folders, and in the root any file or folder Sound Board doesn't ship (a DLL,
    ///     an exe, a config, a culture folder). data\ and staging\ are never touched, and a junction or link is removed
    ///     as a link, never followed. Anywhere else (dist\, a copy run from elsewhere) nothing is ever deleted.
    /// The watcher stands down for good as soon as SoundBoard.exe in the folder is no longer the file this copy runs from
    /// (a newer build or an update replaced it), so it never fights a build or an update.
    /// </summary>
    internal static class AppFiles
    {
        public const string ExeName = "SoundBoard.exe";
        public static readonly string[] Folders = { "ui", "browser-extension", "browser-extension-firefox" };
        private static readonly string[] NeverTouched = { "data", "staging" };

        public sealed class Result
        {
            public int Restored, Removed, Skipped;
            public bool Any { get { return Restored + Removed + Skipped > 0; } }
            public override string ToString()
            {
                return "put back " + Restored + ", removed " + Removed + (Skipped > 0 ? ", couldn't fix " + Skipped : "");
            }
        }

        private static Dictionary<string, byte[]> _payload;     // relative path (backslashes) -> bytes, read once

        /// <summary>The shipped files, by path relative to the app folder. Empty when this exe carries none (tests).</summary>
        internal static Dictionary<string, byte[]> Shipped()
        {
            if (_payload != null) return _payload;
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            using (var s = Payload.Open())
            {
                if (s != null)
                    using (var zip = new ZipArchive(s, ZipArchiveMode.Read))
                        foreach (var entry in zip.Entries)
                        {
                            string rel = entry.FullName.Replace('/', '\\');
                            if (rel.Length == 0 || rel.EndsWith("\\")) continue;
                            if (!SafeRelative(rel)) continue;
                            using (var e = entry.Open())
                            using (var m = new MemoryStream())
                            {
                                e.CopyTo(m);
                                files[rel] = m.ToArray();
                            }
                        }
            }
            return _payload = files;
        }

        /// <summary>A plain relative path inside the folder: no drive, no root, no "..", no stream names.</summary>
        internal static bool SafeRelative(string rel)
        {
            if (string.IsNullOrEmpty(rel) || rel.StartsWith("\\") || rel.IndexOf(':') >= 0) return false;
            foreach (string part in rel.Split('\\'))
                if (part.Length == 0 || part == "." || part == "..") return false;
            return rel.IndexOfAny(Path.GetInvalidPathChars()) < 0;
        }

        /// <summary>Puts back what changed; with <paramref name="clean"/> (install folder only) also removes what is unknown.</summary>
        public static Result Sync(string dir, bool clean)
        {
            return Sync(dir, clean, Shipped());
        }

        internal static Result Sync(string dir, bool clean, Dictionary<string, byte[]> shipped)
        {
            var r = new Result();
            string root = Path.GetFullPath(dir).TrimEnd('\\');
            if (shipped.Count == 0) return r;
            uint rootAttr = Kernel.GetFileAttributesW(root);
            if (rootAttr == Invalid || (rootAttr & Directory_) == 0 || (rootAttr & Reparse) != 0) { r.Skipped++; return r; }

            foreach (var kv in shipped)
            {
                string path = root + "\\" + kv.Key;
                if (!PlainFolders(root, Path.GetDirectoryName(path), clean)) { r.Skipped++; continue; }
                uint a = Kernel.GetFileAttributesW(path);
                if (a != Invalid && (a & Directory_) != 0)
                {
                    // a folder (or a link to one) where a file belongs
                    if (!clean) { r.Skipped++; continue; }
                    DeleteTree(path, r);
                }
                else if (a != Invalid && (a & Reparse) == 0 && SameBytes(path, kv.Value)) continue;
                if (Replace(path, kv.Value)) r.Restored++; else r.Skipped++;
            }
            if (!clean) return r;

            // the root: only what Sound Board ships, its exe, and the folders it keeps
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ExeName };
            foreach (string f in Folders) keep.Add(f);
            foreach (string f in NeverTouched) keep.Add(f);
            foreach (string rel in shipped.Keys) if (rel.IndexOf('\\') < 0) keep.Add(rel);
            foreach (string entry in Entries(root))
            {
                string name = Path.GetFileName(entry);
                if (keep.Contains(name)) continue;
                DeleteTree(entry, r);
            }
            // ui\ and the connector folders hold only this version's files
            foreach (string folder in Folders) CleanFolder(root, root + "\\" + folder, shipped, r);
            return r;
        }

        /// <summary>Every folder from the app folder down to <paramref name="folder"/> exists and is a real folder.</summary>
        private static bool PlainFolders(string root, string folder, bool clean)
        {
            if (string.Equals(folder, root, StringComparison.OrdinalIgnoreCase)) return true;
            if (!PlainFolders(root, Path.GetDirectoryName(folder), clean)) return false;
            uint a = Kernel.GetFileAttributesW(folder);
            if (a != Invalid && (a & Directory_) != 0 && (a & Reparse) == 0) return true;
            if (a != Invalid)
            {
                if (!clean) return false;                   // a link or a file in the way: only the install folder fixes it
                DeleteTree(folder, new Result());
            }
            Kernel.CreateDirectoryW(folder, IntPtr.Zero);
            return IsPlainFolder(folder);
        }

        /// <summary>A real folder: there, and not a junction or other link.</summary>
        public static bool IsPlainFolder(string path)
        {
            uint a = Kernel.GetFileAttributesW(path);
            return a != Invalid && (a & Directory_) != 0 && (a & Reparse) == 0;
        }

        private static void CleanFolder(string root, string folder, Dictionary<string, byte[]> shipped, Result r)
        {
            uint a = Kernel.GetFileAttributesW(folder);
            if (a == Invalid || (a & Directory_) == 0 || (a & Reparse) != 0) return;
            foreach (string entry in Entries(folder))
            {
                uint e = Kernel.GetFileAttributesW(entry);
                if (e == Invalid) continue;
                if ((e & Directory_) != 0 && (e & Reparse) == 0)
                {
                    CleanFolder(root, entry, shipped, r);
                    if (!HoldsShipped(root, entry, shipped)) DeleteTree(entry, r);
                    continue;
                }
                string rel = entry.Substring(root.Length + 1);
                if ((e & Reparse) != 0 || (e & Directory_) != 0 || !shipped.ContainsKey(rel)) DeleteTree(entry, r);
            }
        }

        private static bool HoldsShipped(string root, string folder, Dictionary<string, byte[]> shipped)
        {
            string prefix = folder.Substring(root.Length + 1) + "\\";
            foreach (string rel in shipped.Keys) if (rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>The names in a folder, without following anything.</summary>
        private static List<string> Entries(string folder)
        {
            var list = new List<string>();
            try { foreach (string e in Directory.EnumerateFileSystemEntries(folder)) list.Add(e); } catch { }
            return list;
        }

        /// <summary>Removes a file, a folder with what is in it, or a link (as a link: what it points to is left alone).</summary>
        internal static void DeleteTree(string path, Result r)
        {
            uint a = Kernel.GetFileAttributesW(path);
            if (a == Invalid) return;
            try
            {
                if ((a & Reparse) != 0)
                {
                    bool ok = (a & Directory_) != 0 ? Kernel.RemoveDirectoryW(path) : Kernel.DeleteFileW(path);
                    if (ok) r.Removed++; else r.Skipped++;
                    return;
                }
                if ((a & Directory_) != 0)
                {
                    foreach (string e in Entries(path)) DeleteTree(e, r);
                    if (Kernel.RemoveDirectoryW(path)) r.Removed++; else r.Skipped++;
                    return;
                }
                if ((a & ReadOnly) != 0) Kernel.SetFileAttributesW(path, a & ~ReadOnly);
                if (Kernel.DeleteFileW(path)) r.Removed++;
                else if (!IsSetAside(path)) r.Skipped++;        // a set-aside file still in use goes next time
            }
            catch { r.Skipped++; }
        }

        private static bool IsSetAside(string path) { return Path.GetFileName(path).IndexOf(".old-", StringComparison.OrdinalIgnoreCase) > 0; }

        /// <summary>
        /// Writes the file anew next to its place and moves it over the old entry, so a link in the way is replaced and
        /// not written through. A file in use (a loaded DLL) can't be replaced but can be renamed: it is set aside first.
        /// </summary>
        internal static bool Replace(string path, byte[] bytes)
        {
            string temp = path + ".new-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    f.Write(bytes, 0, bytes.Length);
                    f.Flush(true);
                }
                if (Kernel.MoveFileExW(temp, path, ReplaceExisting | WriteThrough)) return true;
                string aside = path + ".old-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
                if (Kernel.MoveFileExW(path, aside, 0) && Kernel.MoveFileExW(temp, path, WriteThrough)) return true;
            }
            catch { }
            try { File.Delete(temp); } catch { }
            return false;
        }

        private static bool SameBytes(string path, byte[] bytes)
        {
            try
            {
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (f.Length != bytes.Length) return false;
                    using (var sha = SHA256.Create())
                    {
                        byte[] a = sha.ComputeHash(bytes), b = sha.ComputeHash(f);
                        int diff = 0;
                        for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
                        return diff == 0;
                    }
                }
            }
            catch { return false; }
        }

        /// <summary>Removes files set aside by an install or an update (anywhere in the install folder, never through a link).</summary>
        public static void RemoveSetAside(string dir)
        {
            string root = Path.GetFullPath(dir).TrimEnd('\\');
            if (IsPlainFolder(root)) RemoveSetAsideIn(root, new Result(), 0);
        }

        private static void RemoveSetAsideIn(string folder, Result r, int depth)
        {
            if (depth > 8) return;
            foreach (string e in Entries(folder))
            {
                uint a = Kernel.GetFileAttributesW(e);
                if (a == Invalid || (a & Reparse) != 0) continue;
                string name = Path.GetFileName(e);
                if ((a & Directory_) != 0)
                {
                    if (depth == 0 && Array.Exists(NeverTouched, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))) continue;
                    RemoveSetAsideIn(e, r, depth + 1);
                }
                else if (IsSetAside(e)) DeleteTree(e, r);
            }
        }

        // ------------------------------------------------------------------------------------------
        // The watcher

        private static FileSystemWatcher _watcher;
        private static Timer _timer;
        private static string _dir;
        private static bool _clean, _stoodDown;
        private static long[] _ownExe;
        private static readonly object _gate = new object();

        /// <summary>Starts watching the app folder (the files of this copy) and fixing what changes.</summary>
        public static void Watch(string dir, bool clean)
        {
            _dir = Path.GetFullPath(dir).TrimEnd('\\');
            _clean = clean;
            _ownExe = FileId(Path.Combine(_dir, ExeName));
            if (_ownExe == null || Shipped().Count == 0) return;
            _timer = new Timer(_ => Check(), null, Timeout.Infinite, Timeout.Infinite);
            try
            {
                _watcher = new FileSystemWatcher(_dir)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
                };
                FileSystemEventHandler changed = (s, e) => { if (Matters(e.FullPath)) Soon(); };
                _watcher.Changed += changed;
                _watcher.Created += changed;
                _watcher.Deleted += changed;
                _watcher.Renamed += (s, e) => { if (Matters(e.FullPath) || Matters(e.OldFullPath)) Soon(); };
                _watcher.Error += (s, e) => Soon();
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) { Log.Write("app files: can't watch the folder (" + ex.GetType().Name + ")"); }
        }

        private static bool Matters(string path)
        {
            if (path == null || !path.StartsWith(_dir + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            string rel = path.Substring(_dir.Length + 1);
            foreach (string n in NeverTouched)
                if (rel.Equals(n, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(n + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static void Soon()
        {
            try { _timer.Change(1500, Timeout.Infinite); } catch { }
        }

        private static void Check()
        {
            lock (_gate)
            {
                if (_stoodDown) return;
                var now = FileId(Path.Combine(_dir, ExeName));
                if (now == null || now[0] != _ownExe[0] || now[1] != _ownExe[1])
                {
                    StandDown("SoundBoard.exe was replaced (a newer build or an update): this copy no longer checks the folder");
                    return;
                }
                var r = Sync(_dir, _clean);
                if (r.Any) Log.Write("app files changed while running: " + r);
            }
        }

        public static void StandDown(string why)
        {
            lock (_gate)
            {
                if (_stoodDown) return;
                _stoodDown = true;
                try { if (_watcher != null) _watcher.EnableRaisingEvents = false; } catch { }
                if (why != null) Log.Write("app files: " + why);
            }
        }

        /// <summary>The file's identity (volume and file index), or null when it can't be opened.</summary>
        internal static long[] FileId(string path)
        {
            using (SafeFileHandle h = Kernel.CreateFileW(path, 0x80 /* FILE_READ_ATTRIBUTES */, 7, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                ByHandleFileInformation info;
                if (!Kernel.GetFileInformationByHandle(h, out info)) return null;
                return new[] { (long)info.VolumeSerialNumber, ((long)info.FileIndexHigh << 32) | info.FileIndexLow };
            }
        }

        private const uint Invalid = 0xFFFFFFFF, Directory_ = 0x10, Reparse = 0x400, ReadOnly = 0x1;
        private const uint ReplaceExisting = 0x1, WriteThrough = 0x8;

        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public long CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        private static class Kernel
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern uint GetFileAttributesW(string path);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool SetFileAttributesW(string path, uint attributes);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool CreateDirectoryW(string path, IntPtr security);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool RemoveDirectoryW(string path);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool DeleteFileW(string path);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool MoveFileExW(string from, string to, uint flags);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation info);
        }
    }
}
