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
    /// transparent WebView2 showing the UI. It stays above other windows. When another app is clicked it
    /// shrinks to a small "Sound Board" chip, which opens again on hover; the chip's ⓧ (or closing the
    /// window) hides it to the tray. The engine keeps running throughout.
    /// </summary>
    internal sealed class MainForm : Form
    {
        private const int WM_GETMINMAXINFO = 0x0024, WM_NCCALCSIZE = 0x0083, WM_NCACTIVATE = 0x0086, WM_NCLBUTTONDOWN = 0x00A1, WM_DPICHANGED = 0x02E0;
        private const int HTCAPTION = 2, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        private const int LogicalWidth = 352, DefaultLogicalHeight = 560, MinLogicalHeight = 420, MaxLogicalHeight = 980;
        private const int ChipWidth = 164, ChipHeight = 40;           // the collapsed chip, about a taskbar button tall
        private const int AnimateMs = 190, LeaveCollapseMs = 450;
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

        // collapsing to the chip
        private bool _collapsed, _hoverOpen, _holdOpen, _wasForeground, _animating, _fullscreenHidden;
        private bool _anchorRight = true, _anchorBottom = true;     // which corner of the widget the chip sits in
        private readonly System.Windows.Forms.Timer _animTimer = new System.Windows.Forms.Timer { Interval = 10 };
        private readonly System.Windows.Forms.Timer _watch = new System.Windows.Forms.Timer { Interval = 120 };
        private readonly Stopwatch _animClock = new Stopwatch();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private Rectangle _animFrom, _animTo;
        private Action _animDone;
        private double _outsideSince = -1, _lastFullscreenCheck, _lastTrace;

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
            TopMost = true;                          // in front of every app; when not in use it shrinks to its chip
            try { if (File.Exists(paths.IconFile)) Icon = new Icon(paths.IconFile); } catch { }

            _engine.StateReady += OnEngineState;
            _animTimer.Tick += (s, e) => AnimateTick();
            _watch.Tick += (s, e) => Watch();
            // Activated and Deactivate also fire for focus moving inside our own thread (WebView2 does that), so the
            // foreground window is what counts (see Watch); Deactivate only makes the shrink quicker.
            Deactivate += (s, e) => MaybeCollapse();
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
            _watch.Start();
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
                case WM_GETMINMAXINFO:
                    base.WndProc(ref m);
                    if (_collapsed || _animating)
                    {
                        // let it be as small as the chip (Windows otherwise keeps a resizable window wider than that)
                        Marshal.WriteInt32(m.LParam, 24, 1);
                        Marshal.WriteInt32(m.LParam, 28, 1);
                    }
                    return;
                case WM_NCCALCSIZE:
                    if (m.WParam != IntPtr.Zero) { m.Result = IntPtr.Zero; return; }   // no title bar or borders: all client
                    break;
                case WM_NCACTIVATE:
                    // Keep the frosted backdrop looking "active" when focus moves to another window.
                    if (_backdrop == "acrylic" || _backdrop == "mica") m.WParam = new IntPtr(1);
                    break;

                case WM_DPICHANGED:
                    var r = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                    float newScale = (m.WParam.ToInt64() & 0xFFFF) / 96f;
                    if (_collapsed || _animating)
                    {
                        // moved to a screen with another scale while small: keep the chip's corner where it is
                        StopAnimation();
                        if (_collapsed) SetRect(ChipRect(new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), newScale));
                    }
                    else
                    {
                        ApplySizeLimits(newScale);
                        Native.SetWindowPos(Handle, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                    }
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
            if (!IsHandleCreated || WindowState != FormWindowState.Normal || _animating) return;
            float scale = Scale();
            Rectangle full;
            if (_collapsed)
            {
                // the chip was dragged: the widget opens from its new spot next time
                full = FullRect(Bounds, scale);
            }
            else full = Bounds;
            lock (_settings.Sync)
            {
                _settings.X = full.X;
                _settings.Y = full.Y;
                if (!_collapsed) _settings.Height = (int)Math.Round(full.Height / scale);
            }
            _engine.MarkSettingsDirty();
        }

        // ------------------------------------------------------------------------------------------
        // Shrinking to the chip, and opening again
        // ------------------------------------------------------------------------------------------
        private bool KeepOpen { get { return _settings.Pinned || _holdOpen || !_uiReady || _quitting; } }

        private bool IsForeground { get { return IsHandleCreated && Native.GetForegroundWindow() == Handle; } }

        /// <summary>SOUNDBOARD_TRACE=1 logs what the shrink-and-open logic sees, twice a second (for fixing it, not for everyday use).</summary>
        private static readonly bool Trace = Environment.GetEnvironmentVariable("SOUNDBOARD_TRACE") == "1";

        private void MaybeCollapse()
        {
            if (!Visible || _collapsed || KeepOpen) return;
            // a moment's grace: activation can bounce between our own windows (the tray menu, a dialog)
            BeginInvoke(new Action(() => { if (!IsForeground && Visible && !_collapsed && !_hoverOpen && !KeepOpen) Collapse(); }));
        }

        private void Collapse()
        {
            if (_collapsed) return;
            float scale = Scale();
            Rectangle work = Screen.FromRectangle(Bounds).WorkingArea;
            _anchorRight = Left + Width / 2 >= work.Left + work.Width / 2;
            _anchorBottom = Top + Height / 2 >= work.Top + work.Height / 2;
            RememberBounds();
            _collapsed = true;
            _hoverOpen = false;
            _outsideSince = -1;
            SendView(false);                                     // the UI fades out...
            Rectangle chip = ChipRect(Bounds, scale);
            MinimumSize = Size.Empty;
            MaximumSize = Size.Empty;
            DelayThen(140, () => AnimateTo(chip, () => SendView(true)));   // ...the window shrinks, and the chip fades in
        }

        /// <summary>Opens the widget from its chip. byHover: under the pointer without taking focus.</summary>
        private void Expand(bool byHover)
        {
            if (!_collapsed) return;
            float scale = Scale();
            Rectangle full = FullRect(Bounds, scale);
            _collapsed = false;
            _hoverOpen = byHover;
            _outsideSince = -1;
            SendView(false);
            AnimateTo(full, () =>
            {
                ApplySizeLimits(Scale());
                SendView(true);
                if (!byHover) Activate();
            });
        }

        /// <summary>The chip, in the corner of the widget nearest the screen's corner.</summary>
        private Rectangle ChipRect(Rectangle from, float scale)
        {
            int w = Px(ChipWidth, scale), h = Px(ChipHeight, scale);
            int x = _anchorRight ? from.Right - w : from.Left;
            int y = _anchorBottom ? from.Bottom - h : from.Top;
            return new Rectangle(x, y, w, h);
        }

        /// <summary>The full widget, opening out of the chip's corner and kept on its screen.</summary>
        private Rectangle FullRect(Rectangle chip, float scale)
        {
            int w = Px(LogicalWidth, scale);
            int logicalH = _settings.Height > 0 ? Math.Max(MinLogicalHeight, Math.Min(MaxLogicalHeight, _settings.Height)) : DefaultLogicalHeight;
            int h = Px(logicalH, scale);
            int x = _anchorRight ? chip.Right - w : chip.Left;
            int y = _anchorBottom ? chip.Bottom - h : chip.Top;
            Rectangle work = Screen.FromRectangle(chip).WorkingArea;
            h = Math.Min(h, work.Height);
            x = Math.Max(work.Left, Math.Min(x, work.Right - w));
            y = Math.Max(work.Top, Math.Min(y, work.Bottom - h));
            return new Rectangle(x, y, w, h);
        }

        private void SetRect(Rectangle r)
        {
            Native.SetWindowPos(Handle, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }

        private void DelayThen(int ms, Action then)
        {
            var t = new System.Windows.Forms.Timer { Interval = Math.Max(1, ms) };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); then(); };
            t.Start();
        }

        private void AnimateTo(Rectangle target, Action done)
        {
            StopAnimation();
            _animFrom = Bounds;
            _animTo = target;
            _animDone = done;
            _animating = true;
            _animClock.Restart();
            _animTimer.Start();
            AnimateTick();
        }

        private void AnimateTick()
        {
            if (!_animating) { _animTimer.Stop(); return; }
            double k = Math.Min(1.0, _animClock.Elapsed.TotalMilliseconds / AnimateMs);
            double e = 1 - Math.Pow(1 - k, 3);                   // ease out
            Func<int, int, int> lerp = (a, b) => (int)Math.Round(a + (b - a) * e);
            SetRect(new Rectangle(lerp(_animFrom.X, _animTo.X), lerp(_animFrom.Y, _animTo.Y),
                                  lerp(_animFrom.Width, _animTo.Width), lerp(_animFrom.Height, _animTo.Height)));
            if (k < 1) return;
            _animTimer.Stop();
            _animating = false;
            var done = _animDone;
            _animDone = null;
            if (done != null) done();
        }

        private void StopAnimation()
        {
            if (!_animating) return;
            _animTimer.Stop();
            _animating = false;
            _animDone = null;
        }

        /// <summary>Runs while the window is on screen: closes it again when the pointer leaves after a hover, hides the chip over full-screen apps.</summary>
        private void Watch()
        {
            if (!Visible && !_fullscreenHidden) return;
            double now = _clock.Elapsed.TotalMilliseconds;
            if (Trace && now - _lastTrace > 500)
            {
                _lastTrace = now;
                Log.Write(string.Format("watch: hover={0} collapsed={1} animating={2} foreground={3} hold={4} bounds={5} cursor={6} outside={7}",
                    _hoverOpen, _collapsed, _animating, IsForeground, _holdOpen, Bounds, Cursor.Position, _outsideSince));
            }
            bool fg = IsForeground;
            if (fg && !_wasForeground) _hoverOpen = false;        // clicked into after opening on hover: it stays open now
            else if (_wasForeground && !_collapsed && !_animating) MaybeCollapse();   // in case Deactivate never came
            _wasForeground = fg;
            if (_hoverOpen && !_collapsed && !_animating && !_holdOpen)
            {
                Rectangle zone = Bounds;
                zone.Inflate(Px(8, Scale()), Px(8, Scale()));
                bool buttons = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x02) & 0x8000) != 0;
                if (zone.Contains(Cursor.Position) || buttons) _outsideSince = -1;
                else if (_outsideSince < 0) _outsideSince = now;
                else if (now - _outsideSince >= LeaveCollapseMs) Collapse();
            }
            if (_collapsed && !_animating && now - _lastFullscreenCheck >= 700)
            {
                _lastFullscreenCheck = now;
                bool full = Native.FullScreenAppRunning(Handle);
                if (full && !_fullscreenHidden)
                {
                    _fullscreenHidden = true;
                    Native.ShowWindow(Handle, Native.SW_HIDE);
                }
                else if (!full && _fullscreenHidden)
                {
                    _fullscreenHidden = false;
                    Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
                }
            }
        }

        /// <summary>Tells the UI which face to show. settled: the window has its final size.</summary>
        private void SendView(bool settled)
        {
            if (_web == null || _web.CoreWebView2 == null || !_uiReady) return;
            var v = new Dictionary<string, object> { { "type", "view" }, { "collapsed", _collapsed }, { "settled", settled } };
            try { _web.CoreWebView2.PostWebMessageAsJson(Json.Stringify(v)); } catch { }
        }

        /// <summary>Back to the full widget straight away (while hidden, or before showing it).</summary>
        private void ResetToFull()
        {
            StopAnimation();
            _hoverOpen = false;
            if (_fullscreenHidden) _fullscreenHidden = false;
            if (!_collapsed) return;
            float scale = Scale();
            Rectangle full = FullRect(Bounds, scale);
            _collapsed = false;
            SetRect(full);
            ApplySizeLimits(scale);
            SendView(true);
        }

        // ------------------------------------------------------------------------------------------
        // Show / hide / quit
        // ------------------------------------------------------------------------------------------
        public void ShowWidget()
        {
            _allowShow = true;
            ResetToFull();
            if (!Visible) Show();
            if (_web != null) _web.Visible = true;
            if (_web != null && _web.CoreWebView2 != null)
                _web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            Activate();
            EnsureWebView();
            UpdateUiActive();
            _watch.Start();
            _engine.RequestPush();
        }

        public void HideWidget()
        {
            Hide();
            ResetToFull();
            _watch.Stop();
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
                _tray.ShowBalloonTip(4000, "Sound Board is still listening", "It keeps pausing things in the background. Click the tray icon to open it again.", ToolTipIcon.None);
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
            _miEnabled = new MenuItem("Power on", (s, e) =>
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
                    SendView(!_animating);
                    UpdateUiActive();
                    _engine.RequestPush();
                    break;
                case "drag":
                    Native.ReleaseCapture();
                    Native.SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);   // returns when the drag ends
                    if (_collapsed)
                    {
                        Rectangle work = Screen.FromRectangle(Bounds).WorkingArea;
                        _anchorRight = Left + Width / 2 >= work.Left + work.Width / 2;
                        _anchorBottom = Top + Height / 2 >= work.Top + work.Height / 2;
                    }
                    RememberBounds();
                    break;
                case "expand":
                    Expand(Json.Bool(msg, "hover"));
                    break;
                case "touch":                                         // a click inside: opened on hover or not, it stays open now
                    _hoverOpen = false;
                    break;
                case "holdOpen":
                    _holdOpen = Json.Bool(msg, "value");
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
                    // pinned = kept open: it no longer shrinks to its chip when another app is clicked
                    lock (_settings.Sync) _settings.Pinned = Json.Bool(msg, "value");
                    _engine.MarkSettingsDirty();
                    SendEnv();
                    break;
                case "openExtensions":
                    OpenExtensionsPage(Json.Str(msg, "browser"));
                    break;
                case "showExtensionFolder":
                    string folder = Json.Bool(msg, "firefox") ? _paths.FirefoxExtensionDir : _paths.ExtensionDir;
                    try { Process.Start("explorer.exe", "\"" + folder + "\""); } catch (Exception ex) { Log.Write("explorer: " + ex.Message); }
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
                .Select(b => (object)new Dictionary<string, object> { { "name", b.Name }, { "exe", b.Exe }, { "extensionsUrl", b.ExtensionsUrl }, { "kind", b.Kind } })
                .ToList();
            var env = new Dictionary<string, object>
            {
                { "type", "env" },
                { "version", AppInfo.Version },
                { "extensionPath", _paths.ExtensionDir },
                { "firefoxExtensionPath", _paths.FirefoxExtensionDir },
                { "defaultBrowser", BrowserInfo.DefaultBrowserName() },
                { "installedBrowsers", browsers },
                { "pinned", _settings.Pinned },
                { "collapsed", _collapsed },
                { "sandbox", Program.Sandbox },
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
