using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace ZapretTrayManager
{
    internal sealed partial class MainWindow
    {
        const int IntroDuration = 1450;
        const int WordmarkDuration = 1075;
        const int PageDuration = 155;
        WordmarkLabel wordmark;
        System.Windows.Forms.Timer introTimer;
        System.Windows.Forms.Timer pageTimer;
        readonly Stopwatch pageClock = new Stopwatch();
        int activePage = -1;
        PanelReveal pageMask, introMask;
        readonly Stopwatch introClock = new Stopwatch();
        readonly Random introNoise = new Random();
        bool introSeen;
        int decodeFrame = -1;

        bool MotionEnabled
        {
            get { return settings.terminal_effects && SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast; }
        }

        void PlayIntro()
        {
            if (introSeen || !Visible) return;
            introSeen = true;
            if (!MotionEnabled) return;

            introMask = new PanelReveal(pages[0]);
            introTimer = new System.Windows.Forms.Timer { Interval = 16 };
            introTimer.Tick += (s, e) => RenderIntro();
            introClock.Restart();
            RenderIntro();
            introTimer.Start();
        }

        void RenderIntro()
        {
            if (!Visible || !MotionEnabled || introClock.ElapsedMilliseconds >= IntroDuration)
            {
                FinishIntro();
                return;
            }
            double elapsed = introClock.Elapsed.TotalMilliseconds;
            var title = ProductIdentity.Wordmark;
            const int frameMs = 85;
            if (elapsed < WordmarkDuration)
            {
                int frame = (int)(elapsed / frameMs);
                if (frame != decodeFrame)
                {
                    decodeFrame = frame;
                    wordmark.PreviousPreview = wordmark.PreviewText;
                    int resolved = Math.Min(title.Length, (int)(elapsed * title.Length / WordmarkDuration));
                    var chars = title.ToCharArray();
                    const string pool = "acdefhklmnoprstuxz0123456789";
                    for (int i = resolved; i < chars.Length; i++)
                        if (Char.IsLetterOrDigit(chars[i])) chars[i] = pool[introNoise.Next(pool.Length)];
                    wordmark.PreviewText = new string(chars);
                }
                wordmark.PreviewBlend = (float)Ease((elapsed % frameMs) / frameMs);
                wordmark.Invalidate();
            }
            else if (wordmark.PreviewText != null)
            {
                wordmark.PreviewText = null;
                wordmark.PreviousPreview = null;
                wordmark.Invalidate();
            }

            for (int i = 0; i < navigation.Length; i++)
            {
                var button = (PanelButton)navigation[i];
                float opacity = (float)Ease((elapsed - 185 - i * 90) / 150);
                if (button.EntranceOpacity == opacity && button.Visible == (opacity > 0)) continue;
                button.EntranceOpacity = opacity;
                button.Visible = opacity > 0;
                button.Invalidate();
            }
            introMask.Reveal(Ease((elapsed - 410) / (IntroDuration - 410)));
        }

        void FinishIntro()
        {
            if (introTimer == null) return;
            introTimer.Dispose();
            introTimer = null;
            introClock.Stop();
            introMask.Dispose();
            introMask = null;
            wordmark.PreviewText = null;
            wordmark.PreviousPreview = null;
            wordmark.Invalidate();
            foreach (PanelButton button in navigation)
            {
                button.EntranceOpacity = 1;
                button.Visible = true;
                button.Invalidate();
            }
        }

        void PlayPageReveal(Panel page)
        {
            if (!MotionEnabled) return;
            pageMask = new PanelReveal(page);
            pageMask.Reveal(.22);
            pageClock.Restart();
            pageTimer = new System.Windows.Forms.Timer { Interval = 15 };
            pageTimer.Tick += (s, e) =>
            {
                double progress = pageClock.Elapsed.TotalMilliseconds / PageDuration;
                if (!MotionEnabled || progress >= 1) FinishPageReveal();
                else pageMask.Reveal(.22 + .78 * Ease(progress));
            };
            pageTimer.Start();
        }

        void FinishPageReveal()
        {
            if (pageTimer == null) return;
            pageTimer.Dispose();
            pageTimer = null;
            pageClock.Stop();
            pageMask.Dispose();
            pageMask = null;
        }

        static double Ease(double value)
        {
            double progress = Math.Max(0, Math.Min(1, value));
            return progress * progress * (3 - 2 * progress);
        }
    }

    internal sealed class PanelReveal : IDisposable
    {
        readonly Panel page;
        int height = -1;

        internal PanelReveal(Panel page) { this.page = page; }

        internal void Reveal(double progress)
        {
            int visibleHeight = Math.Max(1, (int)Math.Round(page.ClientSize.Height * progress));
            if (visibleHeight == height) return;
            height = visibleHeight;
            // Change the native clip without sizing the panel or its HWND children.
            page.Region = new Region(new Rectangle(0, 0, page.ClientSize.Width, height));
        }

        public void Dispose()
        {
            page.Region = null;
        }
    }
}
