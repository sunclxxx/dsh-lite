using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Windows.Forms;

namespace DshWebDesk
{
    // Pure native WinForms 32px seamless top window frame (no bottom divider line,
    // adaptive top-left pixel-art logo only, flush top-right ─ □/❐ × caption buttons).
    // Keeps WebView2 content 100% untouched original dsh web.
    internal sealed class WebDeskTitleBar : Control
    {
        private const int WM_NCHITTEST = 0x0084;
        private const int HTTRANSPARENT = -1;
        public const int BaseHeight = 32;
        private const int ButtonWidth = 44;

        private readonly Action _onMinimize;
        private readonly Action _onToggleMaximize;
        private readonly Action _onClose;
        private readonly bool _lockDpi;
        private readonly bool _ownsLogos;
        private readonly ToolTip _toolTip;
        private Image _logoLight;
        private Image _logoDark;
        private NeutralPalette _pal;
        private float _dpi;
        private bool _isMaximized;
        private bool _isWindowActive = true;
        private int _hoverBtn;   // 0=none, 1=min, 2=max, 3=close
        private int _pressedBtn; // 0=none, 1=min, 2=max, 3=close
        private int _tooltipBtn;

        public WebDeskTitleBar(
            bool dark,
            Action onMinimize = null,
            Action onToggleMaximize = null,
            Action onClose = null,
            float dpiOverride = 0f,
            bool lockDpi = false,
            Image logoLight = null,
            Image logoDark = null,
            bool ownsLogos = false)
        {
            _onMinimize = onMinimize;
            _onToggleMaximize = onToggleMaximize;
            _onClose = onClose;
            _logoLight = logoLight;
            _logoDark = logoDark;
            _ownsLogos = ownsLogos;
            _pal = new NeutralPalette(dark);
            _lockDpi = lockDpi && dpiOverride > 0f;
            _dpi = dpiOverride > 0f ? dpiOverride : NativeUi.GetDpiScaleForPoint(Cursor.Position);

            Dock = DockStyle.Top;
            Height = S(BaseHeight);
            Margin = Padding.Empty;
            TabStop = false;
            DoubleBuffered = true;
            AccessibleName = "Window title bar";
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            _toolTip = new ToolTip
            {
                InitialDelay = 550,
                ReshowDelay = 200,
                AutoPopDelay = 4000,
                ShowAlways = false
            };
        }

        private int S(int px) { return NativeUi.Scale(px, _dpi); }

        private static bool IsZhUi()
        {
            try
            {
                return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
                    .Equals("zh", StringComparison.OrdinalIgnoreCase);
            }
            catch { return true; }
        }

        public void SetTheme(bool dark)
        {
            if (_pal.Dark != dark)
            {
                _pal = new NeutralPalette(dark);
                Invalidate();
            }
        }

        public void SetMaximized(bool maximized)
        {
            if (_isMaximized != maximized)
            {
                _isMaximized = maximized;
                if (_tooltipBtn == 2) UpdateToolTip(2, true);
                Invalidate();
            }
        }

        public void SetWindowActive(bool active)
        {
            if (_isWindowActive != active)
            {
                _isWindowActive = active;
                Invalidate();
            }
        }

        public void UpdateDpi(float dpi)
        {
            if (!_lockDpi && dpi >= 0.9f && Math.Abs(dpi - _dpi) > 0.01f)
            {
                _dpi = dpi;
                Height = S(BaseHeight);
                Invalidate();
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!_lockDpi)
            {
                UpdateDpi(NativeUi.GetDpiScale(Handle));
            }
        }

        private Rectangle CloseRect { get { int bw = S(ButtonWidth); return new Rectangle(Width - bw, 0, bw, Height); } }
        private Rectangle MaxRect { get { int bw = S(ButtonWidth); return new Rectangle(Width - bw * 2, 0, bw, Height); } }
        private Rectangle MinRect { get { int bw = S(ButtonWidth); return new Rectangle(Width - bw * 3, 0, bw, Height); } }

