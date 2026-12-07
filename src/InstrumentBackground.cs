using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ZapretTrayManager
{
    internal sealed class InstrumentPanel : Panel
    {
        internal InstrumentPanel()
        {
            DoubleBuffered = true;
        }

        protected override CreateParams CreateParams
        {
            get { var parameters = base.CreateParams; parameters.Style |= 0x02000000; return parameters; }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { InstrumentBackdrop.Paint(this, e.Graphics); }
    }

    internal static class InstrumentBackdrop
    {
        internal static void Paint(Control control, Graphics graphics)
        {
            int x = 0, y = 0;
            Control parent = control;
            while (parent != null && !(parent is Form))
            {
                x += parent.Left;
                y += parent.Top;
                parent = parent.Parent;
            }
            if (parent is MainWindow)
                ((MainWindow)parent).PaintBackdrop(graphics, x, y);
            else
                using (var fill = new SolidBrush(control.BackColor)) graphics.FillRectangle(fill, control.ClientRectangle);
        }
    }

    internal sealed class DashedRule : Control
    {
        readonly Func<Color> ink;

        internal DashedRule(Func<Color> ink)
        {
            this.ink = ink;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            SetStyle(ControlStyles.Selectable, false);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { InstrumentBackdrop.Paint(this, e.Graphics); }
        protected override void OnPaint(PaintEventArgs e)
        {
            float scale = Math.Max(1f, e.Graphics.DpiX / 96f);
            using (var pen = new Pen(ink(), scale) { DashPattern = new[] { 3f, 3f } })
                e.Graphics.DrawLine(pen, 0, (Height - 1) / 2f, Width, (Height - 1) / 2f);
        }
    }

    internal sealed class DialogShade : Form
    {
        internal DialogShade(Rectangle bounds)
        {
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            BackColor = Color.Black;
            Opacity = .90;
            Bounds = bounds;
        }

        protected override bool ShowWithoutActivation { get { return true; } }
    }

    internal sealed partial class MainWindow
    {
        const int HeaderBottom = 89;
        const int ReticleSegmentMs = 240;
        Timer reticleTimer;
        readonly Stopwatch reticleClock = new Stopwatch();
        Bitmap backdropBitmap;
        UiPalette backdropPalette;
        bool backdropHighContrast;
        int modalDepth;

        void UpdateReticleMotion()
        {
            if (!Visible || !MotionEnabled || modalDepth > 0)
            {
                if (reticleTimer != null) reticleTimer.Stop();
                reticleClock.Reset();
                InvalidateBackdrop();
                return;
            }
            if (reticleTimer == null)
            {
                reticleTimer = new Timer { Interval = 32 };
                reticleTimer.Tick += (s, e) =>
                {
                    if (!MotionEnabled) { UpdateReticleMotion(); return; }
                    InvalidateBackdrop();
                };
            }
            if (!reticleClock.IsRunning) reticleClock.Restart();
            reticleTimer.Start();
        }

        void InvalidateBackdrop()
        {
            int top = ClientSize.Height * HeaderBottom / UiMetrics.WindowHeight;
            Invalidate(new Rectangle(1, top, ClientSize.Width - 2, ClientSize.Height - top - 1));
            if (activePage < 0 || !pages[activePage].Visible) return;
            pages[activePage].Invalidate();
            if (activePage == 1) (profileLists.Visible ? profileLists : profileOptions).Invalidate();
        }

        protected override CreateParams CreateParams
        {
            get { var parameters = base.CreateParams; parameters.Style |= 0x02000000; return parameters; }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { PaintBackdrop(e.Graphics, 0, 0); }

        internal void PaintBackdrop(Graphics g, int offsetX, int offsetY)
        {
            if (ClientSize.Width < 1 || ClientSize.Height < 1) return;
            bool highContrast = SystemInformation.HighContrast;
            if (backdropBitmap == null || backdropBitmap.Size != ClientSize || backdropPalette != palette ||
                backdropHighContrast != highContrast)
            {
                if (backdropBitmap != null) backdropBitmap.Dispose();
                backdropBitmap = new Bitmap(ClientSize.Width, ClientSize.Height);
                backdropPalette = palette;
                backdropHighContrast = highContrast;
                using (var cache = Graphics.FromImage(backdropBitmap))
                {
                    cache.Clear(palette == null ? BackColor : background);
                    if (palette != null && !highContrast) DrawReticle(cache, false);
                }
            }
            g.DrawImageUnscaled(backdropBitmap, -offsetX, -offsetY);
            if (palette == null || highContrast || !reticleClock.IsRunning) return;
            var state = g.Save();
            try
            {
                g.TranslateTransform(-offsetX, -offsetY);
                DrawReticle(g, true);
            }
            finally { g.Restore(state); }
        }

        void DrawReticle(Graphics g, bool motionFrame)
        {
            float top = ClientSize.Height * HeaderBottom / (float)UiMetrics.WindowHeight;
            float x = ClientSize.Width / 2f;
            float y = (ClientSize.Height + top) / 2f;
            float scale = ClientSize.Width / (float)UiMetrics.WindowWidth;
            float radius = x - 11 * scale;
            if (radius <= 0) return;

            g.SetClip(new RectangleF(1, top, ClientSize.Width - 2, ClientSize.Height - top - 1), CombineMode.Intersect);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var ring = new RectangleF(x - radius, y - radius, radius * 2, radius * 2);
            using (var arc = new Pen(Color.FromArgb(17, white), 2 * scale))
            {
                if (motionFrame)
                {
                    double phase = reticleClock.Elapsed.TotalMilliseconds / ReticleSegmentMs % 12;
                    int current = (int)phase;
                    double fraction = phase - current;
                    arc.Color = Color.FromArgb((int)Math.Round(8 * (1 - fraction)), white);
                    g.DrawArc(arc, ring, current * 30 - 100, 20);
                    arc.Color = Color.FromArgb((int)Math.Round(8 * fraction), white);
                    g.DrawArc(arc, ring, ((current + 1) % 12) * 30 - 100, 20);
                    return;
                }
                using (var guide = new Pen(Color.FromArgb(15, white), scale) { DashPattern = new[] { 3f, 4f } })
                {
                    g.DrawLine(guide, 0, y, ClientSize.Width, y);
                    g.DrawLine(guide, x, top, x, ClientSize.Height);
                    float inner = radius * .72f;
                    g.DrawEllipse(guide, x - inner, y - inner, inner * 2, inner * 2);
                    for (int i = 0; i < 12; i++) g.DrawArc(arc, ring, i * 30 - 100, 20);
                }
            }
        }
    }
}
