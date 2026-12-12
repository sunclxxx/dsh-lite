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

        private static async Task CheckTrayControls()
        {
            var config = new TraySettings();
            config.ApplyDictionary(new Dictionary<string, object> {
                { "trayPlugins", new object[] {
                    new Dictionary<string, object> { { "id", "fixture-b" }, { "label", "Tool B" },
                        { "glyph", new object[] { new object[] { -3, -3, 3, 3 } } } },
                    new Dictionary<string, object> { { "id", "fixture-b" } }, "other",
                    new Dictionary<string, object> { { "id", "fixture-a" }, { "label", "Tool A" } }
                } }
            });
            Check(config.TrayGlyphs["fixture-b"][0][0] == -3 && config.TrayControlLabels["fixture-b"] == "Tool B", "Control metadata lost");
            Check(config.trayPlugins.SequenceEqual(new[] { "fixture-b", "fixture-a" }), "Incorrect pin order");
            foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f })
            {
                var items = WebDeskTrayPopup.CreateMenu(false, true, true, null, null, null, null, null, null);
                using (var popup = new WebDeskTrayPopup(items, false, scale))
                {
                    var rows = config.trayPlugins.Select(id => new TrayPluginRow(id, config.TrayControlLabels[id], true) { Enabled = true }).ToArray();
                    int emptyHeight = popup.Height;
                    string changed = "", opened = "";
                    int reads = 0;
                    popup.SetPlugins(rows.Take(1), row => {}, id => {});
                    int onePluginHeight = popup.Height;
                    popup.SetPlugins(new TrayPluginRow[0], row => {}, id => {});
                    Check(popup.Height == emptyHeight && !items.Any(i => i.IconKind == "plugins"), "Hidden plugins left a gap");
                    popup.SetPlugins(rows, row => changed = row.Id, id => opened = id, () => reads++);
                    var entry = items.Single(i => i.IconKind == "plugins");
                    var actions = items.Where(i => i.Kind == "action").ToArray();
                    Check(actions.Length == 7 && actions.All(i => i.Plugin == null && i.Bounds.Width == popup.Width) &&
                        actions.Select(i => i.Bounds.Y).Distinct().Count() == 7, "Expected one plugin entry and six full rows");
                    Check(popup.Height == onePluginHeight && popup.PluginMenu == null && reads == 0, "Eager plugin menu");
                    int idleHeight = popup.Height;
                    popup.SetTasks(new List<TrayTaskRow> { new TrayTaskRow { SessionId = "test" } }, row => { });
                    Check(popup.Height > idleHeight && idleHeight > emptyHeight, "Missing task or plugin rows");
                    foreach (var item in items)
                    {
                        Check(popup.ClientRectangle.Contains(item.Bounds), "Clipped menu item");
                        Check(!items.Any(i => i != item && i.Bounds.IntersectsWith(item.Bounds)), "Overlapping hit targets");
                    }
                    popup.SetTasks(new List<TrayTaskRow>(), row => { });
                    Check(popup.Height == idleHeight, "Task area left a gap");
                    var mouse = typeof(WebDeskTrayPopup).GetMethod("OnMouseClick",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var move = typeof(WebDeskTrayPopup).GetMethod("OnMouseMove",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var leave = typeof(WebDeskTrayPopup).GetMethod("OnMouseLeave",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var keyDown = typeof(WebDeskTrayPopup).GetMethod("OnKeyDown",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    Action<Keys> key = code => keyDown.Invoke(popup, new object[] { new KeyEventArgs(code) });
                    Action<WebDeskTrayPopup, int> hover = (target, y) => move.Invoke(target, new object[] {
                        new MouseEventArgs(MouseButtons.None, 0, 10, y, 0) });
                    hover(popup, entry.Bounds.Top + 8);
                    await Until(() => popup.PluginMenu != null, "Hover failed to open plugin menu");
                    var menu = popup.PluginMenu;
                    Check(reads == 1 && menu.Items.Count() == 4 && popup.Height == idleHeight, "Bad plugin menu layout");
                    var screen = new System.Drawing.Rectangle(-1920, -100, 1920, 1080);
                    popup.Location = new System.Drawing.Point(screen.Right - popup.Width - 5, screen.Bottom - popup.Height);
                    popup.PositionPlugins(screen);
                    Check(menu.Right <= popup.Left && screen.Contains(menu.Bounds), "Clipped left flyout");
                    popup.Left = screen.Left + 5;
                    popup.PositionPlugins(screen);
                    Check(menu.Left >= popup.Right && screen.Contains(menu.Bounds), "Clipped right flyout");
                    if (scale == 1f)
                    {
                        // Cross a different menu row on the diagonal, then enter the flyout.
                        hover(popup, actions[1].Bounds.Top + 5);
                        leave.Invoke(popup, new object[] { EventArgs.Empty });
                        await Task.Delay(60);
                        hover(menu, 8);
                        await Task.Delay(340);
                        Check(popup.PluginMenu == menu && reads == 1, "Flyout closed during pointer transfer");
                        leave.Invoke(menu, new object[] { EventArgs.Empty });
                        await Until(() => popup.PluginMenu == null, "Pointer leave kept the flyout open");
                        Check(menu.IsDisposed && !popup.IsDisposed, "Dismissal leaked a window or closed the root");
                        key(Keys.Down);
                        key(Keys.Right);
                        Check(popup.PluginMenu != null, "Right did not expand");
                        key(Keys.Escape);
                        Check(popup.PluginMenu == null && !popup.IsDisposed, "Escape did not return to the root");
                        key(Keys.Enter);
                        menu = popup.PluginMenu;
                        Check(menu != null && reads == 3, "Reopening did not refresh plugins");
                    }
                    foreach (var item in menu.Items)
                        Check(menu.ClientRectangle.Contains(item.Bounds) &&
                            !menu.Items.Any(i => i != item && i.Bounds.IntersectsWith(item.Bounds)), "Bad flyout hit targets");
                    var gear = menu.Items.First(i => i.Gear);
                    Action<int> click = x => mouse.Invoke(menu, new object[] {
                        new MouseEventArgs(MouseButtons.Left, 1, x, gear.Bounds.Top + gear.Bounds.Height / 2, 0) });
                    rows[0].Missing = true;
                    rows[0].Enabled = null;
                    click(gear.Bounds.Left);
                    click(gear.Bounds.Left - 1);
                    Check(changed == "" && opened == "", "Missing plugin was actionable");
                    rows[0].Missing = false;
                    rows[0].Enabled = false;
                    click(gear.Bounds.Left - 1);
                    Check(changed == "fixture-b" && opened == "" && !popup.IsDisposed, "Switch hit the gear");
                    hover(menu, gear.Bounds.Top + 3);
                    key(Keys.Down);
                    key(Keys.Space);
                    Check(changed == "fixture-a" && opened == "", "Down did not reach the next plugin");
                    changed = "";
                    if (scale == 1f)
                    {
                        key(Keys.Up);
                        key(Keys.Right);
                        key(Keys.Enter);
                    }
                    else click(gear.Bounds.Left);
                    Check(opened == "fixture-b" && changed == "", "Gear toggled the switch");
                    Check(menu.IsDisposed && popup.IsDisposed, "Gear did not close both menus");
                }
            }
            var pin = new Dictionary<string, object> { { "page", "tab:foo" }, { "label", "My plugin" } };
            config.ApplyDictionary(new Dictionary<string, object> {
                { "trayPlugins", new object[] { pin, pin, new Dictionary<string, object> { { "page", "https://example.org" } } } }
            });
            Check(config.TrayGlyphs.Count == 0 && config.TrayControlLabels.Count == 0, "Stale controls after unpinning");
            Check(config.trayPlugins.SequenceEqual(new[] { "tab:foo" }) &&
                config.TrayPageLabels["tab:foo"] == "My plugin", "Invalid page pin");
            var many = Enumerable.Range(1, 9).Select(i => new TrayPluginRow("tab:" + i, "Plugin " + i));
            using (var popup = new WebDeskTrayPopup(
                WebDeskTrayPopup.CreateMenu(true, true, false, null, null, null, null, null, null), true, 1f))
            {
                string opened = "";
                popup.SetPlugins(many, row => { throw new Exception("Unexpected switch"); }, id => opened = id);
                popup.OpenPlugins(true);
                var menu = popup.PluginMenu;
                var next = menu.Items.Single(item => item.Plugin == null);
                Check(next.KeepOpen && menu.Items.Count(i => i.Gear) == 8, "Missing plugin pagination");
                next.OnClick();
                var page = menu.Items.Single(item => item.Plugin != null && !item.Gear);
                Check(page.CanClick && !page.Plugin.HasSwitch && !page.KeepOpen && page.Label == "Plugin 9", "Invalid page row");
                page.OnClick();
                Check(opened == "tab:9", "Page row did not open the plugin");
                opened = "";
                menu.Items.Single(i => i.Gear).OnClick();
                Check(opened == "tab:9", "Page gear did not open the plugin");
            }
            // Exercise actual owned HWNDs with no visible windows or cursor movement.
            var main = WebDeskTrayPopup.CreateMenu(true, true, false, null, null, null, null, null, null);
            using (var popup = new WebDeskTrayPopup(main, true, 1f))
            {
                popup.Opacity = 0;
                var work = Screen.PrimaryScreen.WorkingArea;
                popup.Location = new System.Drawing.Point(work.Left + 20, work.Top + 90);
                popup.SetPlugins(new[] { new TrayPluginRow("fixture-b", "Tool B", true) { Enabled = true } },
                    row => {}, id => {}, () => popup.PluginMenu.Opacity = 0);
                popup.Show();
                popup.OpenPlugins(false);
                var menu = popup.PluginMenu;
                Check(menu != null && menu.Visible && menu.Owner == popup && popup.Visible, "Flyout lost the root");
                Check(SendMessage(menu.Handle, 0x0021, popup.Handle, new IntPtr(1)).ToInt32() == 3,
                    "A flyout click would deactivate the main menu");
                int y = menu.Top;
                popup.SetTasks(new List<TrayTaskRow> { new TrayTaskRow { SessionId = "test" } }, row => { });
                Check(popup.PluginMenu == menu && menu.Visible && menu.Top == y, "Task updates displaced the flyout");
                popup.Close();
                Check(menu.IsDisposed, "Closing the root left a flyout behind");
            }
            Console.WriteLine("Verified tray plugin controls at 100%, 125%, 150% and 200%");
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

        private static async Task CheckPluginWindow(string dataDir, Uri service, string id, bool shared = false)
        {
            var iconPath = Environment.GetEnvironmentVariable("DSH_WEBDESK_PROBE_ICON");
            using (var icon = NativeUi.LoadManagedIcon(iconPath, 32))
            using (var window = new MainWebWindow(icon, iconPath, null, dataDir, () => true,
                () => false, Console.Error.WriteLine, pluginPageId: id))
            {
                window.ShowInTaskbar = false;
                window.Opacity = 0;
                window.Show();
                window.NavigateTo(service, service.AbsoluteUri);
                await Until(() => window.CurrentPageUrl != null, "Settings view did not load");
                var view = window.Controls.OfType<WebView2>().Single();
                var core = view.CoreWebView2;
                bool opened = false;
                for (int i = 0; i < 60 && !opened; i++)
                {
                    opened = view.Visible && await core.ExecuteScriptAsync(
                        "!!document.getElementById('test-" + id + "') && !document.querySelector('[data-slot=sidebar],[data-slot=main],[data-modal=settings]')") == "true";
                    if (!opened) await Task.Delay(125);
                }
                Check(opened, "Missing standalone plugin page " + id);
                Console.WriteLine("Opened standalone plugin " + id);
                var pids = window.BrowserPids();
                await core.ExecuteScriptAsync("document.getElementById('test-" + id + "').click()");
                await Until(() => window.IsDisposed && (shared || pids.All(HasExited)), "Settings browser was not released");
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

            if (!fixture && Path.GetFileName(dataDir) == "real-user-data")
            {
                foreach (string id in new[] { "fixture-a", "fixture-b", "section:fixture-third" })
                    await CheckPluginWindow(dataDir, service, id);
            }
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
                        if (!fixture && cycle == 0)
                        {
                            await CheckPluginWindow(dataDir, service, "tab:fixture-tab", true);
                            Check(await core.ExecuteScriptAsync(
                                "window.webdeskTestSelected === '" + desired + "' && !window.__webdeskPluginPage && " +
                                "localStorage.getItem('test-page') === 'tab:fixture-tab' && !document.querySelector('[data-webdesk-page],[data-modal=settings]')")
                                == "true", "Plugin tab disturbed the original session or lost shared storage");
                        }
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
                        await CheckTrayControls();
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
