using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ZapretTrayManager
{
    internal sealed class UiPalette
    {
        internal const string StudioUrl = "https://t.me/prodbyill";

        internal readonly Color Background, Surface, Input, Stroke, Text, Muted, Accent, Warning,
            Selected, SelectedText, Hover, Rule, Disabled, Focus;
        internal Color StopFill { get { return Background.GetBrightness() < .5f ? ColorAt(0xF5A27C) : ColorAt(0x9E3D24); } }
        internal Color StopText { get { return Background.GetBrightness() < .5f ? ColorAt(0x231614) : ColorAt(0xFFF8F4); } }

        UiPalette(int background, int surface, int input, int stroke, int text, int muted,
            int accent, int warning, int selected, int selectedText, int hover, int rule, int disabled, int focus)
        {
            Background = ColorAt(background);
            Surface = ColorAt(surface);
            Input = ColorAt(input);
            Stroke = ColorAt(stroke);
            Text = ColorAt(text);
            Muted = ColorAt(muted);
            Accent = ColorAt(accent);
            Warning = ColorAt(warning);
            Selected = ColorAt(selected);
            SelectedText = ColorAt(selectedText);
            Hover = ColorAt(hover);
            Rule = ColorAt(rule);
            Disabled = ColorAt(disabled);
            Focus = ColorAt(focus);
        }

        static Color ColorAt(int value) { return Color.FromArgb(unchecked((int)0xff000000) | value); }

        internal static UiPalette FromName(string name)
        {
            return name != "light"
                ? new UiPalette(0x161B20, 0x20272E, 0x1B2229, 0x687987, 0xF0F5F7, 0xB5C2CC,
                    0xFFC17A, 0xFFAA8A, 0xEDF3F7, 0x172129, 0x2B3640, 0x485763, 0x9DAAB5, 0xFFD191)
                : new UiPalette(0xF3F5F6, 0xE3E9ED, 0xFAFCFD, 0x78838D, 0x141C23, 0x505E6A,
                    0x9C4317, 0x953719, 0x17232C, 0xF8FCFF, 0xD6E0E7, 0xB2BFC9, 0x596672, 0x99501F);
        }
    }

    internal static class UiMetrics
    {
        internal const int WindowWidth = 310, WindowHeight = 435, Margin = 12, ContentWidth = 286;
        internal const int ContentTop = 98, ContentHeight = 286, ActionHeight = 36, Gap = 8;
        internal const string BodyFont = "Segoe UI", DisplayFont = "Bahnschrift", DataFont = "Consolas";
        internal const float BodySize = 10, CaptionSize = 9, BrandSize = 15, ReadoutSize = 24;
    }

    internal static class Wordmark
    {
        static readonly PrivateFontCollection fonts = new PrivateFontCollection();
        // GDI+ reads the embedded font from this memory for the lifetime of the app.
        static readonly IntPtr fontData = Load();

        static IntPtr Load()
        {
            using (var asset = Assembly.GetExecutingAssembly().GetManifestResourceStream("Syncopate-Bold.ttf"))
            using (var data = new MemoryStream())
            {
                asset.CopyTo(data);
                byte[] bytes = data.ToArray();
                IntPtr memory = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, memory, bytes.Length);
                fonts.AddMemoryFont(memory, bytes.Length);
                return memory;
            }
        }

        internal static Font Create()
        {
            return new Font(fonts.Families[0], UiMetrics.BrandSize, FontStyle.Bold);
        }
    }

    internal class InstrumentLabel : Label
    {
        protected override void OnPaintBackground(PaintEventArgs e) { InstrumentBackdrop.Paint(this, e.Graphics); }
    }

    internal sealed class FlushLabel : InstrumentLabel
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            var align = TextAlign == ContentAlignment.MiddleRight ? TextFormatFlags.Right : TextFormatFlags.Left;
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, align | TextFormatFlags.NoPadding |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                TextFormatFlags.VerticalCenter);
        }
    }

    internal sealed class WordmarkLabel : InstrumentLabel
    {
        internal string PreviewText { get; set; }
        internal string PreviousPreview { get; set; }
        internal float PreviewBlend { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var style = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                style.LineAlignment = StringAlignment.Center;
                e.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                if (PreviousPreview != null)
                    using (var previous = new SolidBrush(Color.FromArgb((int)(255 * (1 - PreviewBlend)), ForeColor)))
                        e.Graphics.DrawString(PreviousPreview, Font, previous, ClientRectangle, style);
                using (var ink = new SolidBrush(Color.FromArgb(PreviousPreview == null ? 255 : (int)(255 * PreviewBlend), ForeColor)))
                    e.Graphics.DrawString(PreviewText ?? Text, Font, ink, ClientRectangle, style);
            }
        }
    }

    // Keep the native button's keyboard and accessibility behavior while drawing its states.
    internal sealed class PanelButton : Button
    {
        readonly Func<UiPalette> colors;
        readonly Func<bool> motion;
        readonly Stopwatch hoverClock = new Stopwatch();
        Timer hoverTimer;
        bool hover;
        float hoverAmount, hoverFrom;
        internal bool Primary, Tab, Chrome, IconOnly, Danger, StopAction;
        internal string IconName;
        internal float EntranceOpacity = 1;

        internal PanelButton(Func<UiPalette> colors, Func<bool> motion)
        {
            this.colors = colors;
            this.motion = motion;
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = colors();
            if (IconOnly)
            {
                PaintNavigation(e.Graphics, p);
                return;
            }
            bool selected = Primary && Enabled;
            bool stopping = StopAction && Enabled;
            var fill = stopping ? p.StopFill : selected ? p.Selected : Tab || Chrome ? p.Background : p.Surface;
            if (Enabled)
                fill = Blend(fill, stopping ? Blend(p.StopFill, p.StopText, .12f) :
                    selected ? Blend(p.Selected, p.SelectedText, .12f) : p.Hover, hoverAmount);
            var ink = !Enabled ? p.Disabled : Tab ? (selected ? p.SelectedText : p.Muted) :
                stopping ? p.StopText : selected ? p.SelectedText : Danger ? p.Warning : p.Text;
            var bounds = ClientRectangle;
            using (var brush = new SolidBrush(fill))
            {
                e.Graphics.FillRectangle(brush, bounds);
                int unit = Math.Max(1, (int)Math.Round(e.Graphics.DpiX / 96f));
                if (Tab && selected)
                {
                    using (var marker = new SolidBrush(p.StopFill))
                        e.Graphics.FillRectangle(marker, 0, bounds.Height - 2 * unit, 16 * unit, 2 * unit);
                }
                var textBounds = bounds;
                if (IconName != null)
                {
                    int size = (int)Math.Round(16 * e.Graphics.DpiX / 96f);
                    int gap = 4 * unit;
                    int textWidth = Chrome ? 0 : TextRenderer.MeasureText(e.Graphics, Text, Font,
                        new Size(Int32.MaxValue, Int32.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
                    int left = (bounds.Width - size - (Chrome ? 0 : gap + textWidth)) / 2;
                    Phosphor.Draw(e.Graphics, IconName, left, (bounds.Height - size) / 2, size, ink);
                    textBounds = new Rectangle(left + size + gap, 0, textWidth, bounds.Height);
                }
                if (!Chrome || IconName == null) TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                if (Focused && ShowFocusCues)
                {
                    using (var focus = new Pen(stopping ? p.StopText : selected ? p.SelectedText : p.Focus))
                    {
                        var outline = Rectangle.Inflate(bounds, -3 * unit, -3 * unit);
                        outline.Width--;
                        outline.Height--;
                        e.Graphics.DrawRectangle(focus, outline);
                    }
                }
            }
        }

        void PaintNavigation(Graphics graphics, UiPalette palette)
        {
            // Transparent WinForms buttons can replay sibling paint into their own client area.
            using (var fill = new SolidBrush(palette.Background)) graphics.FillRectangle(fill, ClientRectangle);
            float highlight = Enabled ? hoverAmount : 0;
            Color ink = Enabled ? Blend(Primary ? palette.Accent : palette.Muted, palette.Accent, highlight) : palette.Disabled;
            int icon = (int)Math.Round((Primary ? 22 : 21) * graphics.DpiX / 96f);
            int x = (Width - icon) / 2;
            int y = (Height - icon) / 2;
            Phosphor.Draw(graphics, IconName, x, y, icon, Blend(palette.Background, ink, EntranceOpacity),
                highlight * EntranceOpacity);
            if (Focused && ShowFocusCues)
            {
                using (var pen = new Pen(palette.Focus))
                    graphics.DrawRectangle(pen, x - 4, y - 4, icon + 7, icon + 7);
            }
        }

        static Color Blend(Color from, Color to, float amount)
        {
            return Color.FromArgb((int)Math.Round(from.R + (to.R - from.R) * amount),
                (int)Math.Round(from.G + (to.G - from.G) * amount),
                (int)Math.Round(from.B + (to.B - from.B) * amount));
        }

        void SetHover(bool value)
        {
            hover = value && Enabled && Visible;
            hoverFrom = hoverAmount;
            hoverClock.Restart();
            if (hoverTimer == null)
            {
                hoverTimer = new Timer { Interval = 15 };
                hoverTimer.Tick += (s, e) => PaintHoverFrame();
            }
            if (motion() && Visible) hoverTimer.Start();
            PaintHoverFrame();
        }

        void PaintHoverFrame()
        {
            const double duration = 145;
            double elapsed = motion() && Visible ? Math.Min(1, hoverClock.Elapsed.TotalMilliseconds / duration) : 1;
            float opacity = (float)(1 - Math.Pow(1 - elapsed, 3));
            hoverAmount = hoverFrom + ((hover ? 1f : 0f) - hoverFrom) * opacity;
            if (elapsed >= 1) hoverTimer.Stop();
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); SetHover(true); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(false); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); if (!Enabled && hover) SetHover(false); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible && hoverTimer != null)
            {
                hover = false;
                hoverAmount = 0;
                hoverTimer.Stop();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && hoverTimer != null) { hoverTimer.Dispose(); hoverTimer = null; }
            base.Dispose(disposing);
        }
    }

    internal sealed class PanelCheckBox : CheckBox
    {
        readonly Func<UiPalette> colors;

        internal PanelCheckBox(Func<UiPalette> colors)
        {
            this.colors = colors;
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = colors();
            float scale = Math.Max(1f, e.Graphics.DpiX / 96f);
            int side = (int)Math.Round(12 * scale);
            var box = new Rectangle((int)Math.Round(8 * scale), (Height - side) / 2, side, side);
            using (var backdrop = new SolidBrush(p.Background)) e.Graphics.FillRectangle(backdrop, ClientRectangle);
            using (var fill = new SolidBrush(Checked ? p.Selected : p.Input))
            using (var border = new Pen(Checked ? p.Selected : p.Stroke))
            {
                e.Graphics.FillRectangle(fill, box);
                e.Graphics.DrawRectangle(border, box);
            }
            if (Checked)
            {
                using (var pen = new Pen(p.SelectedText, 1.5f * scale))
                    e.Graphics.DrawLines(pen, new[] {
                        new PointF(box.X + 3 * scale, box.Y + 6 * scale), new PointF(box.X + 5 * scale, box.Y + 8 * scale),
                        new PointF(box.X + 10 * scale, box.Y + 3 * scale) });
            }
            int left = box.Right + (int)Math.Round(7 * scale);
            var label = new Rectangle(left, 0, Width - left - (int)Math.Round(3 * scale), Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, label, Enabled ? p.Text : p.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            if (Focused && ShowFocusCues)
            {
                using (var focus = new Pen(p.Focus))
                {
                    e.Graphics.DrawRectangle(focus, 2, 2, Width - 5, Height - 5);
                }
            }
        }
    }

    internal sealed class PanelCombo : ComboBox
    {
        internal int FieldHeight = UiMetrics.ActionHeight;
        internal Func<object, string> Detail;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SizeField();
        }

        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            if ((specified & BoundsSpecified.Height) != 0) FieldHeight = (int)Math.Round(FieldHeight * factor.Height);
            base.ScaleControl(factor, specified);
            if (IsHandleCreated) SizeField();
        }

        void SizeField()
        {
            SendMessage(Handle, 0x0153, (IntPtr)(-1), (IntPtr)(FieldHeight - 4)); // CB_SETITEMHEIGHT
        }

        [DllImport("user32")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);

    }

    internal sealed partial class MainWindow
    {
        enum Tone { Muted, Accent, Warning, Stroke, Text }

        UiPalette palette;
        Color background { get { return palette.Background; } }
        Color surface { get { return palette.Surface; } }
        Color white { get { return palette.Text; } }
        Color muted { get { return palette.Muted; } }
        Color accent { get { return palette.Accent; } }
        Color warning { get { return palette.Warning; } }
        Button lightTheme, darkTheme;
        bool indicatorReady;
        LinkLabel studio;
        readonly ToolTip toolTips = new ToolTip { ShowAlways = true };

        [DllImport("user32")]
        static extern bool ReleaseCapture();
        [DllImport("user32")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);

        void Build()
        {
            wordmark = new WordmarkLabel { Text = ProductIdentity.Wordmark, Font = Wordmark.Create(),
                Bounds = new Rectangle(12, 10, 180, 36), ForeColor = white };
            var title = wordmark;
            Controls.Add(title);
            title.MouseDown += DragWindow;
            var managerVersion = FlushText(this, Application.ProductVersion, 192, 10, 32, 36, 8, Tone.Muted);
            managerVersion.TextAlign = ContentAlignment.MiddleRight;
            managerVersion.AccessibleName = "Версия zapret.icle " + Application.ProductVersion;
            managerVersion.MouseDown += DragWindow;
            toolTips.SetToolTip(managerVersion, managerVersion.AccessibleName);
            MouseDown += (s, e) => { if (e.Y < 56 * ClientSize.Height / UiMetrics.WindowHeight) DragWindow(s, e); };
            Rule(this, 12, 52, UiMetrics.ContentWidth, 1);
            Rule(this, 12, 88, UiMetrics.ContentWidth, 1);
            Rule(this, 12, 392, UiMetrics.ContentWidth, 1);

            var labels = new[] { "Главная", "Профили", "Настройки", "Диагностика" };
            var icons = new[] { "power", "sliders-horizontal", "gear", "pulse" };
            var tabWidths = new[] { 72, 71, 71, 72 };
            int tabX = UiMetrics.Margin;
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                var button = TabAt(this, labels[i], tabX, 53, tabWidths[i], 35, () => SwitchPage(index));
                tabX += tabWidths[i];
                button.IconOnly = true;
                button.IconName = icons[i];
                toolTips.SetToolTip(button, labels[i]);
                button.TabIndex = i;
                navigation[i] = button;
            }
            for (int i = 0; i < pages.Length; i++)
            {
                pages[i] = new InstrumentPanel { Name = "page-" + i, Bounds = new Rectangle(UiMetrics.Margin, UiMetrics.ContentTop,
                    UiMetrics.ContentWidth, UiMetrics.ContentHeight), TabIndex = i + 4 };
                Controls.Add(pages[i]);
            }
            BuildHome(pages[0]);
            BuildProfiles(pages[1]);
            BuildSettings(pages[2]);
            BuildTools(pages[3]);

            status = FlushText(this, "zapret выключен", 101, 396, 197, 30, UiMetrics.CaptionSize, Tone.Muted);
            status.TextAlign = ContentAlignment.MiddleRight;
            studio = new LinkLabel { Text = "111.studio", AccessibleName = "111.studio",
                AccessibleDescription = "Открыть Telegram-канал студии", Bounds = new Rectangle(9, 396, 91, 30),
                Font = new Font(UiMetrics.BodyFont, UiMetrics.CaptionSize, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft, TabIndex = 8,
                UseCompatibleTextRendering = false, BackColor = background,
                LinkBehavior = LinkBehavior.AlwaysUnderline, Cursor = Cursors.Hand };
            studio.Links.Add(0, studio.Text.Length, UiPalette.StudioUrl);
            studio.LinkClicked += (s, e) => Guard(() => Process.Start(new ProcessStartInfo((string)e.Link.LinkData) { UseShellExecute = true }));
            Controls.Add(studio);
            ChromeButton("Свернуть в трей", "minus", 226, 9, Hide);
            ChromeButton("Закрыть окно", "x", 262, 10, CloseFromWindow);
            SwitchPage(0);
        }

        void ChromeButton(string action, string icon, int x, int tabIndex, Action click)
        {
            var button = (PanelButton)ButtonAt(this, action, x, 10, 36, 36, click);
            button.IconName = icon;
            button.Chrome = true;
            button.Font = new Font(UiMetrics.BodyFont, 14);
            button.TabIndex = tabIndex;
        }

        void DragWindow(object sender, MouseEventArgs e)
        {
            BeginDrag(this, e);
        }

        static void BeginDrag(Form window, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(window.Handle, 0x00A1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (palette == null) return;
            using (var pen = new Pen(palette.Stroke))
                e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        void SwitchPage(int index, Control focus = null)
        {
            FinishIntro();
            int previous = activePage;
            FinishPageReveal();
            activePage = index;
            for (int i = 0; i < pages.Length; i++)
            {
                pages[i].Visible = i == index;
                SetPrimary(navigation[i], i == index);
                navigation[i].AccessibleDescription = i == index ? "Текущий раздел" : "";
            }
            if (index == 1) RefreshProfileSummaries();
            if (previous >= 0 && previous != index && Visible && focus == null) PlayPageReveal(pages[index]);
            if (focus != null) focus.Focus();
        }

        void ChangeTheme(string name)
        {
            if (busy) { Notice("Дождитесь завершения операции перед сменой темы."); return; }
            string previous = settings.theme;
            settings.theme = name;
            try { settings.Save(package.State); }
            catch { settings.theme = previous; throw; }
            palette = UiPalette.FromName(name);
            ApplyPalette();
        }

        void ApplyPalette()
        {
            BackColor = background;
            ForeColor = white;
            StyleTree(this);
            bool dark = settings.theme != "light";
            SetPrimary(lightTheme, !dark);
            SetPrimary(darkTheme, dark);
            lightTheme.AccessibleDescription = dark ? "" : "Текущая палитра";
            darkTheme.AccessibleDescription = dark ? "Текущая палитра" : "";
            powerState.ForeColor = indicatorReady ? accent : white;
            Invalidate(true);
        }

        void StyleTree(Control root)
        {
            foreach (Control child in root.Controls)
            {
                if (child is LinkLabel)
                {
                    var link = (LinkLabel)child;
                    link.BackColor = background;
                    link.LinkColor = accent;
                    link.VisitedLinkColor = accent;
                    link.ActiveLinkColor = warning;
                }
                else if (child is Label)
                {
                    child.ForeColor = ColorFor(child.Tag);
                    child.BackColor = background;
                }
                else if (child is CheckBox || child is TextBox || child is ComboBox)
                {
                    child.BackColor = child is CheckBox ? background : palette.Input;
                    child.ForeColor = white;
                }
                else if (child is InstrumentPanel)
                    child.BackColor = background;
                StyleTree(child);
            }
        }

        Color ColorFor(object tag)
        {
            if (Equals(tag, Tone.Muted)) return muted;
            if (Equals(tag, Tone.Accent)) return accent;
            if (Equals(tag, Tone.Warning)) return warning;
            if (Equals(tag, Tone.Stroke)) return palette.Rule;
            return white;
        }

        void Rule(Control parent, int x, int y, int width, int height)
        {
            parent.Controls.Add(new DashedRule(() => palette.Rule)
                { Bounds = new Rectangle(x, y, width, height), TabStop = false });
        }

        Label LabelAt(Control parent, string text, int x, int y, int width, int height, float points, Color color, bool bold = false)
        {
            var label = new InstrumentLabel { Text = text, ForeColor = color, AutoEllipsis = true,
                Tag = color == muted ? Tone.Muted : color == accent ? Tone.Accent : Tone.Text,
                Font = new Font(UiMetrics.BodyFont, points, bold ? FontStyle.Bold : FontStyle.Regular),
                Bounds = new Rectangle(x, y, width, height), TextAlign = ContentAlignment.MiddleLeft };
            parent.Controls.Add(label);
            return label;
        }

        Label FlushText(Control parent, string text, int x, int y, int width, int height, float points, Tone tone)
        {
            var label = new FlushLabel { Text = text, Tag = tone, ForeColor = ColorFor(tone), AutoEllipsis = true,
                Font = new Font(UiMetrics.BodyFont, points), Bounds = new Rectangle(x, y, width, height) };
            parent.Controls.Add(label);
            return label;
        }

        Label MonoLabel(Control parent, string text, int x, int y, int width, int height, Tone tone)
        {
            var label = new InstrumentLabel { Text = text, Tag = tone, ForeColor = ColorFor(tone), AutoEllipsis = true,
                Font = new Font(UiMetrics.DataFont, UiMetrics.CaptionSize, FontStyle.Regular), Bounds = new Rectangle(x, y, width, height),
                TextAlign = ContentAlignment.MiddleLeft };
            parent.Controls.Add(label);
            return label;
        }

        Button ButtonAt(Control parent, string text, int x, int y, int width, int height, Action action)
        {
            var button = new PanelButton(() => palette, () => MotionEnabled) { Text = text, AccessibleName = text,
                Bounds = new Rectangle(x, y, width, height) };
            if (action != null) button.Click += (s, e) => Guard(action);
            parent.Controls.Add(button);
            return button;
        }

        PanelButton TabAt(Control parent, string text, int x, int y, int width, int height, Action action)
        {
            var button = (PanelButton)ButtonAt(parent, text, x, y, width, height, action);
            button.Tab = true;
            return button;
        }

        void SetPrimary(Button button, bool primary)
        {
            ((PanelButton)button).Primary = primary;
            button.Invalidate();
        }

        PanelCombo ComboAt(Control parent, string name, int x, int y, int width)
        {
            var combo = new PanelCombo() { AccessibleName = name, DropDownStyle = ComboBoxStyle.DropDownList,
                Bounds = new Rectangle(x, y, width, UiMetrics.ActionHeight), BackColor = palette.Input, ForeColor = white,
                DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false, DropDownHeight = 224,
                FlatStyle = FlatStyle.Flat, ItemHeight = 30 };
            combo.DrawItem += (s, e) =>
            {
                if (e.Index < 0 || e.Index >= combo.Items.Count || e.Bounds.Width <= 10 || e.Bounds.Height <= 0) return;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                using (var fill = new SolidBrush(selected ? palette.Selected : palette.Input))
                    e.Graphics.FillRectangle(fill, e.Bounds);
                var textBounds = Rectangle.Inflate(e.Bounds, -5, 0);
                string detail = combo.Detail == null ? null : combo.Detail(combo.Items[e.Index]);
                Color ink = selected ? palette.SelectedText : white;
                int detailWidth = String.IsNullOrEmpty(detail) ? 0 : TextRenderer.MeasureText(e.Graphics, detail, combo.Font).Width + 4;
                if (detailWidth > 0 && textBounds.Width >= detailWidth * 2 && (e.State & DrawItemState.ComboBoxEdit) == 0)
                {
                    var resultBounds = new Rectangle(textBounds.Right - detailWidth, textBounds.Top, detailWidth, textBounds.Height);
                    TextRenderer.DrawText(e.Graphics, detail, combo.Font, resultBounds, selected ? ink : muted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    textBounds.Width -= detailWidth + 6;
                }
                TextRenderer.DrawText(e.Graphics, combo.GetItemText(combo.Items[e.Index]), combo.Font, textBounds,
                    ink, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                // Selected rows already have a solid fill. The closed field has a solid focus border.
            };
            parent.Controls.Add(combo);
            return combo;
        }
    }
}