        private int HitTestButton(Point pt)
        {
            if (pt.Y < 0 || pt.Y > Height) return 0;
            var c = CloseRect;
            if (pt.X >= c.Left && (_isMaximized ? pt.X <= Width : pt.X < c.Right)) return 3;
            var m = MaxRect;
            if (pt.X >= m.Left && pt.X < c.Left) return 2;
            var n = MinRect;
            if (pt.X >= n.Left && pt.X < m.Left) return 1;
            return 0;
        }

        private void UpdateToolTip(int btn, bool force = false)
        {
            if (!force && _tooltipBtn == btn) return;
            _tooltipBtn = btn;
            if (IsDisposed || _toolTip == null) return;
            try
            {
                if (btn == 0)
                {
                    _toolTip.SetToolTip(this, null);
                    return;
                }
                bool zh = IsZhUi();
                string text;
                if (btn == 1) text = zh ? "最小化" : "Minimize";
                else if (btn == 2) text = _isMaximized ? (zh ? "向下还原" : "Restore") : (zh ? "最大化" : "Maximize");
                else text = zh ? "关闭（后台运行）" : "Close to tray";
                _toolTip.SetToolTip(this, text);
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                long lp = m.LParam.ToInt64();
                var pt = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                bool inTopResize = !_isMaximized && pt.Y < S(5);
                if (inTopResize || HitTestButton(pt) == 0)
                {
                    m.Result = (IntPtr)HTTRANSPARENT;
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next = HitTestButton(e.Location);
            if (next != _hoverBtn)
            {
                _hoverBtn = next;
                UpdateToolTip(next);
                InvalidateButtons();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverBtn != 0 || _pressedBtn != 0)
            {
                _hoverBtn = 0;
                _pressedBtn = 0;
                UpdateToolTip(0);
                InvalidateButtons();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int hit = HitTestButton(e.Location);
            if (hit != 0)
            {
                _pressedBtn = hit;
                Capture = true;
                InvalidateButtons();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right)
            {
                var form = FindForm();
                if (form != null && !form.IsDisposed && form.IsHandleCreated)
                {
                    NativeUi.ShowSystemMenuAtCursor(form.Handle);
                }
                return;
            }
            if (e.Button != MouseButtons.Left) return;

            int wasPressed = _pressedBtn;
            if (wasPressed != 0)
            {
                _pressedBtn = 0;
                Capture = false;
                int hit = HitTestButton(e.Location);
                _hoverBtn = hit;
                InvalidateButtons();
                if (hit == wasPressed)
                {
                    if (hit == 3 && _onClose != null) _onClose();
                    else if (hit == 2 && _onToggleMaximize != null) _onToggleMaximize();
                    else if (hit == 1 && _onMinimize != null) _onMinimize();
                }
            }
        }

        private void InvalidateButtons()
        {
            int totalW = S(ButtonWidth) * 3;
            Invalidate(new Rectangle(Math.Max(0, Width - totalW), 0, totalW, Height));
        }

        public void RenderToGraphics(Graphics g, int width, int simulatedHoverBtn = 0)
        {
            Width = width;
            Height = S(BaseHeight);
            _hoverBtn = simulatedHoverBtn;
            _pressedBtn = 0;
            PaintBar(g);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintBar(e.Graphics);
        }

        private void PaintBar(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.None;
            using (var bg = new SolidBrush(_pal.Canvas))
            {
                g.FillRectangle(bg, 0, 0, Width, Height);
            }

            Image cornerLogo = _pal.Dark ? (_logoDark ?? _logoLight) : (_logoLight ?? _logoDark);
            if (cornerLogo != null)
            {
                int lsz = S(20);
                int lx = S(12);
                int ly = (Height - lsz) / 2;
                var prevInterp = g.InterpolationMode;
                var prevOffset = g.PixelOffsetMode;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                try
                {
                    var dest = new Rectangle(lx, ly, lsz, lsz);
                    if (_isWindowActive)
                    {
                        g.DrawImage(cornerLogo, dest);
                    }
                    else
                    {
                        var cm = new ColorMatrix { Matrix33 = 0.56f };
                        using (var attrs = new ImageAttributes())
                        {
                            attrs.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                            g.DrawImage(cornerLogo, dest, 0, 0, cornerLogo.Width, cornerLogo.Height, GraphicsUnit.Pixel, attrs);
                        }
                    }
                }
                catch { }
                g.InterpolationMode = prevInterp;
                g.PixelOffsetMode = prevOffset;
            }

            DrawCaptionButton(g, MinRect, 1);
            DrawCaptionButton(g, MaxRect, 2);
            DrawCaptionButton(g, CloseRect, 3);
        }

        private void DrawCaptionButton(Graphics g, Rectangle rect, int id)
        {
            bool pressed = _pressedBtn == id && _hoverBtn == id;
            bool hover = _hoverBtn == id;
            if (pressed || hover)
            {
                Color bg;
                if (id == 3)
                {
                    bg = pressed ? Color.FromArgb(197, 15, 31) : Color.FromArgb(232, 17, 35);
                }
                else
                {
                    bg = pressed
                        ? (_pal.Dark ? Color.FromArgb(52, 52, 60) : Color.FromArgb(230, 230, 235))
                        : _pal.HoverBg;
                }
                g.SmoothingMode = SmoothingMode.None;
                using (var brush = new SolidBrush(bg))
                {
                    g.FillRectangle(brush, rect);
                }
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color fg = (hover || pressed) && id == 3
                ? Color.White
                : (_isWindowActive ? _pal.TextSecondary : _pal.TextMuted);
            if ((hover || pressed) && id != 3) fg = _pal.TextPrimary;

            float cx = rect.X + rect.Width / 2f;
            float cy = rect.Y + rect.Height / 2f;
            float stroke = Math.Max(1.05f, 1.15f * _dpi);

            using (var pen = new Pen(fg, stroke))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                if (id == 1)
                {
                    float half = 4.2f * _dpi;
                    g.DrawLine(pen, cx - half, cy, cx + half, cy);
                }
                else if (id == 2)
                {
                    if (_isMaximized)
                    {
                        float inner = 6.2f * _dpi;
                        float off = 2.0f * _dpi;
                        float left = cx - (inner + off) / 2f;
                        float top = cy - (inner + off) / 2f;
                        using (var p = NativeUi.CreateRoundedRectPath(new RectangleF(left, top + off, inner, inner), 0.9f * _dpi))
                            g.DrawPath(pen, p);
                        g.DrawLine(pen, left + off + 0.4f, top, left + inner + off - 0.8f, top);
                        g.DrawLine(pen, left + inner + off, top + 0.8f, left + inner + off, top + inner - 0.4f);
                    }
                    else
                    {
                        float sz = 7.6f * _dpi;
                        using (var p = NativeUi.CreateRoundedRectPath(new RectangleF(cx - sz / 2f, cy - sz / 2f, sz, sz), 1.0f * _dpi))
                            g.DrawPath(pen, p);
                    }
                }
                else
                {
                    float half = 3.6f * _dpi;
                    g.DrawLine(pen, cx - half, cy - half, cx + half, cy + half);
                    g.DrawLine(pen, cx + half, cy - half, cx - half, cy + half);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_toolTip != null)
                {
                    try { _toolTip.Dispose(); } catch { }
                }
                if (_ownsLogos && _logoLight != null)
                {
                    try { _logoLight.Dispose(); } catch { }
                    _logoLight = null;
                }
                if (_ownsLogos && _logoDark != null)
                {
                    try { _logoDark.Dispose(); } catch { }
                    _logoDark = null;
                }
            }
            base.Dispose(disposing);
        }
    }
}
