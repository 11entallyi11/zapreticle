using System;
using System.Diagnostics;
using System.Drawing;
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
            return name == "dark"
                ? new UiPalette(0x161B20, 0x20272E, 0x1B2229, 0x687987, 0xF0F5F7, 0xB5C2CC,
                    0xFFC17A, 0xFFAA8A, 0xEDF3F7, 0x172129, 0x2B3640, 0x485763, 0x9DAAB5, 0xFFD191)
                : new UiPalette(0xF3F5F6, 0xE3E9ED, 0xFAFCFD, 0x78838D, 0x141C23, 0x505E6A,
                    0x9C4317, 0x953719, 0x17232C, 0xF8FCFF, 0xD6E0E7, 0xB2BFC9, 0x596672, 0x99501F);
        }
    }

    internal static class UiMetrics
    {
        internal const int WindowWidth = 464, WindowHeight = 435, Margin = 16, ContentWidth = 432;
        internal const int ContentTop = 100, ContentHeight = 284, ActionHeight = 36, Gap = 8;
        internal const string BodyFont = "Segoe UI", DisplayFont = "Bahnschrift", DataFont = "Consolas";
        internal const float BodySize = 10, CaptionSize = 9, BrandSize = 19, ReadoutSize = 24;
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

    // Keep the native button's keyboard and accessibility behavior while drawing its states.
    internal sealed class PanelButton : Button
    {
        readonly Func<UiPalette> colors;
        bool hover;
        internal bool Primary, Tab, Chrome, Danger, StopAction;
        internal string IconName;

        internal PanelButton(Func<UiPalette> colors)
        {
            this.colors = colors;
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = colors();
            bool selected = Primary && Enabled;
            bool stopping = StopAction && Enabled;
            var fill = Tab || Chrome ? (Tab && selected ? p.Selected : hover && Enabled ? p.Hover : p.Background) :
                stopping ? p.StopFill : selected ? p.Selected : hover && Enabled ? p.Hover : p.Surface;
            var ink = !Enabled ? p.Disabled : Tab ? (selected ? p.SelectedText : p.Muted) :
                stopping ? p.StopText : selected ? p.SelectedText : Danger ? p.Warning : p.Text;
            var bounds = ClientRectangle;
            using (var brush = new SolidBrush(fill))
            using (var border = new Pen(stopping ? p.StopFill : selected ? p.Selected : p.Stroke))
            using (var mark = new SolidBrush(ink))
            {
                e.Graphics.FillRectangle(brush, bounds);
                int unit = Math.Max(1, (int)Math.Round(e.Graphics.DpiX / 96f));
                if (!Tab && !Chrome) e.Graphics.DrawRectangle(border, 0, 0, bounds.Width - 1, bounds.Height - 1);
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

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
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
            int scale = Math.Max(1, (int)Math.Round(e.Graphics.DpiX / 96f));
            int side = 12 * scale;
            var box = new Rectangle(8 * scale, (Height - side) / 2, side, side);
            e.Graphics.Clear(p.Background);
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
                        new Point(box.X + 3 * scale, box.Y + 6 * scale), new Point(box.X + 5 * scale, box.Y + 8 * scale),
                        new Point(box.X + 10 * scale, box.Y + 3 * scale) });
            }
            var label = new Rectangle(box.Right + 7 * scale, 0, Width - box.Right - 10 * scale, Height);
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
        readonly Func<UiPalette> colors;

        internal PanelCombo(Func<UiPalette> colors) { this.colors = colors; }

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

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (message.Msg == 0x000F && IsHandleCreated)
            {
                using (var graphics = Graphics.FromHwnd(Handle)) DrawFrame(graphics);
            }
            else if ((message.Msg == 0x0317 || message.Msg == 0x0318) && message.WParam != IntPtr.Zero)
            {
                using (var graphics = Graphics.FromHdc(message.WParam)) DrawFrame(graphics);
            }
        }

        void DrawFrame(Graphics graphics)
        {
            if (colors == null) return;
            var p = colors();
            int scale = Math.Max(1, (int)Math.Round(graphics.DpiX / 96f));
            int arrowWidth = 19 * scale;
            var arrow = new Rectangle(Width - arrowWidth - 1, 1, arrowWidth, Height - 2);
            using (var fill = new SolidBrush(p.Surface))
            using (var frame = new Pen(Focused ? p.Accent : p.Stroke))
            using (var ink = new Pen(Enabled ? p.Text : p.Muted))
            {
                graphics.FillRectangle(fill, arrow);
                graphics.DrawRectangle(frame, 0, 0, Width - 1, Height - 1);
                graphics.DrawLine(frame, arrow.X, arrow.Top, arrow.X, arrow.Bottom - 1);
                int x = arrow.X + arrow.Width / 2;
                int y = Height / 2;
                graphics.DrawLines(ink, new[] { new Point(x - 3 * scale, y - scale), new Point(x, y + 2 * scale),
                    new Point(x + 3 * scale, y - scale) });
            }
        }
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

        [DllImport("user32")]
        static extern bool ReleaseCapture();
        [DllImport("user32")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);

        void Build()
        {
            var title = LabelAt(this, ProductIdentity.Wordmark, 16, 12, 250, 36, UiMetrics.BrandSize, white, true);
            title.UseCompatibleTextRendering = true;
            title.Font = Wordmark.Create();
            var subtitle = MonoLabel(this, "FLOWSEAL", 278, 12, 82, 36, Tone.Muted);
            title.MouseDown += DragWindow;
            subtitle.MouseDown += DragWindow;
            MouseDown += (s, e) => { if (e.Y < 56 * ClientSize.Height / UiMetrics.WindowHeight) DragWindow(s, e); };
            Rule(this, 16, 52, 432, 1);
            Rule(this, 16, 88, 432, 1);
            Rule(this, 16, 392, 432, 1);

            var labels = new[] { "Управление", "Профили", "Настройки", "Диагностика" };
            var icons = new[] { "power", "sliders-horizontal", "gear", "pulse" };
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                var button = TabAt(this, labels[i], UiMetrics.Margin + 108 * i, 53, 108, 35, () => SwitchPage(index));
                button.IconName = icons[i];
                button.Font = new Font(UiMetrics.BodyFont, UiMetrics.CaptionSize);
                button.TabIndex = i;
                navigation[i] = button;
            }
            for (int i = 0; i < pages.Length; i++)
            {
                pages[i] = new Panel { Name = "page-" + i, Bounds = new Rectangle(UiMetrics.Margin, UiMetrics.ContentTop,
                    UiMetrics.ContentWidth, UiMetrics.ContentHeight), TabIndex = i + 4 };
                Controls.Add(pages[i]);
            }
            BuildHome(pages[0]);
            BuildProfiles(pages[1]);
            BuildSettings(pages[2]);
            BuildTools(pages[3]);

            status = LabelAt(this, "", 120, 396, 328, 32, UiMetrics.CaptionSize, muted);
            studio = new LinkLabel { Text = "111.studio", AccessibleName = "111.studio",
                AccessibleDescription = "Открыть Telegram-канал студии", Bounds = new Rectangle(16, 396, 96, 32),
                Font = new Font(UiMetrics.DataFont, 10, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft, TabIndex = 8,
                LinkBehavior = LinkBehavior.AlwaysUnderline, Cursor = Cursors.Hand };
            studio.Links.Add(0, studio.Text.Length, UiPalette.StudioUrl);
            studio.LinkClicked += (s, e) => Guard(() => Process.Start(new ProcessStartInfo((string)e.Link.LinkData) { UseShellExecute = true }));
            Controls.Add(studio);
            ChromeButton("Свернуть в трей", "minus", 368, 9, Hide);
            ChromeButton("Закрыть программу", "x", 408, 10, () => Quit());
            SwitchPage(0);
        }

        void ChromeButton(string action, string icon, int x, int tabIndex, Action click)
        {
            var button = (PanelButton)ButtonAt(this, action, x, 12, 40, 36, click);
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
            for (int i = 0; i < pages.Length; i++)
            {
                pages[i].Visible = i == index;
                SetPrimary(navigation[i], i == index);
                navigation[i].AccessibleDescription = i == index ? "Текущий раздел" : "";
            }
            if (index == 1) RefreshProfileSummaries();
            if (index != 0 && signal != null) signal.CancelPulse();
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
            bool dark = settings.theme == "dark";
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
                    link.LinkColor = accent;
                    link.VisitedLinkColor = accent;
                    link.ActiveLinkColor = warning;
                }
                else if (child is Label)
                    child.ForeColor = ColorFor(child.Tag);
                else if (child is CheckBox || child is TextBox || child is ComboBox)
                {
                    child.BackColor = child is CheckBox ? surface : palette.Input;
                    child.ForeColor = white;
                }
                else if (child is Panel)
                    child.BackColor = child.Tag == null ? background : ColorFor(child.Tag);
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
            parent.Controls.Add(new Panel { Tag = Tone.Stroke, BackColor = palette.Rule,
                Bounds = new Rectangle(x, y, width, height), TabStop = false });
        }

        Label LabelAt(Control parent, string text, int x, int y, int width, int height, float points, Color color, bool bold = false)
        {
            var label = new Label { Text = text, ForeColor = color, AutoEllipsis = true,
                Tag = color == muted ? Tone.Muted : color == accent ? Tone.Accent : Tone.Text,
                Font = new Font(UiMetrics.BodyFont, points, bold ? FontStyle.Bold : FontStyle.Regular),
                Bounds = new Rectangle(x, y, width, height), TextAlign = ContentAlignment.MiddleLeft };
            parent.Controls.Add(label);
            return label;
        }

        Label MonoLabel(Control parent, string text, int x, int y, int width, int height, Tone tone)
        {
            var label = new Label { Text = text, Tag = tone, ForeColor = ColorFor(tone), AutoEllipsis = true,
                Font = new Font(UiMetrics.DataFont, UiMetrics.CaptionSize, FontStyle.Regular), Bounds = new Rectangle(x, y, width, height),
                TextAlign = ContentAlignment.MiddleLeft };
            parent.Controls.Add(label);
            return label;
        }

        Button ButtonAt(Control parent, string text, int x, int y, int width, int height, Action action)
        {
            var button = new PanelButton(() => palette) { Text = text, AccessibleName = text,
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
            var combo = new PanelCombo(() => palette) { AccessibleName = name, DropDownStyle = ComboBoxStyle.DropDownList,
                Bounds = new Rectangle(x, y, width, UiMetrics.ActionHeight), BackColor = palette.Input, ForeColor = white,
                DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false, DropDownHeight = 224,
                FlatStyle = FlatStyle.Flat, ItemHeight = 30 };
            combo.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                using (var fill = new SolidBrush(selected ? palette.Selected : palette.Input))
                    e.Graphics.FillRectangle(fill, e.Bounds);
                var textBounds = Rectangle.Inflate(e.Bounds, -5, 0);
                string detail = combo.Detail == null ? null : combo.Detail(combo.Items[e.Index]);
                Color ink = selected ? palette.SelectedText : white;
                if (!String.IsNullOrEmpty(detail) && (e.State & DrawItemState.ComboBoxEdit) == 0)
                {
                    var resultBounds = new Rectangle(textBounds.Right - 48, textBounds.Top, 48, textBounds.Height);
                    TextRenderer.DrawText(e.Graphics, detail, combo.Font, resultBounds, selected ? ink : muted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    textBounds.Width -= 54;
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
