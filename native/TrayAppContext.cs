using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DshWebDesk
{
    internal sealed partial class TrayAppContext : ApplicationContext
    {
        private const string NotifyPrefix = "__DSH_WEBDESK_NOTIFY__ ";
        private const string ConfigPrefix = "__DSH_WEBDESK_CONFIG__ ";
        private const string CmdPrefix = "__DSH_WEBDESK_CMD__ ";
        private const string DismissPrefix = "__DSH_WEBDESK_DISMISS__ ";

        private const long MaxLogBytes = 2L * 1024 * 1024;
        private const int TrimKeepLogBytes = 200 * 1024;
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly Regex AnsiRegex = new Regex(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
        private static readonly Regex TokenMaskRegex = new Regex(@"([?&]token=)[^&\s]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex CmdShellMetaRegex = new Regex("[&|;><`$%^()!\\r\\n\"]", RegexOptions.Compiled);

        private readonly TraySettings _settings;
        private readonly string _runtimeDir;
        private readonly string _logFilePath;
        private readonly string _appPngPath;
        private readonly string _webViewDataDir;
        private string _ipcSecret;
        private WebBridge _bridge;
        private int _activeTurns;
        private readonly HashSet<string> _pendingRequests = new HashSet<string>();
        private readonly HashSet<string> _sendingDecisions = new HashSet<string>();
        private DateTime _lastRecovery = DateTime.MinValue;
        private readonly string _appIconPath;
        private readonly object _logFileLock = new object();
        private readonly EventWaitHandle _openSignal;
        private readonly EventWaitHandle _stopSignal;
        private readonly EventWaitHandle _releaseSignal;
        private readonly Icon _appIcon;
        private readonly Icon _traySmallIcon;
        private readonly NotifyIcon _trayIcon;
        private readonly Control _uiInvoker;
        private readonly NativeWindowsToastManager _toasts;

        private long _logBytesWritten;
        private System.Windows.Forms.Timer _startupTimer;
        private string _startupError;
        private bool _windowNeedsNavigation;

        private WebDeskTrayPopup _activePopup;
        private DateTime _popupClosedAt = DateTime.MinValue;
        private MainWebWindow _mainWindow;
        private ProcessJob _job;
        private Process _dshProcess;
        private int _dshGeneration;
        private int _activePort;
        private Uri _serviceUri;
        private string _lastPageUrl;
        private string _statusShort = "正在启动";
        private string _statusDetail = "正在启动...";
        private Color _statusDotColor = Color.FromArgb(148, 163, 184);
        private volatile bool _isExiting;
        private volatile bool _isReady;
        private Thread _signalThread;

        public TrayAppContext(
            TraySettings settings,
            string runtimeDir,
            bool noOpenOnStart,
            EventWaitHandle openSignal,
            EventWaitHandle stopSignal,
            EventWaitHandle releaseSignal,
            int attachPort)
        {
            _settings = settings;
            _runtimeDir = runtimeDir;
            _openSignal = openSignal;
            _stopSignal = stopSignal;
            _releaseSignal = releaseSignal;
            var key = TraySettings.GetInstanceKey(runtimeDir, settings.profile);
            _logFilePath = Path.Combine(_runtimeDir, string.Equals(settings.profile, "web", StringComparison.OrdinalIgnoreCase)
                ? "dsh-webdesk.log" : "dsh-webdesk-" + key + ".log");
            try { if (File.Exists(_logFilePath)) _logBytesWritten = new FileInfo(_logFilePath).Length; }
            catch (IOException) { }
            _appPngPath = Path.Combine(_runtimeDir, "app-256.png");
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            // Reuse the same profile when upgrading, without copying active browser databases.
            var folder = key == "web" ? "WebView2" : Path.Combine(key, "WebView2");
            _webViewDataDir = Path.Combine(local, "DshWebDesk", folder);
            if (!Directory.Exists(_webViewDataDir))
            {
                var previous = Path.Combine(local, "DshDesk", folder);
                var lite = Path.Combine(local, "DshLite", folder);
                if (Directory.Exists(previous)) _webViewDataDir = previous;
                else if (key == "web" && Directory.Exists(lite)) _webViewDataDir = lite;
            }

            _appIconPath = ResolveIconPath();
            _appIcon = NativeUi.LoadManagedIcon(_appIconPath, 32) ?? Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            _traySmallIcon = NativeUi.LoadManagedIcon(_appIconPath, 16) ?? _appIcon;

            _uiInvoker = new Control();
            _uiInvoker.CreateControl();

            _trayIcon = new NotifyIcon
            {
                Icon = _traySmallIcon,
                Text = "DSH WebDesk · 正在启动",
                Visible = true
            };

            _toasts = new NativeWindowsToastManager(
                _runtimeDir, key, settings.profile,
                WriteLog,
                id => RunOnUi(() => OpenSession(id)),
                (reqId, dec) => RunOnUi(() => SendToastDecision(reqId, dec)),
                (title, msg, icon) => RunOnUi(() => { try { _trayIcon.ShowBalloonTip(4000, title, msg, icon); } catch { } }));

            _trayIcon.MouseDoubleClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) ShowOrRestoreMainWindow();
            };
            _trayIcon.MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Right) ShowTrayPopup();
            };

            SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

            StartSignalListener();
            // Cold-start window visibility follows settings.silentStart ("startup" | "always" | "off") and CLI overrides.
            StartDsh(attachPort);
            if (!noOpenOnStart) ShowOrRestoreMainWindow();
            StartMetrics();
        }

        private static Image TryLoadImageUnlocked(string path)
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

        private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (_isExiting || e.Category != UserPreferenceCategory.General) return;
            if (!string.Equals(_settings.dshThemeMode, "system", StringComparison.OrdinalIgnoreCase)) return;
            RunOnUi(() =>
            {
                bool dark = _settings.ResolveDarkMode();
                if (_mainWindow != null && !_mainWindow.IsDisposed) _mainWindow.ApplyTheme(dark);
            });
        }

        private string ResolveIconPath()
        {
            var custom = Path.Combine(_runtimeDir, "custom.ico");
            if (File.Exists(custom)) return custom;
            var app = Path.Combine(_runtimeDir, "app.ico");
            if (File.Exists(app)) return app;
            var tray = Path.Combine(_runtimeDir, "tray.ico");
            if (File.Exists(tray)) return tray;
            return null;
        }

        private void ShowTrayPopup()
        {
            if (_activePopup != null && !_activePopup.IsDisposed)
            {
                _activePopup.Close();
                _activePopup = null;
                return;
            }
            if ((DateTime.UtcNow - _popupClosedAt).TotalMilliseconds < 220)
            {
                return;
            }

            bool hasWin = _mainWindow != null && !_mainWindow.IsDisposed;
            var items = new List<TrayPopupItem>
            {
                new TrayPopupItem
                {
                    Kind = "header",
                    Label = _statusShort,
                    Secondary = hasWin ? (_mainWindow.Visible ? "窗口已打开" : "窗口已隐藏") : "前端已休眠",
                    DotColor = _statusDotColor
                },
                new TrayPopupItem { Kind = "metrics" },
                new TrayPopupItem { Kind = "separator" },
                new TrayPopupItem
                {
                    Kind = "action",
                    IconKind = "window",
                    Label = "打开窗口",
                    Secondary = "双击托盘",
                    Enabled = true,
                    OnClick = ShowOrRestoreMainWindow
                },
                new TrayPopupItem
                {
                    Kind = "action",
                    IconKind = "hibernate",
                    Label = hasWin ? "休眠界面" : "界面已休眠",
                    Secondary = hasWin ? "释放内存" : "",
                    Enabled = hasWin,
                    OnClick = ReleaseMainWindow
                },
                new TrayPopupItem
                {
                    Kind = "action",
                    IconKind = "log",
                    Label = "运行日志",
                    ShowChevron = true,
                    Enabled = true,
                    OnClick = OpenNativeTerminalLog
                },
                new TrayPopupItem { Kind = "separator" },
                new TrayPopupItem
                {
                    Kind = "action",
                    IconKind = "window",
                    Label = "重新加载界面",
                    Secondary = "保留任务",
                    Enabled = _isReady,
                    OnClick = ReloadWindow
                },
                new TrayPopupItem
                {
                    Kind = "action",
                    IconKind = "restart",
                    Label = _bridge != null ? "服务由终端管理" : "重启服务",
                    Enabled = _bridge == null,
                    OnClick = RestartDsh
                },
                new TrayPopupItem { Kind = "separator" },
                new TrayPopupItem
                {
                    Kind = "action",
                    IconKind = "exit",
                    Label = _bridge == null ? "退出" : "断开并退出托盘",
                    IsDanger = true,
                    Enabled = true,
                    OnClick = () => { if (ConfirmInterrupt("退出")) ExitApplication(); }
                }
            };

            _activePopup = new WebDeskTrayPopup(items, _settings.ResolveDarkMode());
            _activePopup.SetTasks(_tasks, OpenTask);
            RefreshMetrics();
            SampleMemory();
            _metricsTimer.Interval = 2000;
            _activePopup.FormClosed += (s, e) =>
            {
                if (!_isExiting) _metricsTimer.Interval = 6000;
                _popupClosedAt = DateTime.UtcNow;
                if (ReferenceEquals(_activePopup, s)) _activePopup = null;
            };
            _activePopup.ShowNearCursor();
        }

        private static string GenerateIpcSecret()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var sb = new StringBuilder(64);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }

        private void StartSignalListener()
        {
            _signalThread = new Thread(() =>
            {
                var handles = new WaitHandle[] { _openSignal, _stopSignal, _releaseSignal };
                while (!_isExiting)
                {
                    int idx = WaitHandle.WaitAny(handles);
                    if (idx == 0 && !_isExiting) RunOnUi(ShowOrRestoreMainWindow);
                    else if (idx == 1) { RunOnUi(ExitApplication); break; }
                    else if (idx == 2 && !_isExiting) RunOnUi(ReleaseMainWindow);
                }
            }) { IsBackground = true };
            _signalThread.Start();
        }

        private void RunOnUi(Action action)
        {
            if (_isExiting || _uiInvoker.IsDisposed || !_uiInvoker.IsHandleCreated) return;
            if (!_uiInvoker.InvokeRequired) { action(); return; }
            try { _uiInvoker.BeginInvoke(new Action(() => { if (!_isExiting) action(); })); }
            catch (InvalidOperationException) { } // Handle was destroyed during shutdown.
        }

        private void RunForService(int generation, Action action)
        {
            RunOnUi(() => { if (generation == _dshGeneration) action(); });
        }

        private void WriteLog(string line)
        {
            if (line == null) return;
            var cleaned = line.IndexOf('\x1B') >= 0 ? AnsiRegex.Replace(line, "") : line;
            var safeLine = cleaned.IndexOf("token=", StringComparison.OrdinalIgnoreCase) >= 0
                ? TokenMaskRegex.Replace(cleaned, "$1***")
                : cleaned;
            var entry = string.Format("[{0:HH:mm:ss}] {1}{2}", DateTime.Now, safeLine, Environment.NewLine);
            var entryBytes = Utf8NoBom.GetBytes(entry);
            try
            {
                lock (_logFileLock)
                {
                    // Prevent unbounded multi-day log growth (>2 MB trims back to latest ~200 KB via seek without loading whole file)
                    if (_logBytesWritten + entryBytes.Length > MaxLogBytes && File.Exists(_logFilePath))
                    {
                        var info = new FileInfo(_logFilePath);
                        if (info.Length > MaxLogBytes)
                        {
                            int keep = (int)Math.Min(TrimKeepLogBytes, info.Length);
                            var tail = new byte[keep];
                            using (var rfs = new FileStream(_logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                            {
                                rfs.Seek(-keep, SeekOrigin.End);
                                int read = rfs.Read(tail, 0, keep);
                                int start = 0;
                                while (start < read && tail[start] != (byte)'\n') start++;
                                if (start < read) start++;
                                int remaining = Math.Max(0, read - start);
                                rfs.Close();
                                using (var wfs = new FileStream(_logFilePath, FileMode.Create, FileAccess.Write, FileShare.Read))
                                {
                                    if (remaining > 0) wfs.Write(tail, start, remaining);
                                    wfs.Write(entryBytes, 0, entryBytes.Length);
                                }
                                _logBytesWritten = remaining + entryBytes.Length;
                                return;
                            }
                        }
                        _logBytesWritten = info.Length;
                    }
                    using (var afs = new FileStream(_logFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    {
                        afs.Write(entryBytes, 0, entryBytes.Length);
                    }
                    _logBytesWritten += entryBytes.Length;
                }
            }
            catch { }
        }

        private bool TryHandleProtocolLine(string rawLine, int generation)
        {
            if (string.IsNullOrEmpty(rawLine)) return false;

            if (rawLine.StartsWith(ConfigPrefix, StringComparison.Ordinal))
            {
                try
                {
                    var json = rawLine.Substring(ConfigPrefix.Length).Trim();
                    var ser = new JavaScriptSerializer();
                    var dict = ser.Deserialize<Dictionary<string, object>>(json);
                    if (dict != null)
                    {
                        RunForService(generation, () =>
                        {
                            ReadActivity(dict);
                            if (dict.Count == 0) return;
                            dict.Remove("profile"); // The running instance owns its profile and notification identity.
                            _settings.ApplyDictionary(dict);
                            bool dark = _settings.ResolveDarkMode();
                            if (_mainWindow != null && !_mainWindow.IsDisposed) _mainWindow.ApplyTheme(dark);
                        });
                    }
                }
                catch { }
                return true;
            }

            if (rawLine.StartsWith(CmdPrefix, StringComparison.Ordinal))
            {
                try
                {
                    var json = rawLine.Substring(CmdPrefix.Length).Trim();
                    var ser = new JavaScriptSerializer();
                    var cmd = ser.Deserialize<TrayCmdPayload>(json);
                    if (cmd != null && !string.IsNullOrEmpty(cmd.action))
                    {
                        RunForService(generation, () =>
                        {
                            if (cmd.action == "show-log") OpenNativeTerminalLog();
                            else if (cmd.action == "release-window") ReleaseMainWindow();
                            else if (cmd.action == "restart-dsh") RestartDsh();
                        });
                    }
                }
                catch { }
                return true;
            }

            if (rawLine.StartsWith(DismissPrefix, StringComparison.Ordinal))
            {
                try
                {
                    var json = rawLine.Substring(DismissPrefix.Length).Trim();
                    var ser = new JavaScriptSerializer();
                    var d = ser.Deserialize<TrayDismissPayload>(json);
                    if (d != null && !string.IsNullOrEmpty(d.requestId))
                    {
                        RunForService(generation, () =>
                        {
                            CompleteRequest(d.requestId);
                        });
                    }
                }
                catch { }
                return true;
            }

            if (rawLine.StartsWith(NotifyPrefix, StringComparison.Ordinal))
            {
                try
                {
                    var json = rawLine.Substring(NotifyPrefix.Length).Trim();
                    var ser = new JavaScriptSerializer();
                    var payload = ser.Deserialize<TrayNotifyPayload>(json);
                    if (payload != null)
                    {
                        WriteLog(string.Format("[NOTIFY] [{0}] {1} — {2}", payload.kind ?? "info", payload.title ?? "", payload.body ?? ""));
                        RunForService(generation, () => DispatchNotification(payload));
                    }
                }
                catch (Exception ex) { WriteLog("[WARN] 解析通知失败: " + ex.Message); }
                return true;
            }

            return false;
        }

        private void DispatchNotification(TrayNotifyPayload payload)
        {
            if (!payload.force && !_settings.notifyEnabled) return;

            var kind = (payload.kind ?? "info").ToLowerInvariant();
            bool needsAttention = kind == "approval" || kind == "question";

            if (needsAttention && !payload.force && !string.IsNullOrEmpty(payload.requestId))
            {
                _pendingRequests.Add(payload.requestId);
                RefreshServiceStatus();
            }

            if (!payload.force && NativeUi.IsWindowForeground(_mainWindow) && !_settings.notifyWhenFocused) return;
            _toasts.ShowToast(payload, _settings.notifySound, _settings.toastDurationSec);
        }

        private void SendToastDecision(string requestId, string decision)
        {
            if (string.IsNullOrEmpty(requestId)) return;
            if (!_isReady)
            {
                ShowLocalToast("warning", "审批未送达", "服务未连接，请在主窗口核对审批状态。");
                return;
            }
            if (!_sendingDecisions.Add(requestId)) return;
            var generation = _dshGeneration;
            var endpoint = new Uri(_serviceUri, "/dsh-webdesk/api/decision");
            var secret = _ipcSecret;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(endpoint);
                    req.Method = "POST";
                    req.Proxy = null;
                    req.AllowAutoRedirect = false;
                    req.ContentType = "application/json; charset=utf-8";
                    req.Headers["X-Dsh-WebDesk-Secret"] = secret;
                    req.Timeout = 4000;
                    req.ReadWriteTimeout = 4000;
                    var json = new JavaScriptSerializer { MaxJsonLength = 4096 };
                    var bytes = Encoding.UTF8.GetBytes(json.Serialize(new { requestId = requestId, decision = decision }));
                    req.ContentLength = bytes.Length;
                    using (var stream = req.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
                    bool resolved;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        if (resp.StatusCode != HttpStatusCode.OK || resp.ContentLength > 4096)
                            throw new InvalidDataException("审批回执异常。");
                        var receipt = new char[4097];
                        int count = reader.ReadBlock(receipt, 0, receipt.Length);
                        if (count == receipt.Length) throw new InvalidDataException("审批回执过长。");
                        resolved = TrayDecisionReply.Read(new string(receipt, 0, count), decision);
                    }
                    RunForService(generation, () =>
                    {
                        _sendingDecisions.Remove(requestId);
                        CompleteRequest(requestId);
                        WriteLog(resolved ? "[INFO] 快捷审批已确认。" : "[INFO] 该审批已处理或已过期。");
                        if (!resolved) ShowLocalToast("info", "审批已结束", "这条请求已处理或已过期，请在主窗口核对结果。");
                    });
                }
                catch (Exception ex)
                {
                    var webError = ex as WebException;
                    if (webError != null && webError.Response != null) webError.Response.Dispose();
                    WriteLog("[WARN] 回传快捷审批失败: " + ex.Message);
                    RunForService(generation, () =>
                    {
                        _sendingDecisions.Remove(requestId);
                        if (_pendingRequests.Contains(requestId) || requestId.StartsWith("preview-", StringComparison.Ordinal))
                            ShowLocalToast("warning", "审批结果未确认", "请打开主窗口核对，必要时在会话中处理。");
                    });
                }
            });
        }

        private void ShowLocalToast(string kind, string title, string body)
        {
            RunOnUi(() =>
            {
                _toasts.ShowToast(
                    new TrayNotifyPayload { kind = kind, title = title, body = body, force = true },
                    false,
                    _settings.toastDurationSec);
            });
        }

        private void CompleteRequest(string requestId)
        {
            _toasts.DismissByRequestId(requestId);
            if (_pendingRequests.Remove(requestId)) RefreshServiceStatus();
        }

        private void RefreshServiceStatus()
        {
            if (!_isReady) return;
            if (WaitingCount > 0)
            {
                var label = "待处理 " + WaitingCount + " 项";
                UpdateStatus(label, label, Color.FromArgb(245, 158, 11));
                return;
            }
            var status = _bridge == null ? "运行中" : "已连接";
            UpdateStatus(status + " · " + _activePort,
                status + " | Profile: " + _settings.profile + " | " + _serviceUri.GetLeftPart(UriPartial.Authority),
                Color.FromArgb(34, 197, 94));
        }

        private void UpdateStatus(string shortStatus, string detailStatus, Color dotColor)
        {
            RunOnUi(() =>
            {
                _statusShort = shortStatus;
                _statusDetail = detailStatus ?? shortStatus;
                _statusDotColor = dotColor;
                RefreshMetrics();
            });
        }

        private readonly RestartBudget _restartBudget = new RestartBudget();
        private System.Windows.Forms.Timer _retry;
        private bool _recovering;

        private void CancelRetry()
        {
            if (_retry == null) return;
            _retry.Stop();
            _retry.Dispose();
            _retry = null;
        }

        private void HandleServiceLoss(string message, bool allowRecovery)
        {
            bool first = !_recovering;
            StopDshProcess();
            int seconds = allowRecovery && _settings.recoverBackend && !_isExiting
                ? _restartBudget.NextDelay(DateTime.UtcNow) : 0;
            if (seconds == 0)
            {
                _recovering = false;
                ReportStartupFailure(message + " 请从托盘手动重启服务。");
                return;
            }
            _recovering = true;
            var generation = _dshGeneration;
            var notice = message + " " + seconds + " 秒后尝试恢复服务，已中断的任务不会自动重放。";
            WriteLog("[WARN] " + notice);
            UpdateStatus("正在恢复", notice, Color.FromArgb(245, 158, 11));
            _startupError = notice;
            if (_mainWindow != null) _mainWindow.SetStartupError(notice);
            if (first && _settings.notifyEnabled) ShowLocalToast("warning", "后台服务异常退出", notice);
            _retry = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
            _retry.Tick += (s, e) =>
            {
                if (generation != _dshGeneration || _isExiting) return;
                CancelRetry();
                StartDsh(0, true);
            };
            _retry.Start();
        }

        private void ReportStartupFailure(string message)
        {
            _startupError = message;
            WriteLog("[ERROR] " + message);
            UpdateStatus("启动失败", message, Color.FromArgb(239, 68, 68));
            if (_mainWindow != null) _mainWindow.SetStartupError(message);
            ShowLocalToast("error", "后台服务未就绪", message);
        }

        private void CancelStartupTimer()
        {
            if (_startupTimer == null) return;
            _startupTimer.Stop();
            _startupTimer.Dispose();
            _startupTimer = null;
        }

        private void ServiceReady(Uri url)
        {
            CancelStartupTimer();
            _serviceUri = url;
            _activePort = url.Port;
            _isReady = true;
            if (_recovering) WriteLog("[INFO] 已恢复受管服务，请核对中断的任务。");
            _recovering = false;
            _startupError = null;
            WriteLog("[INFO] dsh Web 服务已就绪: " + url.GetLeftPart(UriPartial.Authority));
            RefreshServiceStatus();
            SampleMemory();
            if (_mainWindow != null && _mainWindow.Visible) NavigateWindowIfNeeded();
        }

        private async void ReadBridge(WebBridge bridge, int generation)
        {
            try
            {
                string line;
                while ((line = await bridge.ReadLineAsync()) != null)
                {
                    if (_isExiting || generation != _dshGeneration) return;
                    TryHandleProtocolLine(line, generation);
                }
            }
            catch (Exception ex)
            {
                if (!_isExiting && generation == _dshGeneration) WriteLog("[WARN] 终端连接中断: " + ex.Message);
            }
            if (_isExiting || generation != _dshGeneration) return;
            StopDshProcess();
            ReportStartupFailure("终端服务已断开。可从托盘重新启动服务。");
        }

        private async void StartDsh(int attachPort = 0, bool recovery = false)
        {
            StopDshProcess();
            _recovering = recovery;
            if (!recovery) _restartBudget.Reset();
            int generation = _dshGeneration;
            _serviceUri = null;
            _startupError = null;
            _lastPageUrl = null;
            _windowNeedsNavigation = true;

            string host = _settings.host;
            string profile = _settings.profile;
            int requested = attachPort == 0 ? _settings.port : attachPort;
            UpdateStatus("正在启动", "正在连接本地服务...", Color.FromArgb(148, 163, 184));
            try
            {
                var bridge = recovery ? null : await WebBridge.ConnectAsync(_runtimeDir, profile, requested);
                if (_isExiting || generation != _dshGeneration)
                {
                    if (bridge != null) bridge.Dispose();
                    return;
                }
                if (bridge != null)
                {
                    _bridge = bridge;
                    _ipcSecret = bridge.Secret;
                    WriteLog("[INFO] 复用当前终端的 dsh Web 服务。");
                    ServiceReady(bridge.Service);
                    ReadBridge(bridge, generation);
                    return;
                }
                if (attachPort != 0)
                {
                    ReportStartupFailure("原服务已离线，请在终端确认 dsh web 的运行状态。");
                    return;
                }
            }
            catch (Exception ex)
            {
                if (_isExiting || generation != _dshGeneration) return;
                WriteLog("[WARN] 连接本地服务失败: " + ex.Message);
                if (attachPort != 0 || FindAvailablePort(host, requested) != requested)
                {
                    ReportStartupFailure("无法连接已有服务，请检查终端中的 dsh web。");
                    return;
                }
            }
            _ipcSecret = GenerateIpcSecret();
            int port = FindAvailablePort(host, requested);
            _activePort = port;
            if (port == 0)
            {
                ReportStartupFailure("找不到可绑定的端口，请检查监听地址与端口设置，再从托盘重启。");
                return;
            }
            if (port != _settings.port)
                WriteLog(string.Format("[INFO] 端口 {0} 已被占用，自动切换至 {1}。", _settings.port, port));

            var extraArgs = string.IsNullOrWhiteSpace(_settings.extraArgs) ? "" : " " + _settings.extraArgs.Trim();
            var dshArgs = string.Format("--profile {0} --no-open --host {1} --port {2}{3}",
                QuoteIfNeeded(profile), TraySettings.FormatHostForBindArg(host), port, extraArgs);
            if (_settings.lazyWindowsMcp && extraArgs.IndexOf("--patch", StringComparison.OrdinalIgnoreCase) < 0)
            {
                try
                {
                    var overlay = McpOverlay.Create(_runtimeDir, profile);
                    if (overlay != null)
                    {
                        dshArgs = "--patch " + QuoteIfNeeded(overlay) + " " + dshArgs;
                        WriteLog("[INFO] Windows MCP 按需启动已配置。");
                    }
                }
                catch (Exception ex)
                {
                    WriteLog("[WARN] MCP 按需配置不可用，保留原有配置。" + ex.GetType().Name);
                }
            }
            var psi = BuildDshStartInfo(dshArgs);
            if (psi == null)
            {
                ReportStartupFailure("无法启动 dsh，请检查 Node.js、全局 @deepseek-ai/dsh 及启动参数。详情见托盘运行日志。");
                return;
            }
            psi.EnvironmentVariables["DSH_WEBDESK_LAUNCHER"] = "1";
            psi.EnvironmentVariables["DSH_WEBDESK_IPC_SECRET"] = _ipcSecret;
            WriteLog(string.Format("[INFO] 正在后台启动 dsh，Profile: {0}，端口: {1}", profile, port));
            UpdateStatus("正在启动", "正在等待 dsh Web 服务就绪...", Color.FromArgb(148, 163, 184));

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (s, e) =>
            {
                if (e.Data == null || generation != Volatile.Read(ref _dshGeneration)) return;
                if (TryHandleProtocolLine(e.Data, generation)) return;
                var line = e.Data;
                if (!_isReady)
                {
                    Uri url;
                    if (line.IndexOf('\x1B') >= 0) line = AnsiRegex.Replace(line, "");
                    if (TraySettings.TryGetAnnouncedUrl(line.Trim(), host, port, out url))
                        RunForService(generation, () =>
                        {
                            if (_isReady || IsProcessExitedSafe(proc)) return;
                            ServiceReady(url);
                        });
                }
                WriteLog(line);
            };
            proc.ErrorDataReceived += (s, e) =>
            {
                if (e.Data != null && generation == Volatile.Read(ref _dshGeneration)) WriteLog("[stderr] " + e.Data);
            };
            proc.Exited += (s, e) => RunForService(generation, () =>
            {
                var code = proc.ExitCode;
                HandleServiceLoss("dsh 已退出（退出码 " + code + "）。", code != 0 && (_isReady || _recovering));
            });

            try
            {
                _job = new ProcessJob();
                _dshProcess = proc;
                proc.Start();
                if (!_job.AddProcess(proc))
                    throw new InvalidOperationException("无法将 dsh 加入进程作业。");
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                _startupTimer = new System.Windows.Forms.Timer { Interval = 60000 };
                _startupTimer.Tick += (s, e) =>
                {
                    CancelStartupTimer();
                    if (_recovering) HandleServiceLoss("服务恢复超时。", true);
                    else ReportStartupFailure("等待 dsh 输出 Web 就绪地址超时。请从托盘查看运行日志。");
                };
                _startupTimer.Start();
            }
            catch (Exception ex)
            {
                HandleServiceLoss("启动进程失败: " + ex.Message, _recovering);
                proc.Dispose();
            }
        }

        private ProcessStartInfo BuildDshStartInfo(string dshArgs)
        {
            var workDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dshCmd = ResolveDshCommand();
            var nodeExe = ResolveNodeExe(dshCmd);
            var dshBinJs = ResolveDshBinJs(dshCmd);

            if (!string.IsNullOrEmpty(nodeExe) && !string.IsNullOrEmpty(dshBinJs) && File.Exists(dshBinJs))
            {
                return new ProcessStartInfo
                {
                    FileName = nodeExe,
                    Arguments = string.Format("\"{0}\" {1}", dshBinJs, dshArgs),
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
            }

            if (string.IsNullOrEmpty(dshCmd)) return null;

            if (CmdShellMetaRegex.IsMatch(dshArgs ?? ""))
            {
                WriteLog("[ERROR] 拒绝通过 cmd.exe 传递包含 shell 元字符的启动参数。");
                return null;
            }

            return new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = string.Format("/d /c \"\"{0}\" {1}\"", dshCmd, dshArgs),
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
        }

        private static string ResolveDshBinJs(string dshCmd)
        {
            if (!string.IsNullOrEmpty(dshCmd))
            {
                var cmdDir = Path.GetDirectoryName(dshCmd);
                if (!string.IsNullOrEmpty(cmdDir))
                {
                    var sibling = Path.Combine(cmdDir, "node_modules", "@deepseek-ai", "dsh", "lib", "bin.js");
                    if (File.Exists(sibling)) return sibling;
                }
            }
            var npmBin = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "npm", "node_modules", "@deepseek-ai", "dsh", "lib", "bin.js");
            return File.Exists(npmBin) ? npmBin : null;
        }

        private static string ResolveNodeExe(string dshCmd)
        {
            if (!string.IsNullOrEmpty(dshCmd))
            {
                var cmdDir = Path.GetDirectoryName(dshCmd);
                if (!string.IsNullOrEmpty(cmdDir))
                {
                    var siblingNode = Path.Combine(cmdDir, "node.exe");
                    if (File.Exists(siblingNode)) return siblingNode;
                }
            }
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(Path.PathSeparator))
            {
                var trimmed = dir.Trim();
                if (trimmed.Length == 0) continue;
                var candidate = Path.Combine(trimmed, "node.exe");
                if (File.Exists(candidate)) return candidate;
            }
            var defaultNode = @"C:\Program Files\nodejs\node.exe";
            return File.Exists(defaultNode) ? defaultNode : null;
        }

        private static string ResolveDshCommand()
        {
            var npmDsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "dsh.cmd");
            if (File.Exists(npmDsh)) return npmDsh;
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(Path.PathSeparator))
            {
                var trimmed = dir.Trim();
                if (trimmed.Length == 0) continue;
                var cmdCandidate = Path.Combine(trimmed, "dsh.cmd");
                if (File.Exists(cmdCandidate)) return cmdCandidate;
                var exeCandidate = Path.Combine(trimmed, "dsh.exe");
                if (File.Exists(exeCandidate)) return exeCandidate;
            }
            return null;
        }

        private static bool IsProcessExitedSafe(Process proc)
        {
            if (proc == null) return true;
            try { return proc.HasExited; }
            catch (ObjectDisposedException) { return true; }
            catch (InvalidOperationException) { return true; }
        }

        private void NavigateWindowIfNeeded()
        {
            if (!_windowNeedsNavigation || !_isReady) return;
            _windowNeedsNavigation = false;
            var target = TraySettings.IsSameWebOrigin(_serviceUri, _lastPageUrl) ? _lastPageUrl : _serviceUri.AbsoluteUri;
            _mainWindow.NavigateTo(_serviceUri, target);
        }

        private void ShowOrRestoreMainWindow()
        {
            if (_mainWindow == null || _mainWindow.IsDisposed)
            {
                var window = new MainWebWindow(
                    _appIcon, _appIconPath, TryLoadImageUnlocked(_appPngPath), _webViewDataDir,
                    () => _settings.releaseOnClose, () => _settings.ResolveDarkMode(), WriteLog,
                    ownsPixelPng: true, initialSubtitle: _isReady ? "正在加载界面..." : "正在启动本地服务...");
                _mainWindow = window;
                window.BrowserFailed += () => RecoverWindow(window);
                window.SessionOpenFailed += () => ShowLocalToast("warning", "未能定位会话", "请在主窗口中查看任务。");
                _windowNeedsNavigation = true;
                if (_startupError != null) window.SetStartupError(_startupError);
                window.FormClosing += (s, e) =>
                {
                    if (_isExiting || !_isReady) return;
                    var url = window.CurrentPageUrl;
                    if (TraySettings.IsSameWebOrigin(_serviceUri, url)) _lastPageUrl = url;
                };
                window.FormClosed += (s, e) =>
                {
                    if (ReferenceEquals(_mainWindow, window)) _mainWindow = null;
                    if (!_isExiting) WriteLog("[INFO] 已关闭前端窗口，dsh 后台服务继续运行。");
                };
            }

            NavigateWindowIfNeeded();
            _mainWindow.RestoreAndFocus();
        }

        private void ReleaseMainWindow()
        {
            if (_mainWindow != null && !_mainWindow.IsDisposed) _mainWindow.ForceClose();
        }

        internal static int FindAvailablePort(string host, int preferredPort)
        {
            var bindHost = TraySettings.FormatHostForBindArg(host);
            IPAddress ip;
            if (!IPAddress.TryParse(bindHost, out ip))
            {
                try
                {
                    var addresses = Dns.GetHostAddresses(bindHost);
                    ip = Array.Find(addresses, address => address.AddressFamily == AddressFamily.InterNetwork)
                        ?? Array.Find(addresses, address => address.AddressFamily == AddressFamily.InterNetworkV6);
                }
                catch (SocketException) { return 0; }
                catch (ArgumentException) { return 0; }
                if (ip == null) return 0;
            }
            for (int port = preferredPort; port < preferredPort + 30 && port <= 65535; port++)
            {
                var listener = new TcpListener(ip, port);
                try
                {
                    listener.ExclusiveAddressUse = true;
                    listener.Start();
                    return port;
                }
                catch (SocketException) { }
                finally { listener.Stop(); }
            }
            return 0;
        }

        private static string EscapePsSingleQuoted(string value)
        {
            return "'" + (value ?? "").Replace("'", "''") + "'";
        }

        private static string ResolveWindowsTerminalExe()
        {
            var localWt = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "wt.exe");
            if (File.Exists(localWt)) return localWt;

            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(Path.PathSeparator))
            {
                var trimmed = dir.Trim();
                if (trimmed.Length == 0) continue;
                var candidate = Path.Combine(trimmed, "wt.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private void OpenNativeTerminalLog()
        {
            try
            {
                if (!File.Exists(_logFilePath))
                {
                    lock (_logFileLock) { File.WriteAllText(_logFilePath, "", Encoding.UTF8); }
                }

                string script =
                    "$Host.UI.RawUI.WindowTitle = 'DSH WebDesk · 运行日志'\n" +
                    "[Console]::InputEncoding = [Text.UTF8Encoding]::new($false)\n" +
                    "[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)\n" +
                    "$OutputEncoding = [Text.UTF8Encoding]::new($false)\n" +
                    "$logPath = " + EscapePsSingleQuoted(_logFilePath) + "\n" +
                    "$statusText = " + EscapePsSingleQuoted(_statusDetail) + "\n" +
                    "Write-Host ''\n" +
                    "Write-Host '  DSH WebDesk · 运行日志' -ForegroundColor White\n" +
                    "Write-Host ('  ' + $statusText) -ForegroundColor DarkGray\n" +
                    "Write-Host ('  ' + $logPath + '  (关闭本终端窗口不影响后台服务)') -ForegroundColor DarkGray\n" +
                    "Write-Host ('  ' + ('-' * 72)) -ForegroundColor DarkGray\n" +
                    "Get-Content -LiteralPath $logPath -Encoding UTF8 -Tail 200 -Wait | ForEach-Object {\n" +
                    "  $line = $_\n" +
                    "  if ($line -match '\\[(ERROR|stderr)\\]') { Write-Host $line -ForegroundColor Red }\n" +
                    "  elseif ($line -match '\\[WARN\\]') { Write-Host $line -ForegroundColor Yellow }\n" +
                    "  elseif ($line -match '\\[NOTIFY\\]') { Write-Host $line -ForegroundColor Green }\n" +
                    "  elseif ($line -match '\\[(INFO|dsh-webdesk)\\]') { Write-Host $line -ForegroundColor Gray }\n" +
                    "  else { Write-Host $line }\n" +
                    "}\n";

                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                string psArgs = "-NoLogo -NoProfile -ExecutionPolicy Bypass -EncodedCommand " + encoded;

                string wtExe = ResolveWindowsTerminalExe();
                ProcessStartInfo psi;
                if (!string.IsNullOrEmpty(wtExe))
                {
                    psi = new ProcessStartInfo
                    {
                        FileName = wtExe,
                        Arguments = "-w new new-tab --title \"DSH WebDesk · 运行日志\" --suppressApplicationTitle powershell.exe " + psArgs,
                        UseShellExecute = false
                    };
                }
                else
                {
                    psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = psArgs,
                        UseShellExecute = true
                    };
                }
                using (var p = Process.Start(psi)) { }
            }
            catch (Exception ex)
            {
                WriteLog("[WARN] 打开系统终端日志失败: " + ex.Message);
            }
        }

        private void ReloadWindow()
        {
            ReleaseMainWindow();
            ShowOrRestoreMainWindow();
        }

        private void RecoverWindow(MainWebWindow window)
        {
            if (_isExiting || !_isReady || window != _mainWindow || window.IsDisposed) return;
            var reopen = window.Visible && window.WindowState != FormWindowState.Minimized;
            ReleaseMainWindow();
            if (!reopen) return;
            if ((DateTime.UtcNow - _lastRecovery).TotalSeconds < 30)
            {
                ShowLocalToast("error", "界面连续异常", "后台服务仍在运行。请从托盘重新加载界面。");
                return;
            }
            _lastRecovery = DateTime.UtcNow;
            ShowOrRestoreMainWindow();
        }

        private bool ConfirmInterrupt(string action)
        {
            if (_bridge != null || !_isReady || (_activeTurns == 0 && _activeJobs == 0 && WaitingCount == 0)) return true;
            string prompt = string.Format("有 {0} 个运行中的会话、{1} 个后台作业和 {2} 项待处理请求。{3}将中断当前任务，是否继续？",
                _activeTurns, _activeJobs, WaitingCount, action);
            return MessageBox.Show(prompt, "DSH WebDesk", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private void RestartDsh()
        {
            if (_bridge != null || !ConfirmInterrupt("重启服务")) return;
            WriteLog("[INFO] 正在重启 dsh 服务...");
            StartDsh();
        }

        private void StopDshProcess()
        {
            CancelRetry();
            Interlocked.Increment(ref _dshGeneration);
            CancelStartupTimer();
            _isReady = false;
            if (_bridge != null) { _bridge.Dispose(); _bridge = null; }
            _tasks.Clear();
            if (_activePopup != null && !_activePopup.IsDisposed) _activePopup.SetTasks(_tasks, OpenTask);
            _activeTurns = 0;
            _activeJobs = _waitingRequests = 0;
            _partialActivity = false;
            _hasActivity = false;
            _memory = null;
            _pendingRequests.Clear();
            _sendingDecisions.Clear();
            if (!_isExiting && _dshGeneration > 1) _toasts.CloseAll();
            var job = _job;
            _job = null;
            if (job != null) { try { job.Dispose(); } catch { } }

            var proc = _dshProcess;
            _dshProcess = null;
            if (proc != null)
            {
                try { if (!proc.HasExited) proc.Kill(); } catch { }
                try { proc.Dispose(); } catch { }
            }
        }

        private void ExitApplication()
        {
            if (_isExiting) return;
            _isExiting = true;
            _metricsTimer.Stop();
            _metricsTimer.Dispose();

            try { SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged; } catch { }
            WriteLog(_bridge == null ? "[INFO] 正在停止 dsh 服务并退出..." : "[INFO] 正在断开终端连接并退出...");
            _toasts.Dispose();
            if (_activePopup != null && !_activePopup.IsDisposed) { try { _activePopup.Close(); } catch { } }
            ReleaseMainWindow();

            StopDshProcess();
            try { _stopSignal.Set(); } catch { }

            if (_signalThread != null) _signalThread.Join(1000);
            if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
            if (_uiInvoker != null) { _uiInvoker.Dispose(); }
            if (_traySmallIcon != null && !ReferenceEquals(_traySmallIcon, _appIcon)) _traySmallIcon.Dispose();
            if (_appIcon != null) _appIcon.Dispose();

            ExitThread();
        }

        private static string QuoteIfNeeded(string value)
        {
            if (string.IsNullOrEmpty(value)) return "\"\"";
            return value.Contains(" ") ? "\"" + value + "\"" : value;
        }
    }
}
