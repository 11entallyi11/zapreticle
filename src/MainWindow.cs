using System;
using System.Collections.Generic;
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
            if (SelfUpdate.HandleStartup(args)) return;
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
                catch (Exception ex) { MessageBox.Show(ex.Message, MainWindow.Caption, MessageBoxButtons.OK, MessageBoxIcon.Error); }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }

    internal sealed partial class MainWindow : Form
    {
        internal const string Caption = ProductIdentity.Name;
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string StartupValue = "ZapretTrayManager";
        const int ShowMessage = 0x8034;
        readonly Package package;
        readonly Engine engine;
        readonly Settings settings;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer;
        readonly System.Windows.Forms.Timer updateTimer;
        readonly Panel[] pages = new Panel[4];
        readonly Button[] navigation = new Button[4];
        readonly Icon appIcon;
        Label version, powerState, updateStatus, status, homeHint;
        Button power, update, admin, goToUpdates;
        Button managerUpdate;
        Release pendingManagerRelease;
        string pendingManagerFile;
        ComboBox strategies;
        Release available;
        bool busy, checkingRelease, binding, allowClose, exitRequested, adminAtLaunch, suppressActivate, autoEnablePending;
        CancellationTokenSource exitSignal = new CancellationTokenSource();
        int trayRetries;
        Version mountedVersion;
        bool localEngine;
        Label contextLabel;
        string pendingLaunchNotice;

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
            bool recoveredSettings;
            settings = Settings.LoadForStartup(package.State, out recoveredSettings);
            MigrateStartupCommand();
            palette = UiPalette.FromName(settings.theme);
            engine = new Engine(package);
            adminAtLaunch = Engine.IsAdmin;
            suppressActivate = args.Contains("--startup");
            autoEnablePending = args.Contains("--enable") || (suppressActivate && settings.auto_enable);
            Text = Caption;
            Name = "ZapretTrayManager";
            Font = new Font(UiMetrics.BodyFont, UiMetrics.BodySize);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            BackColor = background;
            ForeColor = white;
            FormBorderStyle = FormBorderStyle.None;
            DoubleBuffered = true;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(UiMetrics.WindowWidth, UiMetrics.WindowHeight);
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
                if (!exitRequested && e.CloseReason == CloseReason.UserClosing)
                    BeginInvoke(new Action(CloseFromWindow));
                else if (!exitRequested) BeginInvoke(new Action(Quit));
            };
            VisibleChanged += (s, e) =>
            {
                if (!Visible) { FinishIntro(); FinishPageReveal(); }
                UpdateReticleMotion();
            };
            Resize += (s, e) => { if (WindowState == FormWindowState.Minimized) Hide(); };

            Build();
            ApplyPalette();
            if (recoveredSettings) Notice("Повреждённые настройки сохранены отдельно. Используются настройки по умолчанию.", true);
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
                else PlayIntro();
                if (autoEnablePending && Package.IsReady(package.Root))
                    await Run(TryAutoEnable);
                await CheckRelease(false);
                if (autoEnablePending && Package.IsReady(package.Root))
                    await Run(TryAutoEnable);
            };
        }

        protected override bool ShowWithoutActivation { get { return suppressActivate; } }

        void BuildHome(Panel panel)
        {
            powerState = FlushText(panel, "", 0, 0, 258, 46, UiMetrics.ReadoutSize, Tone.Text);
            powerState.Font = new Font(UiMetrics.DisplayFont, UiMetrics.ReadoutSize, FontStyle.Bold);
            FlushText(panel, "Flowseal", 0, 49, 90, 24, UiMetrics.CaptionSize, Tone.Muted);
            version = MonoLabel(panel, "", 96, 49, 190, 24, Tone.Text);
            version.TextAlign = ContentAlignment.MiddleRight;
            Rule(panel, 0, 74, UiMetrics.ContentWidth, 1);
            FlushText(panel, "Права", 0, 77, 90, 24, UiMetrics.CaptionSize, Tone.Muted);
            var rights = LabelAt(panel, adminAtLaunch ? "Администратор" : "Пользователь", 96, 77, 190, 24,
                UiMetrics.CaptionSize, white);
            rights.TextAlign = ContentAlignment.MiddleRight;
            Rule(panel, 0, 105, UiMetrics.ContentWidth, 1);
            contextLabel = FlushText(panel, "", 0, 109, 178, 23, UiMetrics.CaptionSize, Tone.Muted);
            strategyResult = FlushText(panel, "", 184, 109, 102, 23, UiMetrics.CaptionSize, Tone.Muted);
            strategyResult.Name = "strategy-result";
            strategyResult.TextAlign = ContentAlignment.MiddleRight;
            power = ButtonAt(panel, "Включить zapret", 0, 178, UiMetrics.ContentWidth, UiMetrics.ActionHeight, null);
            ((PanelButton)power).IconName = "power";
            power.Click += async (s, e) =>
            {
                if (mountedVersion == null) SwitchPage(2, update);
                else await Run(ToggleEngine);
            };
            SetPrimary(power, true);

            var strategyPicker = ComboAt(panel, "Стратегия", 0, 134, UiMetrics.ContentWidth);
            strategies = strategyPicker;
            strategyPicker.Detail = item => StrategyScore((string)item, true);
            strategies.TabIndex = 0;
            power.TabIndex = 1;
            strategies.SelectedIndexChanged += async (s, e) =>
            {
                if (binding || strategies.SelectedItem == null) return;
                await Run(() => ChangeStrategy((string)strategies.SelectedItem));
            };
            homeHint = LabelAt(panel, "", 0, 223, UiMetrics.ContentWidth, 36, UiMetrics.CaptionSize, muted);
            goToUpdates = ButtonAt(panel, "", 0, 222, UiMetrics.ContentWidth, UiMetrics.ActionHeight, () => SwitchPage(2, update));
            admin = ButtonAt(panel, "Запуск от администратора", 0, 222, UiMetrics.ContentWidth, UiMetrics.ActionHeight, () => Elevate(false));
            admin.Visible = !adminAtLaunch;
        }

        Task ChangeStrategy(string selected)
        {
            string previous = settings.selected;
            if (String.Equals(previous, selected, StringComparison.OrdinalIgnoreCase)) return Task.FromResult(0);
            bool restart = engine.Running;
            try
            {
                if (restart)
                {
                    engine.Stop();
                    LaunchStrategy(selected);
                }
                settings.selected = selected;
                settings.Save(package.State);
                RefreshStrategyScore();
            }
            catch (Exception error)
            {
                settings.selected = previous;
                binding = true;
                try { strategies.SelectedItem = previous; }
                finally { binding = false; }
                if (restart)
                {
                    try
                    {
                        engine.Stop();
                        LaunchStrategy(previous);
                    }
                    catch (Exception recovery)
                    {
                        throw new IOException(error.Message + "\r\nПрежняя стратегия не запустилась: " + recovery.Message, error);
                    }
                }
                throw;
            }
            return Task.FromResult(0);
        }

        void FillStrategies()
        {
            LoadStrategyScores();
            var list = package.Strategies();
            mountedVersion = list.Length == 0 ? null : Package.ReadVersion(package.Root);
            RankStrategies(list);
            RefreshStatus();
        }

        void RankStrategies(string[] list)
        {
            string selection = settings.selected;
            binding = true;
            strategies.BeginUpdate();
            try
            {
                strategies.Items.Clear();
                strategies.Items.AddRange(SortStrategies(list, strategyScores));
                if (list.Length != 0)
                {
                    settings.selected = list.FirstOrDefault(name => String.Equals(name, selection,
                        StringComparison.OrdinalIgnoreCase)) ?? list[0];
                    strategies.SelectedItem = settings.selected;
                }
            }
            finally { strategies.EndUpdate(); binding = false; }
        }

        void RefreshStatus()
        {
            if (engine.StartFailed)
            {
                engine.Stop();
                pendingLaunchNotice = null;
                Notice("winws2 завершился. Подробности в диагностике.", true);
            }
            if (pendingLaunchNotice != null && engine.Ready)
            {
                pendingLaunchNotice = null;
                Notice("Стратегия запущена.");
            }
            bool mounted = strategies.Items.Count > 0;
            localEngine = !engine.Running && engine.HasInstallationEngine();
            version.Text = mounted ? mountedVersion.ToString() : "—";
            powerState.Text = !mounted ? "НЕТ ПАКЕТА" : engine.Ready || localEngine ? "ВКЛЮЧЁН" :
                engine.Running ? "ЗАПУСК…" : "ВЫКЛЮЧЕН";
            indicatorReady = engine.Ready || localEngine;
            powerState.ForeColor = indicatorReady ? accent : white;
            power.Text = !mounted ? "К установке" :
                engine.Running || localEngine ? "Выключить zapret" : "Включить zapret";
            ((PanelButton)power).IconName = mounted ? "power" : null;
            ((PanelButton)power).StopAction = engine.Running || localEngine;
            power.AccessibleName = power.Text;
            power.Enabled = !busy;
            strategies.Enabled = mounted && !busy && !localEngine;
            update.Enabled = !busy && !checkingRelease;
            managerUpdate.Enabled = !busy && !checkingRelease;
            admin.Enabled = !busy && !adminAtLaunch;
            update.Text = !mounted ? "Скачать zapret 2.0.0" : available != null ? "Установить Flowseal " + available.Version : "Проверить обновления Flowseal";
            update.AccessibleName = update.Text;
            bool hasUpdate = mounted && available != null;
            goToUpdates.Text = hasUpdate ? "Доступно обновление " + available.Version : "";
            goToUpdates.AccessibleName = goToUpdates.Text;
            goToUpdates.Visible = hasUpdate && adminAtLaunch;
            homeHint.Visible = !hasUpdate && adminAtLaunch;
            homeHint.Text = !mounted ? (Equals(updateStatus.Tag, Tone.Warning) ?
                "Не удалось скачать пакет. Повторите в настройках." : "Flowseal 2.0.0 устанавливается в настройках.") :
                localEngine ? "Движок запущен из этой папки вручную или через службу." :
                !adminAtLaunch ? "При включении Windows запросит права администратора." :
                engine.Ready ? "Изменение стратегии перезапустит движок." : "";
            RefreshDiagnosticActions();
            RefreshStrategyScore();
            UpdateHomeContext();
            if (++trayRetries == 4 && !Visible)
            {
                tray.Visible = false;
                tray.Visible = true;
            }
        }

        void UpdateHomeContext()
        {
            contextLabel.Text = testingStrategy == null ? "СТРАТЕГИЯ" :
                "ПРОВЕРКА " + (testTotal > 1 ? testPosition + "/" + testTotal + " · " : "· ") +
                Path.GetFileNameWithoutExtension(testingStrategy);
        }

        void Notice(string message, bool error = false)
        {
            if (message.EndsWith(".", StringComparison.Ordinal) && !message.EndsWith("..", StringComparison.Ordinal))
                message = message.Substring(0, message.Length - 1);
            status.Text = message;
            status.AccessibleDescription = message;
            toolTips.SetToolTip(status, message);
            status.Tag = error ? Tone.Warning : Tone.Muted;
            status.ForeColor = error ? warning : muted;
        }

        void LaunchStrategy(string strategy)
        {
            engine.Start(strategy, settings);
            pendingLaunchNotice = strategy;
            Notice("Запуск стратегии " + Path.GetFileNameWithoutExtension(strategy) + ".");
        }

        void Guard(Action action)
        {
            try { action(); }
            catch (Exception ex) { Report(ex); }
        }

        void Report(Exception ex)
        {
            Notice(ex.Message, true);
            if (Visible) ShowPanelMessage(ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else tray.ShowBalloonTip(4500, Caption, ex.Message, ToolTipIcon.Warning);
        }

        async Task Run(Func<Task> action, bool updateOperation = false)
        {
            if (busy || exitRequested || modalDepth > 0) return;
            busy = true;
            try
            {
                RefreshStatus();
                await action();
            }
            catch (Exception ex)
            {
                if (exitRequested) return;
                if (updateOperation)
                    ReleaseError(ex);
                else Report(ex);
            }
            finally
            {
                busy = false;
                if (exitRequested) FinishExit();
                else
                {
                    RefreshStatus();
                    if (updateOperation && pages[1].Visible) RefreshProfileSummaries();
                }
            }
        }

        async Task ToggleEngine()
        {
            if (engine.Running || localEngine)
            {
                bool driversStopped = engine.StopInstallation();
                pendingLaunchNotice = null;
                if (!driversStopped)
                {
                    Notice("zapret выключен. WinDivert не выгружен", true);
                    return;
                }
                Notice("zapret выключен.");
                if (available != null && !Engine.OtherEngineRunning())
                {
                    try { await Install(available); }
                    catch (Exception ex) { if (!exitRequested) ReleaseError(ex); }
                }
            }
            else if (!adminAtLaunch) Elevate(true);
            else LaunchStrategy(settings.selected);
        }

        Task TryAutoEnable()
        {
            autoEnablePending = false;
            if (adminAtLaunch) return ToggleEngine();
            Notice("Откройте менеджер из трея и включите zapret с правами администратора.");
            if (!Visible) tray.ShowBalloonTip(3500, Caption, status.Text, ToolTipIcon.Info);
            return Task.FromResult(0);
        }

        void Elevate(bool enable)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(Application.ExecutablePath, enable ? "--enable" : "--admin")
                    { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory })) { }
                allowClose = true;
                Close();
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) Notice("Запрос прав администратора отменён.");
                else throw;
            }
        }

        async Task CheckRelease(bool manual)
        {
            if (busy || checkingRelease || exitRequested || modalDepth > 0) return;
            checkingRelease = true;
            try
            {
                RefreshStatus();
                var installed = Package.ReadVersion(package.Root);
                bool initial = !Package.IsReady(package.Root);
                if (initial && installed != null && installed > Package.Baseline)
                    throw new InvalidDataException("Пакет " + installed + " повреждён. Для восстановления нужен релиз этой версии.");
                SetUpdateStatus(initial ? "Получаю Flowseal 2.0.0…" : "Проверяю стабильный релиз на GitHub…");
                var release = await Package.FindRelease(initial);
                if (exitRequested || IsDisposed) return;
                available = initial || release.Version > installed ? release : null;
                if (available == null)
                {
                    SetUpdateStatus("Установлена актуальная версия");
                    return;
                }
                SetUpdateStatus("Доступно обновление " + release.Version);
                if (modalDepth == 0 && (initial || (!manual && !busy && !engine.Running && !Engine.OtherEngineRunning())))
                    await Run(() => Install(release), true);
            }
            catch (Exception ex) { if (!exitRequested && !IsDisposed) ReleaseError(ex); }
            finally { checkingRelease = false; if (!exitRequested && !IsDisposed) RefreshStatus(); }
        }

        void ReleaseError(Exception exception)
        {
            string message = exception is WebException ? "GitHub недоступен. Повторите проверку позже." : exception.Message;
            SetUpdateStatus(message, true);
        }

        void SetUpdateStatus(string message, bool error = false)
        {
            updateStatus.Text = message;
            updateStatus.AccessibleDescription = message;
            toolTips.SetToolTip(updateStatus, message);
            updateStatus.Tag = error ? Tone.Warning : Tone.Muted;
            updateStatus.ForeColor = error ? warning : muted;
        }

        Task UpdateClick()
        {
            return available != null ? Run(() => Install(available), true) : CheckRelease(true);
        }

        async Task Install(Release release)
        {
            if (engine.Running || Engine.OtherEngineRunning())
            {
                SetUpdateStatus("Перед установкой остановите zapret.", true);
                return;
            }
            SetUpdateStatus("Скачиваю Flowseal " + release.Version + "…");
            string file = await package.Download(release, exitSignal.Token);
            try
            {
                if (exitRequested) return;
                if (Engine.OtherEngineRunning()) throw new IOException("Остановите запущенный winws перед установкой.");
                SetUpdateStatus("Проверяю и устанавливаю " + release.Version + "…");
                await Task.Run(() => package.Install(file, release));
            }
            finally { File.Delete(file); }
            if (exitRequested) return;
            available = null;
            FillStrategies();
            if (!listEditor.Modified) LoadUserList();
            SetUpdateStatus("Установлена версия " + release.Version);
            Notice("Flowseal " + release.Version + " готов к запуску.");
        }

        void OpenWindow()
        {
            if (exitRequested) return;
            suppressActivate = false;
            Show();
            PlayIntro();
            WindowState = FormWindowState.Normal;
            Activate();
            NativeBringToFront(Handle);
        }

        [System.Runtime.InteropServices.DllImport("user32", EntryPoint = "SetForegroundWindow")]
        static extern bool NativeBringToFront(IntPtr window);

        void CloseFromWindow()
        {
            if (exitRequested) return;
            if (settings.close_to_tray) Hide();
            else Quit();
        }

        void Quit()
        {
            if (exitRequested) return;
            exitRequested = true;
            updateTimer.Stop();
            timer.Stop();
            exitSignal.Cancel();
            if (tests != null) tests.Cancel();
            if (busy)
            {
                Notice("Завершаю текущую операцию и закрываю программу…");
                return;
            }
            FinishExit();
        }

        void FinishExit()
        {
            try
            {
                engine.StopInstallation();
                if (pendingManagerFile != null) SelfUpdate.Schedule(pendingManagerFile, pendingManagerRelease);
            }
            catch (Exception ex)
            {
                if (pendingManagerFile != null)
                {
                    try { File.Delete(pendingManagerFile); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    pendingManagerFile = null;
                }
                exitRequested = false;
                // The shutdown token has already fired; recreate it before accepting a retry.
                exitSignal.Dispose();
                exitSignal = new CancellationTokenSource();
                timer.Start();
                updateTimer.Start();
                OpenWindow();
                Report(ex);
                return;
            }
            allowClose = true;
            Close();
        }

        async Task UpdateManager()
        {
            Notice("Проверяю обновление zapret.icle…");
            var current = Version.Parse(Application.ProductVersion);
            var release = await SelfUpdate.Find(current, exitSignal.Token);
            if (release == null) { Notice("Установлена актуальная версия zapret.icle"); return; }
            if (exitRequested) return;
            if (ShowPanelMessage("Установить zapret.icle " + release.Version +
                "? Движок будет остановлен, менеджер перезапустится.", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes || exitRequested) return;
            Notice("Скачиваю zapret.icle " + release.Version + "…");
            string incoming = await package.Download(release, exitSignal.Token);
            if (exitRequested) { File.Delete(incoming); return; }
            pendingManagerFile = incoming;
            pendingManagerRelease = release;
            Quit();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (timer != null) timer.Dispose();
                FinishIntro();
                FinishPageReveal();
                if (reticleTimer != null) reticleTimer.Dispose();
                if (backdropBitmap != null) backdropBitmap.Dispose();
                toolTips.Dispose();
                if (updateTimer != null) updateTimer.Dispose();
                if (tray != null) { tray.Visible = false; tray.Dispose(); }
                if (engine != null) engine.Dispose();
                exitSignal.Dispose();
                if (appIcon != null) appIcon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
