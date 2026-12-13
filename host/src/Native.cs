using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace SoundBoard
{
    /// <summary>Win32 / DWM entry points the widget needs. Kept in one place so the rest stays readable.</summary>
    internal static class Native
    {
        // ---- DWM -------------------------------------------------------------------------------
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("dwmapi.dll")]
        public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS { public int Left, Right, Top, Bottom; }

        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWA_BORDER_COLOR = 34;
        public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

        // Undocumented but long-standing: the accent policy gives a blur behind a window that stays on
        // when the window is not focused (the system backdrops above fall back to a flat colour then).
        [DllImport("user32.dll")]
        public static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWCOMPOSITIONATTRIBDATA { public int Attrib; public IntPtr pvData; public int cbData; }

        [StructLayout(LayoutKind.Sequential)]
        public struct ACCENT_POLICY { public int AccentState; public int AccentFlags; public uint GradientColor; public int AnimationId; }

        public const int WCA_ACCENT_POLICY = 19;
        public const int ACCENT_ENABLE_BLURBEHIND = 3;
        public const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

        // ---- Windows ---------------------------------------------------------------------------
        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int processId);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int cmd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam; }

        [DllImport("shell32.dll")]
        private static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

        private const uint ABM_GETSTATE = 4, ABM_GETTASKBARPOS = 5, ABS_AUTOHIDE = 1, ABE_BOTTOM = 3;

        /// <summary>
        /// When the taskbar auto-hides along the bottom of this screen it reserves no space, yet covers the
        /// bottom of any window there when it pops up. Returns the line to stay above, or 0 when that isn't the case.
        /// </summary>
        public static int AutoHideTaskbarTop(System.Drawing.Rectangle screen, int minHeight)
        {
            try
            {
                var abd = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)) };
                if ((SHAppBarMessage(ABM_GETSTATE, ref abd).ToUInt32() & ABS_AUTOHIDE) == 0) return 0;
                abd = new APPBARDATA { cbSize = Marshal.SizeOf(typeof(APPBARDATA)) };
                if (SHAppBarMessage(ABM_GETTASKBARPOS, ref abd) == UIntPtr.Zero || abd.uEdge != ABE_BOTTOM) return 0;
                if (abd.rc.Right <= screen.Left || abd.rc.Left >= screen.Right) return 0;   // it's on another screen
                return screen.Bottom - Math.Max(abd.rc.Bottom - abd.rc.Top, minHeight);
            }
            catch { return 0; }
        }

        public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int state);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int key);

        /// <summary>
        /// True while a game, a video or a slide show fills the screen in front: a window without a title bar, as big as
        /// its screen, that is not just maximized (with a taskbar that hides itself, a maximized window covers the whole
        /// screen too, and that is not full screen), or a game that took the screen for itself (Direct3D exclusive).
        /// </summary>
        public static bool FullScreenAppRunning(IntPtr self)
        {
            try
            {
                int state;
                if (SHQueryUserNotificationState(out state) == 0 && state == 3) return true;   // Direct3D, exclusive full screen
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero || fg == self || IsZoomed(fg) || IsIconic(fg)) return false;
                if ((GetWindowLong(fg, GWL_STYLE) & WS_CAPTION) == WS_CAPTION) return false;     // has a title bar: an ordinary window
                if (ShellClasses.Contains(ClassOf(fg))) return false;
                RECT r;
                if (!GetWindowRect(fg, out r)) return false;
                var screen = System.Windows.Forms.Screen.FromHandle(fg).Bounds;
                if (r.Left > screen.Left || r.Top > screen.Top || r.Right < screen.Right || r.Bottom < screen.Bottom) return false;
                return !IsShellProcess(fg);                                                  // not the desktop, Alt+Tab or a screenshot tool
            }
            catch { return false; }
        }

        /// <summary>
        /// True when a window of another app that stays on top (Task Manager set to stay on top, a picture-in-picture
        /// video) is over part of ours. Menus, tooltips, a window's own pop-ups, the taskbar, the Start menu, Alt+Tab,
        /// screenshot tools and screen-wide overlays don't count: ours shouldn't cover them.
        /// </summary>
        public static bool CoveredByTopmost(IntPtr self, System.Drawing.Rectangle bounds)
        {
            try
            {
                int guard = 0;
                for (IntPtr h = GetWindow(self, GW_HWNDPREV); h != IntPtr.Zero && guard < 400; h = GetWindow(h, GW_HWNDPREV), guard++)
                {
                    if (!IsWindowVisible(h) || IsIconic(h)) continue;
                    int ex = GetWindowLong(h, GWL_EXSTYLE);
                    if ((ex & WS_EX_TOPMOST) == 0 || (ex & WS_EX_TRANSPARENT) != 0) continue;
                    if (GetWindow(h, GW_OWNER) != IntPtr.Zero) continue;
                    RECT r;
                    if (!GetWindowRect(h, out r)) continue;
                    var rect = System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                    if (rect.Width <= 0 || rect.Height <= 0 || !rect.IntersectsWith(bounds)) continue;
                    if (rect.Contains(System.Windows.Forms.Screen.FromHandle(h).Bounds)) continue;
                    if (Cloaked(h) || ShellClasses.Contains(ClassOf(h))) continue;
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    if (pid == OwnPid || IsShellProcess(h)) continue;
                    return true;
                }
            }
            catch { }
            return false;
        }

        // the desktop, the taskbar, Alt+Tab and Task View, menus, tooltips, the Start menu and its relatives
        private static readonly HashSet<string> ShellClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
            "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "ForegroundStaging", "Windows.UI.Core.CoreWindow",
            "#32768", "tooltips_class32", "SysShadow", "Xaml_WindowedPopupClass", "IME", "MSCTFIME UI",
        };

        // Windows' own shell, and screenshot tools: never full screen apps to give way to, nor windows to cover
        private static readonly HashSet<string> ShellProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "TextInputHost", "LockApp",
            "ShellHost", "ScreenClippingHost", "SnippingTool", "ScreenSketch", "dwm", "csrss",
            "Widgets", "WidgetBoard", "GameBar", "XboxGameBarWidgets", "GameBarFTServer",
        };

        private static readonly uint OwnPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        private static readonly Dictionary<uint, string> PidNames = new Dictionary<uint, string>();
        private static DateTime _pidNamesAt = DateTime.UtcNow;

        private static bool IsShellProcess(IntPtr window)
        {
            uint pid;
            GetWindowThreadProcessId(window, out pid);
            if (pid == 0) return true;
            if ((DateTime.UtcNow - _pidNamesAt).TotalMinutes > 5) { PidNames.Clear(); _pidNamesAt = DateTime.UtcNow; }   // ids get reused
            string name;
            if (!PidNames.TryGetValue(pid, out name))
            {
                try { using (var p = System.Diagnostics.Process.GetProcessById((int)pid)) name = p.ProcessName; }
                catch { name = ""; }
                PidNames[pid] = name;
            }
            return ShellProcesses.Contains(name);
        }

        private static string ClassOf(IntPtr window)
        {
            var cls = new StringBuilder(64);
            GetClassName(window, cls, cls.Capacity);
            return cls.ToString();
        }

        private static bool Cloaked(IntPtr window)
        {
            int cloaked;
            return DwmGetWindowAttribute(window, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0;   // on another virtual desktop, or a suspended app
        }

        public const uint SWP_NOOWNERZORDER = 0x0200;
        private const int GWL_STYLE = -16, GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14;
        private const uint GW_OWNER = 4, GW_HWNDPREV = 3;
        private const int WS_CAPTION = 0x00C00000, WS_EX_TOPMOST = 0x00000008, WS_EX_TRANSPARENT = 0x00000020;

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

        // Dark context menus for the tray icon (uxtheme ordinals 135/136, used by Explorer itself).
        [DllImport("uxtheme.dll", EntryPoint = "#135")]
        public static extern int SetPreferredAppMode(int mode);

        [DllImport("uxtheme.dll", EntryPoint = "#136")]
        public static extern void FlushMenuThemes();

        // ---- Processes -------------------------------------------------------------------------
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, StringBuilder exeName, ref int size);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr h);

        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W entry);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W entry);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        public const uint TH32CS_SNAPPROCESS = 0x2;
        public static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        // ---- Icons -----------------------------------------------------------------------------
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[] ids, uint count, uint flags);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr h);

        /// <summary>pid -> (parent pid, exe name) for every running process.</summary>
        public static Dictionary<uint, KeyValuePair<uint, string>> ProcessTable()
        {
            var map = new Dictionary<uint, KeyValuePair<uint, string>>();
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == INVALID_HANDLE_VALUE || snap == IntPtr.Zero) return map;
            try
            {
                var e = new PROCESSENTRY32W();
                e.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W));
                if (!Process32FirstW(snap, ref e)) return map;
                do
                {
                    map[e.th32ProcessID] = new KeyValuePair<uint, string>(e.th32ParentProcessID, e.szExeFile ?? "");
                } while (Process32NextW(snap, ref e));
            }
            finally { CloseHandle(snap); }
            return map;
        }
    }
}
