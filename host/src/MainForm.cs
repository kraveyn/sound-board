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
    /// transparent WebView2 showing the UI. It is always on screen, in front of every other app. When
    /// another app is clicked it folds up into its own title, a small "Sound Board" bar that stays where the
    /// title was, and opens again from there on hover. The engine keeps running throughout.
    /// </summary>
    internal sealed class MainForm : Form
    {
        private const int WM_GETMINMAXINFO = 0x0024, WM_NCCALCSIZE = 0x0083, WM_NCACTIVATE = 0x0086, WM_NCLBUTTONDOWN = 0x00A1, WM_DPICHANGED = 0x02E0;
        private const int HTCAPTION = 2, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        private const int LogicalWidth = 352, DefaultLogicalHeight = 560, MinLogicalHeight = 420, MaxLogicalHeight = 980;
        private const int BarLogicalWidth = 144, BarLogicalHeight = 40; // the bar until the page measures its own title (and its ⊗)
        private const int AnimateMs = 190, LeaveCollapseMs = 450, FadeFirstMs = 140, PageFirstMs = 34;
        private const string UiHost = "ui.soundboard.example", IconHost = "icons.soundboard.example";
        internal const string QuietBrowserArgs = "--disable-background-networking --disable-component-update --disable-domain-reliability"
            + " --no-pings --no-proxy-server --host-resolver-rules=\"MAP * ~NOTFOUND\"";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        private readonly Settings _settings;
        private readonly AudioEngine _engine;
        private readonly AppPaths _paths;
        private WebView2 _web;
        private bool _webStarted, _uiReady, _quitting;
        // started as the bar: the page is held at the widget's full size while it warms up, so the warm-up is drawn
        // whole (in a page the bar's size, most of it would be cut off and never prepared); the bar clips it
        private bool _warmHold, _warmed;
        // hidden to the tray (the bar's ⊗): the window stays off the screen, from the start too, until the tray opens it
        private bool _stayHidden;
        private NotifyIcon _tray;
        private MenuItem _miEnabled, _miStartup;
        private string _pendingState;
        private int _postScheduled;
        private string _backdrop = "none";

        // folding up into the bar
        private bool _collapsed, _hoverOpen, _holdOpen, _wasForeground, _animating, _fullscreenBar;
        private readonly bool _startAsBar;
        private Point _home;                                        // the bar's top-left: where the title sits, unless the widget must move to fit
        private Size _bar;                                          // the bar: the title, as big as the page draws it
        private FrameClock _frames;                                 // steps the window once per screen refresh while it animates
        private int _framePending;                                  // a step is posted to the window's thread and hasn't run yet
        private int _animSteps;                                     // with SOUNDBOARD_TRACE=1: how evenly the last animation stepped
        private double _animLastStep, _animLongest;
        private readonly System.Windows.Forms.Timer _watch = new System.Windows.Forms.Timer { Interval = 120 };
        private readonly Stopwatch _animClock = new Stopwatch();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private Rectangle _animFrom, _animTo;
        private Action _animDone;
        private int _animDelay;                                     // ms the window waits before it starts to move
        private double _outsideSince = -1, _lastFullscreenCheck, _lastRaise, _lastTrace, _raiseRestUntil;
        private readonly Queue<double> _raises = new Queue<double>();   // when it last came back up over another window
        private int _foldGen;
        private float _limitScale;                                  // the open widget's resize limits, for this scale; 0: none                                       // a fold-up that was overtaken by opening again is dropped

        /// <param name="startAsBar">started with Windows (--hidden): show only the bar, and don't take the focus</param>
        public MainForm(Settings settings, AudioEngine engine, AppPaths paths, bool startAsBar)
        {
            _settings = settings;
            _engine = engine;
            _paths = paths;
            _startAsBar = startAsBar;
            // hidden to the tray when it last ran: starting with Windows keeps it there; the person starting it shows it
            _stayHidden = settings.Hidden && startAsBar;
            if (settings.Hidden && !startAsBar)
            {
                lock (settings.Sync) settings.Hidden = false;
                engine.MarkSettingsDirty();
            }

            Text = "Sound Board";
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.Sizable;
            ControlBox = false;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.Black;                 // black = see-through once the frame covers the client area
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            try { if (File.Exists(paths.IconFile)) Icon = new Icon(paths.IconFile); } catch { }

            _engine.StateReady += OnEngineState;
            _frames = new FrameClock(() =>
            {
                // one step per frame; a frame that comes while the last step still waits is skipped, never queued up
                if (Interlocked.Exchange(ref _framePending, 1) != 0) return;
                try { BeginInvoke((Action)(() => { _framePending = 0; AnimateTick(); })); }
                catch (InvalidOperationException) { _framePending = 0; }   // the window is going away
            });
            _watch.Tick += (s, e) => Watch();
            // Activated and Deactivate also fire for focus moving inside our own thread (WebView2 does that), so the
            // foreground window is what counts (see Watch); Deactivate only makes the shrink quicker.
            Deactivate += (s, e) => MaybeCollapse();
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
            BuildTray();
        }

        // ------------------------------------------------------------------------------------------
        // Window chrome
        // ------------------------------------------------------------------------------------------
        protected override bool ShowWithoutActivation { get { return _startAsBar; } }

        /// <summary>In front of every app, from the start. Not through the TopMost property: setting that also activates
        /// the window, which would take the focus at start-up even as the bar.</summary>
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x8;                   // WS_EX_TOPMOST
                cp.ExStyle |= 0x80;                  // WS_EX_TOOLWINDOW: not in Alt+Tab or Task View (the bar and the tray open it)
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyChrome();
            PlaceWindow();
        }

        protected override void SetVisibleCore(bool value)
        {
            // hidden to the tray when it last ran: the window (and with it the page) only comes when the tray opens it
            if (_stayHidden && value)
            {
                if (!IsHandleCreated) CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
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

        /// <summary>The open widget's limits for resizing: its own width, and a height between the two.
        /// Kept here and given to Windows in WM_GETMINMAXINFO, not through MinimumSize and MaximumSize: setting those
        /// moves the window without SWP_NOACTIVATE, which can take the focus from the app the person is using.</summary>
        private void ApplySizeLimits(float scale) { _limitScale = scale; }

        private void ClearSizeLimits() { _limitScale = 0; }

        private int LogicalHeight()
        {
            return _settings.Height > 0 ? Math.Max(MinLogicalHeight, Math.Min(MaxLogicalHeight, _settings.Height)) : DefaultLogicalHeight;
        }

        private void PlaceWindow()
        {
            float scale = Scale();
            _bar = DefaultBarSize(scale);
            _home = new Point(_settings.X, _settings.Y);
            if (_settings.X == int.MinValue || _settings.Y == int.MinValue || !Screen.AllScreens.Any(sc => sc.WorkingArea.Contains(Center(BarRect()))))
                _home = DefaultHome(scale);
            _home = Placement.KeepOn(_home, _bar, Screen.FromRectangle(BarRect()).WorkingArea);
            if (_startAsBar)
            {
                _collapsed = true;
                _engine.UiCollapsed = true;
                ClearSizeLimits();
                Bounds = BarRect();
            }
            else
            {
                ApplySizeLimits(scale);
                Bounds = FullRect(scale);
            }
        }

        private static Point Center(Rectangle r) { return new Point(r.X + r.Width / 2, r.Y + r.Height / 2); }

        /// <summary>The first time: the bottom right corner of the main screen, clear of an auto-hiding taskbar.</summary>
        private Point DefaultHome(float scale)
        {
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            int w = Px(LogicalWidth, scale), h = Px(LogicalHeight(), scale), margin = Px(14, scale);
            int bottom = work.Bottom;
            // An auto-hiding taskbar reserves no space, so stay clear of where it pops up.
            int taskbarTop = Native.AutoHideTaskbarTop(Screen.PrimaryScreen.Bounds, Px(48, scale));
            if (taskbarTop > 0) bottom = Math.Min(bottom, taskbarTop);
            return new Point(work.Right - w - margin, Math.Max(work.Top, bottom - h - margin));
        }

        /// <summary>The bar before the page has measured its title: Windows' text size zooms the page, so it counts too.</summary>
        private static Size DefaultBarSize(float scale)
        {
            double text = 1;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility"))
                {
                    object v = k == null ? null : k.GetValue("TextScaleFactor");
                    if (v is int && (int)v >= 100 && (int)v <= 225) text = (int)v / 100.0;
                }
            }
            catch { }
            return new Size((int)Math.Ceiling(BarLogicalWidth * scale * text), (int)Math.Round(BarLogicalHeight * scale * text));
        }

        private Rectangle BarRect() { return new Rectangle(_home, _bar); }

        /// <summary>The open widget: its title where the bar is, moved only as far as it must to fit on the bar's screen.</summary>
        private Rectangle FullRect(float scale)
        {
            Rectangle work = Screen.FromRectangle(BarRect()).WorkingArea;
            return Placement.Fit(_home, new Size(Px(LogicalWidth, scale), Px(LogicalHeight(), scale)), work);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_GETMINMAXINFO:
                    base.WndProc(ref m);
                    if (_collapsed || _animating || _limitScale <= 0)
                    {
                        // let it be as small as the bar (Windows otherwise keeps a resizable window wider than that)
                        Marshal.WriteInt32(m.LParam, 24, 1);
                        Marshal.WriteInt32(m.LParam, 28, 1);
                    }
                    else
                    {
                        Marshal.WriteInt32(m.LParam, 24, Px(LogicalWidth, _limitScale));        // ptMinTrackSize
                        Marshal.WriteInt32(m.LParam, 28, Px(MinLogicalHeight, _limitScale));
                        Marshal.WriteInt32(m.LParam, 32, Px(LogicalWidth, _limitScale));        // ptMaxTrackSize
                        Marshal.WriteInt32(m.LParam, 36, Px(MaxLogicalHeight, _limitScale));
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
                    if (_collapsed)
                    {
                        // the bar went to a screen with another scale: Windows' size is right until the page measures again
                        bool folding = _animating;
                        StopAnimation();
                        _home = new Point(r.Left, r.Top);
                        _bar = new Size(r.Right - r.Left, r.Bottom - r.Top);
                        SetRect(BarRect());
                        FitPage();
                        if (folding) SendView(true);
                    }
                    else if (_animating)
                    {
                        StopAnimation();
                        FitPage();
                        ApplySizeLimits(newScale);
                        SetRect(Placement.Fit(_home, new Size(Px(LogicalWidth, newScale), Px(LogicalHeight(), newScale)), Screen.FromRectangle(BarRect()).WorkingArea));
                        SendView(true);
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

        /// <summary>The person moved the title (dragging the widget or its bar, or pulling its top edge): it lives there now.
        /// The bar stays whole on screen.</summary>
        private void MovedByUser()
        {
            Point at = Location;
            Point kept = Placement.KeepOn(at, _bar, Screen.FromRectangle(new Rectangle(at, _bar)).WorkingArea);
            if (_collapsed && kept != at) AnimateTo(new Rectangle(kept, _bar), null);   // the bar slides back on screen
            at = kept;                                   // the open widget stays where it was dropped; its bar will be whole
            _home = at;
            lock (_settings.Sync)
            {
                _settings.X = at.X;
                _settings.Y = at.Y;
            }
            _engine.MarkSettingsDirty();
        }

        private void RememberHeight()
        {
            if (_collapsed || _animating) return;
            lock (_settings.Sync) _settings.Height = (int)Math.Round(Height / Scale());
            _engine.MarkSettingsDirty();
        }

        /// <summary>A screen was added, taken away or changed: keep the bar, and the widget, where they can be seen.</summary>
        private void OnDisplaysChanged(object sender, EventArgs e)
        {
            try { BeginInvoke(new Action(KeepOnScreen)); } catch { }
        }

        private void KeepOnScreen()
        {
            if (IsDisposed || !IsHandleCreated || _animating) return;
            if (!Screen.AllScreens.Any(sc => sc.WorkingArea.Contains(Center(BarRect())))) _home = DefaultHome(Scale());
            Rectangle work = Screen.FromRectangle(BarRect()).WorkingArea;
            _home = Placement.KeepOn(_home, _bar, work);
            SetRect(_collapsed ? BarRect() : FullRect(Scale()));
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

        /// <summary>Folds the widget up into its title, which stays where it was and becomes the bar. A widget that had to
        /// move to fit on screen goes back to where the bar was.</summary>
        private void Collapse()
        {
            if (_collapsed) return;
            StopAnimation();
            _collapsed = true;
            _hoverOpen = false;
            _outsideSince = -1;
            _engine.UiCollapsed = true;
            SendView(false);                                     // everything but the title fades out...
            ClearSizeLimits();
            // the page keeps its size while the window folds up around it: it is clipped, not laid out again each step
            Rectangle full = FullRect(Scale());
            HoldPage(new Size(Math.Max(Width, full.Width), Math.Max(Height, full.Height)));
            int gen = ++_foldGen;
            DelayThen(FadeFirstMs, () =>                         // ...then the widget folds up into it
            {
                if (gen == _foldGen && _collapsed && !_animating) AnimateTo(BarRect(), () => { FitPage(); SendView(true); });
            });
        }

        /// <summary>Opens the widget from its bar: the title stays put, unless the widget has to move to fit on screen.
        /// byHover: under the pointer, without taking the focus.</summary>
        private void Expand(bool byHover, bool activate)
        {
            if (!_collapsed) return;
            StopAnimation();
            ++_foldGen;
            float scale = Scale();
            Rectangle full = FullRect(scale);
            _collapsed = false;
            _hoverOpen = byHover;
            _outsideSince = -1;
            _engine.UiCollapsed = false;
            _engine.RequestPush();
            SendView(false);
            // the page takes its full size at once, under the bar, and the window grows to show it: nothing is drawn
            // late at the growing edges. It gets a moment to lay itself out first.
            HoldPage(full.Size);
            AnimateTo(full, () =>
            {
                FitPage();
                ApplySizeLimits(Scale());
                SendView(true);
                if (activate) Activate();
            }, PageFirstMs);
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

        /// <summary>The page at a size of its own while the window folds up or opens (the window clips it).</summary>
        private void HoldPage(Size size)
        {
            if (_web == null) return;
            _web.Dock = DockStyle.None;
            _web.Bounds = new Rectangle(Point.Empty, size);
        }

        /// <summary>The page fills the window again.</summary>
        private void FitPage()
        {
            if (_web != null && _web.Dock != DockStyle.Fill) _web.Dock = DockStyle.Fill;
        }

        /// <summary>The warm-up is over: the page fits the bar again, unless the widget is opening or open by now.</summary>
        private void EndWarmHold()
        {
            if (!_warmHold) return;
            _warmHold = false;
            if (_collapsed && !_animating) FitPage();
        }

        private void AnimateTo(Rectangle target, Action done, int delayMs = 0)
        {
            _warmHold = false;                                      // the animation sizes the page itself from here
            StopAnimation();
            _animFrom = Bounds;
            _animTo = target;
            _animDone = done;
            _animDelay = delayMs;
            _animating = true;
            _animClock.Restart();
            _animSteps = 0;
            _animLongest = 0;
            _frames.Start(Screen.FromRectangle(_animTo).DeviceName);
            AnimateTick();
        }

        private void AnimateTick()
        {
            if (!_animating) { _frames.Stop(); return; }
            double t = _animClock.Elapsed.TotalMilliseconds - _animDelay;
            if (t < 0) return;                                   // still waiting for the page
            double k = Math.Min(1.0, t / AnimateMs);
            double e = 1 - Math.Pow(1 - k, 3);                   // ease out
            Func<int, int, int> lerp = (a, b) => (int)Math.Round(a + (b - a) * e);
            SetRect(new Rectangle(lerp(_animFrom.X, _animTo.X), lerp(_animFrom.Y, _animTo.Y),
                                  lerp(_animFrom.Width, _animTo.Width), lerp(_animFrom.Height, _animTo.Height)));
            if (_animSteps++ > 0) _animLongest = Math.Max(_animLongest, t - _animLastStep);
            _animLastStep = t;
            if (k < 1) return;
            _frames.Stop();
            _animating = false;
            if (Trace) Log.Write(string.Format("animation: {0} steps in {1:0} ms, longest step {2:0.0} ms, to {3}", _animSteps, t, _animLongest, _animTo));
            var done = _animDone;
            _animDone = null;
            if (done != null) done();
        }

        private void StopAnimation()
        {
            if (!_animating) return;
            _frames.Stop();
            _animating = false;
            _animDone = null;
        }

        /// <summary>Runs all the time: closes the widget again when the pointer leaves after a hover, keeps it in front of
        /// other windows that stay on top, and shows only the bar over full-screen games and videos.</summary>
        private void Watch()
        {
            if (!Visible) return;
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
                else if (now - _outsideSince >= LeaveCollapseMs)
                {
                    if (_settings.Pinned && !_fullscreenBar) _hoverOpen = false;   // kept open, and nothing full screen now: stays
                    else Collapse();
                }
            }
            if (now - _lastFullscreenCheck >= 700)
            {
                _lastFullscreenCheck = now;
                if (Native.FullScreenAppRunning(Handle))
                {
                    // a full-screen game, video or slide show in front: only the bar, even while kept open
                    if (!_collapsed && !_animating && !_hoverOpen && !_holdOpen && _uiReady)
                    {
                        _fullscreenBar = true;
                        Collapse();
                    }
                }
                else if (_fullscreenBar)
                {
                    _fullscreenBar = false;
                    if (_collapsed && _settings.Pinned && !_holdOpen) Expand(false, false);   // kept open: open again, without taking the focus
                }
            }
            if (now - _lastRaise >= 500 && now >= _raiseRestUntil)
            {
                _lastRaise = now;
                // another window that stays on top (Task Manager, a picture-in-picture video) went over it: come back up
                if (Native.CoveredByTopmost(Handle, Bounds))
                {
                    while (_raises.Count > 0 && now - _raises.Peek() > 8000) _raises.Dequeue();
                    _raises.Enqueue(now);
                    if (_raises.Count >= 8)
                    {
                        // that window keeps putting itself back on top too: taking turns would only flicker, so let it be a while
                        _raises.Clear();
                        _raiseRestUntil = now + 30000;
                        Log.Write("another always-on-top window keeps going over the widget: leaving it in front for 30 s");
                    }
                    else Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
                }
            }
        }

        /// <summary>Tells the UI which face to show. settled: the window has its final size.</summary>
        private void SendView(bool settled)
        {
            if (_web == null || _web.CoreWebView2 == null || !_uiReady) return;
            float scale = Scale();
            var v = new Dictionary<string, object>
            {
                { "type", "view" }, { "collapsed", _collapsed }, { "settled", settled },
                // the open widget's size: the bar draws the same glass as the widget's top (see .shell-chip)
                { "fullWidth", Px(LogicalWidth, scale) }, { "fullHeight", Px(LogicalHeight(), scale) },
            };
            try { _web.CoreWebView2.PostWebMessageAsJson(Json.Stringify(v)); } catch { }
        }

        // ------------------------------------------------------------------------------------------
        // Opening and quitting. Closing it (Alt+F4, the title's button) folds it up into its bar; only the bar's ⊗ (or
        // the menu's Hide) takes it off the screen, to the tray.
        // ------------------------------------------------------------------------------------------
        /// <summary>The tray icon, or starting Sound Board again while it runs: open the widget and give it the focus.</summary>
        public void ShowWidget()
        {
            if (_stayHidden || _settings.Hidden)
            {
                _stayHidden = false;
                lock (_settings.Sync) _settings.Hidden = false;
                _engine.MarkSettingsDirty();
            }
            if (!_webStarted && _collapsed)
            {
                // hidden since it started: there is no page yet to grow out of the bar, so it opens whole
                _collapsed = false;
                _engine.UiCollapsed = false;
                ApplySizeLimits(Scale());
                SetRect(FullRect(Scale()));
            }
            if (!Visible) Show();
            if (_collapsed) Expand(false, true);
            else Activate();
            _engine.RequestPush();
        }

        /// <summary>The bar's ⊗ (or the menu's Hide): off the screen, folded into its bar, still working. The tray icon
        /// brings it back, and it stays hidden through a restart until then.</summary>
        private void HideToTray()
        {
            StopAnimation();
            ++_foldGen;
            _warmHold = false;
            if (!_collapsed)
            {
                _collapsed = true;
                _hoverOpen = false;
                _outsideSince = -1;
                _engine.UiCollapsed = true;
                ClearSizeLimits();
                SetRect(BarRect());
            }
            FitPage();
            SendView(true);
            bool first;
            lock (_settings.Sync)
            {
                _settings.Hidden = true;
                first = !_settings.TrayHintShown;
                _settings.TrayHintShown = true;
            }
            _engine.MarkSettingsDirty();
            Hide();
            if (first && _tray != null)
            {
                try { _tray.ShowBalloonTip(4000, "Sound Board is still on", "It keeps working from here. Click its icon to open it again.", ToolTipIcon.None); }
                catch { }
            }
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
                Collapse();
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
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
                if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
                if (_web != null) { _web.Dispose(); _web = null; }
                if (_frames != null) { _frames.Dispose(); _frames = null; }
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
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowWidget(); };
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
                // before anything touches WebView2: its loader DLL, checked and loaded by full path (Hardening.cs)
                WebViewLoader.Load(_paths.BaseDir);
                // and WebView2 is told to use that copy: otherwise it first looks for (and would load) a
                // runtimes\win-x64\native\WebView2Loader.dll inside the app folder
                CoreWebView2Environment.SetLoaderDllFolderPath(_paths.BaseDir);
                // the page comes only from the app's own ui\ folder, never through a link to somewhere else
                if (!AppFiles.IsPlainFolder(_paths.UiDir)) throw new InvalidOperationException(_paths.UiDir + " is missing or is a link to another folder.");
                _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Transparent, BackColor = Color.Black };
                Controls.Add(_web);
                // WebView2 quiet: the widget's pages are local, so no background requests, pings, proxy look-up or name
                // look-ups. Sandbox test copies may add arguments (a debugging port) through WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS.
                string browserArgs = QuietBrowserArgs;
                // (read once at start: the variable itself is cleared so it can't replace these arguments)
                string extra = Program.SandboxBrowserArgs;
                if (!string.IsNullOrEmpty(extra)) browserArgs += " " + extra;
                Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", null);
                var env = await CoreWebView2Environment.CreateAsync(null, _paths.WebViewDataDir, new CoreWebView2EnvironmentOptions(browserArgs));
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
                st.IsReputationCheckingRequired = false;            // SmartScreen: nothing to check on local pages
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
                core.Navigate("https://" + UiHost + "/index.html" + (_collapsed ? "?view=chip" : ""));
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
                    if (!_warmed && _collapsed && !_animating)
                    {
                        _warmHold = true;
                        HoldPage(FullRect(Scale()).Size);
                        DelayThen(8000, EndWarmHold);                 // the page gives up after 6 s itself
                    }
                    break;
                case "warmed":
                    if (Trace) Log.Write("page warmed up" + (_warmHold ? ", at full size under the bar" : ""));
                    _warmed = true;
                    EndWarmHold();
                    break;
                case "drag":
                    Point dragFrom = Location;
                    Native.ReleaseCapture();
                    Native.SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);   // returns when the drag ends
                    if (Location != dragFrom) MovedByUser();
                    break;
                case "expand":
                    bool byHover = Json.Bool(msg, "hover");
                    Expand(byHover, !byHover);
                    break;
                case "minimize":                                      // the title's button: fold up into the bar now
                    _hoverOpen = false;
                    Collapse();
                    break;
                case "chipSize":                                      // the page measured its title: that is the bar
                    int bw = (int)Json.Num(msg, "width"), bh = (int)Json.Num(msg, "height");
                    if (bw >= 40 && bw <= 1200 && bh >= 16 && bh <= 400) SetBarSize(new Size(bw, bh));
                    break;
                case "touch":                                         // a click inside: opened on hover or not, it stays open now
                    _hoverOpen = false;
                    break;
                case "holdOpen":
                    _holdOpen = Json.Bool(msg, "value");
                    break;
                case "resize":
                    int ht = EdgeToHit(Json.Str(msg, "edge"));
                    if (ht != 0 && !_collapsed)
                    {
                        Point sizeFrom = Location;
                        Native.ReleaseCapture();
                        Native.SendMessage(Handle, WM_NCLBUTTONDOWN, new IntPtr(ht), IntPtr.Zero);   // returns when the resize ends
                        if (Location != sizeFrom) MovedByUser();          // pulled from the top: the title moved with it
                        RememberHeight();
                    }
                    break;
                case "quit":
                    Quit();
                    break;
                case "hide":
                    HideToTray();
                    break;
                case "nudgePointer":
                    {
                        // the scroll wheel moved a deck: the pointer rides along with it, a few pixels each frame
                        int dy = (int)Json.Num(msg, "dy");
                        if (dy == 0 || Math.Abs(dy) > 400 || !Visible) break;
                        Point p = Cursor.Position;
                        Rectangle b = Bounds;
                        Cursor.Position = new Point(p.X, Math.Max(b.Top, Math.Min(b.Bottom - 1, p.Y + dy)));
                        break;
                    }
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
                    try { Process.Start(new ProcessStartInfo(DllSearch.ExplorerExe(), "\"" + folder + "\"") { UseShellExecute = false }); }
                    catch (Exception ex) { Log.Write("explorer: " + ex.Message); }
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

        private void SetBarSize(Size size)
        {
            if (size == _bar) return;
            _bar = size;
            if (!_collapsed || _animating) return;
            Rectangle work = Screen.FromRectangle(BarRect()).WorkingArea;
            _home = Placement.KeepOn(_home, _bar, work);
            SetRect(BarRect());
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

        /// <summary>
        /// Links open in the person's browser only for the few addresses the widget really links to (Sound Board's own
        /// GitHub pages). Anything else a page could try to open is ignored.
        /// </summary>
        private static void OpenExternal(string url)
        {
            if (!ExternalLinks.Allowed(url)) return;
            try { Process.Start(new ProcessStartInfo(new Uri(url).AbsoluteUri) { UseShellExecute = true }); } catch { }
        }
    }
}
