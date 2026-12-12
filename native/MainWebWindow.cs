using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DshWebDesk
{
    internal sealed class MainWebWindow : Form
    {
        private const int WM_WINDOWPOSCHANGED = 0x0047;
        private const int WM_NCCALCSIZE = 0x0083;
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_NCRBUTTONUP = 0x00A5;
        private const int WM_DPICHANGED = 0x02E0;
        private const int HTCAPTION = 2;
        private const int HTTOP = 12;
        private const int HTTOPLEFT = 13;
        private const int HTTOPRIGHT = 14;

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NCCALCSIZE_PARAMS
        {
            public RECT rgrc0;
            public RECT rgrc1;
            public RECT rgrc2;
            public IntPtr lppos;
        }

        private readonly string _userDataDir;
        private readonly string _stateFilePath;
        internal readonly string PluginPageId;
        private readonly string _iconFilePath;
        private readonly Func<bool> _shouldReleaseOnClose;
        private readonly Func<bool> _isDarkMode;
        private readonly Action<string> _log;

        private const int BackgroundLowMemoryDelayMs = 45000;
        // Disk-cache budgets. The runtime manages renderer count and security features.
        private const string BrowserArgs = "--disk-cache-size=16777216 --media-cache-size=4194304";

        private System.Windows.Forms.Timer _revealFallbackTimer;
        private System.Windows.Forms.Timer _bgLowMemTimer;
        private WebDeskTitleBar _titleBar;
        private WebView2 _webView;

        internal int[] BrowserPids()
        {
            if (_webView == null || _webView.IsDisposed || _webView.CoreWebView2 == null) return new int[0];
            var result = new System.Collections.Generic.List<int>();
            foreach (var info in _webView.CoreWebView2.Environment.GetProcessInfos()) result.Add(info.ProcessId);
            return result.ToArray();
        }
        private WebDeskSplashPanel _splash;
        private bool _lowMemoryTargetActive;
        private IntPtr _hSmallIcon;
        private IntPtr _hBigIcon;
        private bool _allowClose;
        private bool _webViewReady;
        private bool _initStarted;
        private bool _isWindowActive = true;
        private bool _currentDark;
        private string _pendingUrl;
        private Uri _serviceOrigin;
        public string CurrentPageUrl { get; private set; }
        public event Action BrowserFailed;
        public event Action SessionOpenFailed;
        private string _requestedSession;
        private int _selectionSerial;
        private bool _workspaceReady;
        private readonly System.Windows.Forms.Timer _selectionTimeout = new System.Windows.Forms.Timer { Interval = 20000 };

        public void SelectSession(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 256 || IsDisposed) return;
            _requestedSession = id;
            _selectionSerial++;
            _selectionTimeout.Stop();
            _selectionTimeout.Tick -= SelectionTimedOut;
            _selectionTimeout.Tick += SelectionTimedOut;
            _selectionTimeout.Start();
            SendSelection();
        }

        private void SelectionTimedOut(object sender, EventArgs e)
        {
            _selectionTimeout.Stop();
            _requestedSession = null;
            if (SessionOpenFailed != null) SessionOpenFailed();
        }

        private void SendSelection()
        {
            if (!_workspaceReady || _requestedSession == null || !_webViewReady || IsDisposed) return;
            var core = _webView.CoreWebView2;
            if (!TraySettings.IsSameWebOrigin(_serviceOrigin, core.Source)) return;
            var message = new { type = "webdesk.openSession", id = _requestedSession, serial = _selectionSerial };
            core.PostWebMessageAsJson(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(message));
        }

        // A standalone settings page may only reveal or close its own window.
        private void OnWorkspaceMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (IsDisposed || !TraySettings.IsSameWebOrigin(_serviceOrigin, e.Source)) return;
            string message;
            try { message = e.TryGetWebMessageAsString(); } catch { return; }
            if (PluginPageId != null)
            {
                if (message == "webdesk.page.ready") RevealWebView();
                else if (message == "webdesk.page.close" && IsHandleCreated) BeginInvoke(new Action(ForceClose));
                return;
            }
            if (message == "webdesk.ready") { _workspaceReady = true; SendSelection(); }
            else if (_requestedSession != null && message == "webdesk.opened:" + _selectionSerial)
            {
                _selectionTimeout.Stop();
                _requestedSession = null;
            }
            else if (_requestedSession != null && message == "webdesk.failed:" + _selectionSerial)
                SelectionTimedOut(sender, e);
        }
        private bool _wasMaximized;
        private Rectangle _savedNormalBounds;
        private Rectangle _lastNormalBounds;
        private bool _wasZoomed;
        private bool _restoringFromMax;

        public MainWebWindow(
            Icon icon,
            string iconFilePath,
            Image pixelAppPng,
            string userDataDir,
            Func<bool> shouldReleaseOnClose,
            Func<bool> isDarkMode,
            Action<string> log,
            bool ownsPixelPng = false,
            string initialSubtitle = null, string pluginPageId = null)
        {
            Disposed += (s, e) => _selectionTimeout.Dispose();
            PluginPageId = pluginPageId;
            _iconFilePath = iconFilePath;
            _userDataDir = userDataDir;
            _stateFilePath = Path.Combine(userDataDir, "window-state.txt");
            _shouldReleaseOnClose = shouldReleaseOnClose;
            _isDarkMode = isDarkMode;
            _log = log;

            _currentDark = isDarkMode();
            var pal = new NeutralPalette(_currentDark);

            var cursorPt = Cursor.Position;
            float initDpi = NativeUi.GetDpiScaleForPoint(cursorPt);
            var targetWa = Screen.FromPoint(cursorPt).WorkingArea;

            int maxAllowedW = Math.Max(320, targetWa.Width - 40);
            int maxAllowedH = Math.Max(240, targetWa.Height - 40);
            int minW = Math.Min(NativeUi.Scale(PluginPageId == null ? 760 : 420, initDpi), maxAllowedW);
            int minH = Math.Min(NativeUi.Scale(PluginPageId == null ? 460 : 340, initDpi), maxAllowedH);

            // Default to a balanced 16:9 windowed landscape rectangle (1280x720 visible DWM bounds at 100% DPI),
            // leaving comfortable desktop margins and preserving the 16:9 ratio on smaller or high-DPI screens.
            int maxVisW = Math.Max(320, Math.Min(maxAllowedW, (int)Math.Floor(targetWa.Width * 0.84)));
            int maxVisH = Math.Max(240, Math.Min(maxAllowedH, (int)Math.Floor(targetWa.Height * 0.84)));
            int targetVisW = Math.Min(NativeUi.Scale(1280, initDpi), maxVisW);
            int targetVisH = (int)Math.Round(targetVisW * 9.0 / 16.0);
            if (targetVisH > maxVisH)
            {
                targetVisH = maxVisH;
                targetVisW = (int)Math.Round(targetVisH * 16.0 / 9.0);
            }
            if (PluginPageId != null)
            {
                targetVisW = Math.Min(NativeUi.Scale(720, initDpi), maxVisW);
                targetVisH = Math.Min(NativeUi.Scale(690, initDpi), maxVisH);
            }
            Size outerDef = SizeFromClientSize(new Size(Math.Max(1, targetVisW - 2), Math.Max(1, targetVisH - 2)));
            int defW = Math.Max(minW, Math.Min(outerDef.Width, maxAllowedW));
            int defH = Math.Max(minH, Math.Min(outerDef.Height, maxAllowedH));

            AutoScaleMode = AutoScaleMode.None;
            Text = "DSH WebDesk";
            if (icon != null) Icon = icon;
            MinimumSize = new Size(minW, minH);
            WindowState = FormWindowState.Normal;
            Width = defW;
            Height = defH;
            StartPosition = FormStartPosition.Manual;
            int initX = targetWa.Left + Math.Max(0, (targetWa.Width - defW) / 2);
            int initY = Math.Max(targetWa.Top, Math.Min(targetWa.Top + (targetWa.Height - targetVisH) / 2, targetWa.Bottom - defH));
            Location = new Point(initX, initY);
            _lastNormalBounds = new Rectangle(Location, new Size(defW, defH));
            Padding = Padding.Empty;
            BackColor = pal.Canvas;

            _titleBar = new WebDeskTitleBar(
                _currentDark,
                () => { WindowState = FormWindowState.Minimized; },
                ToggleMaximizeState,
                () => { Close(); },
                initDpi,
                lockDpi: false,
                icon: icon);
            if (PluginPageId != null)
            {
                _titleBar.IsPluginPage = true;
                _titleBar.Text = "插件设置";
            }

            _splash = new WebDeskSplashPanel(
                icon,
                pixelAppPng,
                _currentDark,
                initDpi,
                lockDpi: false,
                ownsPixelPng: ownsPixelPng);
            if (!string.IsNullOrEmpty(initialSubtitle))
            {
                _splash.SetSubtitle(initialSubtitle);
            }

            _webView = new WebView2
            {
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                Visible = false,
                DefaultBackgroundColor = pal.Canvas
            };

            // WinForms docks controls in reverse z-order: add Fill children first, Top frame last
            // so _titleBar reserves the top 32px and WebView2 hosts 100% unmodified original dsh web below it.
            Controls.Add(_webView);
            Controls.Add(_splash);
            Controls.Add(_titleBar);

            if (PluginPageId == null) LoadSavedWindowState();
            _titleBar.SetMaximized(WindowState == FormWindowState.Maximized);
        }

        protected override Size SizeFromClientSize(Size clientSize)
        {
            IntPtr hwnd = IsHandleCreated ? Handle : IntPtr.Zero;
            int fx = NativeUi.GetSystemMetricForWindow(hwnd, NativeUi.SM_CXFRAME) +
                     NativeUi.GetSystemMetricForWindow(hwnd, NativeUi.SM_CXPADDEDBORDER);
            int fy = NativeUi.GetSystemMetricForWindow(hwnd, NativeUi.SM_CYFRAME) +
                     NativeUi.GetSystemMetricForWindow(hwnd, NativeUi.SM_CXPADDEDBORDER);
            return new Size(clientSize.Width + fx * 2, clientSize.Height + 1 + fy);
        }

        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if (_restoringFromMax && _lastNormalBounds.Width >= MinimumSize.Width && _lastNormalBounds.Height >= MinimumSize.Height)
            {
                width = _lastNormalBounds.Width;
                height = _lastNormalBounds.Height;
            }
            base.SetBoundsCore(x, y, width, height, specified);
        }

        private void SnapshotNormalBounds()
        {
            if (!IsHandleCreated || !Visible || NativeUi.IsZoomed(Handle) || IsIconic(Handle)) return;
            RECT wr;
            if (GetWindowRect(Handle, out wr))
            {
                int w = wr.Right - wr.Left;
                int h = wr.Bottom - wr.Top;
                if (w >= MinimumSize.Width && h >= MinimumSize.Height)
                {
                    _lastNormalBounds = new Rectangle(wr.Left, wr.Top, w, h);
                }
            }
        }

        private void ToggleMaximizeState()
        {
            WindowState = WindowState == FormWindowState.Maximized
                ? FormWindowState.Normal
                : FormWindowState.Maximized;
            CaptureWindowState();
            if (_titleBar != null && !_titleBar.IsDisposed)
            {
                _titleBar.SetMaximized(WindowState == FormWindowState.Maximized);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeUi.DestroyIconSafe(ref _hSmallIcon);
            NativeUi.DestroyIconSafe(ref _hBigIcon);
            NativeUi.ApplyWindowIconFromFile(Handle, _iconFilePath, out _hSmallIcon, out _hBigIcon);
            ApplyTheme(_isDarkMode());
            NativeUi.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                NativeUi.SWP_FRAMECHANGED | NativeUi.SWP_NOMOVE | NativeUi.SWP_NOSIZE |
                NativeUi.SWP_NOZORDER | NativeUi.SWP_NOACTIVATE);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            _isWindowActive = true;
            CancelBackgroundLowMemoryTimer();
            SetWebViewMemoryTarget(false);
            if (_titleBar != null && !_titleBar.IsDisposed) _titleBar.SetWindowActive(true);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            _isWindowActive = false;
            ScheduleBackgroundLowMemory();
            if (_titleBar != null && !_titleBar.IsDisposed) _titleBar.SetWindowActive(false);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && _webViewReady && _splash == null && _webView != null && !_webView.IsDisposed)
            {
                _webView.Visible = true;
                CancelBackgroundLowMemoryTimer();
                SetWebViewMemoryTarget(false);
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            bool isMin = WindowState == FormWindowState.Minimized;
            if (isMin)
            {
                CancelBackgroundLowMemoryTimer();
                SetWebViewMemoryTarget(true);
            }
            else if (Visible && _isWindowActive)
            {
                SetWebViewMemoryTarget(false);
            }
            bool isMax = WindowState == FormWindowState.Maximized;
            if (_titleBar != null && !_titleBar.IsDisposed) _titleBar.SetMaximized(isMax);
        }

        private void SetWebViewMemoryTarget(bool low)
        {
            if (_lowMemoryTargetActive == low) return;
            if (IsDisposed || !_webViewReady || _webView == null || _webView.IsDisposed || _webView.CoreWebView2 == null) return;
            try
            {
                _webView.CoreWebView2.MemoryUsageTargetLevel = low
                    ? CoreWebView2MemoryUsageTargetLevel.Low
                    : CoreWebView2MemoryUsageTargetLevel.Normal;
                _lowMemoryTargetActive = low;
            }
            catch { }
        }

        private void ScheduleBackgroundLowMemory()
        {
            if (IsDisposed || !_webViewReady || _lowMemoryTargetActive) return;
            if (_bgLowMemTimer == null)
            {
                _bgLowMemTimer = new System.Windows.Forms.Timer { Interval = BackgroundLowMemoryDelayMs };
                _bgLowMemTimer.Tick += (s, e) =>
                {
                    CancelBackgroundLowMemoryTimer();
                    if (!IsDisposed && (!_isWindowActive || !Visible || WindowState == FormWindowState.Minimized))
                    {
                        SetWebViewMemoryTarget(true);
                    }
                };
            }
            _bgLowMemTimer.Stop();
            _bgLowMemTimer.Start();
        }

        private void CancelBackgroundLowMemoryTimer()
        {
            if (_bgLowMemTimer != null)
            {
                _bgLowMemTimer.Stop();
                _bgLowMemTimer.Dispose();
                _bgLowMemTimer = null;
            }
        }

        protected override void WndProc(ref Message m)
        {
            // Keep symmetrical 1px native Win11 rounded border in windowed mode and 0px flush in maximized mode (zero frame jump!)
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                var p = (NCCALCSIZE_PARAMS)Marshal.PtrToStructure(m.LParam, typeof(NCCALCSIZE_PARAMS));
                int fx = NativeUi.GetSystemMetricForWindow(Handle, NativeUi.SM_CXFRAME) +
                         NativeUi.GetSystemMetricForWindow(Handle, NativeUi.SM_CXPADDEDBORDER);
                int fy = NativeUi.GetSystemMetricForWindow(Handle, NativeUi.SM_CYFRAME) +
                         NativeUi.GetSystemMetricForWindow(Handle, NativeUi.SM_CXPADDEDBORDER);

                if (NativeUi.IsZoomed(Handle))
                {
                    p.rgrc0.Left += fx;
                    p.rgrc0.Right -= fx;
                    p.rgrc0.Top += fy;
                    p.rgrc0.Bottom -= fy;
                }
                else
                {
                    p.rgrc0.Left += fx;
                    p.rgrc0.Right -= fx;
                    p.rgrc0.Top += 1;
                    p.rgrc0.Bottom -= fy;
                }

                Marshal.StructureToPtr(p, m.LParam, false);
                m.Result = IntPtr.Zero;
                return;
            }

            if (m.Msg == WM_NCHITTEST)
            {
                base.WndProc(ref m);
                if (m.Result == (IntPtr)1) // HTCLIENT (passed through via HTTRANSPARENT from WebDeskTitleBar / WebDeskSplashPanel)
                {
                    long lp = m.LParam.ToInt64();
                    var pt = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                    float dpi = NativeUi.GetDpiScale(Handle);
                    int resizeTop = NativeUi.Scale(5, dpi);
                    int cornerW = NativeUi.Scale(10, dpi);

                    if (!NativeUi.IsZoomed(Handle) && pt.Y < resizeTop)
                    {
                        if (pt.X < cornerW) { m.Result = (IntPtr)HTTOPLEFT; return; }
                        if (pt.X >= ClientSize.Width - cornerW) { m.Result = (IntPtr)HTTOPRIGHT; return; }
                        m.Result = (IntPtr)HTTOP;
                        return;
                    }
                    if ((_titleBar != null && !_titleBar.IsDisposed && pt.Y < _titleBar.Height) ||
                        (_splash != null && !_splash.IsDisposed && _splash.Visible))
                    {
                        m.Result = (IntPtr)HTCAPTION;
                        return;
                    }
                }
                return;
            }

            if (m.Msg == WM_NCRBUTTONUP && m.WParam == (IntPtr)HTCAPTION)
            {
                NativeUi.ShowSystemMenuAtCursor(Handle);
                m.Result = IntPtr.Zero;
                return;
            }

            if (m.Msg == WM_DPICHANGED)
            {
                base.WndProc(ref m);
                float nextDpi = NativeUi.GetDpiScale(Handle);
                if (_titleBar != null && !_titleBar.IsDisposed) _titleBar.UpdateDpi(nextDpi);
                if (_splash != null && !_splash.IsDisposed) _splash.UpdateDpi(nextDpi);
                return;
            }

            if (m.Msg == WM_WINDOWPOSCHANGED && IsHandleCreated && Visible)
            {
                if (NativeUi.IsZoomed(Handle))
                {
                    _wasZoomed = true;
                    base.WndProc(ref m);
                    return;
                }
                if (!IsIconic(Handle))
                {
                    if (_wasZoomed)
                    {
                        _wasZoomed = false;
                        _restoringFromMax = true;
                        try { base.WndProc(ref m); }
                        finally { _restoringFromMax = false; }
                        SnapshotNormalBounds();
                        return;
                    }
                    base.WndProc(ref m);
                    SnapshotNormalBounds();
                    return;
                }
            }

            base.WndProc(ref m);
        }

        public void ApplyTheme(bool dark)
        {
            if (IsDisposed) return;
            _currentDark = dark;
            var pal = new NeutralPalette(dark);
            BackColor = pal.Canvas;
            if (_titleBar != null && !_titleBar.IsDisposed) _titleBar.SetTheme(dark);
            if (_webView != null && !_webView.IsDisposed) _webView.DefaultBackgroundColor = pal.Canvas;
            if (_splash != null && !_splash.IsDisposed) _splash.SetTheme(dark);
            if (IsHandleCreated) NativeUi.ApplyStandardWindowChrome(Handle, dark);
        }

        private void RevealWebView()
        {
            if (IsDisposed) return;
            if (_revealFallbackTimer != null)
            {
                _revealFallbackTimer.Stop();
                _revealFallbackTimer.Dispose();
                _revealFallbackTimer = null;
            }
            if (_webView != null && !_webView.IsDisposed) _webView.Visible = Visible;
            if (_splash != null)
            {
                var sp = _splash;
                _splash = null;
                try
                {
                    if (!sp.IsDisposed)
                    {
                        sp.StopAnimation();
                        sp.Visible = false;
                        Controls.Remove(sp);
                        sp.Dispose();
                    }
                }
                catch { }
            }
        }

        private void StartRevealFallback()
        {
            if (_revealFallbackTimer != null) return;
            _revealFallbackTimer = new System.Windows.Forms.Timer { Interval = PluginPageId == null ? 2800 : 18000 };
            _revealFallbackTimer.Tick += (s, e) =>
            {
                if (PluginPageId == null) RevealWebView();
                else
                {
                    _revealFallbackTimer.Stop();
                    SetStartupError("未能加载插件设置，请确认插件已启用后重试。");
                }
            };
            _revealFallbackTimer.Start();
        }

        public void SetStartupError(string message)
        {
            if (_splash == null || _splash.IsDisposed) return;
            _splash.StopAnimation();
            _splash.SetSubtitle(message);
        }

        public void NavigateTo(Uri service, string url)
        {
            if (!TraySettings.IsSameWebOrigin(service, url)) return;
            _serviceOrigin = service;
            _workspaceReady = false;
            _pendingUrl = url;
            CurrentPageUrl = null;
            if (_splash != null) _splash.SetSubtitle(PluginPageId == null ? "正在加载界面..." : "正在加载插件设置...");
            if (_webViewReady)
            {
                StartRevealFallback();
                _webView.CoreWebView2.Navigate(url);
            }
            else EnsureWebViewInitialized();
        }

        public void RestoreAndFocus()
        {
            if (!Visible) Show();

            if (WindowState == FormWindowState.Minimized)
                WindowState = _wasMaximized ? FormWindowState.Maximized : FormWindowState.Normal;
            else if (_wasMaximized && WindowState != FormWindowState.Maximized)
                WindowState = FormWindowState.Maximized;

            Activate();
            NativeUi.SetForegroundWindow(Handle);
            if (_pendingUrl != null && !_webViewReady) EnsureWebViewInitialized();
        }

        private async void EnsureWebViewInitialized()
        {
            if (_initStarted || IsDisposed) return;
            _initStarted = true;

            try
            {
                Directory.CreateDirectory(_userDataDir);
                var envOptions = new CoreWebView2EnvironmentOptions(BrowserArgs)
                {
                    ExclusiveUserDataFolderAccess = true
                };
                var env = await CoreWebView2Environment.CreateAsync(null, _userDataDir, envOptions);
                if (IsDisposed || _webView == null || _webView.IsDisposed) return;

                await _webView.EnsureCoreWebView2Async(env);
                if (IsDisposed || _webView == null || _webView.IsDisposed || _webView.CoreWebView2 == null) return;

                var core = _webView.CoreWebView2;
                core.Settings.AreDevToolsEnabled = true;
                core.Settings.AreDefaultContextMenusEnabled = true;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = true;
                core.Settings.IsWebMessageEnabled = true;
                core.WebMessageReceived += OnWorkspaceMessage;
                if (PluginPageId != null)
                {
                    // Isolated to this control: never select a settings view from a shared URL or cookie.
                    var json = new System.Web.Script.Serialization.JavaScriptSerializer();
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(
                        "if(self===top && location.origin===" + json.Serialize(_serviceOrigin.GetLeftPart(UriPartial.Authority)) +
                        ")Object.defineProperty(window,'__webdeskPluginPage',{value:" + json.Serialize(PluginPageId) + "});");
                    if (IsDisposed || _allowClose) return;
                }
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsSwipeNavigationEnabled = false;

                core.DocumentTitleChanged += (s, e) =>
                {
                    if (!IsDisposed)
                    {
                        var title = core.DocumentTitle;
                        Text = string.IsNullOrWhiteSpace(title) ? "DSH WebDesk" : title;
                        if (PluginPageId != null)
                        {
                            _titleBar.Text = Text;
                            _titleBar.Invalidate();
                        }
                    }
                };

                core.NavigationStarting += (s, e) =>
                {
                    if (TraySettings.IsSameWebOrigin(_serviceOrigin, e.Uri)) { _workspaceReady = false; return; }
                    e.Cancel = true;
                    if (e.IsUserInitiated && !e.IsRedirected) OpenExternalLink(e.Uri);
                };
                core.SourceChanged += (s, e) =>
                {
                    if (!e.IsNewDocument && CurrentPageUrl != null && TraySettings.IsSameWebOrigin(_serviceOrigin, core.Source))
                        CurrentPageUrl = core.Source;
                };
                core.NavigationCompleted += (s, e) =>
                {
                    if (IsDisposed || _allowClose) return;
                    if (PluginPageId == null) RevealWebView();
                    if (e.IsSuccess && e.HttpStatusCode >= 200 && e.HttpStatusCode < 400 &&
                        TraySettings.IsSameWebOrigin(_serviceOrigin, core.Source)) CurrentPageUrl = core.Source;
                    if (!Visible) SuspendHiddenView();
                };
                core.ProcessFailed += (s, e) =>
                {
                    _log("[WARN] WebView2 进程异常: " + e.ProcessFailedKind);
                    if (IsDisposed || _allowClose || !IsHandleCreated || BrowserFailed == null) return;
                    if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                        e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                        BeginInvoke(BrowserFailed); // Leave the WebView callback before disposing the control.
                };
                core.NewWindowRequested += (s, e) =>
                {
                    e.Handled = true;
                    if (TraySettings.IsSameWebOrigin(_serviceOrigin, e.Uri)) core.Navigate(e.Uri);
                    else if (e.IsUserInitiated) OpenExternalLink(e.Uri);
                };
                core.PermissionRequested += (s, e) =>
                {
                    if (!TraySettings.IsSameWebOrigin(_serviceOrigin, e.Uri))
                        e.State = CoreWebView2PermissionState.Deny;
                    else if (e.PermissionKind == CoreWebView2PermissionKind.Notifications ||
                             (e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead && e.IsUserInitiated))
                        e.State = CoreWebView2PermissionState.Allow;
                };

                _webViewReady = true;

                if (!string.IsNullOrEmpty(_pendingUrl))
                {
                    StartRevealFallback();
                    core.Navigate(_pendingUrl);
                }
            }
            catch (Exception ex)
            {
                _initStarted = false;
                if (IsDisposed || _allowClose) return;
                _log("[ERROR] WebView2 初始化失败: " + ex.Message);
                if (!IsDisposed && _splash != null)
                {
                    _splash.StopAnimation();
                    _splash.SetSubtitle("WebView2 初始化失败：" + ex.Message);
                }
            }
        }

        private void OpenExternalLink(string url)
        {
            Uri target;
            if (!Uri.TryCreate(url, UriKind.Absolute, out target) ||
                (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) ||
                target.UserInfo.Length != 0) return;
            try
            {
                using (var p = Process.Start(new ProcessStartInfo { FileName = target.AbsoluteUri, UseShellExecute = true })) { }
            }
            catch (Exception ex) { _log("[WARN] 打开外部链接失败: " + ex.Message); }
        }

        private async void SuspendHiddenView()
        {
            if (!_webViewReady || Visible || _allowClose || IsDisposed || _webView == null) return;
            CancelBackgroundLowMemoryTimer();
            SetWebViewMemoryTarget(true);
            try { await _webView.CoreWebView2.TrySuspendAsync(); }
            catch (Exception ex) { if (!IsDisposed) _log("[WARN] 暂停隐藏界面失败: " + ex.Message); }
        }

        private void CaptureWindowState()
        {
            if (WindowState == FormWindowState.Maximized)
            {
                _wasMaximized = true;
                _savedNormalBounds = RestoreBounds;
            }
            else if (WindowState == FormWindowState.Normal)
            {
                _wasMaximized = false;
                _savedNormalBounds = Bounds;
            }
            if (PluginPageId == null) SaveWindowStateToDisk();
        }

        private void LoadSavedWindowState()
        {
            try
            {
                if (!File.Exists(_stateFilePath)) return;
                var parts = File.ReadAllText(_stateFilePath, Encoding.UTF8).Trim().Split(',');
                if (parts.Length < 5) return;

                int x = int.Parse(parts[0]);
                int y = int.Parse(parts[1]);
                int w = int.Parse(parts[2]);
                int h = int.Parse(parts[3]);
                bool maximized = bool.Parse(parts[4]);

                if (w >= MinimumSize.Width && h >= MinimumSize.Height)
                {
                    var rect = new Rectangle(x, y, w, h);
                    Rectangle clamped;
                    if (TryClampRectToWorkingArea(rect, MinimumSize, out clamped))
                    {
                        StartPosition = FormStartPosition.Manual;
                        Bounds = clamped;
                        _savedNormalBounds = clamped;
                        _lastNormalBounds = clamped;
                    }
                }

                _wasMaximized = maximized;
                if (_wasMaximized) WindowState = FormWindowState.Maximized;
            }
            catch { }
        }

        private static bool TryClampRectToWorkingArea(Rectangle rect, Size minSize, out Rectangle clamped)
        {
            clamped = Rectangle.Empty;
            Screen bestScreen = null;
            int bestArea = 0;
            foreach (var screen in Screen.AllScreens)
            {
                var inter = Rectangle.Intersect(screen.WorkingArea, rect);
                int area = inter.Width * inter.Height;
                if (inter.Width >= 200 && inter.Height >= 150 && area > bestArea)
                {
                    bestArea = area;
                    bestScreen = screen;
                }
            }
            if (bestScreen == null) return false;

            var wa = bestScreen.WorkingArea;
            int w = Math.Min(rect.Width, wa.Width);
            int h = Math.Min(rect.Height, wa.Height);
            if (w < Math.Min(minSize.Width, wa.Width) || h < Math.Min(minSize.Height, wa.Height))
            {
                w = Math.Max(w, Math.Min(minSize.Width, wa.Width));
                h = Math.Max(h, Math.Min(minSize.Height, wa.Height));
            }
            int x = Math.Max(wa.Left, Math.Min(rect.Left, wa.Right - w));
            int y = Math.Max(wa.Top, Math.Min(rect.Top, wa.Bottom - h));
            clamped = new Rectangle(x, y, w, h);
            return true;
        }

        private void SaveWindowStateToDisk()
        {
            try
            {
                if (_savedNormalBounds.Width < MinimumSize.Width || _savedNormalBounds.Height < MinimumSize.Height) return;
                Directory.CreateDirectory(_userDataDir);
                var data = string.Format("{0},{1},{2},{3},{4}",
                    _savedNormalBounds.X, _savedNormalBounds.Y,
                    _savedNormalBounds.Width, _savedNormalBounds.Height,
                    _wasMaximized);
                File.WriteAllText(_stateFilePath, data, Encoding.UTF8);
            }
            catch { }
        }

        public void ForceClose()
        {
            _allowClose = true;
            if (!IsDisposed) Close();
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            if (Visible && WindowState == FormWindowState.Normal) CaptureWindowState();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                if (Visible) CaptureWindowState();
                if (!_allowClose && !_shouldReleaseOnClose())
                {
                    e.Cancel = true;
                    if (_webView != null) _webView.Visible = false;
                    Hide();
                    SuspendHiddenView();
                    return;
                }
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CancelBackgroundLowMemoryTimer();
                if (_revealFallbackTimer != null)
                {
                    _revealFallbackTimer.Stop();
                    _revealFallbackTimer.Dispose();
                    _revealFallbackTimer = null;
                }
                if (_webView != null)
                {
                    if (!_webView.IsDisposed)
                    {
                        try { _webView.Dispose(); } catch { }
                    }
                    _webView = null;
                }
            }
            NativeUi.DestroyIconSafe(ref _hSmallIcon);
            NativeUi.DestroyIconSafe(ref _hBigIcon);
            base.Dispose(disposing);
        }
    }
}
