using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DshLite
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
        private readonly string _iconFilePath;
        private readonly string _localHost;
        private readonly Func<bool> _shouldReleaseOnClose;
        private readonly Func<bool> _isDarkMode;
        private readonly Action<string> _log;
        private readonly Action<string, string, bool> _onClosedToTray;
        private readonly Action _onAuthedNavigation;

        private const long MaxWebViewCacheBytes = 36L * 1024 * 1024;
        private const int BackgroundLowMemoryDelayMs = 45000;
        private const string LightweightBrowserArgs =
            "--disk-cache-size=16777216 " +
            "--media-cache-size=4194304 " +
            "--renderer-process-limit=2 " +
            "--disable-background-networking " +
            "--disable-component-update " +
            "--disable-domain-reliability " +
            "--disable-sync " +
            "--disable-breakpad " +
            "--no-pings " +
            "--disable-features=Translate,OptimizationHints,MediaRouter,AutofillServerCommunication,InterestFeedContentSuggestions,msEdgeSmartScreen,BackForwardCache";

        private System.Windows.Forms.Timer _revealFallbackTimer;
        private System.Windows.Forms.Timer _bgLowMemTimer;
        private LiteTitleBar _titleBar;
        private WebView2 _webView;
        private LiteSplashPanel _splash;
        private bool _lowMemoryTargetActive;
        private IntPtr _hSmallIcon;
        private IntPtr _hBigIcon;
        private int _closeToTrayGen;
        private bool _allowClose;
        private bool _closingToTray;
        private bool _webViewReady;
        private bool _initStarted;
        private bool _isWindowActive = true;
        private bool _currentDark;
        private string _pendingUrl;
        private string _pendingDraftToRestore;
        private string _loadedUrl;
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
            string localHost,
            Func<bool> shouldReleaseOnClose,
            Func<bool> isDarkMode,
            Action<string> log,
            Action<string, string, bool> onClosedToTray,
            Action onAuthedNavigation,
            bool ownsPixelPng = false,
            string initialSubtitle = null)
        {
            _iconFilePath = iconFilePath;
            _userDataDir = userDataDir;
            _stateFilePath = Path.Combine(userDataDir, "window-state.txt");
            _localHost = localHost;
            _shouldReleaseOnClose = shouldReleaseOnClose;
            _isDarkMode = isDarkMode;
            _log = log;
            _onClosedToTray = onClosedToTray;
            _onAuthedNavigation = onAuthedNavigation;

            _currentDark = isDarkMode();
            var pal = new NeutralPalette(_currentDark);

            var cursorPt = Cursor.Position;
            float initDpi = NativeUi.GetDpiScaleForPoint(cursorPt);
            var targetWa = Screen.FromPoint(cursorPt).WorkingArea;

            int maxAllowedW = Math.Max(320, targetWa.Width - 40);
            int maxAllowedH = Math.Max(240, targetWa.Height - 40);
            int minW = Math.Min(NativeUi.Scale(760, initDpi), maxAllowedW);
            int minH = Math.Min(NativeUi.Scale(460, initDpi), maxAllowedH);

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
            Size outerDef = SizeFromClientSize(new Size(Math.Max(1, targetVisW - 2), Math.Max(1, targetVisH - 2)));
            int defW = Math.Max(minW, Math.Min(outerDef.Width, maxAllowedW));
            int defH = Math.Max(minH, Math.Min(outerDef.Height, maxAllowedH));

            AutoScaleMode = AutoScaleMode.None;
            Text = "DeepSeek Harness";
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

            var logoDir = !string.IsNullOrEmpty(iconFilePath) ? Path.GetDirectoryName(iconFilePath) : null;
            var logoLight = !string.IsNullOrEmpty(logoDir) ? TryLoadBitmapUnlocked(Path.Combine(logoDir, "logo-light.png")) : null;
            var logoDark = !string.IsNullOrEmpty(logoDir) ? TryLoadBitmapUnlocked(Path.Combine(logoDir, "logo-dark.png")) : null;

            _titleBar = new LiteTitleBar(
                _currentDark,
                () => { WindowState = FormWindowState.Minimized; },
                ToggleMaximizeState,
                () => { Close(); },
                initDpi,
                lockDpi: false,
                logoLight: logoLight,
                logoDark: logoDark,
                ownsLogos: true);

            _splash = new LiteSplashPanel(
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

            LoadSavedWindowState();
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

        public void CancelPendingCloseToTray()
        {
            Interlocked.Increment(ref _closeToTrayGen);
            _closingToTray = false;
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

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            bool isMin = WindowState == FormWindowState.Minimized;
            if (isMin)
            {
                CancelBackgroundLowMemoryTimer();
                SetWebViewMemoryTarget(true);
                NativeUi.TrimMemory();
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

        private static long MeasureDirBytesCapped(string dir, long cap)
        {
            if (!Directory.Exists(dir)) return 0;
            long total = 0;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        total += new FileInfo(file).Length;
                        if (total > cap) return total;
                    }
                    catch { }
                }
            }
            catch { }
            return total;
        }

        private static void TryClearDirectoryFiles(string dir)
        {
            if (!Directory.Exists(dir)) return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { File.Delete(file); } catch { }
                }
            }
            catch { }
        }

        // Keep loopback WebView2 HTTP/JS disk cache bounded without touching cookies, localStorage, or login state
        private static void PruneOversizedWebViewCache(string userDataDir)
        {
            try
            {
                var defaultDir = Path.Combine(userDataDir, "EBWebView", "Default");
                if (!Directory.Exists(defaultDir)) return;
                var httpCache = Path.Combine(defaultDir, "Cache", "Cache_Data");
                var codeCache = Path.Combine(defaultDir, "Code Cache", "js");
                long total = MeasureDirBytesCapped(httpCache, MaxWebViewCacheBytes);
                if (total <= MaxWebViewCacheBytes)
                {
                    total += MeasureDirBytesCapped(codeCache, MaxWebViewCacheBytes - total);
                }
                if (total > MaxWebViewCacheBytes)
                {
                    TryClearDirectoryFiles(httpCache);
                    TryClearDirectoryFiles(codeCache);
                }
            }
            catch { }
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
                if (m.Result == (IntPtr)1) // HTCLIENT (passed through via HTTRANSPARENT from LiteTitleBar / LiteSplashPanel)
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
            if (_webView != null && !_webView.IsDisposed) _webView.Visible = true;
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
                // Release splash GDI double-buffer backbuffer and one-time startup allocations
                NativeUi.TrimMemory();
            }
        }

        private void StartRevealFallback()
        {
            if (_revealFallbackTimer != null) return;
            _revealFallbackTimer = new System.Windows.Forms.Timer { Interval = 2800 };
            _revealFallbackTimer.Tick += (s, e) => RevealWebView();
            _revealFallbackTimer.Start();
        }

        public void NavigateTo(string url, bool forceReload, string draftToRestore)
        {
            if (string.IsNullOrEmpty(url)) return;
            if (!string.IsNullOrEmpty(draftToRestore)) _pendingDraftToRestore = draftToRestore;
            if (!forceReload && string.Equals(_loadedUrl, url, StringComparison.Ordinal)) return;

            _pendingUrl = url;
            if (_splash != null && !_splash.IsDisposed)
            {
                _splash.SetSubtitle("正在加载界面...");
            }
            EnsureWebViewInitialized();

            if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
            {
                _loadedUrl = url;
                StartRevealFallback();
                _webView.CoreWebView2.Navigate(url);
            }
        }

        public void RestoreAndFocus()
        {
            CancelPendingCloseToTray();
            EnsureWebViewInitialized();
            if (!Visible) Show();

            if (WindowState == FormWindowState.Minimized)
                WindowState = _wasMaximized ? FormWindowState.Maximized : FormWindowState.Normal;
            else if (_wasMaximized && WindowState != FormWindowState.Maximized)
                WindowState = FormWindowState.Maximized;

            Activate();
            NativeUi.SetForegroundWindow(Handle);
        }

        private static Image TryLoadBitmapUnlocked(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                var bytes = File.ReadAllBytes(path);
                using (var ms = new MemoryStream(bytes))
                using (var img = Image.FromStream(ms))
                {
                    return new Bitmap(img);
                }
            }
            catch { return null; }
        }

        private async void EnsureWebViewInitialized()
        {
            if (_initStarted || IsDisposed) return;
            _initStarted = true;

            try
            {
                Directory.CreateDirectory(_userDataDir);
                var dataDir = _userDataDir;
                await Task.Run(() => PruneOversizedWebViewCache(dataDir));
                if (IsDisposed || _webView == null || _webView.IsDisposed) return;

                var envOptions = new CoreWebView2EnvironmentOptions(LightweightBrowserArgs)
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
                core.Settings.IsWebMessageEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsSwipeNavigationEnabled = false;

                core.DocumentTitleChanged += (s, e) =>
                {
                    if (!IsDisposed)
                    {
                        var title = core.DocumentTitle;
                        Text = string.IsNullOrWhiteSpace(title) ? "DeepSeek Harness" : title;
                    }
                };

                core.NavigationCompleted += async (s, e) =>
                {
                    if (IsDisposed) return;
                    RevealWebView();
                    if (!e.IsSuccess) return;
                    if (_onAuthedNavigation != null) _onAuthedNavigation();

                    var draft = _pendingDraftToRestore;
                    if (!string.IsNullOrEmpty(draft))
                    {
                        _pendingDraftToRestore = null;
                        await TryRestoreDraftAsync(draft);
                    }
                };

                core.NewWindowRequested += (s, e) =>
                {
                    try
                    {
                        Uri targetUri;
                        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out targetUri))
                        {
                            var isLocal = TraySettings.IsLocalHost(targetUri.Host, _localHost);
                            if (!isLocal && (targetUri.Scheme == Uri.UriSchemeHttp || targetUri.Scheme == Uri.UriSchemeHttps))
                            {
                                e.Handled = true;
                                using (var p = Process.Start(new ProcessStartInfo { FileName = e.Uri, UseShellExecute = true })) { }
                            }
                        }
                    }
                    catch (Exception ex) { _log("[WARN] 打开外部链接失败: " + ex.Message); }
                };

                core.PermissionRequested += (s, e) =>
                {
                    try
                    {
                        Uri originUri;
                        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out originUri) &&
                            TraySettings.IsLocalHost(originUri.Host, _localHost))
                        {
                            if (e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead ||
                                e.PermissionKind == CoreWebView2PermissionKind.Notifications)
                            {
                                e.State = CoreWebView2PermissionState.Allow;
                            }
                        }
                    }
                    catch { }
                };

                _webViewReady = true;

                if (!string.IsNullOrEmpty(_pendingUrl))
                {
                    _loadedUrl = _pendingUrl;
                    StartRevealFallback();
                    core.Navigate(_pendingUrl);
                }
            }
            catch (Exception ex)
            {
                _initStarted = false;
                if (IsDisposed || _allowClose || _closingToTray) return;
                _log("[ERROR] WebView2 初始化失败: " + ex.Message);
                if (!IsDisposed && _splash != null)
                {
                    _splash.StopAnimation();
                    _splash.SetSubtitle("WebView2 初始化失败：" + ex.Message);
                }
            }
        }

        private const string TryCaptureDraftScript = @"
