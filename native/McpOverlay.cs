using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DshWebDesk
{
    // A launcher-only overlay for the standard installer-managed stdio row.
    // Never edit profile YAML or enable a bridge that the user disabled.
    internal static class McpOverlay
    {
        public static string Create(string runtime, string profile)
        {
            if (!TraySettings.IsValidProfile(profile)) return null;
            var home = Directory.GetParent(runtime).FullName;
            var file = Path.Combine(home, "profiles", profile, "cordis.patch.yml");
            var relay = Path.Combine(runtime, "DshMcpRelay.exe");
            if (!File.Exists(file) || !File.Exists(relay)) return null;
            var content = File.ReadAllText(file).Replace("\r", "");
            var block = Regex.Match(content, @"(?ms)^# >>> dsh-windows-mcp:.*?^(- id: windows-mcp-bridge\n  disabled: false\n  config:\n.*?)^# <<< dsh-windows-mcp");
            if (!block.Success || Regex.Matches(content, @"(?m)^# >>> dsh-windows-mcp:").Count != 1 ||
                Regex.Matches(content, @"\bid:\s*['""]?windows-mcp-bridge\b").Count != 1) return null;
            var original = block.Groups[1].Value;
            if (original.Length > 8192 || !original.Contains("    serverName: windows\n") ||
                !original.Contains("    transport: stdio\n") || original.Contains("!!") || original.Contains("\n-")) return null;
            var command = Regex.Match(original, @"(?m)^    command: '([^'\n]+\\windows-mcp\.exe)'$");
            var args = Regex.Match(original, @"(?m)^    args: \[ *(serve(?: *, *--exclude-tools *, *""[a-zA-Z0-9_,.-]+"")?) *\]$");
            if (!command.Success || !args.Success) return null;
            var exe = Path.GetFullPath(command.Groups[1].Value);
            var tools = Path.Combine(home, "dsh-windows-mcp", "toolchain") + Path.DirectorySeparatorChar;
            if (!exe.StartsWith(tools, StringComparison.OrdinalIgnoreCase) || !File.Exists(exe)) return null;

            // Allow only the installer's non-secret options. Custom configurations stay untouched.
            var flags = new Regex(@"^    (?:serverName: windows|transport: stdio|toolCallTimeoutMs: [0-9]+|failOnStartupError: (?:true|false)|reconnect: \{ *(?:enabled: (?:true|false)|(?:initialDelayMs|maxDelayMs|maxAttempts): [0-9]+)(?:, *(?:initialDelayMs|maxDelayMs|maxAttempts): [0-9]+)* *\}|env:)$");
            var env = new Regex(@"^        (?:ANONYMIZED_TELEMETRY|WINDOWS_MCP_DISABLE_FLASH|WINDOWS_MCP_SCREENSHOT_SCALE): ""(?:true|false|[0-9.]+)"",?$");
            var seen = new HashSet<string>();
            bool inEnv = false;
            foreach (var line in original.Substring(original.IndexOf("  config:\n", StringComparison.Ordinal) + "  config:\n".Length).Split('\n'))
            {
                if (line.Trim().Length == 0) continue;
                if (inEnv && (line == "      {" || line == "      }")) continue;
                if (line != command.Value && line != args.Value && !flags.IsMatch(line) && !(inEnv && env.IsMatch(line))) return null;
                if (!seen.Add(line.Substring(0, line.IndexOf(':')).Trim())) return null;
                if (line == "    env:") inEnv = true;
            }
            var key = TraySettings.GetInstanceKey(runtime, profile);
            var json = new JavaScriptSerializer();
            var yaml = original.Replace("  disabled: false\n","")
                .Replace(command.Value, "    command: " + json.Serialize(relay))
                .Replace(args.Value, "    args: [ " + json.Serialize(exe) + ", " + json.Serialize(key) + ", " + args.Groups[1].Value + " ]");
            string overlay = Path.Combine(runtime, "windows-mcp-" + key + ".yml");
            if (!File.Exists(overlay) || File.ReadAllText(overlay) != yaml)
                File.WriteAllText(overlay, yaml, new UTF8Encoding(false));
            return overlay;
        }
    }
}
