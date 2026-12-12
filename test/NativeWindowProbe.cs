using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;

namespace DshWebDesk
{
    // Runs on a WinForms message loop with a disposable browser profile and no tray registration.
    internal static class NativeWindowProbe
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static async Task Until(Func<bool> ready, string message)
        {
            var watch = Stopwatch.StartNew();
            while (!ready())
            {
                Check(watch.ElapsedMilliseconds < 20000, message);
                await Task.Delay(50);
            }
        }

        private static int[] Sample(string stage, WebView2 view)
        {
            var ids = view == null ? new int[0] :
                view.CoreWebView2.Environment.GetProcessInfos().Select(info => info.ProcessId).Distinct().ToArray();
            long browserBytes = 0;
            foreach (int id in ids)
            {
                using (var process = Process.GetProcessById(id)) browserBytes += process.PrivateMemorySize64;
            }
            using (var host = Process.GetCurrentProcess())
                Console.WriteLine("{0}  WebView2 processes={1} privateMiB={2:F1}  window host privateMiB={3:F1}",
                    stage, ids.Length, browserBytes / 1048576.0, host.PrivateMemorySize64 / 1048576.0);
            return ids;
        }

        private static bool HasExited(int id)
        {
            try { using (var p = Process.GetProcessById(id)) return p.HasExited; }
            catch (ArgumentException) { return true; }
        }

