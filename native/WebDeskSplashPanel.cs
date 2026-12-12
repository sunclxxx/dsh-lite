using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace DshWebDesk
{
    // Lightweight loading splash docked directly beneath native WebDeskTitleBar
    internal sealed class WebDeskSplashPanel : Panel
    {
        private const int WM_NCHITTEST = 0x0084;
        private const int HTTRANSPARENT = -1;

        private readonly Icon _icon;
        private Image _pixelAppPng;
        private readonly bool _ownsPixelPng;
        private readonly Timer _timer;
        private readonly bool _lockDpi;
        private NeutralPalette _pal;
        private float _dpi;
        private string _subtitle = "正在启动本地服务...";
        private float _phase;

        public WebDeskSplashPanel(
            Icon icon,
            Image pixelAppPng,
            bool dark,
            float dpiOverride = 0f,
            bool lockDpi = false,
            bool ownsPixelPng = false)
        {
            _icon = icon;
            _pixelAppPng = pixelAppPng;
            _ownsPixelPng = ownsPixelPng;
            _pal = new NeutralPalette(dark);
            _lockDpi = lockDpi && dpiOverride > 0f;
            _dpi = dpiOverride > 0f ? dpiOverride : NativeUi.GetDpiScaleForPoint(Cursor.Position);

            Dock = DockStyle.Fill;
            DoubleBuffered = true;
            AccessibleName = "DSH WebDesk";
            AccessibleDescription = _subtitle;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            _timer = new Timer { Interval = 33 };
            _timer.Tick += (s, e) =>
            {
                _phase = (_phase + 0.036f) % 1.0f;
                Invalidate(GetProgressBarInvalidateRect());
            };
            _timer.Start();
        }

        private Rectangle GetProgressBarInvalidateRect()
        {
            int cx = Width / 2;
            int cy = Height / 2 - S(24);
            int barW = S(144);
            int barH = Math.Max(2, S(3));
            return new Rectangle(cx - barW / 2 - 4, cy + S(74) - 4, barW + 8, barH + 8);
        }

        private int S(int px) { return NativeUi.Scale(px, _dpi); }

        public void SetTheme(bool dark) { _pal = new NeutralPalette(dark); Invalidate(); }

        public void SetSubtitle(string text)
        {
            _subtitle = text ?? "";
            AccessibleDescription = _subtitle;
            Invalidate();
        }

        public void StopAnimation() { _timer.Stop(); }

        public void UpdateDpi(float dpi)
        {
            if (!_lockDpi && dpi >= 0.9f && Math.Abs(dpi - _dpi) > 0.01f)
            {
                _dpi = dpi;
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

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                m.Result = (IntPtr)HTTRANSPARENT;
                return;
            }
            base.WndProc(ref m);
        }

        public void RenderToGraphics(Graphics g, int width, int height, float simulatedPhase = 0.42f)
        {
            _timer.Stop();
            _phase = simulatedPhase;
            Width = width;
            Height = height;
            PaintSplash(g);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintSplash(e.Graphics);
        }

        private void PaintSplash(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.None;
            using (var bg = new SolidBrush(_pal.Canvas)) g.FillRectangle(bg, 0, 0, Width, Height);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            int iconSz = S(48);
            int cx = Width / 2;
            int cy = Height / 2 - S(24);

            var prevInterp = g.InterpolationMode;
            var prevOffset = g.PixelOffsetMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            if (_pixelAppPng != null)
            {
                try { g.DrawImage(_pixelAppPng, new Rectangle(cx - iconSz / 2, cy - iconSz, iconSz, iconSz)); } catch { }
            }
            else if (_icon != null)
            {
                try { g.DrawIcon(_icon, new Rectangle(cx - iconSz / 2, cy - iconSz, iconSz, iconSz)); } catch { }
            }
            g.InterpolationMode = prevInterp;
            g.PixelOffsetMode = prevOffset;

            using (var titleFont = new Font(NativeUi.UiFontName, 16.67f * _dpi, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                int tw = S(400);
                NativeUi.DrawTextClean(g, "DSH WebDesk", titleFont,
                    new RectangleF(cx - tw / 2f, cy + S(12), tw, S(26)),
                    _pal.TextPrimary, StringAlignment.Center, StringAlignment.Center, true);
            }

            using (var subFont = new Font(NativeUi.UiFontName, 11.67f * _dpi, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                int sw = S(440);
                NativeUi.DrawTextClean(g, _subtitle, subFont,
                    new RectangleF(cx - sw / 2f, cy + S(40), sw, S(20)),
                    _pal.TextMuted, StringAlignment.Center, StringAlignment.Center, true);
            }

            float barW = S(144);
            float barH = Math.Max(2f, S(3));
            var barRect = new RectangleF(cx - barW / 2f, cy + S(74), barW, barH);
            using (var trackPath = NativeUi.CreateRoundedRectPath(barRect, barH / 2f))
            using (var trackBrush = new SolidBrush(_pal.Border))
            using (var fillBrush = new SolidBrush(_pal.TextPrimary))
            {
                g.FillPath(trackBrush, trackPath);
                g.SetClip(trackPath);
                float segW = S(48);
                float segX = barRect.X - segW + (barRect.Width + segW) * _phase;
                g.FillRectangle(fillBrush, segX, barRect.Y, segW, barRect.Height);
                g.ResetClip();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop();
                _timer.Dispose();
                if (_ownsPixelPng && _pixelAppPng != null)
                {
                    try { _pixelAppPng.Dispose(); } catch { }
                    _pixelAppPng = null;
                }
            }
            base.Dispose(disposing);
        }
    }
}
