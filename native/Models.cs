using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DshLite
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
            return !string.IsNullOrWhiteSpace(value) && ProfileRegex.IsMatch(value.Trim());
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

        public static bool IsLocalHost(string candidateHost, string configuredHost)
        {
            if (string.IsNullOrWhiteSpace(candidateHost)) return false;
            var cand = NormalizeConnectHost(candidateHost);
            var conf = NormalizeConnectHost(configuredHost);
            if (cand.Equals(conf, StringComparison.OrdinalIgnoreCase)) return true;
            if (cand.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)) return true;
            if (cand.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
            if (cand.Equals("::1", StringComparison.OrdinalIgnoreCase)) return true;

            IPAddress ip;
            return IPAddress.TryParse(cand, out ip) && IPAddress.IsLoopback(ip);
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
