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
        public bool ShowChevron;
        public bool Enabled = true;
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

        public WebDeskTrayPopup(List<TrayPopupItem> items, bool dark, float dpiOverride = 0f)
        {
            _items = items;
            _pal = new NeutralPalette(dark);
            _dpi = dpiOverride > 0f ? dpiOverride : NativeUi.GetDpiScaleForPoint(Cursor.Position);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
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
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeUi.ApplyPopupChrome(Handle, _pal.Dark, _pal.Border);
        }

        private const int PageSize = 4;
        private int _taskPage;

        public void SetTasks(List<TrayTaskRow> rows, Action<TrayTaskRow> open)
        {
            int bottom = Bottom;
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
            ComputeLayout();
            if (Visible) Top = Math.Max(Screen.FromControl(this).WorkingArea.Top + S(4), bottom - Height);
            Invalidate();
        }

        private void ComputeLayout()
        {
            int width = S(266);
            int y = S(5);
            foreach (var item in _items)
            {
                int h;
                if (item.Kind == "header") h = S(28);
                else if (item.Kind == "metrics") h = S(108);
                else if (item.Kind == "separator") h = S(9);
                else h = S(30);

                item.Bounds = new Rectangle(0, y, width, h);
                y += h;
            }
            y += S(5);
            ClientSize = new Size(width, y);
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
            Close();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                Close();
            }
            else if (e.KeyCode == Keys.Down)
            {
                MoveFocus(1);
            }
            else if (e.KeyCode == Keys.Up)
            {
                MoveFocus(-1);
            }
            else if (e.KeyCode == Keys.Enter && _hoverIndex >= 0 && _hoverIndex < _items.Count)
            {
                TriggerItem(_items[_hoverIndex]);
            }
        }

        private void MoveFocus(int delta)
        {
            int count = _items.Count;
            if (count == 0) return;
            int start = _hoverIndex >= 0 ? _hoverIndex : (delta < 0 ? 0 : -1);
            for (int step = 0; step < count; step++)
            {
                int idx = (start + delta * (step + 1) + count * 2) % count;
                if (_items[idx].Kind == "action" && _items[idx].Enabled)
                {
                    _hoverIndex = idx;
                    Invalidate();
                    return;
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next = -1;
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                if (it.Kind == "action" && it.Enabled && it.Bounds.Contains(e.Location))
                {
                    next = i;
                    break;
                }
            }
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
                if (it.Kind == "action" && it.Enabled && it.Bounds.Contains(e.Location))
                {
                    TriggerItem(it);
                    return;
                }
            }
        }

        private void TriggerItem(TrayPopupItem item)
        {
            if (!item.Enabled) return;
            var cb = item.OnClick;
            if (!item.KeepOpen) Close();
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

            int padX = S(12);
            int iconBox = S(15);
            int iconGap = S(9);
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

                    if (item.Kind == "separator")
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
                        string[] captions = { "运行任务", "待处理", "私有内存" };
                        int x = padX, w = r.Width - padX * 2;
                        using (var valueFont = new Font(NativeUi.UiFontName, 15f * _dpi, FontStyle.Bold, GraphicsUnit.Pixel))
                        {
                            for (int k = 0; k < 3; k++)
                            {
                                int col = x + k * S(70);
                                int width = k == 2 ? w - S(140) : S(68);
                                NativeUi.DrawTextClean(g, captions[k], secFont, new RectangleF(col, r.Y, width, S(18)),
                                    _pal.TextMuted, StringAlignment.Near, StringAlignment.Center, true);
                                NativeUi.DrawTextClean(g, _readings[k], valueFont, new RectangleF(col, r.Y + S(17), width, S(22)),
                                    _pal.TextPrimary, StringAlignment.Near, StringAlignment.Center, true);
                            }
                        }
                        NativeUi.DrawTextClean(g, _taskSummary, secFont, new RectangleF(x, r.Y + S(41), w, S(17)),
                            _pal.TextSecondary, StringAlignment.Near, StringAlignment.Center, true);
                        using (var line = new Pen(_pal.Separator))
                            g.DrawLine(line, x, r.Y + S(62), x + w, r.Y + S(62));
                        for (int k = 0; k < 4; k++)
                        {
                            var area = new RectangleF(x + k % 2 * w / 2, r.Y + S(66 + 19 * (k / 2)), w / 2, S(19));
                            NativeUi.DrawTextClean(g, _details[k], itemFont, area, _pal.TextSecondary,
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
                    bool isHovered = i == _hoverIndex && item.Enabled;
                    if (isHovered)
                    {
                        var pillRect = new RectangleF(S(4), r.Y + S(1), r.Width - S(8), r.Height - S(2));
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

                    if (!string.IsNullOrEmpty(item.IconKind))
                    {
                        DrawMenuIcon(g, item.IconKind, iconCenterX, r.Y + r.Height / 2f, iconColor);
                    }

                    int rightReserve = 0;
                    if (item.ShowChevron)
                    {
                        rightReserve = S(14);
                        int cx = r.Right - padX - S(3);
                        int cy = r.Y + r.Height / 2;
                        int arm = S(3);
                        using (var pen = new Pen(_pal.TextSecondary, Math.Max(1.1f, 1.25f * _dpi)))
                        {
                            pen.StartCap = LineCap.Round;
                            pen.EndCap = LineCap.Round;
                            pen.LineJoin = LineJoin.Round;
                            g.DrawLines(pen, new[]
                            {
                                new Point(cx - arm, cy - arm),
                                new Point(cx + 1, cy),
                                new Point(cx - arm, cy + arm)
                            });
                        }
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

                    int labelX = !string.IsNullOrEmpty(item.IconKind) ? textStartX : padX;
                    var labelRect = new RectangleF(labelX, r.Y, Math.Max(0, r.Width - labelX - padX - rightReserve), r.Height);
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

        private void DrawMenuIcon(Graphics g, string kind, float cx, float cy, Color color)
        {
            float u = _dpi;
            float stroke = Math.Max(1.15f, 1.25f * u);
            using (var pen = new Pen(color, stroke))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                if (kind == "waiting" || kind == "task")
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
