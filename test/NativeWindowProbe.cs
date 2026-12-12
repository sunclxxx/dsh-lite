using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;

namespace DshWebDesk
{
    // Runs on a WinForms message loop with a disposable browser profile and no tray registration.
    internal static class NativeWindowProbe
    {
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

        private static async Task Exercise(string dataDir, Uri service, bool fixture)
        {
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
                using (var window = new MainWebWindow(null, null, null, dataDir, () => releaseOnClose,
                    () => false, Console.Error.WriteLine))
                {
                    window.ShowInTaskbar = false;
                    window.Opacity = 0;
                    window.Show();
                    window.NavigateTo(service, target);
                    await Until(() => window.CurrentPageUrl != null, "The app page did not load");
                    var view = window.Controls.OfType<WebView2>().Single();
                    var core = view.CoreWebView2;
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
