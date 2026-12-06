using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ZapretTrayManager
{
    internal sealed class SignalReadout : Control
    {
        readonly Func<UiPalette> colors;
        readonly Timer pulse;
        string record;
        bool checking, online, initialized;
        int frame;

        internal SignalReadout(Func<UiPalette> colors)
        {
            this.colors = colors;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            AccessibleName = "Отклик доменов";
            pulse = new Timer { Interval = 65 };
            pulse.Tick += (s, e) =>
            {
                if (!Visible || ++frame > 5) CancelPulse();
                else Invalidate();
            };
        }

        internal bool IsPulsing { get { return pulse.Enabled; } }

        internal void UpdateState(string result, bool testing, bool running, bool effects)
        {
            if (!effects) CancelPulse();
            if (initialized && result == record && testing == checking && running == online) return;
            bool transition = initialized && Visible && effects;
            initialized = true;
            record = result;
            checking = testing;
            online = running;
            AccessibleDescription = checking ? "Идёт проверка" : record ?? "Нет результатов";
            if (transition)
            {
                frame = 1;
                pulse.Stop();
                pulse.Start();
            }
            Invalidate();
        }

        internal void CancelPulse()
        {
            if (frame == 0) return;
            pulse.Stop();
            frame = 0;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = colors();
            var g = e.Graphics;
            g.Clear(p.Surface);
            float scale = Math.Min(Width / 156f, Height / 160f);
            var old = g.Save();
            g.TranslateTransform((Width - 156 * scale) / 2, (Height - 160 * scale) / 2);
            g.ScaleTransform(scale, scale);
            using (var grid = new SolidBrush(Blend(p.Surface, p.Stroke, .39f)))
            using (var trace = new Pen(p.Rule))
            using (var rim = new Pen(p.Stroke))
            using (var active = new Pen(p.Accent, 2))
            {
                for (int y = 8; y <= 128; y += 4)
                    for (int x = 8; x <= 148; x += 4)
                        if ((x + y) % 12 == 0) g.FillRectangle(grid, x, y, 1, 1);
                g.DrawRectangle(rim, 0, 0, 155, 159);
                g.DrawLine(trace, 0, 132, 155, 132);
                g.DrawLine(trace, 13, 69, 143, 69);
                g.DrawLine(trace, 78, 10, 78, 128);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawEllipse(trace, 32, 23, 92, 92);
                g.DrawEllipse(trace, 42, 33, 72, 72);

                int passed, total;
                Parse(record, out passed, out total);
                int lit = total == 0 ? 0 : (int)Math.Ceiling(12d * passed / total);
                for (int sector = 0; sector < 12; sector++)
                    g.DrawArc(sector < lit ? active : rim, 24, 15, 108, 108, -90 + sector * 30 + 2, 20);
                using (var badge = new SolidBrush(p.Surface)) g.FillRectangle(badge, 37, 51, 82, 34);
                if (frame > 0)
                {
                    using (var sweep = new SolidBrush(Blend(p.Surface, p.Accent, .29f)))
                    {
                        int y = 24 + frame * 17;
                        g.FillRectangle(sweep, 16 + frame, y, 11, 2);
                        g.FillRectangle(sweep, 110 - frame, y + 3, 25, 2);
                    }
                }
                g.Restore(old);
                string readout = checking ? "···" : total > 0 ? passed + "/" + total : "—";
                using (var figureFont = new Font(UiMetrics.DataFont, 16, FontStyle.Bold))
                    TextRenderer.DrawText(g, readout, figureFont, Slot(0, 47, 156, 43), p.Text,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                string caption = frame == 1 ? "[.:/]" : frame == 2 ? "[+::]" : checking ? "ПРОВЕРКА" : "ОТКЛИК ДОМЕНОВ";
                TextRenderer.DrawText(g, caption, Font, Slot(0, 133, 156, 26), online ? p.Accent : p.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        Rectangle Slot(int x, int y, int width, int height)
        {
            float scale = Math.Min(Width / 156f, Height / 160f);
            return Rectangle.Round(new RectangleF((Width - 156 * scale) / 2 + x * scale,
                (Height - 160 * scale) / 2 + y * scale, width * scale, height * scale));
        }

        static void Parse(string value, out int passed, out int total)
        {
            passed = total = 0;
            if (value == null) return;
            var fields = value.Split(new[] { " из " }, StringSplitOptions.None);
            if (fields.Length != 2 || !Int32.TryParse(fields[0], out passed) ||
                !Int32.TryParse(fields[1], out total) || passed < 0 || total < passed)
                passed = total = 0;
        }

        static Color Blend(Color from, Color to, float weight)
        {
            return Color.FromArgb((int)(from.R + (to.R - from.R) * weight),
                (int)(from.G + (to.G - from.G) * weight), (int)(from.B + (to.B - from.B) * weight));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) pulse.Dispose();
            base.Dispose(disposing);
        }
    }
}
