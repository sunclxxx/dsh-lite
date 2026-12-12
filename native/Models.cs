using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DshWebDesk
{
    internal sealed class TraySettings
    {
        public static readonly Regex ProfileRegex = new Regex(@"^[a-zA-Z0-9._-]+$", RegexOptions.Compiled);
        public static readonly Regex HostRegex = new Regex(@"^[a-zA-Z0-9._:\[\]-]+$", RegexOptions.Compiled);
        private static readonly Regex ExtraArgsStripRegex = new Regex(@"[\r\n\0]+", RegexOptions.Compiled);

        public string profile = "web";
        public string host = "127.0.0.1";
        public int port = 3080;
        public string silentStart = "startup"; // startup | always | off
        public bool releaseOnClose = true;
        public bool recoverBackend = true;
        public string[] trayPlugins = new string[0];
        public readonly Dictionary<string, string> TrayPageLabels = new Dictionary<string, string>();
        public readonly Dictionary<string, string> TrayControlLabels = new Dictionary<string, string>();

        public readonly Dictionary<string, float[][]> TrayGlyphs = new Dictionary<string, float[][]>();
        private static float[][] ParseGlyph(object raw)
        {
            var lines = raw as System.Collections.IList;
            if (lines == null || lines.Count == 0 || lines.Count > 12) return null;
            var glyph = new List<float[]>();
            foreach (var stroke in lines)
            {
                var values = stroke as System.Collections.IList;
                if (values == null || (values.Count != 4 && values.Count != 5)) return null;
                var line = new float[values.Count];
                for (int i = 0; i < line.Length; ++i)
                {
                    var value = values[i];
                    if (!(value is int || value is decimal || value is double || value is float)) return null;
                    float v = Convert.ToSingle(value);
                    if (float.IsNaN(v) || Math.Abs(v) > 8) return null;
                    line[i] = v;
                }
                if (line.Length == 5 && (line[2] <= line[0] || line[3] <= line[1] || line[4] < 0)) return null;
                glyph.Add(line);
            }
            return glyph.ToArray();
        }

        public string dshThemeMode = "system"; // system | dark | light
        public bool notifyEnabled = true;
        public bool notifyOnApproval = true;
        public bool notifyOnQuestion = true;
        public bool notifyOnComplete = true;
        public bool notifyOnError = true;
        public bool notifySound = true;
        public bool notifyWhenFocused = false;
        public int toastDurationSec = 8;
        public string extraArgs = "";

        public static bool IsValidProfile(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            var name = value.Trim();
            return ProfileRegex.IsMatch(name) && name != "." && name != ".." &&
                !name.Equals("node_modules", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsValidHost(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && HostRegex.IsMatch(value.Trim());
        }

        public static string NormalizeConnectHost(string rawHost)
        {
            var h = string.IsNullOrWhiteSpace(rawHost) ? "127.0.0.1" : rawHost.Trim();
            if (h.StartsWith("[", StringComparison.Ordinal) && h.EndsWith("]", StringComparison.Ordinal) && h.Length > 2)
            {
                h = h.Substring(1, h.Length - 2);
            }
            if (h == "0.0.0.0") return "127.0.0.1";
            if (h == "::" || h == "::0") return "::1";
            return h;
        }

        public static string FormatHostForBindArg(string rawHost)
        {
            var h = string.IsNullOrWhiteSpace(rawHost) ? "127.0.0.1" : rawHost.Trim();
            if (h.StartsWith("[", StringComparison.Ordinal) && h.EndsWith("]", StringComparison.Ordinal) && h.Length > 2)
            {
                h = h.Substring(1, h.Length - 2);
            }
            return h;
        }

        public static string FormatHostForUrl(string rawHost)
        {
            var h = NormalizeConnectHost(rawHost);
            if (h.IndexOf(':') >= 0 && !h.StartsWith("[", StringComparison.Ordinal))
            {
                return "[" + h + "]";
            }
            return h;
        }

        public static string BuildHttpOrigin(string rawHost, int port)
        {
            return string.Format("http://{0}:{1}", FormatHostForUrl(rawHost), port);
        }

        public static string GetInstanceKey(string runtimeDir, string profile)
        {
            var dir = Path.GetFullPath(runtimeDir).TrimEnd(Path.DirectorySeparatorChar);
            var defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dsh", "dsh-webdesk");
            if (string.Equals(dir, defaultDir, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(profile, "web", StringComparison.OrdinalIgnoreCase)) return "web";
            // Keep the 2.0.0 profile key stable for browser data and toast activation.
            if (string.Equals(Path.GetFileName(dir), "dsh-webdesk", StringComparison.OrdinalIgnoreCase))
                dir = Path.Combine(Path.GetDirectoryName(dir), "dsh-desk");
            using (var sha = SHA256.Create())
            {
                var bytes = Encoding.UTF8.GetBytes(dir.ToUpperInvariant() + "\0" + profile.ToUpperInvariant());
                return BitConverter.ToString(sha.ComputeHash(bytes), 0, 16).Replace("-", "");
            }
        }

        private static bool IsLoopback(string host)
        {
            IPAddress ip;
            return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                (IPAddress.TryParse(host, out ip) && IPAddress.IsLoopback(ip));
        }

        public static bool TryGetAnnouncedUrl(string line, string host, int port, out Uri url)
        {
            url = null;
            const string prefix = "dsh web: ";
            if (line == null || !line.StartsWith(prefix, StringComparison.Ordinal)) return false;
            Uri announced;
            if (!Uri.TryCreate(line.Substring(prefix.Length).Trim(), UriKind.Absolute, out announced) ||
                (announced.Scheme != Uri.UriSchemeHttp && announced.Scheme != Uri.UriSchemeHttps) ||
                announced.Port != port || announced.UserInfo.Length != 0) return false;
            var target = NormalizeConnectHost(announced.Host);
            var configured = NormalizeConnectHost(host);
            if (!string.Equals(target, configured, StringComparison.OrdinalIgnoreCase) &&
                !(IsLoopback(target) && IsLoopback(configured))) return false;
            url = new UriBuilder(announced) { Host = target }.Uri;
            return true;
        }

        public static bool IsSameWebOrigin(Uri service, string url)
        {
            Uri target;
            return service != null && Uri.TryCreate(url, UriKind.Absolute, out target) &&
                (target.Scheme == Uri.UriSchemeHttp || target.Scheme == Uri.UriSchemeHttps) &&
                target.UserInfo.Length == 0 && target.Scheme == service.Scheme && target.Port == service.Port &&
                string.Equals(target.IdnHost, service.IdnHost, StringComparison.OrdinalIgnoreCase);
        }

        public bool ResolveDarkMode()
        {
            if (string.Equals(dshThemeMode, "dark", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(dshThemeMode, "light", StringComparison.OrdinalIgnoreCase)) return false;
            return NativeUi.IsSystemDarkMode();
        }

        public bool ShouldStartSilent(bool isStartupLaunch, bool forceSilent, bool toastActivated)
        {
            if (forceSilent || toastActivated) return true;
            if (string.Equals(silentStart, "always", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(silentStart, "off", StringComparison.OrdinalIgnoreCase)) return false;
            return isStartupLaunch;
        }

        public bool ShouldOpenExistingInstance(bool isStartupLaunch, bool forceSilent, bool toastActivated)
        {
            if (forceSilent || toastActivated) return false;
            if (isStartupLaunch && !string.Equals(silentStart, "off", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        public static TraySettings Load(string jsonPath)
        {
            var cfg = new TraySettings();
            if (!File.Exists(jsonPath)) return cfg;
            try
            {
                var raw = File.ReadAllText(jsonPath, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                var dict = ser.Deserialize<Dictionary<string, object>>(raw);
                if (dict != null) cfg.ApplyDictionary(dict);
            }
            catch { }
            return cfg;
        }

        public void ApplyDictionary(Dictionary<string, object> dict)
        {
            if (dict == null) return;
            object v;
            if (dict.TryGetValue("profile", out v) && v is string && IsValidProfile((string)v))
                profile = ((string)v).Trim();
            if (dict.TryGetValue("host", out v) && v is string && IsValidHost((string)v))
                host = ((string)v).Trim();
            if (dict.TryGetValue("port", out v))
            {
                int p;
                if (TryToInt(v, out p) && p >= 1024 && p <= 65535) port = p;
            }
            bool hasSilentStart = false;
            if (dict.TryGetValue("silentStart", out v) && v is string)
            {
                var sm = ((string)v).Trim().ToLowerInvariant();
                if (sm == "startup" || sm == "always" || sm == "off")
                {
                    silentStart = sm;
                    hasSilentStart = true;
                }
            }
            if (!hasSilentStart && !dict.ContainsKey("silentStart") &&
                dict.TryGetValue("autoOpen", out v) && v is bool && !(bool)v)
            {
                silentStart = "always";
            }
            if (dict.TryGetValue("trayPlugins", out v) && v is System.Collections.IList)
            {
                var ids = new List<string>();
                object permission;
                bool allowSwitches = dict.TryGetValue("allowTraySwitches", out permission) && true.Equals(permission);
                TrayPageLabels.Clear();
                TrayControlLabels.Clear();
                TrayGlyphs.Clear();
                foreach (var item in (System.Collections.IList)v)
                {
                    var pin = item as Dictionary<string, object>;
                    object raw;
                    if (pin == null) continue;
                    bool page = pin.TryGetValue("page", out raw);
                    if (!page && (!allowSwitches || !pin.TryGetValue("id", out raw))) continue;
                    string id = raw as string;
                    if (id == null || ids.Contains(id)) continue;
                    if (page)
                    {
                        if (!Regex.IsMatch(id, @"^(section|tab):[^\s\x00-\x1f\x7f]{1,128}\z") ||
                            id == "section:plugins" || id == "section:dsh-webdesk") continue;
                    }
                    else if (!Regex.IsMatch(id, @"^[a-zA-Z0-9@][a-zA-Z0-9@._/-]{0,127}\z") ||
                        id == "plugins" || id == "dsh-webdesk") continue;
                    var label = pin.TryGetValue("label", out raw) ? raw as string : null;
                    label = Regex.Replace(label ?? "", @"[\x00-\x1f\x7f]", " ").Trim();
                    if (label.Length == 0) label = id.Substring(id.IndexOf(':') + 1);
                    (page ? TrayPageLabels : TrayControlLabels)[id] = label.Length > 64 ? label.Substring(0, 64) : label;
                    if (!page && pin.TryGetValue("glyph", out raw)) TrayGlyphs[id] = ParseGlyph(raw);
                    ids.Add(id);
                }
                trayPlugins = ids.ToArray();
            }
            if (dict.TryGetValue("recoverBackend", out v) && v is bool) recoverBackend = (bool)v;
            if (dict.TryGetValue("releaseOnClose", out v) && v is bool) releaseOnClose = (bool)v;
            if (dict.TryGetValue("dshThemeMode", out v) && v is string)
            {
                var tm = ((string)v).Trim().ToLowerInvariant();
                if (tm == "system" || tm == "dark" || tm == "light") dshThemeMode = tm;
            }
            if (dict.TryGetValue("notifyEnabled", out v) && v is bool) notifyEnabled = (bool)v;
            if (dict.TryGetValue("notifyOnApproval", out v) && v is bool) notifyOnApproval = (bool)v;
            if (dict.TryGetValue("notifyOnQuestion", out v) && v is bool) notifyOnQuestion = (bool)v;
            if (dict.TryGetValue("notifyOnComplete", out v) && v is bool) notifyOnComplete = (bool)v;
            if (dict.TryGetValue("notifyOnError", out v) && v is bool) notifyOnError = (bool)v;
            if (dict.TryGetValue("notifySound", out v) && v is bool) notifySound = (bool)v;
            if (dict.TryGetValue("notifyWhenFocused", out v) && v is bool) notifyWhenFocused = (bool)v;
            if (dict.TryGetValue("toastDurationSec", out v))
            {
                int sec;
                if (TryToInt(v, out sec) && sec >= 3 && sec <= 30) toastDurationSec = sec;
            }
            if (dict.TryGetValue("extraArgs", out v) && v is string)
            {
                var ea = ExtraArgsStripRegex.Replace((string)v, " ").Trim();
                if (ea.Length > 500) ea = ea.Substring(0, 500).Trim();
                extraArgs = ea;
            }
        }

        private static bool TryToInt(object v, out int result)
        {
            result = 0;
            if (v is int) { result = (int)v; return true; }
            if (v is long)
            {
                long l = (long)v;
                if (l < int.MinValue || l > int.MaxValue) return false;
                result = (int)l;
                return true;
            }
            if (v is double)
            {
                double d = (double)v;
                if (double.IsNaN(d) || double.IsInfinity(d) || d < int.MinValue || d > int.MaxValue) return false;
                result = (int)Math.Round(d);
                return true;
            }
            if (v is decimal)
            {
                decimal m = (decimal)v;
                if (m < int.MinValue || m > int.MaxValue) return false;
                result = (int)Math.Round(m);
                return true;
            }
            return v != null && int.TryParse(v.ToString(), out result);
        }
    }

    internal sealed class TrayDecisionReply
    {
        public bool ok { get; set; }
        public bool? resolved { get; set; }
        public string reason { get; set; }
        public string decision { get; set; }

        public static bool Read(string json, string requested)
        {
            var reply = new JavaScriptSerializer { MaxJsonLength = 4096 }.Deserialize<TrayDecisionReply>(json);
            if (reply != null && reply.ok)
            {
                if (reply.resolved == true && reply.decision == requested) return true;
                if (reply.resolved == false && reply.reason == "already-settled") return false;
            }
            throw new InvalidDataException("缺少对应的服务确认。");
        }
    }

    internal sealed class TrayNotifyPayload
    {
        public string requestId { get; set; }
        public string kind { get; set; }
        public string title { get; set; }
        public string badge { get; set; }
        public string body { get; set; }
        public string preview { get; set; }
        public string sessionId { get; set; }
        public string allowLabel { get; set; }
        public string rejectLabel { get; set; }
        public bool canDecide { get; set; }
        public bool urgent { get; set; }
        public bool force { get; set; }
    }

    internal sealed class TrayCmdPayload { public string action { get; set; } }
    internal sealed class TrayDismissPayload { public string requestId { get; set; } }

    // Minimalist neutral design palette
    internal sealed class NeutralPalette
    {
        public readonly bool Dark;
        public readonly Color Canvas;
        public readonly Color Surface;
        public readonly Color Border;
        public readonly Color Separator;
        public readonly Color HoverBg;
        public readonly Color TextPrimary;
        public readonly Color TextSecondary;
        public readonly Color TextMuted;
        public readonly Color DangerFg;

        public NeutralPalette(bool dark)
        {
            Dark = dark;
            if (dark)
            {
                Canvas = Color.FromArgb(21, 21, 23);            // #151517 (matches DSH dark boot-theme exact hex)
                Surface = Color.FromArgb(26, 26, 30);           // #1A1A1E
                Border = Color.FromArgb(46, 46, 54);            // #2E2E36 (subtle DWM rounded edge)
                Separator = Color.FromArgb(42, 42, 48);         // #2A2A30
                HoverBg = Color.FromArgb(39, 39, 45);           // #27272D
                TextPrimary = Color.FromArgb(244, 244, 246);    // #F4F4F6
                TextSecondary = Color.FromArgb(168, 168, 180);  // #A8A8B4
                TextMuted = Color.FromArgb(142, 142, 154);      // #8E8E9A (>=4.9:1 on #1A1A1E)
                DangerFg = Color.FromArgb(248, 113, 113);
            }
            else
            {
                Canvas = Color.FromArgb(255, 255, 255);         // #FFFFFF
                Surface = Color.FromArgb(255, 255, 255);        // #FFFFFF (clean white)
                Border = Color.FromArgb(226, 226, 232);         // #E2E2E8
                Separator = Color.FromArgb(238, 238, 242);      // #EEEEF2
                HoverBg = Color.FromArgb(243, 243, 245);        // #F3F3F5
                TextPrimary = Color.FromArgb(20, 20, 23);       // #141417
                TextSecondary = Color.FromArgb(92, 92, 102);    // #5C5C66
                TextMuted = Color.FromArgb(106, 106, 118);      // #6A6A76 (>=5.0:1 on #FFFFFF)
                DangerFg = Color.FromArgb(220, 38, 38);
            }
        }
    }
}
