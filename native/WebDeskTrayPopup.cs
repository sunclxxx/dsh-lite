using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace DshWebDesk
{
    internal sealed class TrayTaskRow
    {
        public string SessionId, Title, Category;
        public bool Waiting;

        public static TrayTaskRow From(Dictionary<string, object> item, int number)
        {
            Func<string, string> text = key => item.ContainsKey(key) ? item[key] as string ?? "" : "";
            var kind = text("kind");
            var id = text("sessionId");
            var label = text("label");
            var badge = text("badge");
            var category = kind == "approval" ? "待审批" : kind == "plan" ? "审阅计划" :
                kind == "job" ? "后台作业" : kind == "running" ? "运行中" : "待回复";
            if (label.Length == 0) label = id.Length > 0 ? "会话 " + id.Substring(0, Math.Min(8, id.Length)) : "任务 " + number;
            return new TrayTaskRow { SessionId = id.Length <= 256 ? id : "",
                Title = label + (badge.Length > 0 ? " · " + badge : ""),
                Category = category, Waiting = kind != "job" && kind != "running" };
        }
    }

    internal sealed class TrayPopupItem
    {
        public string Kind; // "header" | "metrics" | "action" | "separator"
        public string IconKind; // "window" | "hibernate" | "log" | "restart" | "exit"
        public string Label;
        public string Secondary;
        public TrayPluginRow Plugin;
        public bool Gear;
        public bool Enabled = true;
        public bool CanClick
        {
            get { return Enabled && (Plugin == null || !Plugin.HasSwitch || (Gear ? !Plugin.Missing : !Plugin.Busy && Plugin.Enabled.HasValue)); }
        }
        public bool IsDanger;
        public Color DotColor;
        public Action OnClick;
        public bool IsTask, KeepOpen;
        public Rectangle Bounds;
    }

    // Minimalist Win11 Tray Popup (replaces legacy WinForms ContextMenuStrip)
    internal sealed class WebDeskTrayPopup : Form
    {
        private const int CS_DROPSHADOW = 0x00020000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private readonly List<TrayPopupItem> _items;
        private readonly NeutralPalette _pal;
        private readonly float _dpi;
        private int _hoverIndex = -1;
        private readonly WebDeskTrayPopup _parentMenu;
        private readonly List<TrayPopupItem> _pluginItems = new List<TrayPopupItem>();
        private TrayPopupItem _pluginEntry;
        private Action _readPlugins;
        private Timer _pluginDelay;
        private bool _opensLeft;
        internal WebDeskTrayPopup PluginMenu { get; private set; }
        internal IEnumerable<TrayPopupItem> Items { get { return _items; } }
        private string[] _readings = { "—", "—", "…" };
        private string[] _details = { "统计中", "", "", "" };
        private string _taskSummary = "会话与后台作业";

        public void UpdateMetrics(string status, string state, Color color, string tasks, int waiting,
            MemorySample memory, bool attached, int turns, int jobs)
        {
            var header = _items.Find(item => item.Kind == "header");
            if (header != null) { header.Label = status; header.Secondary = state; header.DotColor = color; }
            _readings[0] = tasks;
            _readings[1] = waiting.ToString();
            _taskSummary = tasks == "—" ? "正在等待任务状态" : string.Format("会话 {0}  ·  作业 {1}", turns, jobs);
            if (memory != null)
            {
                _readings[2] = (memory.Incomplete || attached ? "≥" : "") + MemorySample.Format(memory.Total);
                _details[0] = "后端  " + MemorySample.Format(memory.Service);
                _details[1] = attached ? "外部子进程未计入" : "子进程  " + MemorySample.Format(memory.Helpers);
                _details[2] = "前端  " + MemorySample.Format(memory.Browser);
                _details[3] = "托盘  " + MemorySample.Format(memory.Shell);
            }
            AccessibleName = status + "  " + _taskSummary + "  待处理 " + waiting + "  内存 " + _readings[2];
            Invalidate();
        }

        public WebDeskTrayPopup(List<TrayPopupItem> items, bool dark, float dpiOverride = 0f, WebDeskTrayPopup parentMenu = null)
        {
            _items = items;
            _parentMenu = parentMenu;
            _pal = new NeutralPalette(dark);
            _dpi = dpiOverride > 0f ? dpiOverride : NativeUi.GetDpiScaleForPoint(Cursor.Position);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            // WinForms activates a TopMost form while creating its handle. The flyout
            // inherits the owner's stacking order without taking the owner's focus.
            TopMost = parentMenu == null;
            DoubleBuffered = true;
            KeyPreview = true;
            BackColor = _pal.Surface;

            ComputeLayout();
        }

        private int S(int px) { return NativeUi.Scale(px, _dpi); }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= CS_DROPSHADOW;
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                if (_parentMenu != null) cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                return cp;
            }
        }

        // The root owns keyboard focus and closes both menus on outside activation.
        protected override bool ShowWithoutActivation { get { return _parentMenu != null; } }

        protected override void WndProc(ref Message m)
        {
            if (_parentMenu != null && m.Msg == 0x0021) // WM_MOUSEACTIVATE
            {
                m.Result = new IntPtr(3); // MA_NOACTIVATE: deliver the click without closing the root.
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeUi.ApplyPopupChrome(Handle, _pal.Dark, _pal.Border);
        }

        public static List<TrayPopupItem> CreateMenu(bool hasWindow, bool ready, bool attached,
            Action show, Action release, Action reload, Action restart, Action log, Action exit)
        {
            return new List<TrayPopupItem> {
                new TrayPopupItem { Kind = "header" },
                new TrayPopupItem { Kind = "metrics" },
                new TrayPopupItem { Kind = "separator" },
                new TrayPopupItem { Kind = "action", IconKind = "window", Label = "打开窗口", OnClick = show },
                new TrayPopupItem { Kind = "action", IconKind = "hibernate", Label = hasWindow ? "休眠界面" : "界面已休眠", Enabled = hasWindow, OnClick = release },
                new TrayPopupItem { Kind = "action", IconKind = "reload", Label = "重载界面", Enabled = ready, OnClick = reload },
                new TrayPopupItem { Kind = "action", IconKind = "restart", Label = attached ? "终端管理中" : "重启服务", Enabled = !attached, OnClick = restart },
                new TrayPopupItem { Kind = "action", IconKind = "log", Label = "运行日志", OnClick = log },
                new TrayPopupItem { Kind = "action", IconKind = "exit", Label = attached ? "断开并退出" : "退出", IsDanger = true, OnClick = exit }
            };
        }

        public void SetPlugins(IEnumerable<TrayPluginRow> rows, Action<TrayPluginRow> toggle,
            Action<string> settings, Action read = null)
        {
            int bottom = Bottom;
            ClosePlugins();
            _items.RemoveAll(i => i == _pluginEntry || i.Kind == "pluginRule");
            _pluginEntry = null;
            _pluginItems.Clear();
            _readPlugins = read;
            _hoverIndex = -1;
            int index = _items.FindIndex(i => i.Kind == "action" && !i.IsTask);
            if (index < 0) return;
            foreach (var row in rows)
            {
                _pluginItems.Add(new TrayPopupItem { Kind = "action", Plugin = row,
                    Label = row.Name, IconKind = row.HasSwitch ? row.Id : "plugins", KeepOpen = row.HasSwitch,
                    OnClick = () => { if (row.HasSwitch) toggle(row); else settings(row.Id); } });
                _pluginItems.Add(new TrayPopupItem { Kind = "action", Plugin = row, Gear = true,
                    Label = row.Name + "设置", IconKind = "gear", OnClick = () => settings(row.Id) });
            }
            if (_pluginItems.Count > 0)
            {
                _pluginEntry = new TrayPopupItem { Kind = "action", Label = "插件", IconKind = "plugins",
                    KeepOpen = true, OnClick = () => OpenPlugins(true) };
                _items.Insert(index, _pluginEntry);
                _items.Insert(index + 1, new TrayPopupItem { Kind = "pluginRule" });
            }
            UpdatePlacement(bottom);
        }

        // Delay opening when passing over the row and allow diagonal travel to the flyout.
        private void SchedulePlugins(bool open)
        {
            if (_pluginEntry == null || IsDisposed || Disposing) return;
            if (open == (PluginMenu != null))
            {
                if (_pluginDelay != null) _pluginDelay.Stop();
                return;
            }
            if (_pluginDelay == null)
            {
                _pluginDelay = new Timer();
                _pluginDelay.Tick += (s, e) =>
                {
                    if (PluginMenu == null) OpenPlugins(false);
                    else if (Visible && (PluginMenu.Bounds.Contains(Cursor.Position) ||
                        _pluginEntry.Bounds.Contains(PointToClient(Cursor.Position)))) _pluginDelay.Stop();
                    else ClosePlugins();
                };
            }
            if (_pluginDelay.Enabled) return;
            _pluginDelay.Interval = open ? 120 : 280;
            _pluginDelay.Start();
        }

        // A row consists of its title/switch and a separate gear hit target.
        private List<TrayPopupItem> PluginPage(int index)
        {
            const int pageSize = 8 * 2;
            if (_pluginItems.Count <= pageSize) return _pluginItems;
            int pages = (_pluginItems.Count + pageSize - 1) / pageSize;
            int start = index * pageSize;
            var items = _pluginItems.GetRange(start, Math.Min(pageSize, _pluginItems.Count - start));
            items.Add(new TrayPopupItem { Kind = "action", KeepOpen = true, Label = "下一页插件",
                Secondary = (index + 1) + " / " + pages, OnClick = () =>
                {
                    var menu = PluginMenu;
                    if (menu == null) return;
                    menu._items.Clear();
                    menu._items.AddRange(PluginPage((index + 1) % pages));
                    menu._hoverIndex = -1;
                    menu.ComputeLayout();
                    PositionPlugins(Screen.FromRectangle(Bounds).WorkingArea);
                    menu.Invalidate();
                } });
            return items;
        }

        internal void OpenPlugins(bool keyboard)
        {
            if (_pluginEntry == null || IsDisposed || Disposing) return;
            if (_pluginDelay != null) _pluginDelay.Stop();
            if (PluginMenu == null)
            {
                PluginMenu = new WebDeskTrayPopup(PluginPage(0), _pal.Dark, _dpi, this);
                PositionPlugins(Screen.FromRectangle(Bounds).WorkingArea);
                if (_readPlugins != null) _readPlugins();
                if (Visible) PluginMenu.Show(this);
                if (IsDisposed || PluginMenu == null) return;
                Invalidate();
            }
            if (keyboard)
            {
                PluginMenu._hoverIndex = PluginMenu._items.FindIndex(i => !i.Gear && (i.Plugin == null || !i.Plugin.Missing));
                PluginMenu.Invalidate();
            }
        }

        internal void ClosePlugins()
        {
            if (_pluginDelay != null) _pluginDelay.Stop();
            var menu = PluginMenu;
            if (menu == null) return;
            PluginMenu = null;
            menu.Dispose();
            Invalidate();
        }

        internal void PositionPlugins(Rectangle work)
        {
            if (_pluginEntry == null) return;
            int gap = S(2), left = Left - work.Left, right = work.Right - Right;
            _opensLeft = right < S(PluginWidth) + gap && left > right;
            if (PluginMenu == null) return;
            int x = _opensLeft ? Left - gap - PluginMenu.Width : Right + gap;
            int y = Top + _pluginEntry.Bounds.Top + (_pluginEntry.Bounds.Height - PluginMenu.Height) / 2;
            PluginMenu.Location = new Point(Math.Max(work.Left, Math.Min(x, work.Right - PluginMenu.Width)),
                Math.Max(work.Top, Math.Min(y, work.Bottom - PluginMenu.Height)));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_pluginDelay != null) { _pluginDelay.Dispose(); _pluginDelay = null; }
                if (PluginMenu != null) { PluginMenu.Dispose(); PluginMenu = null; }
            }
            base.Dispose(disposing);
        }

        private const int PluginWidth = 194;
        private const int PageSize = 4;
        private int _taskPage;

        public void SetTasks(List<TrayTaskRow> rows, Action<TrayTaskRow> open)
        {
            int bottom = Bottom;
            var previous = _hoverIndex >= 0 ? _items[_hoverIndex] : null;
            _items.RemoveAll(item => item.IsTask);
            _hoverIndex = -1;
            int first = _items.FindIndex(item => item.Kind == "action");
            if (first < 0) return;
            int pages = (rows.Count + PageSize - 1) / PageSize;
            if (_taskPage >= pages) _taskPage = 0;
            for (int i = _taskPage * PageSize; i < Math.Min(rows.Count, (_taskPage + 1) * PageSize); i++)
            {
                var row = rows[i];
                _items.Insert(first++, new TrayPopupItem { Kind = "action", IsTask = true,
                    IconKind = row.Waiting ? "waiting" : "task", Label = row.Title, Secondary = row.Category,
                    Enabled = row.SessionId.Length > 0, OnClick = () => open(row) });
            }
            if (pages > 1)
                _items.Insert(first++, new TrayPopupItem { Kind = "action", IsTask = true, KeepOpen = true,
                    Label = "下一页任务", Secondary = (_taskPage + 1) + " / " + pages,
                    OnClick = () => { _taskPage = (_taskPage + 1) % pages; SetTasks(rows, open); } });
            if (rows.Count > 0) _items.Insert(first, new TrayPopupItem { Kind = "separator", IsTask = true });
            if (previous != null && !previous.IsTask) _hoverIndex = _items.IndexOf(previous);
            UpdatePlacement(bottom);
        }

        private void UpdatePlacement(int bottom)
        {
            ComputeLayout();
            if (Visible)
            {
                var work = Screen.FromControl(this).WorkingArea;
                Top = Math.Max(work.Top + S(4), bottom - Height);
                PositionPlugins(work);
            }
            Invalidate();
        }

        private void ComputeLayout()
        {
            int width = S(_parentMenu == null ? 242 : PluginWidth), y = S(4);
            foreach (var item in _items)
            {
                if (item.Plugin != null)
                {
                    int split = width - S(38);
                    item.Bounds = new Rectangle(item.Gear ? split : 0, y, item.Gear ? width - split : split, S(29));
                    if (item.Gear) y += S(29);
                }
                else
                {
                    int h = S(item.Kind == "header" ? 24 : item.Kind == "metrics" ? 83 :
                        item.Kind == "action" ? 26 : 7);
                    item.Bounds = new Rectangle(0, y, width, h);
                    y += h;
                }
            }
            ClientSize = new Size(width, y + S(4));
        }

        public void ShowNearCursor()
        {
            var pt = Cursor.Position;
            var screen = Screen.FromPoint(pt).WorkingArea;
            int margin = S(8);

            int x = pt.X - Width / 2;
            int y = pt.Y - Height - S(8);

            if (x + Width > screen.Right - margin) x = screen.Right - Width - margin;
            if (x < screen.Left + margin) x = screen.Left + margin;
            if (y < screen.Top + margin) y = pt.Y + S(8);
            if (y + Height > screen.Bottom - margin) y = screen.Bottom - Height - margin;

            Location = new Point(x, y);
            PositionPlugins(screen);
            Show();
            Activate();
            NativeUi.SetForegroundWindow(Handle);
        }

        public void RenderToBitmap(Bitmap target, int simulatedHoverIndex)
        {
            _hoverIndex = simulatedHoverIndex;
            using (var g = Graphics.FromImage(target))
            {
                PaintContent(g, true);
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_parentMenu == null && !Disposing && !IsDisposed) Close();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            var key = keyData & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down ||
                key == Keys.Enter || key == Keys.Escape || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (PluginMenu != null)
            {
                var menu = PluginMenu;
                if (e.KeyCode == Keys.Escape || (e.KeyCode == Keys.Left &&
                    (menu._hoverIndex < 0 || !menu._items[menu._hoverIndex].Gear)))
                {
                    ClosePlugins();
                    _hoverIndex = _items.IndexOf(_pluginEntry);
                }
                else
                {
                    SchedulePlugins(true);
                    menu.OnKeyDown(e);
                }
                return;
            }
            if (_pluginDelay != null) _pluginDelay.Stop();
            if (_hoverIndex >= 0 && _items[_hoverIndex] == _pluginEntry &&
                (e.KeyCode == Keys.Right || (_opensLeft && e.KeyCode == Keys.Left)))
            {
                OpenPlugins(true);
                return;
            }
            if (e.KeyCode == Keys.Escape)
            {
                Close();
            }
            else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Right)
            {
                MoveFocus(1, e.KeyCode == Keys.Right);
            }
            else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Left)
            {
                MoveFocus(-1, e.KeyCode == Keys.Left);
            }
            else if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && _hoverIndex >= 0 && _hoverIndex < _items.Count)
            {
                TriggerItem(_items[_hoverIndex]);
            }
        }

        private void MoveFocus(int delta, bool horizontal)
        {
            int count = _items.Count;
            if (count == 0) return;
            var current = _hoverIndex < 0 ? null : _items[_hoverIndex];
            int start = current != null ? _hoverIndex : (delta < 0 ? 0 : -1);
            int next = -1;
            for (int step = 1; step <= count; step++)
            {
                int idx = (start + delta * step + count * 2) % count;
                var item = _items[idx];
                if (item.Kind != "action" || !item.CanClick) continue;
                if (current == null) { next = idx; break; }
                if (horizontal)
                {
                    if (item.Bounds.Top == current.Bounds.Top &&
                        Math.Sign(item.Bounds.Left - current.Bounds.Left) == delta) next = idx;
                    break;
                }
                // Keep the same column unless only one action is available on the next row.
                if (item.Bounds.Top == current.Bounds.Top) continue;
                if (next >= 0 && item.Bounds.Top != _items[next].Bounds.Top) break;
                next = idx;
                if ((item.Bounds.Left == 0) == (current.Bounds.Left == 0)) break;
            }
            if (next < 0) return;
            _hoverIndex = next;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next = -1;
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                if (it.Kind == "action" && it.CanClick && it.Bounds.Contains(e.Location))
                {
                    next = i;
                    break;
                }
            }
            if (_parentMenu != null) _parentMenu.SchedulePlugins(true);
            else SchedulePlugins(next >= 0 && _items[next] == _pluginEntry);
            if (next != _hoverIndex)
            {
                _hoverIndex = next;
                Cursor = next >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            (_parentMenu ?? this).SchedulePlugins(false);
            if (_hoverIndex != -1)
            {
                _hoverIndex = -1;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                if (it.Kind == "action" && it.CanClick && it.Bounds.Contains(e.Location))
                {
                    TriggerItem(it);
                    return;
                }
            }
        }

        private void TriggerItem(TrayPopupItem item)
        {
            if (!item.CanClick) return;
            var cb = item.OnClick;
            if (_parentMenu != null) _parentMenu.SchedulePlugins(true);
            if (!item.KeepOpen) (_parentMenu ?? this).Close();
            if (cb != null) cb();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintContent(e.Graphics, false);
        }

        private void PaintContent(Graphics g, bool drawPreviewBorder)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            using (var bg = new SolidBrush(_pal.Surface))
            {
                g.FillRectangle(bg, 0, 0, ClientSize.Width, ClientSize.Height);
            }

            int padX = S(11);
            int iconBox = S(15);
            int iconGap = S(7);
            int textStartX = padX + iconBox + iconGap;
            float iconCenterX = padX + iconBox / 2f;

            using (var headerFont = new Font(NativeUi.UiFontName, 10.67f * _dpi, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var itemFont = new Font(NativeUi.UiFontName, 11.67f * _dpi, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var secFont = new Font(NativeUi.UiFontName, 10.67f * _dpi, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                for (int i = 0; i < _items.Count; i++)
                {
                    var item = _items[i];
                    var r = item.Bounds;

                    if (item.Kind == "separator" || item.Kind == "pluginRule")
                    {
                        int sy = r.Y + r.Height / 2;
                        using (var pen = new Pen(_pal.Separator, 1f))
                        {
                            g.DrawLine(pen, S(10), sy, ClientSize.Width - S(10), sy);
                        }
                        continue;
                    }

                    if (item.Kind == "metrics")
                    {
                        var captions = new[] { "运行任务", "待处理", "私有内存" };
                        int w = r.Width - 2 * padX;
                        using (var valueFont = new Font(NativeUi.UiFontName, 14f * _dpi, FontStyle.Bold, GraphicsUnit.Pixel))
                        {
                            for (int k = 0; k < 3; k++)
                            {
                                int x = padX + k * S(61), width = k == 2 ? w - S(122) : S(60);
                                NativeUi.DrawTextClean(g, captions[k], secFont, new RectangleF(x, r.Y, width, S(15)),
                                    _pal.TextSecondary, StringAlignment.Near, StringAlignment.Center, true);
                                var tint = k == 1 && _readings[k] != "0" ? (_pal.Dark ? Color.FromArgb(255, 190, 96) : Color.FromArgb(171, 92, 8)) : _pal.TextPrimary;
                                NativeUi.DrawTextClean(g, _readings[k], valueFont, new RectangleF(x, r.Y + S(15), width, S(19)),
                                    tint, StringAlignment.Near, StringAlignment.Center, true);
                            }
                        }
                        NativeUi.DrawTextClean(g, _taskSummary, secFont, new RectangleF(padX, r.Y + S(34), w, S(15)),
                            _pal.TextMuted, StringAlignment.Near, StringAlignment.Center, true);
                        for (int k = 0; k < 4; k++)
                        {
                            var area = new RectangleF(padX + k % 2 * (w / 2 + S(3)), r.Y + S(50 + 16 * (k / 2)), w / 2, S(16));
                            NativeUi.DrawTextClean(g, _details[k], secFont, area, _pal.TextSecondary,
                                StringAlignment.Near, StringAlignment.Center, true);
                        }
                        continue;
                    }
                    if (item.Kind == "header")
                    {
                        int textX = padX;
                        if (item.DotColor != Color.Empty)
                        {
                            float dotSz = Math.Max(5.5f, 6.2f * _dpi);
                            float dotX = iconCenterX - dotSz / 2f;
                            float dotY = r.Y + (r.Height - dotSz) / 2f;
                            using (var dotBrush = new SolidBrush(item.DotColor))
                            {
                                g.FillEllipse(dotBrush, dotX, dotY, dotSz, dotSz);
                            }
                            using (var dotRing = new Pen(Color.FromArgb(_pal.Dark ? 56 : 40, item.DotColor), 1f))
                            {
                                g.DrawEllipse(dotRing, dotX, dotY, dotSz, dotSz);
                            }
                            textX = textStartX;
                        }

                        int secReserve = 0;
                        if (!string.IsNullOrEmpty(item.Secondary))
                        {
                            int secW = (int)Math.Ceiling(g.MeasureString(item.Secondary, headerFont, r.Width, StringFormat.GenericTypographic).Width);
                            secReserve = Math.Min(r.Width / 2, secW + S(8));
                            var rightRect = new RectangleF(r.Right - padX - secReserve, r.Y, secReserve, r.Height);
                            NativeUi.DrawTextClean(g, item.Secondary, headerFont, rightRect, _pal.TextMuted,
                                StringAlignment.Far, StringAlignment.Center, true);
                        }

                        var leftRect = new RectangleF(textX, r.Y, Math.Max(0, r.Width - textX - padX - secReserve), r.Height);
                        NativeUi.DrawTextClean(g, item.Label ?? "", headerFont, leftRect, _pal.TextMuted,
                            StringAlignment.Near, StringAlignment.Center, true);
                        continue;
                    }

                    // Action row: inset rounded hover pill
                    bool isHovered = (i == _hoverIndex && item.CanClick) ||
                        (item == _pluginEntry && PluginMenu != null);
                    if (isHovered)
                    {
                        var pillRect = new RectangleF(r.X + S(3), r.Y + S(1), r.Width - S(6), r.Height - S(2));
                        using (var hoverPath = NativeUi.CreateRoundedRectPath(pillRect, S(5)))
                        using (var hoverBrush = new SolidBrush(_pal.HoverBg))
                        {
                            g.FillPath(hoverBrush, hoverPath);
                        }
                    }

                    Color fg = !item.Enabled
                        ? _pal.TextMuted
                        : (item.IsDanger ? _pal.DangerFg : _pal.TextPrimary);

                    Color iconColor = !item.Enabled
                        ? Color.FromArgb(_pal.Dark ? 110 : 120, _pal.TextMuted)
                        : (item.IsDanger
                            ? _pal.DangerFg
                            : (isHovered ? _pal.TextPrimary : _pal.TextSecondary));

                    float cy = r.Y + r.Height / 2f;
                    if (item.Gear)
                    {
                        DrawMenuIcon(g, "gear", r.X + r.Width / 2f, cy, item.CanClick ? iconColor : _pal.TextMuted);
                        continue;
                    }
                    if (!string.IsNullOrEmpty(item.IconKind))
                        DrawMenuIcon(g, item.IconKind, r.X + iconCenterX, cy, iconColor);

                    int rightReserve = 0;
                    if (item == _pluginEntry)
                    {
                        rightReserve = S(14);
                        float x = r.Right - padX - S(5), dx = (_opensLeft ? -1 : 1) * 1.7f * _dpi;
                        using (var pen = new Pen(iconColor, Math.Max(1.1f, 1.25f * _dpi)))
                            g.DrawLines(pen, new[] { new PointF(x - dx, cy - 3.5f * _dpi),
                                new PointF(x + dx, cy), new PointF(x - dx, cy + 3.5f * _dpi) });
                    }
                    else if (item.Plugin != null && item.Plugin.HasSwitch)
                    {
                        rightReserve = S(54);
                        if (item.Plugin.Busy || !item.Plugin.Enabled.HasValue)
                            NativeUi.DrawTextClean(g, item.Plugin.Status ?? "读取中", secFont,
                                new RectangleF(r.Right - S(60), r.Y, S(52), r.Height), _pal.TextMuted,
                                StringAlignment.Far, StringAlignment.Center, true);
                        else
                            DrawSwitch(g, r.Right - S(8), cy, item.Plugin.Enabled.Value);
                    }
                    else if (!string.IsNullOrEmpty(item.Secondary))
                    {
                        int secW = (int)Math.Ceiling(g.MeasureString(item.Secondary, secFont, r.Width, StringFormat.GenericTypographic).Width);
                        rightReserve = Math.Min(r.Width / 2, secW + S(8));
                        var secRect = new RectangleF(r.Right - padX - rightReserve, r.Y, rightReserve, r.Height);
                        NativeUi.DrawTextClean(g, item.Secondary, secFont, secRect,
                            item.Enabled ? _pal.TextSecondary : _pal.TextMuted,
                            StringAlignment.Far, StringAlignment.Center, true);
                    }

                    int labelX = r.X + (!string.IsNullOrEmpty(item.IconKind) ? textStartX : padX);
                    var labelRect = new RectangleF(labelX, r.Y, Math.Max(0, r.Right - labelX - padX - rightReserve), r.Height);
                    NativeUi.DrawTextClean(g, item.Label ?? "", itemFont, labelRect, fg,
                        StringAlignment.Near, StringAlignment.Center, true);
                }
            }

            if (drawPreviewBorder)
            {
                using (var pen = new Pen(_pal.Border, 1f))
                {
                    g.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
                }
            }
        }

        private void DrawSwitch(Graphics g, int right, float cy, bool enabled)
        {
            float w = S(27), h = S(15), inset = 2f * _dpi;
            var accent = _pal.Dark ? Color.FromArgb(89, 178, 255) : Color.FromArgb(0, 108, 196);
            var track = enabled ? accent : (_pal.Dark ? Color.FromArgb(86, 90, 99) : Color.FromArgb(185, 191, 201));
            var bounds = new RectangleF(right - w, cy - h / 2, w, h);
            using (var shape = NativeUi.CreateRoundedRectPath(bounds, h / 2))
            using (var brush = new SolidBrush(track))
                g.FillPath(brush, shape);
            using (var dot = new SolidBrush(_pal.Dark && enabled ? _pal.Surface : Color.White))
                g.FillEllipse(dot, (enabled ? right - h : right - w) + inset, bounds.Y + inset, h - 2 * inset, h - 2 * inset);
        }

        private void DrawMenuIcon(Graphics g, string kind, float cx, float cy, Color color)
        {
            float u = _dpi;
            float stroke = Math.Max(1.15f, 1.25f * u);
            using (var pen = new Pen(color, stroke))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                if (kind == "plugins")
                {
                    for (int i = 0; i < 4; i++)
                    {
                        float x = cx + (i % 2 == 0 ? -5.3f : 1.1f) * u;
                        float y = cy + (i < 2 ? -5.3f : 1.1f) * u;
                        using (var box = NativeUi.CreateRoundedRectPath(new RectangleF(x, y, 4.2f * u, 4.2f * u), u))
                            g.DrawPath(pen, box);
                    }
                }
                else if (kind == "gear")
                {
                    var points = new PointF[32];
                    for (int p = 0; p < points.Length; p++)
                    {
                        double a = (p + 0.5) * Math.PI / 16;
                        float radius = (p % 4 < 2 ? 6.2f : 4.9f) * u;
                        points[p] = new PointF(cx + (float)Math.Cos(a) * radius, cy + (float)Math.Sin(a) * radius);
                    }
                    g.DrawPolygon(pen, points);
                    g.DrawEllipse(pen, cx - 2 * u, cy - 2 * u, 4 * u, 4 * u);
                }
                else if (kind == "dsh-captions")
                {
                    using (var box = NativeUi.CreateRoundedRectPath(new RectangleF(cx - 6*u, cy - 4.7f*u, 12*u, 9.4f*u), 2*u))
                        g.DrawPath(pen, box);
                    g.DrawLine(pen, cx - 3*u, cy - 1*u, cx + 3*u, cy - 1*u);
                    g.DrawLine(pen, cx - 3*u, cy + 1.6f*u, cx + u, cy + 1.6f*u);
                }
                else if (kind == "dsh-select")
                {
                    g.DrawLine(pen, cx - 4*u, cy - 5*u, cx + 4*u, cy - 5*u);
                    g.DrawLine(pen, cx, cy - 5*u, cx, cy + 5*u);
                    g.DrawLine(pen, cx - 2*u, cy + 5*u, cx + 2*u, cy + 5*u);
                    g.DrawLine(pen, cx - 4*u, cy - 5*u, cx - 4*u, cy - 3*u);
                    g.DrawLine(pen, cx + 4*u, cy - 5*u, cx + 4*u, cy - 3*u);
                }
                else if (kind == "reload")
                {
                    g.DrawArc(pen, cx - 5*u, cy - 5*u, 10*u, 10*u, 42, 275);
                    g.DrawLines(pen, new[] {new PointF(cx + 4*u, cy - 6*u), new PointF(cx + 4*u, cy - 3*u),
                        new PointF(cx + u, cy - 3*u)});
                }
                else if (kind == "waiting" || kind == "task")
                {
                    pen.Color = kind == "waiting" ? Color.FromArgb(224, 146, 30) : Color.FromArgb(46, 151, 218);
                    g.DrawEllipse(pen, cx - 4.6f * u, cy - 4.6f * u, 9.2f * u, 9.2f * u);
                    g.DrawLine(pen, cx, cy - 2.5f * u, cx, cy);
                    g.DrawLine(pen, cx, cy, cx + 2f * u, cy + 1.3f * u);
                }
                else if (kind == "window")
                {
                    var rect = new RectangleF(cx - 5.4f * u, cy - 4.4f * u, 10.8f * u, 8.8f * u);
                    using (var path = NativeUi.CreateRoundedRectPath(rect, 2.0f * u))
                    {
                        g.DrawPath(pen, path);
                    }
                    float barY = cy - 1.5f * u;
                    g.DrawLine(pen, rect.Left + 0.6f * u, barY, rect.Right - 0.6f * u, barY);
                }
                else if (kind == "hibernate")
                {
                    var pts = new[]
                    {
                        new PointF(cx + 0.9f * u, cy - 5.3f * u),
                        new PointF(cx - 4.1f * u, cy + 0.5f * u),
                        new PointF(cx - 0.3f * u, cy + 0.5f * u),
                        new PointF(cx - 0.9f * u, cy + 5.3f * u),
                        new PointF(cx + 4.1f * u, cy - 0.5f * u),
                        new PointF(cx + 0.3f * u, cy - 0.5f * u)
                    };
                    g.DrawPolygon(pen, pts);
                }
                else if (kind == "log")
                {
                    var rect = new RectangleF(cx - 4.4f * u, cy - 5.2f * u, 8.8f * u, 10.4f * u);
                    using (var path = NativeUi.CreateRoundedRectPath(rect, 1.8f * u))
                    {
                        g.DrawPath(pen, path);
                    }
                    float lx = cx - 2.1f * u;
                    float rx = cx + 2.1f * u;
                    g.DrawLine(pen, lx, cy - 2.1f * u, rx, cy - 2.1f * u);
                    g.DrawLine(pen, lx, cy + 0.1f * u, rx, cy + 0.1f * u);
                    g.DrawLine(pen, lx, cy + 2.3f * u, cx + 0.9f * u, cy + 2.3f * u);
                }
                else if (kind == "restart")
                {
                    float rad = 4.8f * u;
                    var arcRect = new RectangleF(cx - rad, cy - rad, rad * 2f, rad * 2f);
                    g.DrawArc(pen, arcRect, 0f, 305f);

                    double tipAngle = -55.0 * Math.PI / 180.0;
                    float tipX = cx + (float)(rad * Math.Cos(tipAngle));
                    float tipY = cy + (float)(rad * Math.Sin(tipAngle));
                    double tang = tipAngle + Math.PI / 2.0;
                    float arm = 2.6f * u;
                    double w1 = tang + Math.PI - 0.72;
                    double w2 = tang + Math.PI + 0.72;
                    g.DrawLines(pen, new[]
                    {
                        new PointF(tipX + (float)(arm * Math.Cos(w1)), tipY + (float)(arm * Math.Sin(w1))),
                        new PointF(tipX, tipY),
                        new PointF(tipX + (float)(arm * Math.Cos(w2)), tipY + (float)(arm * Math.Sin(w2)))
                    });
                }
                else if (kind == "exit")
                {
                    float rad = 4.8f * u;
                    var arcRect = new RectangleF(cx - rad, cy - rad, rad * 2f, rad * 2f);
                    g.DrawArc(pen, arcRect, -55f, 290f);
                    g.DrawLine(pen, cx, cy - 5.4f * u, cx, cy - 0.8f * u);
                }
            }
        }
    }
}
