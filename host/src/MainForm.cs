using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace SoundBoard
{
    /// <summary>
    /// The widget window: a borderless, frosted (DWM backdrop) window whose whole client area is a
    /// transparent WebView2 showing the UI. Closing it hides it to the tray; the engine keeps running.
    /// </summary>
    internal sealed class MainForm : Form
    {
        private const int WM_NCCALCSIZE = 0x0083, WM_NCACTIVATE = 0x0086, WM_NCLBUTTONDOWN = 0x00A1, WM_DPICHANGED = 0x02E0;
        private const int HTCAPTION = 2, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        private const int LogicalWidth = 352, DefaultLogicalHeight = 560, MinLogicalHeight = 420, MaxLogicalHeight = 980;
        private const string UiHost = "ui.soundboard.example", IconHost = "icons.soundboard.example";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        private readonly Settings _settings;
        private readonly AudioEngine _engine;
        private readonly AppPaths _paths;
        private WebView2 _web;
        private bool _webStarted, _uiReady, _allowShow, _quitting;
        private NotifyIcon _tray;
        private MenuItem _miEnabled, _miStartup;
        private string _pendingState;
        private int _postScheduled;
        private string _backdrop = "none";

        public MainForm(Settings settings, AudioEngine engine, AppPaths paths, bool startHidden)
        {
            _settings = settings;
            _engine = engine;
            _paths = paths;
            _allowShow = !startHidden;

            Text = "Sound Board";
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.Sizable;
            ControlBox = false;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.Black;                 // black = see-through once the frame covers the client area
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = settings.Pinned;
            try { if (File.Exists(paths.IconFile)) Icon = new Icon(paths.IconFile); } catch { }

            _engine.StateReady += OnEngineState;
            BuildTray();
        }

        // ------------------------------------------------------------------------------------------
        // Window chrome
        // ------------------------------------------------------------------------------------------
        protected override void SetVisibleCore(bool value)
        {
            if (!_allowShow)
            {
                value = false;
                if (!IsHandleCreated) CreateHandle();
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyChrome();
            PlaceWindow();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            EnsureWebView();
            UpdateUiActive();
        }

        private void ApplyChrome()
        {
            IntPtr h = Handle;
            var margins = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Native.DwmExtendFrameIntoClientArea(h, ref margins);
            int on = 1;
            Native.DwmSetWindowAttribute(h, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, 4);
            int round = 2;
            Native.DwmSetWindowAttribute(h, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
            int border = 0x00463E3A;                 // COLORREF (BGR): a soft graphite hairline
            Native.DwmSetWindowAttribute(h, Native.DWMWA_BORDER_COLOR, ref border, 4);

            string wanted = Environment.GetEnvironmentVariable("SOUNDBOARD_BACKDROP");
            if (string.IsNullOrEmpty(wanted)) wanted = _settings.Backdrop ?? "auto";
            wanted = wanted.ToLowerInvariant();
            // Windows 11's acrylic. It stays see-through while another window has focus (checked on build 26300,
            // see WM_NCACTIVATE below). Windows 10 has no system backdrop, so it gets the older blur-behind instead.
            if (wanted == "auto") wanted = "acrylic";

            _backdrop = "none";
            if (wanted == "acrylic" || wanted == "mica")
            {
                int type = wanted == "mica" ? 2 : 3;   // DWMSBT_MAINWINDOW / DWMSBT_TRANSIENTWINDOW
                if (Native.DwmSetWindowAttribute(h, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref type, 4) == 0) _backdrop = wanted;
                else wanted = "blur";
            }
            if (wanted == "blur" && SetAccent(Native.ACCENT_ENABLE_BLURBEHIND, 0)) _backdrop = "blur";
            Log.Write("backdrop: " + _backdrop);
            Native.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_FRAMECHANGED | Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }

        private bool SetAccent(int state, uint abgr)
        {
            var accent = new Native.ACCENT_POLICY { AccentState = state, AccentFlags = 2, GradientColor = abgr };
            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new Native.WINDOWCOMPOSITIONATTRIBDATA { Attrib = Native.WCA_ACCENT_POLICY, pvData = ptr, cbData = size };
                return Native.SetWindowCompositionAttribute(Handle, ref data) != 0;
            }
            catch { return false; }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        private float Scale()
        {
            try { uint dpi = Native.GetDpiForWindow(Handle); return dpi > 0 ? dpi / 96f : 1f; }
            catch { return 1f; }
        }

        private static int Px(int logical, float scale) { return (int)Math.Round(logical * scale); }

        private void ApplySizeLimits(float scale)
        {
            MinimumSize = new Size(Px(LogicalWidth, scale), Px(MinLogicalHeight, scale));
            MaximumSize = new Size(Px(LogicalWidth, scale), Px(MaxLogicalHeight, scale));
        }

        private void PlaceWindow()
        {
            float scale = Scale();
            ApplySizeLimits(scale);
            int w = Px(LogicalWidth, scale);
            int logicalH = _settings.Height > 0 ? Math.Max(MinLogicalHeight, Math.Min(MaxLogicalHeight, _settings.Height)) : DefaultLogicalHeight;
            int h = Px(logicalH, scale);
            int x, y;
            var saved = new Rectangle(_settings.X, _settings.Y, w, h);
            if (_settings.X != int.MinValue && _settings.Y != int.MinValue &&
                Screen.AllScreens.Any(sc => sc.WorkingArea.Contains(saved.X + w / 2, saved.Y + Px(20, scale))))
            {
                x = saved.X;
                y = saved.Y;
            }
            else
            {
                Rectangle work = Screen.PrimaryScreen.WorkingArea;
                int margin = Px(14, scale);
                int bottom = work.Bottom;
                // An auto-hiding taskbar reserves no space, so stay clear of where it pops up.
                int taskbarTop = Native.AutoHideTaskbarTop(Screen.PrimaryScreen.Bounds, Px(48, scale));
                if (taskbarTop > 0) bottom = Math.Min(bottom, taskbarTop);
                x = work.Right - w - margin;
                y = bottom - h - margin;
            }
            Bounds = new Rectangle(x, y, w, h);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_NCCALCSIZE:
                    if (m.WParam != IntPtr.Zero) { m.Result = IntPtr.Zero; return; }   // no title bar or borders: all client
                    break;
                case WM_NCACTIVATE:
                    // Keep the frosted backdrop looking "active" when focus moves to another window.
                    if (_backdrop == "acrylic" || _backdrop == "mica") m.WParam = new IntPtr(1);
                    break;

                case WM_DPICHANGED:
                    var r = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                    ApplySizeLimits((m.WParam.ToInt64() & 0xFFFF) / 96f);
                    Native.SetWindowPos(Handle, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                    m.Result = IntPtr.Zero;
                    return;
            }
            base.WndProc(ref m);
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            RememberBounds();
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (Visible) RememberBounds();
        }

        private void RememberBounds()
        {
            if (!IsHandleCreated || WindowState != FormWindowState.Normal) return;
            float scale = Scale();
            lock (_settings.Sync)
            {
                _settings.X = Left;
                _settings.Y = Top;
                _settings.Height = (int)Math.Round(Height / scale);
            }
            _engine.MarkSettingsDirty();
        }

        // ------------------------------------------------------------------------------------------
        // Show / hide / quit
        // ------------------------------------------------------------------------------------------
        public void ShowWidget()
        {
            _allowShow = true;
            if (!Visible) Show();
            if (_web != null) _web.Visible = true;
            if (_web != null && _web.CoreWebView2 != null)
                _web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            Activate();
            EnsureWebView();
            UpdateUiActive();
            _engine.RequestPush();
        }

        public void HideWidget()
        {
            Hide();
            UpdateUiActive();
            if (_web != null && _web.CoreWebView2 != null)
            {
                try
                {
                    _web.Visible = false;
                    _web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                    var ignored = _web.CoreWebView2.TrySuspendAsync();
                }
                catch (Exception ex) { Log.Write("suspend: " + ex.Message); }
            }
            if (!_settings.TrayHintShown && _tray != null)
            {
                lock (_settings.Sync) _settings.TrayHintShown = true;
                _engine.MarkSettingsDirty();
                _tray.ShowBalloonTip(4000, "Sound Board is still listening", "It keeps fading things in the background. Click the tray icon to open it again.", ToolTipIcon.None);
            }
        }

        private void ToggleWidget()
        {
            if (Visible) HideWidget(); else ShowWidget();
        }

        public void Quit()
        {
            _quitting = true;
            if (_tray != null) _tray.Visible = false;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_quitting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideWidget();
                return;
            }
            _quitting = true;
            if (_tray != null) _tray.Visible = false;
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
                if (_web != null) { _web.Dispose(); _web = null; }
            }
            base.Dispose(disposing);
        }

        private void UpdateUiActive()
        {
            _engine.UiActive = Visible && _uiReady;
        }

        // ------------------------------------------------------------------------------------------
        // Tray
        // ------------------------------------------------------------------------------------------
        private void BuildTray()
        {
            try { Native.SetPreferredAppMode(2); Native.FlushMenuThemes(); } catch { }   // dark native menus

            var open = new MenuItem("Open Sound Board", (s, e) => ShowWidget()) { DefaultItem = true };
            _miEnabled = new MenuItem("Auto-fade", (s, e) =>
                _engine.HandleUiCommand(new Dictionary<string, object> { { "type", "setEnabled" }, { "value", !_engine.Enabled } }));
            _miStartup = new MenuItem("Start with Windows", (s, e) => SetStartup(!IsStartupEnabled()));
            var quit = new MenuItem("Quit Sound Board", (s, e) => Quit());
            var menu = new ContextMenu(new[] { open, new MenuItem("-"), _miEnabled, _miStartup, new MenuItem("-"), quit });
            menu.Popup += (s, e) =>
            {
                _miEnabled.Checked = _engine.Enabled;
                _miStartup.Checked = IsStartupEnabled();
            };

            Icon trayIcon = null;
            try { if (File.Exists(_paths.IconFile)) trayIcon = new Icon(_paths.IconFile, SystemInformation.SmallIconSize); } catch { }
            _tray = new NotifyIcon { Icon = trayIcon ?? SystemIcons.Application, Text = "Sound Board", ContextMenu = menu, Visible = true };
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ToggleWidget(); };
        }

        private static bool IsStartupEnabled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue("SoundBoard") != null;
            }
            catch { return false; }
        }

        private static void SetStartup(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue("SoundBoard", "\"" + Application.ExecutablePath + "\" --hidden");
                    else k.DeleteValue("SoundBoard", false);
                }
            }
            catch (Exception ex) { Log.Write("startup toggle failed: " + ex.Message); }
        }

        // ------------------------------------------------------------------------------------------
        // WebView2 UI
        // ------------------------------------------------------------------------------------------
        private async void EnsureWebView()
        {
            if (_webStarted) return;
            _webStarted = true;
            try
            {
                _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Transparent, BackColor = Color.Black };
                Controls.Add(_web);
                var env = await CoreWebView2Environment.CreateAsync(null, _paths.WebViewDataDir, null);
                await _web.EnsureCoreWebView2Async(env);
                var core = _web.CoreWebView2;
                bool dev = Environment.GetEnvironmentVariable("SOUNDBOARD_DEVTOOLS") == "1";
                var st = core.Settings;
                st.AreDevToolsEnabled = dev;
                st.AreDefaultContextMenusEnabled = dev;
                st.AreBrowserAcceleratorKeysEnabled = dev;
                st.IsZoomControlEnabled = false;
                st.IsStatusBarEnabled = false;
                st.IsPinchZoomEnabled = false;
                st.IsSwipeNavigationEnabled = false;
                st.IsPasswordAutosaveEnabled = false;
                st.IsGeneralAutofillEnabled = false;
                st.AreHostObjectsAllowed = false;
                core.SetVirtualHostNameToFolderMapping(UiHost, _paths.UiDir, CoreWebView2HostResourceAccessKind.Allow);
                core.SetVirtualHostNameToFolderMapping(IconHost, _paths.IconsDir, CoreWebView2HostResourceAccessKind.Allow);
                core.WebMessageReceived += OnWebMessage;
                core.NewWindowRequested += (s, e) => { e.Handled = true; OpenExternal(e.Uri); };
                core.NavigationStarting += (s, e) =>
                {
                    if (!e.Uri.StartsWith("https://" + UiHost + "/", StringComparison.OrdinalIgnoreCase))
                    {
                        e.Cancel = true;
                        OpenExternal(e.Uri);
                    }
                };
                core.ProcessFailed += (s, e) =>
                {
                    Log.Write("webview process failed: " + e.ProcessFailedKind);
                    if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited ||
                        e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                    {
                        try { core.Reload(); } catch { }
                    }
                };
                core.Navigate("https://" + UiHost + "/index.html");
            }
            catch (Exception ex)
            {
                Log.Write("WebView2 failed to start: " + ex);
                _webStarted = false;
                MessageBox.Show(this,
                    "Sound Board draws its window with the Microsoft Edge WebView2 Runtime, which could not start.\n\n" + ex.Message,
                    "Sound Board", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnEngineState(string json)
        {
            // Called on the engine thread. Keep only the newest snapshot and post it once the UI thread is free.
            _pendingState = json;
            if (Interlocked.Exchange(ref _postScheduled, 1) == 1) return;
            try
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(FlushState));
                else Interlocked.Exchange(ref _postScheduled, 0);
            }
            catch { Interlocked.Exchange(ref _postScheduled, 0); }
        }

        private void FlushState()
        {
            Interlocked.Exchange(ref _postScheduled, 0);
            string json = _pendingState;
            if (json == null || !_uiReady || _web == null || _web.CoreWebView2 == null) return;
            try { _web.CoreWebView2.PostWebMessageAsJson(json); }
            catch (Exception ex) { Log.Write("post to UI failed: " + ex.Message); }
        }

        private void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            Dictionary<string, object> msg;
            try { msg = Json.ParseObject(e.WebMessageAsJson); } catch { return; }
            if (msg == null) return;
            switch (Json.Str(msg, "type"))
            {
                case "ready":
                    _uiReady = true;
                    SendEnv();
                    UpdateUiActive();
                    _engine.RequestPush();
                    break;
                case "drag":
                    Native.ReleaseCapture();
                    Native.SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
                    RememberBounds();
                    break;
                case "resize":
                    int ht = EdgeToHit(Json.Str(msg, "edge"));
                    if (ht != 0)
                    {
                        Native.ReleaseCapture();
                        Native.SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(ht), IntPtr.Zero);
                        RememberBounds();
                    }
                    break;
                case "hide":
                    HideWidget();
                    break;
                case "quit":
                    Quit();
                    break;
                case "pin":
                    TopMost = Json.Bool(msg, "value");
                    lock (_settings.Sync) _settings.Pinned = TopMost;
                    _engine.MarkSettingsDirty();
                    SendEnv();
                    break;
                case "openExtensions":
                    OpenExtensionsPage(Json.Str(msg, "browser"));
                    break;
                case "showExtensionFolder":
                    try { Process.Start("explorer.exe", "\"" + _paths.ExtensionDir + "\""); } catch (Exception ex) { Log.Write("explorer: " + ex.Message); }
                    break;
                case "copy":
                    try { Clipboard.SetText(Json.Str(msg, "text") ?? ""); } catch { }
                    break;
                case "openUrl":
                    OpenExternal(Json.Str(msg, "url"));
                    break;
                default:
                    _engine.HandleUiCommand(msg);
                    break;
            }
        }

        private static int EdgeToHit(string edge)
        {
            switch (edge)
            {
                case "top": return HTTOP;
                case "bottom": return HTBOTTOM;
                case "left": return HTLEFT;
                case "right": return HTRIGHT;
                case "top-left": return HTTOPLEFT;
                case "top-right": return HTTOPRIGHT;
                case "bottom-left": return HTBOTTOMLEFT;
                case "bottom-right": return HTBOTTOMRIGHT;
                default: return 0;
            }
        }

        private void SendEnv()
        {
            if (_web == null || _web.CoreWebView2 == null) return;
            var browsers = BrowserInfo.Installed()
                .Select(b => (object)new Dictionary<string, object> { { "name", b.Name }, { "exe", b.Exe }, { "extensionsUrl", b.ExtensionsUrl } })
                .ToList();
            var env = new Dictionary<string, object>
            {
                { "type", "env" },
                { "version", AppInfo.Version },
                { "extensionPath", _paths.ExtensionDir },
                { "defaultBrowser", BrowserInfo.DefaultBrowserName() },
                { "installedBrowsers", browsers },
                { "pinned", TopMost },
                { "host", "webview2" },
                { "backdrop", _backdrop },
            };
            try { _web.CoreWebView2.PostWebMessageAsJson(Json.Stringify(env)); } catch { }
        }

        private void OpenExtensionsPage(string browserName)
        {
            var entry = BrowserInfo.Installed().FirstOrDefault(b => b.Name == browserName);
            if (entry == null) return;
            try { Process.Start(new ProcessStartInfo(entry.Path, entry.ExtensionsUrl) { UseShellExecute = false }); }
            catch (Exception ex) { Log.Write("open extensions page: " + ex.Message); }
        }

        private static void OpenExternal(string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return;
            try { Process.Start(url); } catch { }
        }
    }
}
