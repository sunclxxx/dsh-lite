using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DshWebDesk
{
    // Compiled only into the disposable service probe. The popup stays off screen.
    internal sealed partial class TrayAppContext
    {
        private bool _probedPlugins;

        private async void ProbeTrayPlugins()
        {
            if (_probedPlugins) return;
            _probedPlugins = true;
            var items = WebDeskTrayPopup.CreateMenu(false, true, false, null, null, null, null, null, null);
            using (var popup = new WebDeskTrayPopup(items, false, 1f))
            {
                try
                {
                    _activePopup = popup;
                    LoadTrayPlugins();
                    var entry = items.Single(i => i.IconKind == "plugins");
                    if (items.Any(i => i.Plugin != null) || _pluginRows.Values.Any(r => r.Busy || r.Enabled.HasValue) ||
                        popup.Width != 242 || popup.Height != 311)
                        throw new Exception("plugin controls loaded before expansion");
                    var move = typeof(WebDeskTrayPopup).GetMethod("OnMouseMove",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    move.Invoke(popup, new object[] { new MouseEventArgs(MouseButtons.None, 0, 10, entry.Bounds.Top + 8, 0) });
                    for (int i = 0; i < 40 && popup.PluginMenu == null; i++) await Task.Delay(50);
                    var menu = popup.PluginMenu;
                    if (menu == null) throw new Exception("hover did not expand");
                    var rows = menu.Items.Where(i => i.Plugin != null && !i.Gear).ToArray();
                    if (rows.Length != 2) throw new Exception("missing shortcut");
                    var mouse = typeof(WebDeskTrayPopup).GetMethod("OnMouseClick",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    for (int step = 0; step < 3; step++)
                    {
                        for (int i = 0; i < 200 && rows.Any(r => r.Plugin.Busy); i++) await Task.Delay(50);
                        foreach (var row in rows)
                        {
                            bool expected = (row.Plugin.Id == "dsh-select") != (step == 1);
                            if (row.Plugin.Enabled != expected || !row.CanClick)
                                throw new Exception(row.Plugin.Id + " step " + step + " " + row.Plugin.Status);
                            if (step == 2) continue;
                            var click = new MouseEventArgs(MouseButtons.Left, 1, row.Bounds.Right - 15, row.Bounds.Top + 10, 0);
                            mouse.Invoke(menu, new object[] { click });
                            if (row.CanClick || !row.Plugin.Busy) throw new Exception("not locked during switch");
                            mouse.Invoke(menu, new object[] { click });
                        }
                        if (_mainWindow != null || _activePopup != popup || popup.IsDisposed || popup.PluginMenu != menu || menu.IsDisposed)
                            throw new Exception("unexpected window change");
                    }
                    WriteLog("[PROBE] tray plugins OK");
                }
                catch (Exception ex) { WriteLog("[PROBE] tray plugins " + ex.Message); }
                finally { _activePopup = null; }
            }
        }
    }
}
