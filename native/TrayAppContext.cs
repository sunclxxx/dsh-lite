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

namespace DshLite
{
    internal sealed class TrayAppContext : ApplicationContext
    {
        private const string NotifyPrefix = "__DSH_LITE_NOTIFY__ ";
        private const string ConfigPrefix = "__DSH_LITE_CONFIG__ ";
        private const string CmdPrefix = "__DSH_LITE_CMD__ ";
        private const string DismissPrefix = "__DSH_LITE_DISMISS__ ";

        private const long MaxLogBytes = 2L * 1024 * 1024;
        private const int TrimKeepLogBytes = 200 * 1024;
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly Regex AnsiRegex = new Regex(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
        private static readonly Regex WebUrlRegex = new Regex(@"(?:^|\s)(https?://[^\s]+)", RegexOptions.Compiled);
        private static readonly Regex TokenMaskRegex = new Regex(@"([?&]token=)[^&\s]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex CmdShellMetaRegex = new Regex("[&|;><`$%^()!\\r\\n\"]", RegexOptions.Compiled);

        private readonly TraySettings _settings;
        private readonly bool _noOpenOnStart;
        private readonly string _runtimeDir;
        private readonly string _logFilePath;
        private readonly string _appPngPath;
        private readonly string _webViewDataDir;
        private readonly string _ipcSecret;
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
        private System.Windows.Forms.Timer _deferredTrimTimer;

        private LiteTrayPopup _activePopup;
        private DateTime _popupClosedAt = DateTime.MinValue;
        private MainWebWindow _mainWindow;
        private ProcessJob _job;
        private Process _dshProcess;
        private int _dshGeneration;
        private int _activePort;
        private volatile string _activeUrl;
        private string _lastPageUrl;
        private string _savedDraft;
        private string _statusShort = "正在启动";
        private string _statusDetail = "正在启动...";
        private Color _statusDotColor = Color.FromArgb(148, 163, 184);
        private volatile string _detectedUrl;
        private volatile bool _isExiting;
        private volatile bool _isReady;
        private bool _hasAuthedOnce;
        private bool _hasPendingAttention;
        private Thread _signalThread;

        public TrayAppContext(
            TraySettings settings,
            string runtimeDir,
            bool noOpenOnStart,
            EventWaitHandle openSignal,
            EventWaitHandle stopSignal,
            EventWaitHandle releaseSignal)
        {
            _settings = settings;
            _runtimeDir = runtimeDir;
            _noOpenOnStart = noOpenOnStart;
            _openSignal = openSignal;
            _stopSignal = stopSignal;
            _releaseSignal = releaseSignal;
            _ipcSecret = GenerateIpcSecret();
            _logFilePath = Path.Combine(_runtimeDir, "dsh-lite.log");
            _appPngPath = Path.Combine(_runtimeDir, "app-256.png");
            _webViewDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DshLite", "WebView2");

            _appIconPath = ResolveIconPath();
            _appIcon = NativeUi.LoadManagedIcon(_appIconPath, 32) ?? Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            _traySmallIcon = NativeUi.LoadManagedIcon(_appIconPath, 16) ?? _appIcon;

            _uiInvoker = new Control();
            _uiInvoker.CreateControl();

            _trayIcon = new NotifyIcon
            {
                Icon = _traySmallIcon,
                Text = "DeepSeek Harness · 正在启动",
                Visible = true
            };

            _toasts = new NativeWindowsToastManager(
                _runtimeDir,
                WriteLog,
                () => RunOnUi(ShowOrRestoreMainWindow),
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
            bool openNow = !_noOpenOnStart;
            StartDsh(openNow);
            if (openNow)
            {
                ShowOrRestoreMainWindow();
            }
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
                    Secondary = hasWin ? "窗口已打开" : "前端已休眠",
                    DotColor = _statusDotColor
                },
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
                    Secondary = hasWin ? "释放内存" : "0 MB",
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
                    IconKind = "restart",
                    Label = "重启服务",
                    Enabled = true,
                    OnClick = RestartDsh
                },
                new TrayPopupItem { Kind = "separator" },
                new TrayPopupItem
                {
                    Kind = "action",
                    IconKind = "exit",
                    Label = "退出",
                    IsDanger = true,
                    Enabled = true,
                    OnClick = ExitApplication
                }
            };

            _activePopup = new LiteTrayPopup(items, _settings.ResolveDarkMode());
            _activePopup.FormClosed += (s, e) =>
            {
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
            if (_uiInvoker != null && !_uiInvoker.IsDisposed && _uiInvoker.IsHandleCreated)
            {
                try { _uiInvoker.BeginInvoke(action); return; } catch { }
            }
            action();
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

        private bool TryHandleProtocolLine(string rawLine)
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
                        RunOnUi(() =>
                        {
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
                        RunOnUi(() =>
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
                        RunOnUi(() =>
                        {
                            _toasts.DismissByRequestId(d.requestId);
                            ClearPendingAttentionIfReady();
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
                        RunOnUi(() => DispatchNotification(payload));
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

            bool isFocused = NativeUi.IsWindowForeground(_mainWindow);
            if (!payload.force && isFocused && !_settings.notifyWhenFocused) return;

            var kind = (payload.kind ?? "info").ToLowerInvariant();
            bool needsAttention = kind == "approval" || kind == "question";

            if (needsAttention && !payload.force)
            {
                _hasPendingAttention = true;
                UpdateStatus(
                    string.Format("等待审批 · {0}", _activePort),
                    string.Format("等待处理 | {0}: {1}", payload.title, payload.body),
                    Color.FromArgb(245, 158, 11));
            }

            _toasts.ShowToast(payload, _settings.notifySound, _settings.toastDurationSec);
        }

        private void SendToastDecision(string requestId, string decision)
        {
            if (string.IsNullOrEmpty(requestId) || !_isReady) return;
            ClearPendingAttentionIfReady();
            WriteLog(string.Format("[INFO] 审批快捷操作: {0} ({1})", decision == "allow" ? "允许" : "拒绝", requestId));

            var endpoint = TraySettings.BuildHttpOrigin(_settings.host, _activePort) + "/dsh-lite/api/decision";
            var secret = _ipcSecret;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(endpoint);
                    req.Method = "POST";
                    req.Proxy = null;
                    req.ContentType = "application/json; charset=utf-8";
                    req.Headers["X-Dsh-Lite-Secret"] = secret;
                    req.Timeout = 4000;

                    var ser = new JavaScriptSerializer();
                    var bytes = Encoding.UTF8.GetBytes(ser.Serialize(new { requestId = requestId, decision = decision }));
                    req.ContentLength = bytes.Length;
                    using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        int code = (int)resp.StatusCode;
                        if (code < 200 || code >= 300)
                        {
                            WriteLog("[WARN] 回传快捷审批返回异常状态: HTTP " + code);
                        }
                    }
                }
                catch (WebException wex)
                {
                    var resp = wex.Response as HttpWebResponse;
                    if (resp != null)
                    {
                        try { WriteLog("[WARN] 回传快捷审批失败: HTTP " + (int)resp.StatusCode); }
                        finally { resp.Dispose(); }
                    }
                    else
                    {
                        WriteLog("[WARN] 回传快捷审批失败: " + wex.Message);
                    }
                }
                catch (Exception ex) { WriteLog("[WARN] 回传快捷审批失败: " + ex.Message); }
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

        private void ClearPendingAttentionIfReady()
        {
            if (_hasPendingAttention && _isReady)
            {
                _hasPendingAttention = false;
                var displayUrl = TraySettings.BuildHttpOrigin(_settings.host, _activePort);
                UpdateStatus(
                    string.Format("运行中 · {0}", _activePort),
                    string.Format("运行中 | Profile: {0} | {1}", _settings.profile, displayUrl),
                    Color.FromArgb(34, 197, 94));
            }
        }

        private void TryCaptureWebUrl(string rawLine)
        {
            if (_detectedUrl != null || string.IsNullOrEmpty(rawLine)) return;
            if (rawLine.IndexOf("http://", StringComparison.OrdinalIgnoreCase) < 0 &&
                rawLine.IndexOf("https://", StringComparison.OrdinalIgnoreCase) < 0) return;
            var cleaned = rawLine.IndexOf('\x1B') >= 0 ? AnsiRegex.Replace(rawLine, "") : rawLine;
            var urlMatches = WebUrlRegex.Matches(cleaned);
            foreach (Match match in urlMatches)
            {
                if (!match.Success) continue;
                var url = match.Groups[1].Value.TrimEnd('.', ',', ';', ')', ']');
                Uri parsed;
                if (Uri.TryCreate(url, UriKind.Absolute, out parsed) && parsed.Port == _activePort)
                {
                    _detectedUrl = url;
                    _activeUrl = url;
                    return;
                }
            }
        }

        private void UpdateStatus(string shortStatus, string detailStatus, Color dotColor)
        {
            RunOnUi(() =>
            {
                _statusShort = shortStatus;
                _statusDetail = detailStatus ?? shortStatus;
                _statusDotColor = dotColor;
                var tip = "DeepSeek Harness · " + shortStatus;
                if (tip.Length > 63) tip = tip.Substring(0, 63);
                _trayIcon.Text = tip;
            });
        }

        private void StartDsh(bool autoOpenWindow)
        {
            StopDshProcess();
            int dshGen = Interlocked.Increment(ref _dshGeneration);
            _isReady = false;
            _hasAuthedOnce = false;
            _hasPendingAttention = false;
            _detectedUrl = null;
            _lastPageUrl = null;

            try { lock (_logFileLock) { File.WriteAllText(_logFilePath, "", Utf8NoBom); _logBytesWritten = 0; } } catch { }

            _activePort = FindAvailablePort(_settings.host, _settings.port);
            _activeUrl = TraySettings.BuildHttpOrigin(_settings.host, _activePort);

            if (_activePort != _settings.port)
                WriteLog(string.Format("[INFO] 端口 {0} 已被占用，自动切换至 {1}。", _settings.port, _activePort));

            var extraArgs = string.IsNullOrWhiteSpace(_settings.extraArgs) ? "" : " " + _settings.extraArgs.Trim();
            var dshArgs = string.Format("--profile {0} --no-open --host {1} --port {2}{3}",
                QuoteIfNeeded(_settings.profile), TraySettings.FormatHostForBindArg(_settings.host), _activePort, extraArgs);

            var psi = BuildDshStartInfo(dshArgs);
            if (psi == null)
            {
                const string err = "未找到 node.exe 或全局 @deepseek-ai/dsh（或启动参数包含非法字符），请检查环境与配置。";
                WriteLog("[ERROR] " + err);
                UpdateStatus("启动失败", err, Color.FromArgb(239, 68, 68));
                ShowLocalToast("error", "启动失败", err);
                OpenNativeTerminalLog();
                return;
            }

            psi.EnvironmentVariables["DSH_LITE_LAUNCHER"] = "1";
            psi.EnvironmentVariables["DSH_LITE_IPC_SECRET"] = _ipcSecret;

            WriteLog(string.Format("[INFO] 正在后台启动: \"{0}\" {1}", psi.FileName, psi.Arguments));
            UpdateStatus("正在启动", "正在后台启动 " + _activeUrl + " ...", Color.FromArgb(148, 163, 184));

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (s, e) =>
            {
                if (e.Data == null) return;
                if (TryHandleProtocolLine(e.Data)) return;
                TryCaptureWebUrl(e.Data);
                WriteLog(e.Data);
            };
            proc.ErrorDataReceived += (s, e) =>
            {
                if (e.Data == null) return;
                TryCaptureWebUrl(e.Data);
                WriteLog("[stderr] " + e.Data);
            };

            var job = new ProcessJob();
            try
            {
                proc.Start();
                job.AddProcess(proc);
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                job.Dispose();
                WriteLog("[ERROR] 启动进程失败: " + ex.Message);
                UpdateStatus("启动失败", "启动失败: " + ex.Message, Color.FromArgb(239, 68, 68));
                OpenNativeTerminalLog();
                return;
            }

            _job = job;
            _dshProcess = proc;

            proc.Exited += (s, e) =>
            {
                if (_isExiting || dshGen != Volatile.Read(ref _dshGeneration) || !ReferenceEquals(_dshProcess, proc)) return;
                _isReady = false;
                int code = -1;
                try { code = proc.ExitCode; } catch { }
                WriteLog("[WARN] dsh 进程已退出，退出码: " + code);
                UpdateStatus("已停止", "dsh 已退出 (退出码 " + code + ")，可右键托盘重启。", Color.FromArgb(239, 68, 68));
                ShowLocalToast("error", "后台服务已停止", "dsh 进程意外退出（退出码 " + code + "），请右键托盘查看日志。");
            };

            var startedProc = proc;
            var targetHost = _settings.host;
            var targetPort = _activePort;
            var waitThread = new Thread(() => WaitUntilReady(startedProc, dshGen, targetHost, targetPort, autoOpenWindow)) { IsBackground = true };
            waitThread.Start();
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

        private void WaitUntilReady(Process proc, int dshGen, string host, int port, bool autoOpenWindow)
        {
            var deadline = DateTime.UtcNow.AddSeconds(60);
            DateTime? portOpenSince = null;

            while (!_isExiting && dshGen == Volatile.Read(ref _dshGeneration) && ReferenceEquals(_dshProcess, proc) && DateTime.UtcNow < deadline)
            {
                if (IsProcessExitedSafe(proc)) return;

                if (IsPortListening(host, port))
                {
                    if (portOpenSince == null) portOpenSince = DateTime.UtcNow;

                    if (_detectedUrl != null || (DateTime.UtcNow - portOpenSince.Value).TotalSeconds >= 3.0)
                    {
                        if (_isExiting || dshGen != Volatile.Read(ref _dshGeneration) || !ReferenceEquals(_dshProcess, proc)) return;
                        _isReady = true;
                        var displayUrl = TraySettings.BuildHttpOrigin(host, port);
                        var hasToken = _detectedUrl != null && _detectedUrl.IndexOf("token=", StringComparison.OrdinalIgnoreCase) >= 0;
                        WriteLog(string.Format("[INFO] dsh Web 服务已就绪: {0} (鉴权令牌: {1})", displayUrl, hasToken ? "已捕获" : "无"));
                        UpdateStatus(
                            string.Format("运行中 · {0}", port),
                            string.Format("运行中 | Profile: {0} | {1}", _settings.profile, displayUrl),
                            Color.FromArgb(34, 197, 94));

                        RunOnUi(() =>
                        {
                            if (_isExiting || dshGen != Volatile.Read(ref _dshGeneration)) return;
                            if (_mainWindow != null && !_mainWindow.IsDisposed)
                            {
                                _mainWindow.NavigateTo(GetTargetNavigationUrl(), true, _savedDraft);
                                _savedDraft = null;
                            }
                            else if (autoOpenWindow) ShowOrRestoreMainWindow();
                        });

                        NativeUi.TrimMemory();
                        return;
                    }
                }
                Thread.Sleep(200);
            }

            if (!_isExiting && dshGen == Volatile.Read(ref _dshGeneration) && ReferenceEquals(_dshProcess, proc) && !IsProcessExitedSafe(proc))
            {
                WriteLog("[WARN] 等待服务监听超时，请查看日志。");
                UpdateStatus("启动超时", "等待端口监听超时，请查看日志。", Color.FromArgb(245, 158, 11));
                RunOnUi(OpenNativeTerminalLog);
            }
        }

        private bool IsMatchingOriginUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                   uri.Port == _activePort &&
                   TraySettings.IsLocalHost(uri.Host, _settings.host);
        }

        private string GetTargetNavigationUrl()
        {
            if (_hasAuthedOnce && IsMatchingOriginUrl(_lastPageUrl))
            {
                return _lastPageUrl;
            }
            return _activeUrl;
        }

        private void ShowOrRestoreMainWindow()
        {
            ClearPendingAttentionIfReady();

            CancelDeferredTrim();
            if (_mainWindow == null || _mainWindow.IsDisposed)
            {
                // Lazy-load splash PNG only while opening a window; LiteSplashPanel disposes it on WebView2 reveal
                var splashPng = TryLoadImageUnlocked(_appPngPath);
                string initSubtitle = _isReady
                    ? "正在加载界面..."
                    : (IsProcessExitedSafe(_dshProcess) ? "后台服务已停止，请右键托盘重启" : "正在启动本地服务...");
                _mainWindow = new MainWebWindow(
                    _appIcon,
                    _appIconPath,
                    splashPng,
                    _webViewDataDir,
                    _settings.host,
                    () => _settings.releaseOnClose,
                    () => _settings.ResolveDarkMode(),
                    WriteLog,
                    HandleMainWindowClosedToTray,
                    () => { _hasAuthedOnce = true; },
                    ownsPixelPng: true,
                    initialSubtitle: initSubtitle);
            }
            else
            {
                _mainWindow.CancelPendingCloseToTray();
            }

            if (_isReady && !string.IsNullOrEmpty(_activeUrl))
            {
                var draft = _savedDraft;
                _savedDraft = null;
                _mainWindow.NavigateTo(GetTargetNavigationUrl(), false, draft);
            }

            _mainWindow.RestoreAndFocus();
        }

        private void HandleMainWindowClosedToTray(string capturedUrl, string capturedDraft, bool releaseMemory)
        {
            if (IsMatchingOriginUrl(capturedUrl))
                _lastPageUrl = capturedUrl;
            if (!string.IsNullOrEmpty(capturedDraft)) _savedDraft = capturedDraft;

            if (releaseMemory)
            {
                ReleaseMainWindow();
            }
        }

        private void CancelDeferredTrim()
        {
            if (_deferredTrimTimer != null)
            {
                _deferredTrimTimer.Stop();
                _deferredTrimTimer.Dispose();
                _deferredTrimTimer = null;
            }
        }

        private void ScheduleDeferredTrim()
        {
            CancelDeferredTrim();
            if (_isExiting) return;
            _deferredTrimTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            _deferredTrimTimer.Tick += (s, e) =>
            {
                CancelDeferredTrim();
                if (!_isExiting && (_mainWindow == null || _mainWindow.IsDisposed))
                {
                    NativeUi.TrimMemory();
                }
            };
            _deferredTrimTimer.Start();
        }

        private void ReleaseMainWindow()
        {
            if (_mainWindow != null && !_mainWindow.IsDisposed)
            {
                _mainWindow.ForceClose();
                _mainWindow.Dispose();
                _mainWindow = null;
                NativeUi.TrimMemory();
                ScheduleDeferredTrim();
                WriteLog("[INFO] 已立即释放 WebView2 界面内存，dsh 后台服务继续运行。");
            }
        }

        private static int FindAvailablePort(string host, int preferredPort)
        {
            for (int port = preferredPort; port < preferredPort + 30 && port <= 65535; port++)
            {
                if (!IsPortListening(host, port) && CanBindPort(host, port)) return port;
            }
            return preferredPort;
        }

        private static bool CanBindPort(string host, int port)
        {
            TcpListener listener = null;
            try
            {
                IPAddress ip;
                if (!IPAddress.TryParse(TraySettings.NormalizeConnectHost(host), out ip)) ip = IPAddress.Loopback;
                listener = new TcpListener(ip, port);
                listener.Start();
                return true;
            }
            catch { return false; }
            finally { if (listener != null) { try { listener.Stop(); } catch { } } }
        }

        private static bool IsPortListening(string host, int port)
        {
            try
            {
                var connectHost = TraySettings.NormalizeConnectHost(host);
                IPAddress singleIp;
                if (IPAddress.TryParse(connectHost, out singleIp))
                {
                    return TryConnectAddress(singleIp, port);
                }

                var addrs = Dns.GetHostAddresses(connectHost);
                for (int i = 0; i < addrs.Length; i++)
                {
                    if (TryConnectAddress(addrs[i], port)) return true;
                }
                return false;
            }
            catch { return false; }
        }

        private static bool TryConnectAddress(IPAddress addr, int port)
        {
            try
            {
                using (var client = new TcpClient(addr.AddressFamily))
                {
                    var result = client.BeginConnect(addr, port, null, null);
                    var ok = result.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(200));
                    if (!ok) return false;
                    client.EndConnect(result);
                    return true;
                }
            }
            catch { return false; }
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
                    "$Host.UI.RawUI.WindowTitle = 'DeepSeek Harness · 运行日志'\n" +
                    "[Console]::InputEncoding = [Text.UTF8Encoding]::new($false)\n" +
                    "[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)\n" +
                    "$OutputEncoding = [Text.UTF8Encoding]::new($false)\n" +
                    "$logPath = " + EscapePsSingleQuoted(_logFilePath) + "\n" +
                    "$statusText = " + EscapePsSingleQuoted(_statusDetail) + "\n" +
                    "Write-Host ''\n" +
                    "Write-Host '  DeepSeek Harness · 运行日志' -ForegroundColor White\n" +
                    "Write-Host ('  ' + $statusText) -ForegroundColor DarkGray\n" +
                    "Write-Host ('  ' + $logPath + '  (关闭本终端窗口不影响后台服务)') -ForegroundColor DarkGray\n" +
                    "Write-Host ('  ' + ('-' * 72)) -ForegroundColor DarkGray\n" +
                    "Get-Content -Path $logPath -Encoding UTF8 -Tail 200 -Wait | ForEach-Object {\n" +
                    "  $line = $_\n" +
                    "  if ($line -match '\\[(ERROR|stderr)\\]') { Write-Host $line -ForegroundColor Red }\n" +
                    "  elseif ($line -match '\\[WARN\\]') { Write-Host $line -ForegroundColor Yellow }\n" +
                    "  elseif ($line -match '\\[NOTIFY\\]') { Write-Host $line -ForegroundColor Green }\n" +
                    "  elseif ($line -match '\\[(INFO|dsh-lite)\\]') { Write-Host $line -ForegroundColor Gray }\n" +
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
                        Arguments = "-w new new-tab --title \"DeepSeek Harness · 运行日志\" --suppressApplicationTitle powershell.exe " + psArgs,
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

        private void RestartDsh()
        {
            WriteLog("[INFO] 正在重启 dsh 服务...");
            bool shouldShow = _mainWindow != null && !_mainWindow.IsDisposed && _mainWindow.Visible;
            StartDsh(shouldShow);
        }

        private void StopDshProcess()
        {
            Interlocked.Increment(ref _dshGeneration);
            _isReady = false;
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

            try { SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged; } catch { }
            WriteLog("[INFO] 正在停止 dsh 服务并退出...");
            _toasts.Dispose();
            if (_activePopup != null && !_activePopup.IsDisposed) { try { _activePopup.Close(); } catch { } }
            if (_mainWindow != null) { try { _mainWindow.ForceClose(); _mainWindow.Dispose(); } catch { } _mainWindow = null; }

            StopDshProcess();
            try { _stopSignal.Set(); } catch { }

            CancelDeferredTrim();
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