        // Exercise the WinForms hit test without sending input to the user's desktop.
        private static void ClickTask(MainWebWindow window, int cycle)
        {
            var items = new List<TrayPopupItem> { new TrayPopupItem { Kind = "action", Label = "Main" } };
            using (var popup = new WebDeskTrayPopup(items, false, 1f))
            {
                int hits = 0;
                var rows = new List<TrayTaskRow>();
                for (int i = 0; i < 5; i++)
                    rows.Add(new TrayTaskRow { Title = "row-" + i, Category = "test", Waiting = true,
                        SessionId = i == 0 ? "webdesk-fixture-1" : i == 4 ? "webdesk-fixture-2" : "" });
                popup.SetTasks(rows, row => { hits++; window.SelectSession(row.SessionId); });
                var mouse = typeof(WebDeskTrayPopup).GetMethod("OnMouseClick",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Action<TrayPopupItem> click = item => mouse.Invoke(popup, new object[] {
                    new MouseEventArgs(MouseButtons.Left, 1, item.Bounds.Left + 2, item.Bounds.Top + 2, 0) });
                Check(items.Count(i => i.IsTask && i.Kind == "action" && !i.KeepOpen) == 4, "Incorrect page size");
                click(items.Single(i => i.Label == "row-1"));
                Check(hits == 0 && !popup.IsDisposed, "Job without an owner was actionable");
                if (cycle == 1)
                {
                    click(items.Single(i => i.KeepOpen));
                    Check(hits == 0 && !popup.IsDisposed, "Changing page should keep the popup open");
                }
                click(items.Single(i => i.Label == (cycle == 0 ? "row-0" : "row-4")));
                Check(hits == 1, "Expected exactly one task click");
            }
        }

        private static void CheckOverlay(string home)
        {
            var runtime = Directory.CreateDirectory(Path.Combine(home, "dsh-webdesk")).FullName;
            var profile = Directory.CreateDirectory(Path.Combine(home, "profiles", "web")).FullName;
            var path = Path.Combine(profile, "cordis.patch.yml");
            var tools = Directory.CreateDirectory(Path.Combine(home, "dsh-windows-mcp", "toolchain", "0.9.1")).FullName;
            var exe = Path.Combine(tools, "windows-mcp.exe");
            File.WriteAllText(exe, "");
            File.WriteAllText(Path.Combine(runtime, "DshMcpRelay.exe"), "");
            var row = "# >>> dsh-windows-mcp: fixture\n- id: windows-mcp-bridge\n  disabled: false\n  config:\n" +
                "    serverName: windows\n    transport: stdio\n    command: '" + exe + "'\n" +
                "    args: [ serve, --exclude-tools, \"App,FileSystem\" ]\n" +
                "    env:\n      {\n        ANONYMIZED_TELEMETRY: \"false\"\n      }\n# <<< dsh-windows-mcp <<<\n";
            File.WriteAllText(path, row);
            var patch = File.ReadAllText(McpOverlay.Create(runtime, "web"));
            Check(patch.Contains("DshMcpRelay.exe") && patch.Contains("App,FileSystem") &&
                File.ReadAllText(path) == row, "Overlay mutated the profile or lost exclusions");
            foreach (var other in new[] { row + row, row.Replace("disabled: false", "disabled: true"),
                row.Replace("ANONYMIZED_TELEMETRY", "CUSTOM"), row.Replace("env:", "env: { custom: true }"),
                row.Replace("args: [ serve", "args: [ custom"), row.Replace(">>> dsh-windows-mcp:", "user") })
            {
                File.WriteAllText(path, other);
                Check(McpOverlay.Create(runtime, "web") == null, "Nonstandard config must stay untouched");
            }
        }

        private static async Task Exercise(string dataDir, Uri service, bool fixture)
        {
            if (fixture) CheckOverlay(dataDir + ".overlay");
            var budget = new RestartBudget();
            var now = DateTime.UtcNow;
            Check(budget.NextDelay(now) == 2 && budget.NextDelay(now) == 5 &&
                budget.NextDelay(now) == 15 && budget.NextDelay(now) == 0, "Unbounded backend recovery");
            Check(budget.NextDelay(now.AddMinutes(5)) == 2, "Recovery budget did not renew");
            using (var host = Process.GetCurrentProcess())
            {
                var duplicates = new[] { host.Id, host.Id };
                var sample = MemorySample.Read(host.Id, host.Id, duplicates, duplicates);
                Check(sample.Total == sample.Shell && sample.Total > 0 && !sample.Incomplete,
                    "A repeated PID inflated the memory total");
                Check(MemorySample.Read(host.Id, 0, null, duplicates).Incomplete, "Missing job scope went unnoticed");
                using (var job = new ProcessJob())
                    Check(job.GetProcessIds().Length == 0, "New job scope should be empty");
            }
            Check(TrayDecisionReply.Read("{\"ok\":true,\"resolved\":true,\"decision\":\"allow\"}", "allow"),
                "Matching confirmation was rejected");
            Check(!TrayDecisionReply.Read("{\"ok\":true,\"resolved\":false,\"reason\":\"already-settled\"}", "allow"),
                "A late click must not report success");
            foreach (var reply in new[] { "{}", "{\"ok\":true}", "{\"ok\":true,\"resolved\":true,\"decision\":\"reject\"}" })
            {
                try
                {
                    TrayDecisionReply.Read(reply, "allow");
                    throw new InvalidOperationException("Accepted a missing or mismatched receipt");
                }
                catch (System.IO.InvalidDataException) { }
            }
            Uri url;
            Check(TraySettings.TryGetAnnouncedUrl("dsh web: " + service.AbsoluteUri, service.Host, service.Port, out url),
                "Expected the service readiness announcement");
            Check(!TraySettings.TryGetAnnouncedUrl("opening " + service.AbsoluteUri, service.Host, service.Port, out url),
                "An ordinary log line must not signal readiness");
            Check(!TraySettings.IsSameWebOrigin(service, new UriBuilder(service) { Port = service.Port == 4000 ? 4001 : 4000 }.Uri.AbsoluteUri),
                "Ports must identify distinct origins");
            Check(TraySettings.GetInstanceKey(dataDir, "a.b") != TraySettings.GetInstanceKey(dataDir, "a_b"),
                "Distinct profiles need distinct instance keys");

            Check(TraySettings.GetInstanceKey(System.IO.Path.Combine(dataDir, "dsh-webdesk"), "custom") ==
                TraySettings.GetInstanceKey(System.IO.Path.Combine(dataDir, "dsh-desk"), "custom"),
                "Renaming must preserve a custom profile's browser data and notification key");

            string target = service.AbsoluteUri;
            for (int cycle = 0; cycle < 2; cycle++)
            {
                bool releaseOnClose = cycle == 1;
                var iconPath = Environment.GetEnvironmentVariable("DSH_WEBDESK_PROBE_ICON");
                using (var icon = NativeUi.LoadManagedIcon(iconPath, 32))
                using (var window = new MainWebWindow(icon, iconPath, null, dataDir, () => releaseOnClose,
                    () => false, Console.Error.WriteLine))
                {
                    window.ShowInTaskbar = false;
                    window.Opacity = 0;
                    window.Show();
                    const int WM_GETICON = 0x007F;
                    Check(icon != null && SendMessage(window.Handle, WM_GETICON, IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero &&
                        SendMessage(window.Handle, WM_GETICON, (IntPtr)1, IntPtr.Zero) != IntPtr.Zero,
                        "Expected both small and large window icons");
                    window.NavigateTo(service, target);
                    bool select = fixture || System.IO.Path.GetFileName(dataDir) == "real-user-data";
                    if (select && cycle == 0) ClickTask(window, cycle);
                    await Until(() => window.CurrentPageUrl != null, "The app page did not load");
                    var view = window.Controls.OfType<WebView2>().Single();
                    var core = view.CoreWebView2;
                    if (select)
                    {
                        if (cycle == 1) ClickTask(window, cycle);
                        var desired = cycle == 0 ? "webdesk-fixture-1" : "webdesk-fixture-2";
                        bool selected = false;
                        for (int attempt = 0; attempt < 100 && !selected; attempt++) {
                            selected = await core.ExecuteScriptAsync("window.webdeskTestSelected === '" + desired + "'") == "true";
                            if (!selected) await Task.Delay(120);
                        }
                        Check(selected, "Workspace did not select the requested session");
                        if (!fixture)
                            Check(await core.ExecuteScriptAsync(
                                "Array.from(document.querySelectorAll('link[rel~=icon]')).some(i=>i.type==='image/png' && i.href.endsWith('/dsh-webdesk/api/icon.png'))")
                                == "true", "Missing browser pixel icon");
                        Console.WriteLine("Selected session via " + (fixture ? "WebView2 fixture" : "DSH uiWorkspace"));
                    }
                    if (cycle == 0)
                    {
                        if (fixture) await core.ExecuteScriptAsync(
                            "history.replaceState({}, '', '#session'); localStorage.setItem('draft', 'draft text'); window.warmMarker = 1;");
                        await Task.Delay(fixture ? 300 : 3000);
                        if (!fixture) Check(await core.ExecuteScriptAsync(
                            "document.querySelectorAll('button,[role=button]').length > 0 && document.body.innerText.trim().length > 0") == "true",
                            "Expected an interactive DSH page before sampling");
                        target = window.CurrentPageUrl;
                        Sample("open", view);
                        window.Close();
                        Check(!window.Visible && !window.IsDisposed, "Warm close must keep the window");
                        if (fixture) await Until(() => core.IsSuspended, "The hidden test page did not suspend");
                        else await Task.Delay(1000); // Live pages may decline suspension.
                        Sample("hidden", view);
                        window.Show();
                        await Until(() => !core.IsSuspended, "Showing the window must resume the renderer");
                        if (fixture) Check(await core.ExecuteScriptAsync("window.warmMarker") == "1", "Warm resume reloaded the page");
                    }
                    else if (fixture)
                    {
                        Check(window.CurrentPageUrl.EndsWith("#session", StringComparison.Ordinal), "Session route was lost");
                        Check(await core.ExecuteScriptAsync("localStorage.getItem('draft')") == "\"draft text\"",
                            "Browser storage was lost across hibernation");
                    }

                    var ids = Sample(cycle == 0 ? "before hibernate" : "reopened", view);
                    var exited = new TaskCompletionSource<bool>();
                    core.Environment.BrowserProcessExited += (s, e) => exited.TrySetResult(true);
                    if (cycle == 0) window.ForceClose();
                    else window.Close();
                    Check(window.IsDisposed, "Releasing the window must dispose its controls");
                    await Until(() => exited.Task.IsCompleted && ids.All(HasExited), "WebView2 processes did not exit");
                    Sample("released", null);
                }
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            int result = 1;
            Application.EnableVisualStyles();
            using (var dispatcher = new Control())
            {
                dispatcher.CreateControl();
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try
                    {
                        var service = new Uri(Environment.GetEnvironmentVariable("DSH_WEBDESK_PROBE_URL"));
                        await Exercise(args[0], service, args.Length == 1);
                        result = 0;
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex); }
                    finally { Application.ExitThread(); }
                }));
                Application.Run();
            }
            return result;
        }
    }
}
