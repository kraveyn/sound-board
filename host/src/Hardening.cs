using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace System.Runtime.CompilerServices
{
    /// <summary>The compiler turns a method marked with this into the module initializer: the runtime calls it before
    /// anything else in SoundBoard.exe runs, Main and Program's static fields included. .NET Framework has no such
    /// attribute of its own; the compiler only looks for the name.</summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    internal sealed class ModuleInitializerAttribute : Attribute { }
}

namespace SoundBoard
{
    /// <summary>
    /// Where Windows may look for DLLs. By default a DLL loaded by name is looked for in the exe's own folder first, so
    /// a DLL with a system name dropped next to SoundBoard.exe (in Downloads, say) would be loaded in place of Windows'
    /// own. From the first moment SoundBoard.exe's own code runs, only System32 is searched.
    /// </summary>
    internal static class DllSearch
    {
        public const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x00000800;

        [ModuleInitializer]
        internal static void Harden()
        {
            if (!SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32))
                Environment.FailFast("Sound Board could not limit where Windows loads DLLs from (error " + Marshal.GetLastWin32Error() + ").");
            // takes the current folder out of the search as well (LoadLibrary calls that pass their own flags)
            SetDllDirectoryW("");
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetDefaultDllDirectories(uint directoryFlags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetDllDirectoryW(string path);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr LoadLibraryExW(string fileName, IntPtr reserved, uint flags);

        /// <summary>A program in System32, by its full path: started by bare name, Windows would look in the current
        /// folder first.</summary>
        public static string System32Exe(string name)
        {
            return Path.Combine(Environment.SystemDirectory, name);
        }

        /// <summary>explorer.exe lives in the Windows folder, not System32.</summary>
        public static string ExplorerExe()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        }
    }

    /// <summary>The files SoundBoard.exe carries inside itself (build.ps1 puts them in; Setup.cs unpacks them).</summary>
    internal static class Payload
    {
        public const string ResourceName = "SoundBoard.payload.zip";

        public static Stream Open()
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        }

        /// <summary>One file's bytes, by its path inside the payload (forward slashes); null when it isn't there.</summary>
        public static byte[] Read(string entryName)
        {
            using (var s = Open())
            {
                if (s == null) return null;
                using (var zip = new ZipArchive(s, ZipArchiveMode.Read))
                {
                    var entry = zip.GetEntry(entryName);
                    if (entry == null) return null;
                    using (var e = entry.Open())
                    using (var m = new MemoryStream())
                    {
                        e.CopyTo(m);
                        return m.ToArray();
                    }
                }
            }
        }
    }

    /// <summary>
    /// WebView2's own library calls into WebView2Loader.dll by name. Before anything touches WebView2, the copy next to
    /// the exe is checked (the same bytes as the copy SoundBoard.exe carries, and signed by Microsoft) and loaded by
    /// its full path, its own dependencies from System32 only. WebView2's call by name then gets this copy, the one
    /// already loaded.
    /// </summary>
    internal static class WebViewLoader
    {
        public const string FileName = "WebView2Loader.dll";
        private static IntPtr _module;

        /// <summary>Throws, saying why, when the loader beside the exe can't be trusted or loaded.</summary>
        public static void Load(string baseDir)
        {
            if (_module != IntPtr.Zero) return;
            string path = Path.Combine(baseDir, FileName);
            if (!File.Exists(path)) throw new InvalidOperationException(FileName + " is missing from " + baseDir + ".");

            byte[] carried = Payload.Read(FileName);
            if (carried != null && !SameBytes(File.ReadAllBytes(path), carried))
                throw new InvalidOperationException(FileName + " in " + baseDir + " isn't the copy this Sound Board came with.");

            string why = Signature.CheckMicrosoft(path);
            if (why != null) throw new InvalidOperationException(FileName + " in " + baseDir + ": " + why);

            IntPtr h = DllSearch.LoadLibraryExW(path, IntPtr.Zero, DllSearch.LOAD_LIBRARY_SEARCH_SYSTEM32);
            if (h == IntPtr.Zero) throw new InvalidOperationException("Windows couldn't load " + path + " (error " + Marshal.GetLastWin32Error() + ").");
            _module = h;
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }

    /// <summary>Authenticode checks through Windows' own WinVerifyTrust, without going online (no revocation check, no
    /// downloads: the answer comes from what is on this PC).</summary>
    internal static class Signature
    {
        /// <summary>Null when the file carries a valid signature by Microsoft Corporation; otherwise the reason.</summary>
        public static string CheckMicrosoft(string path)
        {
            int result = Verify(path);
            if (result != 0) return "its digital signature isn't valid (0x" + result.ToString("X8") + ").";
            try
            {
                using (var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path)))
                {
                    string org = cert.GetNameInfo(X509NameType.SimpleName, false);
                    if (cert.Subject.IndexOf("O=Microsoft Corporation", StringComparison.Ordinal) < 0)
                        return "it is signed by " + org + ", not Microsoft.";
                }
            }
            catch (Exception ex) { return "its signer couldn't be read (" + ex.Message + ")."; }
            return null;
        }

        private static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        private const uint WTD_UI_NONE = 2, WTD_REVOKE_NONE = 0, WTD_CHOICE_FILE = 1, WTD_STATEACTION_VERIFY = 1, WTD_STATEACTION_CLOSE = 2;
        private const uint WTD_REVOCATION_CHECK_NONE = 0x10, WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WINTRUST_DATA data);

        private static int Verify(string path)
        {
            var file = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)), pcwszFilePath = path };
            IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)));
            try
            {
                Marshal.StructureToPtr(file, pFile, false);
                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA)),
                    dwUIChoice = WTD_UI_NONE,
                    fdwRevocationChecks = WTD_REVOKE_NONE,
                    dwUnionChoice = WTD_CHOICE_FILE,
                    pFile = pFile,
                    dwStateAction = WTD_STATEACTION_VERIFY,
                    dwProvFlags = WTD_REVOCATION_CHECK_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL,
                };
                int result = WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, ref data);
                data.dwStateAction = WTD_STATEACTION_CLOSE;
                WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, ref data);
                return result;
            }
            finally
            {
                Marshal.DestroyStructure(pFile, typeof(WINTRUST_FILE_INFO));
                Marshal.FreeHGlobal(pFile);
            }
        }
    }

    /// <summary>The only addresses the widget opens in the person's browser: Sound Board's own GitHub pages.</summary>
    internal static class ExternalLinks
    {
        public static bool Allowed(string url)
        {
            Uri u;
            if (string.IsNullOrEmpty(url) || url.Length > 300 || !Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            if (u.Scheme != Uri.UriSchemeHttps || !u.IsDefaultPort || !string.IsNullOrEmpty(u.UserInfo)) return false;
            if (!string.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (char c in url) if (c <= ' ' || c >= 0x7f || c == '"' || c == '<' || c == '>' || c == '\\' || c == '^' || c == '`') return false;
            string path = u.AbsolutePath;
            return path.Equals("/kraveyn/sound-board", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/kraveyn/sound-board/", StringComparison.OrdinalIgnoreCase);
        }
    }
}
