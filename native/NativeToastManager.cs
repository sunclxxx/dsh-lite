using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace DshLite
{
    [StructLayout(LayoutKind.Sequential)]
    public struct NOTIFICATION_USER_INPUT_DATA
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Key;
        [MarshalAs(UnmanagedType.LPWStr)] public string Value;
    }

    [ComImport, Guid("53E31837-6600-4A81-9395-75CFFE746F94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INotificationActivationCallback
    {
        [PreserveSig]
        int Activate(
            [In, MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [In, MarshalAs(UnmanagedType.LPWStr)] string invokedArgs,
            [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 3)] NOTIFICATION_USER_INPUT_DATA[] data,
            [In] uint dataCount);
    }

    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IComClassFactory
    {
        [PreserveSig]
        int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);

        [PreserveSig]
        int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
    }

    [ComVisible(true)]
    internal sealed class ToastActivatorCallback : INotificationActivationCallback
    {
        private readonly Action<string> _onActivate;
        public ToastActivatorCallback(Action<string> onActivate) { _onActivate = onActivate; }

        public int Activate(string appUserModelId, string invokedArgs, NOTIFICATION_USER_INPUT_DATA[] data, uint dataCount)
        {
            try
            {
                if (_onActivate != null) _onActivate(invokedArgs ?? "");
            }
            catch { }
            return 0;
        }
    }

    [ComVisible(true)]
    internal sealed class ToastActivatorClassFactory : IComClassFactory
    {
        private static readonly Guid IidUnknown = new Guid("00000000-0000-0000-C000-000000000046");
        private static readonly Guid IidCallback = new Guid("53E31837-6600-4A81-9395-75CFFE746F94");
        private readonly Action<string> _onActivate;

        public ToastActivatorClassFactory(Action<string> onActivate) { _onActivate = onActivate; }

        public int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject)
        {
            ppvObject = IntPtr.Zero;
            if (pUnkOuter != IntPtr.Zero) return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
            if (riid != IidCallback && riid != IidUnknown) return unchecked((int)0x80004002); // E_NOINTERFACE

            var obj = new ToastActivatorCallback(_onActivate);
            IntPtr punk = Marshal.GetIUnknownForObject(obj);
            try
            {
                int hr = Marshal.QueryInterface(punk, ref riid, out ppvObject);
                return hr;
            }
            finally
            {
                Marshal.Release(punk);
            }
        }

        public int LockServer(bool fLock) { return 0; }
    }

    // Native Windows 10/11 Toast Notification Manager (Action Center + Native Allow/Reject Buttons + Bidirectional Dismiss)
    internal sealed class NativeWindowsToastManager : IDisposable
    {
        public const string AppUserModelId = "DeepSeekHarness.Lite";
        private static readonly Guid ActivatorClsid = new Guid("7E3E29F1-8F5D-4A28-9E15-9C6487D3A1B2");
        private const string ToastGroup = "dsh-lite";
        private const int MaxHandledHistory = 256;
        private const int MaxActiveToasts = 128;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

        [DllImport("ole32.dll")]
        private static extern int CoRegisterClassObject(ref Guid rclsid, [MarshalAs(UnmanagedType.IUnknown)] object pUnk, uint dwClsContext, uint flags, out uint lpdwRegister);

        [DllImport("ole32.dll")]
        private static extern int CoRevokeClassObject(uint dwRegister);

        private readonly string _appPngPath;
        private readonly Action<string> _log;
        private readonly Action _onOpenWindow;
        private readonly Action<string, string> _onDecision;
        private readonly Action<string, string, ToolTipIcon> _fallbackBalloon;
        private readonly object _lock = new object();
        private readonly Dictionary<string, ToastNotification> _activeByTag = new Dictionary<string, ToastNotification>();
        private readonly Queue<string> _activeTagOrder = new Queue<string>();
        private readonly Dictionary<string, string> _tagByRequestId = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _requestIdByTag = new Dictionary<string, string>();
        private readonly HashSet<string> _handledRequestIds = new HashSet<string>();
        private readonly Queue<string> _handledRequestOrder = new Queue<string>();

        private ToastActivatorClassFactory _factory;
        private uint _comCookie;
        private int _seq;

        public NativeWindowsToastManager(
            string runtimeDir,
            Action<string> log,
            Action onOpenWindow,
            Action<string, string> onDecision,
            Action<string, string, ToolTipIcon> fallbackBalloon)
        {
            _appPngPath = Path.Combine(runtimeDir, "app-256.png");
            _log = log;
            _onOpenWindow = onOpenWindow;
            _onDecision = onDecision;
            _fallbackBalloon = fallbackBalloon;

            InitializeRegistration();
        }

        private void InitializeRegistration()
        {
            try { SetCurrentProcessExplicitAppUserModelID(AppUserModelId); } catch { }

            try
            {
                string clsidBrace = ActivatorClsid.ToString("B").ToUpperInvariant();
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppUserModelId))
                {
                    if (key != null)
                    {
                        key.SetValue("DisplayName", "DeepSeek Harness");
                        key.SetValue("IconBackgroundColor", "0");
                        key.SetValue("CustomActivator", clsidBrace);
                        key.SetValue("ShowInSettings", 1, RegistryValueKind.DWord);
                        if (File.Exists(_appPngPath)) key.SetValue("IconUri", _appPngPath);
                    }
                }

                string exeCmd = "\"" + Application.ExecutablePath + "\" --toast-activated";
                using (var clsidKey = Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\" + clsidBrace + @"\LocalServer32"))
                {
                    if (clsidKey != null) clsidKey.SetValue("", exeCmd);
                }

                _factory = new ToastActivatorClassFactory(HandleActivatedArguments);
                Guid g = ActivatorClsid;
                uint cookie;
                // CLSCTX_LOCAL_SERVER = 4, REGCLS_MULTIPLEUSE = 1
                if (CoRegisterClassObject(ref g, _factory, 4, 1, out cookie) == 0)
                {
                    _comCookie = cookie;
                }
            }
            catch (Exception ex)
            {
                if (_log != null) _log("[WARN] 注册 Windows 原生通知标识失败: " + ex.Message);
            }
        }

        private static string EscapeXml(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 16);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                // Strip invalid XML 1.0 control characters so arbitrary shell output never breaks XmlDocument.LoadXml
                if ((c < 0x20 && c != '\t' && c != '\n' && c != '\r') || c == 0xFFFE || c == 0xFFFF) continue;
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        private static string CompactTag(string requestId, int seq)
        {
            if (string.IsNullOrEmpty(requestId)) return "dsh" + seq;
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(requestId));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++) sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public void ShowToast(TrayNotifyPayload payload, bool playSound, int durationSec = 8)
        {
            var kind = (payload.kind ?? "info").ToLowerInvariant();
            string title = string.IsNullOrWhiteSpace(payload.title) ? "DeepSeek Harness" : payload.title.Trim();
            string badge = (payload.badge ?? "").Trim();
            string headline = string.IsNullOrEmpty(badge) ? title : (title + " · " + badge);
            string body = string.IsNullOrWhiteSpace(payload.body) ? "点击查看详情" : payload.body.Trim();
            string preview = (payload.preview ?? "").Trim();
            string requestId = payload.requestId ?? "";
            bool canDecide = payload.canDecide && !string.IsNullOrEmpty(requestId);
            string allowLabel = string.IsNullOrWhiteSpace(payload.allowLabel) ? "允许" : payload.allowLabel.Trim();
            string rejectLabel = string.IsNullOrWhiteSpace(payload.rejectLabel) ? "拒绝" : payload.rejectLabel.Trim();

            try
            {
                string duration = (canDecide || payload.urgent || kind == "error") ? "long" : "short";
                var sb = new StringBuilder();
                sb.Append("<toast duration=\"").Append(duration).Append("\" launch=\"action=open\">");
                sb.Append("<visual><binding template=\"ToastGeneric\">");
                sb.Append("<text>").Append(EscapeXml(headline)).Append("</text>");
                sb.Append("<text>").Append(EscapeXml(body)).Append("</text>");
                if (!string.IsNullOrEmpty(preview))
                {
                    sb.Append("<text>").Append(EscapeXml(preview)).Append("</text>");
                }
                if (File.Exists(_appPngPath))
                {
                    string imgUri = new Uri(_appPngPath).AbsoluteUri;
                    sb.Append("<image placement=\"appLogoOverride\" src=\"").Append(EscapeXml(imgUri)).Append("\" />");
                }
                if (canDecide)
                {
                    sb.Append("<text placement=\"attribution\">快捷审批 · 无需打开窗口</text>");
                }
                sb.Append("</binding></visual>");

                if (canDecide)
                {
                    string allowArgs = "action=allow&requestId=" + Uri.EscapeDataString(requestId);
                    string rejectArgs = "action=reject&requestId=" + Uri.EscapeDataString(requestId);
                    sb.Append("<actions>");
                    sb.Append("<action content=\"").Append(EscapeXml(allowLabel))
                      .Append("\" arguments=\"").Append(EscapeXml(allowArgs))
                      .Append("\" activationType=\"foreground\" />");
                    sb.Append("<action content=\"").Append(EscapeXml(rejectLabel))
                      .Append("\" arguments=\"").Append(EscapeXml(rejectArgs))
                      .Append("\" activationType=\"foreground\" />");
                    sb.Append("</actions>");
                }

                if (!playSound)
                {
                    sb.Append("<audio silent=\"true\" />");
                }
                else
                {
                    sb.Append("<audio src=\"ms-winsoundevent:Notification.Default\" />");
                }
                sb.Append("</toast>");

                var doc = new XmlDocument();
                doc.LoadXml(sb.ToString());
                var toast = new ToastNotification(doc);

                int seq = Interlocked.Increment(ref _seq);
                string tag = CompactTag(requestId, seq);
                toast.Tag = tag;
                toast.Group = ToastGroup;

                if (!canDecide && !payload.urgent && kind != "error")
                {
                    int clampedSec = Math.Max(3, Math.Min(30, durationSec));
                    toast.ExpirationTime = DateTimeOffset.UtcNow.AddSeconds(clampedSec);
                }

                toast.Activated += (s, a) =>
                {
                    try
                    {
                        var ea = a as ToastActivatedEventArgs;
                        HandleActivatedArguments(ea != null ? ea.Arguments : "action=open");
                    }
                    catch (Exception ex)
                    {
                        if (_log != null) _log("[WARN] 处理原生通知点击异常: " + ex.Message);
                    }
                    finally
                    {
                        CleanupTrackedToast(tag, requestId);
                    }
                };
                toast.Dismissed += (s, a) => CleanupTrackedToast(tag, requestId);
                toast.Failed += (s, a) =>
                {
                    CleanupTrackedToast(tag, requestId);
                    if (_log != null) _log("[WARN] Windows 原生通知显示失败: " + a.ErrorCode);
                };

                lock (_lock)
                {
                    if (!_activeByTag.ContainsKey(tag))
                    {
                        _activeTagOrder.Enqueue(tag);
                    }
                    _activeByTag[tag] = toast;
                    if (!string.IsNullOrEmpty(requestId))
                    {
                        _tagByRequestId[requestId] = tag;
                        _requestIdByTag[tag] = requestId;
                    }

                    while (_activeByTag.Count > MaxActiveToasts && _activeTagOrder.Count > 0)
                    {
                        var oldTag = _activeTagOrder.Dequeue();
                        _activeByTag.Remove(oldTag);
                        string oldReqId;
                        if (_requestIdByTag.TryGetValue(oldTag, out oldReqId))
                        {
                            _requestIdByTag.Remove(oldTag);
                            string mappedTag;
                            if (_tagByRequestId.TryGetValue(oldReqId, out mappedTag) && mappedTag == oldTag)
                            {
                                _tagByRequestId.Remove(oldReqId);
                            }
                        }
                    }
                }

                var notifier = ToastNotificationManager.CreateToastNotifier(AppUserModelId);
                notifier.Show(toast);
            }
            catch (Exception ex)
            {
                if (_log != null) _log("[WARN] 原生通知回退至托盘气泡: " + ex.Message);
                if (_fallbackBalloon != null)
                {
                    var icon = kind == "error" ? ToolTipIcon.Error : (kind == "approval" || kind == "warning" ? ToolTipIcon.Warning : ToolTipIcon.Info);
                    string msg = string.IsNullOrEmpty(preview) ? body : (body + "\n" + preview);
                    _fallbackBalloon(headline, msg, icon);
                }
            }
        }

        private void HandleActivatedArguments(string args)
        {
            string action = "open";
            string requestId = "";
            if (!string.IsNullOrEmpty(args))
            {
                foreach (var part in args.Split('&'))
                {
                    int eq = part.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = part.Substring(0, eq).Trim();
                    string rawVal = part.Substring(eq + 1).Trim();
                    string v;
                    try { v = Uri.UnescapeDataString(rawVal); }
                    catch (Exception ex)
                    {
                        if (_log != null) _log("[WARN] 解析通知参数失败: " + ex.Message);
                        v = rawVal;
                    }
                    if (k.Equals("action", StringComparison.OrdinalIgnoreCase)) action = v.ToLowerInvariant();
                    else if (k.Equals("requestId", StringComparison.OrdinalIgnoreCase)) requestId = v;
                }
            }

            if ((action == "allow" || action == "reject") && !string.IsNullOrEmpty(requestId))
            {
                lock (_lock)
                {
                    if (_handledRequestIds.Contains(requestId)) return;
                    _handledRequestIds.Add(requestId);
                    _handledRequestOrder.Enqueue(requestId);
                    while (_handledRequestOrder.Count > MaxHandledHistory)
                    {
                        var oldest = _handledRequestOrder.Dequeue();
                        _handledRequestIds.Remove(oldest);
                    }
                }
                DismissByRequestId(requestId);
                if (_onDecision != null) _onDecision(requestId, action);
                return;
            }

            if (_onOpenWindow != null) _onOpenWindow();
        }

        private void CleanupTrackedToast(string tag, string requestId)
        {
            lock (_lock)
            {
                _activeByTag.Remove(tag);
                _requestIdByTag.Remove(tag);
                if (!string.IsNullOrEmpty(requestId)) _tagByRequestId.Remove(requestId);
            }
        }

        public void DismissByRequestId(string requestId)
        {
            if (string.IsNullOrEmpty(requestId)) return;
            string tag = null;
            lock (_lock)
            {
                if (_tagByRequestId.TryGetValue(requestId, out tag))
                {
                    _tagByRequestId.Remove(requestId);
                    _activeByTag.Remove(tag);
                    _requestIdByTag.Remove(tag);
                }
            }
            if (string.IsNullOrEmpty(tag)) tag = CompactTag(requestId, 0);
            try { ToastNotificationManager.History.Remove(tag, ToastGroup, AppUserModelId); } catch { }
        }

        public void CloseAll()
        {
            lock (_lock)
            {
                _activeByTag.Clear();
                _activeTagOrder.Clear();
                _tagByRequestId.Clear();
                _requestIdByTag.Clear();
            }
            try { ToastNotificationManager.History.RemoveGroup(ToastGroup, AppUserModelId); } catch { }
        }

        public void Dispose()
        {
            CloseAll();
            if (_comCookie != 0)
            {
                try { CoRevokeClassObject(_comCookie); } catch { }
                _comCookie = 0;
            }
            _factory = null;
        }
    }
}
