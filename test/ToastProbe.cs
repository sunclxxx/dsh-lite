using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.UI.Notifications;

namespace DshWebDesk
{
    // Compiled only by the opt-in Windows acceptance test, never included in the shipped binary.
    internal sealed partial class TrayAppContext
    {
        internal bool ProbeReady { get { return _isReady; } }
        internal int ProbePending { get { return WaitingCount; } }
        internal int ProbeRows { get { return _tasks.Count(row => row.Waiting && row.SessionId.StartsWith("WD-")); } }
        internal int ProbeTurns { get { return _activeTurns; } }
        internal bool ProbeMemory { get { return _memory != null && _memory.Shell > 0 && _memory.Service > 0; } }
        internal void EndProbe() { ExitApplication(); }
    }

    internal static class ToastProbe
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 3 && args[2] == "activate")
            {
                try { return Deliver(args[0], args[1]); }
                catch (Exception ex) { return ex.HResult; }
            }
            if (args.Length != 3 || (args[2] != "manual" && args[2] != "callback")) return 2;
            var runtime = Path.GetFullPath(args[0]);
            var settings = new TraySettings { profile = "webdesk-test", port = int.Parse(args[1]), notifySound = false };
            var key = TraySettings.GetInstanceKey(runtime, settings.profile);
            var clsid = new Guid(key);
            var app = "DeepSeekHarness.Desk." + key;
            var regApp = @"Software\Classes\AppUserModelId\" + app;
            var regId = @"Software\Classes\CLSID\" + clsid.ToString("B").ToUpperInvariant();
            if (Registry.CurrentUser.OpenSubKey(regApp) != null || Registry.CurrentUser.OpenSubKey(regId) != null) return 3;
            Application.EnableVisualStyles();
            var clock = Stopwatch.StartNew();
            int result = 1;
            bool both = false, single = false;
            Process dispatcher = null;
            string last = "";
            try
            {
                using (var open = new AutoResetEvent(false))
                using (var stop = new AutoResetEvent(false))
                using (var release = new AutoResetEvent(false))
                using (var tray = new TrayAppContext(settings, runtime, true, open, stop, release, settings.port))
                using (var timer = new System.Windows.Forms.Timer { Interval = 250 })
                {
                    timer.Tick += (s, e) =>
                    {
                        try
                        {
                            if (clock.Elapsed.TotalSeconds > (args[2] == "manual" ? 100 : 24))
                                throw new TimeoutException("No complete pair of confirmed decisions.");
                            if (dispatcher != null)
                            {
                                if (!dispatcher.HasExited) return;
                                if (dispatcher.ExitCode != 0) throw new Exception("COM process exited " + dispatcher.ExitCode);
                                Console.WriteLine(single ? "COM WD-A allow" : "COM WD-B reject");
                                dispatcher.Dispose();
                                dispatcher = null;
                            }
                            if (!tray.ProbeReady) return;
                            if (last == "") Console.WriteLine("CONNECTED");
                            var entries = ToastNotificationManager.History.GetHistory(app)
                                .Where(row => row.Group == "dsh-webdesk").ToArray();
                            string state = string.Format("history={0} pending={1} turns={2} memory={3}",
                                entries.Length, tray.ProbePending, tray.ProbeTurns, tray.ProbeMemory);
                            if (last != state) { Console.WriteLine(state); last = state; }
                            Console.Out.Flush();
                            if (tray.ProbeRows != tray.ProbePending) return;
                            if (!both && entries.Length == 2 && tray.ProbePending == 2 && tray.ProbeTurns == 2)
                            {
                                if (entries[0].Tag == entries[1].Tag) throw new Exception("Duplicate Windows tag");
                                both = true;
                                if (args[2] == "callback") dispatcher = Dispatch(runtime, "WD-B");
                            }
                            else if (both && !single && entries.Length == 1 && tray.ProbePending == 1 && tray.ProbeTurns == 1)
                            {
                                single = true;
                                if (args[2] == "callback") dispatcher = Dispatch(runtime, "WD-A");
                            }
                            else if (single && entries.Length == 0 && tray.ProbePending == 0 && tray.ProbeTurns == 0 && tray.ProbeMemory)
                            {
                                result = 0;
                                timer.Stop();
                                tray.EndProbe();
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.Error.WriteLine(ex);
                            timer.Stop();
                            tray.EndProbe();
                        }
                    };
                    timer.Start();
                    Application.Run(tray);
                }
            }
            finally
            {
                if (dispatcher != null) dispatcher.Dispose();
                // These two registrations were absent before this isolated test.
                Registry.CurrentUser.DeleteSubKey(regApp, false);
                Registry.CurrentUser.DeleteSubKey(regId + @"\LocalServer32", false);
                Registry.CurrentUser.DeleteSubKey(regId, false);
            }
            return result;
        }

        // Integration mode tests the COM contract directly with the data returned by Windows.
        // It is distinct from manual mode, which waits for physical notification button clicks.
        private static Process Dispatch(string runtime, string marker)
        {
            return Process.Start(new ProcessStartInfo(Application.ExecutablePath,
                "\"" + runtime + "\" " + marker + " activate") { UseShellExecute = false, CreateNoWindow = true });
        }

        private static int Deliver(string runtime, string marker)
        {
            if (marker != "WD-A" && marker != "WD-B") return 4;
            string choice = marker == "WD-A" ? "allow" : "reject";
            var key = TraySettings.GetInstanceKey(Path.GetFullPath(runtime), "webdesk-test");
            var clsid = new Guid(key);
            var app = "DeepSeekHarness.Desk." + key;
            string server = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Classes\CLSID\" +
                clsid.ToString("B") + @"\LocalServer32", "", null) as string;
            if (server != "\"" + Application.ExecutablePath + "\" --toast-activated --profile webdesk-test") return 5;
            var toast = ToastNotificationManager.History.GetHistory(app)
                .Single(item => item.Group == "dsh-webdesk" && item.Content.GetXml().Contains(marker));
            var icon = Path.Combine(runtime, "app-256.png");
            var registered = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Classes\AppUserModelId\" + app, "IconUri", null);
            var logo = toast.Content.GetElementsByTagName("image").Single();
            if (!object.Equals(registered, icon) || logo.Attributes.GetNamedItem("src").NodeValue.ToString() != new Uri(icon).AbsoluteUri)
                throw new Exception("Windows notification and app icon disagree");
            string launch = toast.Content.DocumentElement.GetAttribute("launch");
            if (launch != "action=open&sessionId=" + marker) throw new Exception("Wrong notification session");
            var actions = toast.Content.GetElementsByTagName("action");
            var args = actions.Select(a => a.Attributes.GetNamedItem("arguments").NodeValue.ToString())
                .Single(a => a.StartsWith("action=" + choice + "&requestId=", StringComparison.Ordinal));
            var callback = (INotificationActivationCallback)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid));
            if (callback.Activate(app, args, new NOTIFICATION_USER_INPUT_DATA[0], 0) != 0)
                throw new Exception("Activation rejected");
            return 0;
        }
    }
}