(() => {
  var sels = [
    { sel: 'textarea[data-composer]:not([readonly]):not([disabled])', ce: false },
    { sel: '[contenteditable=""true""][data-composer]', ce: true },
    { sel: 'form textarea:not([readonly]):not([disabled])', ce: false },
    { sel: 'textarea:not([readonly]):not([disabled])', ce: false },
    { sel: 'form [contenteditable=""true""]', ce: true },
    { sel: '[contenteditable=""true""]', ce: true }
  ];
  for (var i = 0; i < sels.length; i++) {
    var nodes = document.querySelectorAll(sels[i].sel);
    for (var j = 0; j < nodes.length; j++) {
      var el = nodes[j];
      var val = sels[i].ce ? el.innerText : el.value;
      if (typeof val === 'string' && val.trim().length > 0) return val;
    }
  }
  return '';
})()";

        private static string BuildRestoreDraftScript(string jsonDraft)
        {
            return @"
(function(text) {
  let tries = 0;
  function isVisible(el) {
    return !!(el && (el.offsetParent !== null || el.getClientRects().length > 0));
  }
  function pickCandidate(sels) {
    for (let i = 0; i < sels.length; i++) {
      const nodes = document.querySelectorAll(sels[i]);
      for (let j = 0; j < nodes.length; j++) {
        if (isVisible(nodes[j])) return nodes[j];
      }
      if (nodes.length > 0) return nodes[0];
    }
    return null;
  }
  function attempt() {
    const compTa = pickCandidate(['textarea[data-composer]:not([readonly]):not([disabled])']);
    const compCe = pickCandidate(['[contenteditable=""true""][data-composer]']);
    const ta = compTa || (!compCe ? pickCandidate(['form textarea:not([readonly]):not([disabled])', 'textarea:not([readonly]):not([disabled])']) : null);
    if (ta) {
      if (!ta.value) {
        const setter = Object.getOwnPropertyDescriptor(window.HTMLTextAreaElement.prototype, 'value')?.set;
        if (setter) setter.call(ta, text); else ta.value = text;
        ta.dispatchEvent(new Event('input', { bubbles: true }));
      }
      return;
    }
    const ce = compCe || pickCandidate(['form [contenteditable=""true""]', '[contenteditable=""true""]']);
    if (ce) {
      if (!(ce.innerText || '').trim()) {
        ce.innerText = text;
        ce.dispatchEvent(new Event('input', { bubbles: true }));
      }
      return;
    }
    if (++tries < 20) setTimeout(attempt, 200);
  }
  setTimeout(attempt, 250);
})(" + jsonDraft + ");";
        }

        private async Task TryRestoreDraftAsync(string draft)
        {
            try
            {
                if (IsDisposed || _webView == null || _webView.CoreWebView2 == null) return;
                var serializer = new JavaScriptSerializer();
                var jsonDraft = serializer.Serialize(draft);
                var script = BuildRestoreDraftScript(jsonDraft);
                await _webView.CoreWebView2.ExecuteScriptAsync(script);
            }
            catch { }
        }

        private async Task<string> TryCaptureDraftAsync()
        {
            try
            {
                if (IsDisposed || !_webViewReady || _webView == null || _webView.CoreWebView2 == null) return "";
                var execTask = _webView.CoreWebView2.ExecuteScriptAsync(TryCaptureDraftScript);
                var done = await Task.WhenAny(execTask, Task.Delay(250));
                if (done != execTask) return "";
                var rawJson = await execTask;
                if (string.IsNullOrEmpty(rawJson) || rawJson == "null") return "";
                var serializer = new JavaScriptSerializer();
                return serializer.Deserialize<string>(rawJson) ?? "";
            }
            catch { return ""; }
        }

        private async void HandleCloseToTrayAsync(bool releaseMemory)
        {
            if (_closingToTray) return;
            _closingToTray = true;
            int gen = Interlocked.Increment(ref _closeToTrayGen);

            string currentUrl = "";
            string draft = "";

            try
            {
                if (_webViewReady && _webView != null && _webView.CoreWebView2 != null)
                {
                    currentUrl = _webView.CoreWebView2.Source ?? "";
                    if (releaseMemory) draft = await TryCaptureDraftAsync();
                }
            }
            catch { }

            await Task.Delay(20);
            if (gen != Volatile.Read(ref _closeToTrayGen))
            {
                return;
            }
            _closingToTray = false;
            if (IsDisposed || _allowClose)
            {
                return;
            }

            if (_onClosedToTray != null) _onClosedToTray(currentUrl, draft, releaseMemory);
            if (!releaseMemory && !IsDisposed && !Visible)
            {
                CancelBackgroundLowMemoryTimer();
                SetWebViewMemoryTarget(true);
                NativeUi.TrimMemory();
            }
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
            SaveWindowStateToDisk();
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
            CancelPendingCloseToTray();
            if (Visible) CaptureWindowState();
            _allowClose = true;
            CancelBackgroundLowMemoryTimer();
            if (_revealFallbackTimer != null)
            {
                _revealFallbackTimer.Stop();
                _revealFallbackTimer.Dispose();
                _revealFallbackTimer = null;
            }
            if (_webView != null && !_webView.IsDisposed)
            {
                try { _webView.Dispose(); } catch { }
                _webView = null;
            }
            if (!IsDisposed) Close();
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            if (Visible && WindowState == FormWindowState.Normal) CaptureWindowState();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                CaptureWindowState();
                Hide();
                bool release = _shouldReleaseOnClose != null && _shouldReleaseOnClose();
                HandleCloseToTrayAsync(release);
                return;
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
