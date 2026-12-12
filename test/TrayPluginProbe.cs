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
                    var rows = items.Where(i => i.Plugin != null && !i.Gear).ToArray();
                    if (rows.Length != 2 || popup.Width != 242 || popup.Height != 271)
                        throw new Exception("unexpected idle layout");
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
                            mouse.Invoke(popup, new object[] { click });
                            if (row.CanClick || !row.Plugin.Busy) throw new Exception("not locked during switch");
                            mouse.Invoke(popup, new object[] { click });
                        }
                        if (_mainWindow != null || _activePopup != popup || popup.IsDisposed)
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
