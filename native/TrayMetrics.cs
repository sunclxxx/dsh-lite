using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Threading.Tasks;

namespace DshWebDesk
{
    internal sealed class MemorySample
    {
        public long Shell, Service, Helpers, Browser;
        public bool Incomplete;
        public long Total { get { return Shell + Service + Helpers + Browser; } }

        public static string Format(long bytes)
        {
            return bytes >= 1073741824L ? (bytes / 1073741824.0).ToString("0.00") + " GiB"
                : (bytes / 1048576.0).ToString("0") + " MiB";
        }

        // Get just the counters for our known PIDs. Framework Process.PrivateMemorySize64
        // can otherwise materialize system-wide process data for each PID on every tick.
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessMemoryCountersEx
        {
            public uint Size, PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage;
            public UIntPtr QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
            public UIntPtr PrivateUsage;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint rights, bool inheritHandle, int processId);

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool GetProcessMemoryInfo(SafeProcessHandle process, ref ProcessMemoryCountersEx counters, uint size);

        private static readonly uint CounterSize = (uint)Marshal.SizeOf(typeof(ProcessMemoryCountersEx));
        private const uint QueryLimitedInformation = 0x1000;

        public static MemorySample Read(int host, int service, int[] job, int[] browser)
        {
            var sample = new MemorySample { Incomplete = job == null || browser == null };
            var seen = new HashSet<int>();
            Func<int, long> measure = id =>
            {
                if (id <= 0 || !seen.Add(id)) return 0;
                using (var handle = OpenProcess(QueryLimitedInformation, false, id))
                {
                    var values = new ProcessMemoryCountersEx { Size = CounterSize };
                    if (!handle.IsInvalid && GetProcessMemoryInfo(handle, ref values, CounterSize))
                        return (long)values.PrivateUsage.ToUInt64();
                    // A helper can exit between enumeration and sampling.
                    if (Marshal.GetLastWin32Error() != 87 || id == host || id == service) sample.Incomplete = true;
                    return 0;
                }
            };
            sample.Shell = measure(host);
            sample.Service = measure(service);
            if (browser != null) foreach (var pid in browser) sample.Browser += measure(pid);
            if (job != null) foreach (var pid in job) sample.Helpers += measure(pid);
            return sample;
        }
    }

    internal sealed partial class TrayAppContext
    {
        private readonly System.Windows.Forms.Timer _metricsTimer = new System.Windows.Forms.Timer();
        private MemorySample _memory;
        private int _activeJobs, _waitingRequests;
        private bool _hasActivity, _partialActivity, _sampling;
        private int WaitingCount { get { return Math.Max(_pendingRequests.Count, _waitingRequests); } }

        private void StartMetrics()
        {
            _metricsTimer.Interval = 6000;
            _metricsTimer.Tick += (s, e) => SampleMemory();
            _metricsTimer.Start();
            // ServiceReady requests the first sample once we have a service PID.
        }

        // WebView2 must be queried on the UI thread. Process memory reads run off the UI thread.
        private async void SampleMemory()
        {
            if (_isExiting || _sampling) return;
            _sampling = true;
            int generation = _dshGeneration;
            try
            {
                int host;
                using (var p = Process.GetCurrentProcess()) host = p.Id;
                int service = _bridge != null ? _bridge.ServerPid : (_dshProcess == null ? 0 : _dshProcess.Id);
                int[] job = null, browser = null;
                try { job = _job == null ? new int[0] : _job.GetProcessIds(); }
                catch (Exception) { /* Mark the total as partial if the job is unavailable. */ }
                try
                {
                    var processes = new List<int>();
                    if (_mainWindow != null && !_mainWindow.IsDisposed) processes.AddRange(_mainWindow.BrowserPids());
                    if (_pluginWindow != null && !_pluginWindow.IsDisposed) processes.AddRange(_pluginWindow.BrowserPids());
                    browser = processes.ToArray(); // MemorySample de-duplicates shared WebView2 processes.
                }
                catch (Exception) { /* The browser can be restarting. */ }
                var result = await Task.Run(() => MemorySample.Read(host, service, job, browser));
                if (_isExiting || generation != _dshGeneration) return;
                _memory = result;
                RefreshMetrics();
            }
            catch (Exception) { if (!_isExiting && _memory != null) _memory.Incomplete = true; }
            finally { _sampling = false; }
        }

        private static int TakeCount(Dictionary<string, object> data, string key)
        {
            object value;
            data.TryGetValue(key, out value);
            data.Remove(key);
            return value is int ? Math.Max(0, (int)value) : 0;
        }

        private readonly List<TrayTaskRow> _tasks = new List<TrayTaskRow>();

        private void OpenTask(TrayTaskRow row)
        {
            if (!_isReady || !_tasks.Contains(row)) return;
            OpenSession(row.SessionId);
        }

        private void OpenSession(string id)
        {
            if (_isExiting) return;
            ShowOrRestoreMainWindow();
            if (!string.IsNullOrEmpty(id) && _mainWindow != null) _mainWindow.SelectSession(id);
        }

        private void ReadTasks(Dictionary<string, object> data)
        {
            object raw;
            if (!data.TryGetValue("tasks", out raw)) return;
            data.Remove("tasks");
            var rows = raw as System.Collections.IEnumerable;
            _tasks.Clear();
            if (rows != null) foreach (var obj in rows)
            {
                var entry = obj as Dictionary<string, object>;
                if (entry == null || _tasks.Count >= 100) break;
                _tasks.Add(TrayTaskRow.From(entry, _tasks.Count + 1));
            }
            if (_activePopup != null && !_activePopup.IsDisposed) _activePopup.SetTasks(_tasks, OpenTask);
        }

        private void ReadActivity(Dictionary<string, object> data)
        {
            if (!data.ContainsKey("activeTurns")) return;
            ReadTasks(data);
            _activeTurns = TakeCount(data, "activeTurns");
            _activeJobs = TakeCount(data, "activeJobs");
            _waitingRequests = TakeCount(data, "waitingRequests");
            object incomplete;
            _partialActivity = data.TryGetValue("partial", out incomplete) && true.Equals(incomplete);
            data.Remove("partial");
            _hasActivity = true;
            RefreshServiceStatus();
        }

        private void RefreshMetrics()
        {
            if (_isExiting || _trayIcon == null) return;
            var tasks = _hasActivity ? (_activeTurns + _activeJobs).ToString() + (_partialActivity ? "+" : "") : "—";
            var memory = _memory == null ? "…" : ((_memory.Incomplete || _bridge != null) ? "≥" : "") + MemorySample.Format(_memory.Total);
            var title = WaitingCount > 0 && _isReady ? "运行中" : _statusShort;
            var tip = string.Format("DSH WebDesk · {0}\n任务 {1} · 待处理 {2} · {3}", title, tasks, WaitingCount, memory);
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            if (_trayIcon.Text != tip) _trayIcon.Text = tip;
            if (_activePopup == null || _activePopup.IsDisposed) return;
            var state = _mainWindow == null || _mainWindow.IsDisposed
                ? (_pluginWindow != null && !_pluginWindow.IsDisposed ? "插件设置已打开" : "前端已休眠")
                : (_mainWindow.Visible ? "窗口已打开" : "窗口已隐藏");
            _activePopup.UpdateMetrics(_statusShort, state, _statusDotColor, tasks,
                WaitingCount, _memory, _bridge != null, _activeTurns, _activeJobs);
        }
    }
}
