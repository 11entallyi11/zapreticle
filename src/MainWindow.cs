using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ZapretTrayManager
{
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool elevation = args.Contains("--enable") || args.Contains("--admin");
            using (var mutex = new Mutex(false, @"Local\ZTrayManagerSingleInstance2"))
            {
                bool acquired = false;
                try { acquired = mutex.WaitOne(elevation ? 12000 : 0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                {
                    if (!args.Contains("--startup")) MainWindow.ShowExisting();
                    return;
                }
                try
                {
                    using (var window = new MainWindow(args)) Application.Run(window);
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Zapret Tray Manager 2", MessageBoxButtons.OK, MessageBoxIcon.Error); }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }

    internal sealed partial class MainWindow : Form
    {
        const string Caption = "Zapret Tray Manager 2";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string StartupValue = "ZapretTrayManager";
        const int ShowMessage = 0x8034;
        readonly Color background = Color.FromArgb(14, 21, 20);
        readonly Color surface = Color.FromArgb(25, 37, 34);
        readonly Color stroke = Color.FromArgb(62, 86, 77);
        readonly Color white = Color.FromArgb(229, 241, 235);
        readonly Color muted = Color.FromArgb(166, 192, 182);
        readonly Color accent = Color.FromArgb(144, 241, 190);
        readonly Color warning = Color.FromArgb(255, 201, 145);
        readonly Package package;
        readonly Engine engine;
        readonly Settings settings;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer;
        readonly System.Windows.Forms.Timer updateTimer;
        readonly Panel[] pages = new Panel[4];
        readonly Button[] navigation = new Button[4];
        readonly Icon appIcon;
        Label version, powerState, updateStatus, status;
        Button power, update, admin;
        ComboBox strategies;
        Release available;
        bool busy, checkingRelease, binding, allowClose, adminAtLaunch, suppressActivate, autoEnablePending;
        int trayRetries;
        Version mountedVersion;

        [System.Runtime.InteropServices.DllImport("user32", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr FindWindow(string className, string title);
        [System.Runtime.InteropServices.DllImport("user32")]
        static extern bool PostMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);

        internal static void ShowExisting()
        {
            IntPtr target = FindWindow(null, Caption);
            if (target != IntPtr.Zero) PostMessage(target, ShowMessage, IntPtr.Zero, IntPtr.Zero);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == ShowMessage) OpenWindow();
            base.WndProc(ref message);
        }

        internal MainWindow(string[] args)
        {
            package = new Package(AppDomain.CurrentDomain.BaseDirectory);
            package.Recover();
            settings = Settings.Load(package.State) ?? new Settings();
            engine = new Engine(package);
            adminAtLaunch = Engine.IsAdmin;
            suppressActivate = args.Contains("--startup");
            autoEnablePending = args.Contains("--enable") || (suppressActivate && settings.auto_enable);
            Text = Caption;
            Name = "ZapretTrayManager";
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            BackColor = background;
            ForeColor = white;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(464, 435);
            appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            Icon = appIcon;

            var menu = new ContextMenuStrip();
            menu.Items.Add("Открыть", null, (s, e) => OpenWindow());
            menu.Items.Add("Включить / выключить", null, async (s, e) => await Run(ToggleEngine));
            menu.Items.Add("Проверить обновления", null, async (s, e) => await CheckRelease(true));
            menu.Items.Add("Выход", null, (s, e) => Quit());
            tray = new NotifyIcon { Icon = appIcon, Text = Caption, ContextMenuStrip = menu, Visible = true };
            tray.MouseDoubleClick += (s, e) => OpenWindow();
            FormClosing += (s, e) =>
            {
                if (allowClose || e.CloseReason == CloseReason.WindowsShutDown) return;
                e.Cancel = true;
                Hide();
            };
            Resize += (s, e) => { if (WindowState == FormWindowState.Minimized) Hide(); };

            Build();
            FillStrategies();
            timer = new System.Windows.Forms.Timer { Interval = 500 };
            timer.Tick += (s, e) => RefreshStatus();
            timer.Start();
            updateTimer = new System.Windows.Forms.Timer { Interval = 4 * 60 * 60 * 1000 };
            updateTimer.Tick += async (s, e) => await CheckRelease(false);
            updateTimer.Start();
            Shown += async (s, e) =>
            {
                if (suppressActivate) Hide();
                if (autoEnablePending && Package.IsReady(package.Root))
                    await Run(TryAutoEnable);
                await CheckRelease(false);
                if (autoEnablePending && Package.IsReady(package.Root))
                    await Run(TryAutoEnable);
            };
        }

        protected override bool ShowWithoutActivation { get { return suppressActivate; } }

        void Build()
        {
            var title = LabelAt(this, "Zapret 2", 16, 8, 205, 34, 23, white, true);
            title.AccessibleName = Caption;
            version = LabelAt(this, "", 276, 12, 155, 27, 10, accent, true);
            version.TextAlign = ContentAlignment.MiddleRight;

            string[] names = { "Главная", "Настройки", "Списки", "Диагностика" };
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                navigation[i] = ButtonAt(this, names[i], 16 + 105 * i, 51, 101, 34, () => SwitchPage(index));
                pages[i] = new Panel { BackColor = background, Bounds = new Rectangle(16, 95, 416, 260) };
                Controls.Add(pages[i]);
            }
            BuildHome(pages[0]);
            BuildSettings(pages[1]);
            BuildLists(pages[2]);
            BuildTools(pages[3]);
            status = LabelAt(this, "", 16, 361, 416, 33, 9, muted);
            SwitchPage(0);
        }

        void BuildHome(Panel panel)
        {
            var card = new Panel { BackColor = surface, Bounds = new Rectangle(0, 0, 416, 109) };
            panel.Controls.Add(card);
            powerState = LabelAt(card, "", 12, 7, 391, 30, 13, white, true);
            power = ButtonAt(card, "Включить Zapret", 12, 42, 392, 51, null);
            power.Click += async (s, e) => await Run(ToggleEngine);
            SetPrimary(power, true);

            LabelAt(panel, "Стратегия", 0, 115, 150, 25, 10, muted);
            strategies = ComboAt(panel, "Стратегия", 0, 143, 416);
            strategies.SelectedIndexChanged += async (s, e) =>
            {
                if (binding || strategies.SelectedItem == null) return;
                await Run(() =>
                {
                    var selected = (string)strategies.SelectedItem;
                    if (engine.Running)
                    {
                        engine.Stop();
                        try { engine.Start(selected, settings); }
                        catch
                        {
                            FillStrategies();
                            engine.Start(settings.selected, settings);
                            throw;
                        }
                    }
                    settings.selected = selected;
                    settings.Save(package.State);
                    return Task.FromResult(0);
                }, true);
            };
            updateStatus = LabelAt(panel, "", 0, 182, 416, 29, 10, muted);
            update = ButtonAt(panel, "Проверить обновления", 0, 218, 198, 35, null);
            update.Click += async (s, e) => await UpdateClick();
            admin = ButtonAt(panel, "Запуск от администратора", 206, 218, 210, 35, () =>
            {
                if (adminAtLaunch) Notice("Менеджер запущен с правами администратора.");
                else Elevate(false);
            });
        }

        Label LabelAt(Control parent, string text, int x, int y, int width, int height, float points, Color color, bool bold = false)
        {
            var label = new Label { Text = text, ForeColor = color, AutoEllipsis = true,
                Font = new Font("Segoe UI", points, bold ? FontStyle.Bold : FontStyle.Regular),
                Bounds = new Rectangle(x, y, width, height), TextAlign = ContentAlignment.MiddleLeft };
            parent.Controls.Add(label);
            return label;
        }

        Button ButtonAt(Control parent, string text, int x, int y, int width, int height, Action action)
        {
            var button = new Button { Text = text, AccessibleName = text,
                Bounds = new Rectangle(x, y, width, height), FlatStyle = FlatStyle.Flat,
                BackColor = surface, ForeColor = white, Cursor = Cursors.Hand, UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderColor = stroke;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(44, 66, 57);
            if (action != null) button.Click += (s, e) => Guard(action);
            parent.Controls.Add(button);
            return button;
        }

        void SetPrimary(Button button, bool primary)
        {
            button.BackColor = primary ? accent : surface;
            button.ForeColor = primary ? background : white;
            button.FlatAppearance.BorderColor = primary ? accent : stroke;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(185, 251, 213) : Color.FromArgb(44, 66, 57);
        }

        ComboBox ComboAt(Control parent, string name, int x, int y, int width)
        {
            var combo = new ComboBox { AccessibleName = name, DropDownStyle = ComboBoxStyle.DropDownList,
                Bounds = new Rectangle(x, y, width, 27), BackColor = surface, ForeColor = white,
                FlatStyle = FlatStyle.Flat, MaxDropDownItems = 8 };
            parent.Controls.Add(combo);
            return combo;
        }

        void SwitchPage(int index)
        {
            for (int i = 0; i < pages.Length; i++)
            {
                pages[i].Visible = i == index;
                SetPrimary(navigation[i], i == index);
            }
        }

        void FillStrategies()
        {
            var list = package.Strategies();
            mountedVersion = list.Length == 0 ? null : Package.ReadVersion(package.Root);
            binding = true;
            strategies.Items.Clear();
            strategies.Items.AddRange(list);
            if (list.Length != 0)
            {
                settings.selected = list.FirstOrDefault(name => String.Equals(name, settings.selected,
                    StringComparison.OrdinalIgnoreCase)) ?? list[0];
                strategies.SelectedItem = settings.selected;
            }
            binding = false;
            RefreshStatus();
        }

        void RefreshStatus()
        {
            if (engine.StartFailed)
            {
                engine.Stop();
                Notice("winws2 завершился. Подробности в диагностике.", true);
            }
            bool mounted = strategies.Items.Count > 0;
            version.Text = mounted ? "Flowseal " + mountedVersion : "Flowseal 2.0.0";
            powerState.Text = !mounted ? "Требуется установка" : engine.Ready ? "●  Zapret включён" :
                engine.Running ? "●  Запуск Zapret…" : "○  Zapret выключен";
            powerState.ForeColor = engine.Ready ? accent : white;
            power.Text = engine.Running ? "Выключить Zapret" : "Включить Zapret";
            power.AccessibleName = power.Text;
            power.Enabled = mounted && !busy;
            strategies.Enabled = mounted && !busy;
            update.Enabled = !busy && !checkingRelease;
            admin.Enabled = !busy;
            admin.Text = adminAtLaunch ? "Права администратора" : "Запуск от администратора";
            update.Text = !mounted ? "Скачать Zapret 2.0.0" : available != null ? "Установить " + available.Version : "Проверить обновления";
            update.AccessibleName = update.Text;
            if (++trayRetries == 4 && !Visible)
            {
                tray.Visible = false;
                tray.Visible = true;
            }
        }

        void Notice(string message, bool error = false)
        {
            status.Text = message;
            status.AccessibleDescription = message;
            status.ForeColor = error ? warning : muted;
        }

        void Guard(Action action)
        {
            try { action(); }
            catch (Exception ex) { Report(ex); }
        }

        void Report(Exception ex)
        {
            Notice(ex.Message, true);
            if (Visible) MessageBox.Show(this, ex.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else tray.ShowBalloonTip(4500, Caption, ex.Message, ToolTipIcon.Warning);
        }

        async Task Run(Func<Task> action, bool updateOperation = false)
        {
            if (busy) return;
            busy = true;
            RefreshStatus();
            try { await action(); }
            catch (Exception ex)
            {
                if (updateOperation)
                    ReleaseError(ex);
                else Report(ex);
            }
            finally { busy = false; RefreshStatus(); }
        }

        Task ToggleEngine()
        {
            if (engine.Running)
            {
                engine.Stop();
                Notice("Zapret выключен.");
            }
            else if (!adminAtLaunch) Elevate(true);
            else
            {
                engine.Start(settings.selected, settings);
                Notice("Запуск стратегии " + Path.GetFileNameWithoutExtension(settings.selected) + ".");
            }
            return Task.FromResult(0);
        }

        Task TryAutoEnable()
        {
            autoEnablePending = false;
            if (adminAtLaunch) return ToggleEngine();
            Notice("Откройте менеджер из трея и включите Zapret с правами администратора.");
            if (!Visible) tray.ShowBalloonTip(3500, Caption, status.Text, ToolTipIcon.Info);
            return Task.FromResult(0);
        }

        void Elevate(bool enable)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(Application.ExecutablePath, enable ? "--enable" : "--admin")
                    { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory })) { }
                Quit(true);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) Notice("Запрос прав администратора отменён.");
                else throw;
            }
        }

        async Task CheckRelease(bool manual)
        {
            if (busy || checkingRelease) return;
            checkingRelease = true;
            RefreshStatus();
            try
            {
                var installed = Package.ReadVersion(package.Root);
                bool initial = !Package.IsReady(package.Root);
                if (initial && installed != null && installed > Package.Baseline)
                    throw new InvalidDataException("Пакет " + installed + " повреждён. Для восстановления нужен релиз этой версии.");
                updateStatus.Text = initial ? "Получаю Flowseal 2.0.0…" : "Проверяю стабильный релиз на GitHub…";
                var release = await Package.FindRelease(initial);
                available = initial || release.Version > installed ? release : null;
                if (available == null)
                {
                    updateStatus.Text = "Установлена актуальная версия";
                    return;
                }
                updateStatus.Text = "Доступно обновление " + release.Version;
                if (initial || (!manual && settings.auto_update && !busy && !engine.Running && !Engine.OtherEngineRunning()))
                    await Run(() => Install(release), true);
            }
            catch (Exception ex) { ReleaseError(ex); }
            finally { checkingRelease = false; RefreshStatus(); }
        }

        void ReleaseError(Exception exception)
        {
            string message = exception is WebException ? "GitHub недоступен. Повторите проверку позже." : exception.Message;
            updateStatus.Text = message;
            Notice(message, true);
        }

        Task UpdateClick()
        {
            return available != null ? Run(() => Install(available), true) : CheckRelease(true);
        }

        async Task Install(Release release)
        {
            if (engine.Running || Engine.OtherEngineRunning())
            {
                Notice("Перед установкой остановите Zapret.", true);
                return;
            }
            updateStatus.Text = "Скачиваю Flowseal " + release.Version + "…";
            string file = await package.Download(release);
            try
            {
                if (Engine.OtherEngineRunning()) throw new IOException("Остановите запущенный winws перед установкой.");
                updateStatus.Text = "Проверяю и устанавливаю " + release.Version + "…";
                await Task.Run(() => package.Install(file, release));
            }
            finally { File.Delete(file); }
            available = null;
            FillStrategies();
            if (!listEditor.Modified) LoadUserList();
            updateStatus.Text = "Установлена версия " + release.Version;
            Notice("Flowseal " + release.Version + " готов к запуску.");
        }

        void OpenWindow()
        {
            suppressActivate = false;
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            NativeBringToFront(Handle);
        }

        [System.Runtime.InteropServices.DllImport("user32", EntryPoint = "SetForegroundWindow")]
        static extern bool NativeBringToFront(IntPtr window);

        void Quit(bool handoff = false)
        {
            if (busy && !handoff)
            {
                Notice("Дождитесь завершения операции.");
                return;
            }
            allowClose = true;
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (timer != null) timer.Dispose();
                if (updateTimer != null) updateTimer.Dispose();
                if (tray != null) { tray.Visible = false; tray.Dispose(); }
                if (engine != null) engine.Dispose();
                if (appIcon != null) appIcon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
