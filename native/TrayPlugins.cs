using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace DshWebDesk
{
    internal sealed class TrayPluginRow
    {
        public readonly string Id;
        public readonly string Name;
        public bool? Enabled;
        public bool Busy, Missing;
        public string Status;
        public readonly bool HasSwitch;
        public float[][] Glyph;

        public TrayPluginRow(string id, string label, bool hasSwitch = false)
        {
            Id = id;
            Name = label ?? id;
            HasSwitch = hasSwitch;
        }
    }

    internal sealed partial class TrayAppContext
    {
        // Keep one operation per plugin, even across closing and reopening the popup.
        private readonly Dictionary<string, TrayPluginRow> _pluginRows = new Dictionary<string, TrayPluginRow>();

        private void LoadTrayPlugins()
        {
            if (_activePopup == null || _activePopup.IsDisposed) return;
            var rows = new List<TrayPluginRow>();
            foreach (var id in new List<string>(_pluginRows.Keys))
                if (!_settings.TrayControlLabels.ContainsKey(id)) _pluginRows.Remove(id);
            if (_isReady) foreach (var id in _settings.trayPlugins)
            {
                string label;
                if (_settings.TrayPageLabels.TryGetValue(id, out label))
                {
                    rows.Add(new TrayPluginRow(id, label));
                    continue;
                }
                TrayPluginRow row;
                if (!_settings.TrayControlLabels.TryGetValue(id, out label)) continue;
                if (!_pluginRows.TryGetValue(id, out row) || row.Name != label)
                    _pluginRows[id] = row = new TrayPluginRow(id, label, true);
                _settings.TrayGlyphs.TryGetValue(id, out row.Glyph);
                rows.Add(row);
            }
            _activePopup.SetPlugins(rows, ToggleTrayPlugin, OpenTraySettings, () =>
            {
                foreach (var row in rows)
                    if (row.HasSwitch && !row.Busy) QueryPlugin(row, null);
            });
        }

        private MainWebWindow _pluginWindow;

        private void ClosePluginWindow()
        {
            if (_pluginWindow != null && !_pluginWindow.IsDisposed) _pluginWindow.ForceClose();
            _pluginWindow = null;
        }

        private void OpenTraySettings(string id)
        {
            if (!_isReady || Array.IndexOf(_settings.trayPlugins, id) < 0) return;
            if (_pluginWindow != null && !_pluginWindow.IsDisposed && _pluginWindow.PluginPageId == id)
            {
                _pluginWindow.RestoreAndFocus();
                return;
            }
            ClosePluginWindow();
            var window = new MainWebWindow(_appIcon, _appIconPath, TryLoadImageUnlocked(_appPngPath),
                _webViewDataDir, () => true, () => _settings.ResolveDarkMode(), WriteLog,
                ownsPixelPng: true, initialSubtitle: "正在加载插件设置...", pluginPageId: id);
            _pluginWindow = window;
            window.FormClosed += (s, e) =>
            {
                if (ReferenceEquals(_pluginWindow, window)) _pluginWindow = null;
                if (!_isExiting) SampleMemory();
            };
            window.BrowserFailed += () =>
            {
                if (window.IsDisposed || _isExiting) return;
                window.ForceClose();
                ShowLocalToast("warning", "插件设置加载失败", "请从托盘重新打开。");
            };
            window.NavigateTo(_serviceUri, _serviceUri.AbsoluteUri);
            window.RestoreAndFocus();
        }

        private void ToggleTrayPlugin(TrayPluginRow row)
        {
            if (!row.HasSwitch || !_isReady || row.Busy || !row.Enabled.HasValue || Array.IndexOf(_settings.trayPlugins, row.Id) < 0) return;
            QueryPlugin(row, !row.Enabled.Value);
        }

        private void QueryPlugin(TrayPluginRow row, bool? target)
        {
            if (!_settings.TrayControlLabels.ContainsKey(row.Id) || _serviceUri == null || !_serviceUri.IsLoopback || string.IsNullOrEmpty(_ipcSecret)) return;
            var endpoint = new Uri(_serviceUri, "/dsh-webdesk/api/tray-plugin");
            var generation = _dshGeneration;
            var secret = _ipcSecret;
            row.Busy = true;
            row.Status = target.HasValue ? (target.Value ? "开启中" : "关闭中") : "读取中";
            if (_activePopup != null && _activePopup.PluginMenu != null) _activePopup.PluginMenu.Invalidate();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool? actual = null;
                bool missing = false;
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(endpoint);
                    req.Method = "POST";
                    req.Proxy = null;
                    req.AllowAutoRedirect = false;
                    req.ContentType = "application/json; charset=utf-8";
                    req.Headers["X-Dsh-WebDesk-Secret"] = secret;
                    req.Timeout = req.ReadWriteTimeout = target.HasValue ? 36000 : 12000;
                    var json = new JavaScriptSerializer { MaxJsonLength = 1024 };
                    var data = new Dictionary<string, object> { { "id", row.Id } };
                    if (target.HasValue) data["enabled"] = target.Value;
                    var bytes = Encoding.UTF8.GetBytes(json.Serialize(data));
                    req.ContentLength = bytes.Length;
                    using (var stream = req.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
                    using (var res = (HttpWebResponse)req.GetResponse())
                    using (var reader = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                    {
                        var buffer = new char[1025];
                        int length = reader.ReadBlock(buffer, 0, buffer.Length);
                        var result = json.Deserialize<Dictionary<string, object>>(new string(buffer, 0, length));
                        object value;
                        if (result.TryGetValue("ok", out value) && true.Equals(value) &&
                            result.TryGetValue("enabled", out value) && value is bool) actual = (bool)value;
                        else missing = result.TryGetValue("reason", out value) && "missing".Equals(value);
                    }
                }
                catch (WebException ex) { if (ex.Response != null) ex.Response.Close(); }
                catch (Exception) { /* A malformed response is not a confirmed change. */ }
                RunForService(generation, () =>
                {
                    row.Busy = false;
                    row.Enabled = actual;
                    row.Missing = missing;
                    row.Status = actual.HasValue ? "" : (missing ? "未加载" : "不可用");
                    if (_activePopup != null && _activePopup.PluginMenu != null) _activePopup.PluginMenu.Invalidate();
                    if (target.HasValue && actual != target)
                    {
                        ShowLocalToast("warning", row.Name + "未确认切换", "请在插件设置中核对当前状态。");
                        if (!missing && _activePopup != null && _activePopup.PluginMenu != null) QueryPlugin(row, null);
                    }
                });
            });
        }
    }
}
