using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

namespace ZapretTrayManager
{
    internal static class Smoke
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        static string Hash(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        [STAThread]
        static void Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            if (args[0] == "layout") { Layout(args[1]); return; }
            if (args[0] == "layout-states") { LayoutStates(args[1], args.Length > 2); return; }
            if (args[0] == "layout-empty") { LayoutEmpty(args[1]); return; }
            if (args[0] == "layout-editors") { LayoutEditors(args[1]); return; }
            if (args[0] == "shutdown") { Shutdown(args[1], args[2]); return; }
            var clean = new Package(args[1]);
            var migrated = new Package(args[2]);
            var archive = args[3];
            var release = new Release { Version = Package.Baseline, Length = new FileInfo(archive).Length,
                Digest = "D684DD566FF286A4C4FC5615E06455058859F01E98142E2853468A9509AC3D70" };
            if (args[0] == "online")
            {
                var latest = Package.FindRelease(false).GetAwaiter().GetResult();
                var fallback = Package.ReleaseFromWebsite();
                release = Package.FindRelease(true).GetAwaiter().GetResult();
                Check(latest.Version >= Package.Baseline && release.Version == Package.Baseline, "Wrong GitHub releases.");
                Check(latest.Version == fallback.Version && String.Equals(latest.Digest, fallback.Digest,
                    StringComparison.OrdinalIgnoreCase), "Release sources disagree.");
                foreach (var item in new[] { release, fallback })
                {
                    var downloaded = clean.Download(item).GetAwaiter().GetResult();
                    try
                    {
                        if (item.Version == Package.Baseline)
                            Check(Hash(downloaded) == Hash(archive), "Downloaded archive differs.");
                    }
                    finally { File.Delete(downloaded); }
                }
                Console.WriteLine("Pinned and stable GitHub ZIP downloads verified with SHA-256.");
                return;
            }
            var oldVersion = Package.ReadVersion(migrated.Root);
            Check(oldVersion == new Version(1, 10, 4), "Expected an untouched 1.10.4 fixture.");
            var oldSettings = File.ReadAllText(Path.Combine(migrated.State, "settings.json"));
            const string userFile = "lists/list-general-user.txt";
            var oldList = File.ReadAllText(Path.Combine(migrated.Root, userFile));
            clean.Install(archive, release);
            migrated.Install(archive, release);
            Check(Package.IsReady(clean.Root) && Package.IsReady(migrated.Root), "Installation incomplete.");
            Check(!File.Exists(Path.Combine(migrated.Root, "bin", "winws.exe")), "Stale winws.exe remained active.");
            Check(File.ReadAllText(Path.Combine(migrated.State, "settings.json")) == oldSettings, "Settings changed.");
            Check(File.ReadAllText(Path.Combine(migrated.Root, userFile)) == oldList, "User list changed.");
            var backup = Directory.GetDirectories(args[2], "zapret.backup-*").Single();
            Check(Package.ReadVersion(backup) == oldVersion, "Original was not retained.");
            Console.WriteLine("Clean install and migration 1.10.4 -> 2.0.0 verified.");

            var bad = new Release { Version = release.Version, Length = release.Length, Digest = new string('0', 64) };
            bool rejected = false;
            try { migrated.Install(archive, bad); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected && Package.IsReady(migrated.Root), "Bad hash mutated the installation.");
            Directory.Move(migrated.Root, migrated.Root + ".recovery");
            migrated.Recover();
            Check(Package.IsReady(migrated.Root), "Recovery did not restore the previous directory.");
            Console.WriteLine("Bad archive rejection and interrupted rename recovery verified.");

            if (args.Length < 5) return;
            File.Copy(args[4], migrated.Engine, true);
            using (var engine = new Engine(migrated))
            {
                var strategies = migrated.Strategies();
                Check(strategies.Length == 24, "Wrong strategy count.");
                foreach (var strategy in strategies)
                {
                    var state = Settings.Load(migrated.State);
                    var expected = File.ReadAllLines(Path.Combine(migrated.Root, strategy))
                        .Select(line => line.Trim()).Last(line => line.StartsWith("--")).Split(' ')[0];
                    engine.Start(strategy, state);
                    var end = DateTime.UtcNow.AddSeconds(5);
                    string log = "";
                    while (DateTime.UtcNow < end && engine.Running && !log.Contains(expected))
                    {
                        Thread.Sleep(40);
                        using (var input = new FileStream(engine.Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var reader = new StreamReader(input)) log = reader.ReadToEnd();
                    }
                    Check(log.Contains("--lua-init=@") && log.Contains(expected) && engine.Running,
                        "Strategy failed: " + strategy + Environment.NewLine + log);
                    engine.Stop();
                    Check(!Engine.OtherEngineRunning(), "Child process leaked: " + strategy);
                }
                Console.WriteLine("All 24 BAT strategies passed with an argument-recording engine stub.");
            }
        }

        static void Layout(string output)
        {
            Application.EnableVisualStyles();
            var state = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "zapret", ".tray-manager");
            Package.WriteText(Path.Combine(state, "strategy-results.txt"), "general.bat — 9 из 12\r\ngeneral (ALT).bat — 4 из 12");
            using (var window = new MainWindow(new string[0]))
            {
                window.Show();
                Application.DoEvents();
                Check(window.Size == new Size(464, 435), "Wrong window size: " + window.Size);
                Check(window.Controls.OfType<Label>().Single(label => label.Text == ProductIdentity.Wordmark).Font.Name == "Syncopate",
                    "The private Syncopate font did not load.");
                var homeAdmin = window.Controls["page-0"].Controls.OfType<Button>()
                    .Single(item => item.Text == "Запуск от администратора");
                Check(homeAdmin.Visible != Engine.IsAdmin &&
                    !window.Controls["page-2"].Controls.OfType<Button>().Any(item => item.Text == homeAdmin.Text) &&
                    window.Controls["page-2"].Controls.OfType<CheckBox>().Count() == 3,
                    "Elevation or automatic update settings are in the wrong place.");
                var sections = new[] { "Управление", "Профили", "Настройки", "Диагностика" };
                CheckBounds(window, window.ClientRectangle);
                var studio = window.Controls.OfType<LinkLabel>().Single();
                Check(studio.Text == "111.studio" && Equals(studio.Links[0].LinkData, "https://t.me/prodbyill") && studio.TabStop,
                    "Studio link does not have the requested text, keyboard access, and URL.");
                var settings = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "zapret", ".tray-manager");
                foreach (var theme in new[] { "light", "dark" })
                {
                    window.Controls.OfType<Button>().Single(item => item.Text == "Настройки").PerformClick();
                    var themePage = window.Controls["page-2"];
                    var themeButton = themePage.Controls.OfType<PanelButton>()
                        .Single(item => item.Text == (theme == "light" ? "Светлая" : "Тёмная"));
                    themeButton.PerformClick();
                    Check(Settings.Load(settings).theme == theme && themeButton.Primary, "Theme was not selected and saved.");
                    Check(window.BackColor == UiPalette.FromName(theme).Background, "Theme did not repaint the shell.");
                    for (int i = 0; i < sections.Length; i++)
                    {
                        var button = window.Controls.OfType<Button>().Single(item => item.Text == sections[i]);
                        button.PerformClick();
                        button.Focus();
                        Application.DoEvents();
                        Check(window.Controls["page-" + i].Visible &&
                            window.Controls.OfType<Panel>().Count(p => p.Visible && p.Name.StartsWith("page-")) == 1,
                            "Wrong page visibility.");
                        Capture(window, output, theme + "-" + i);
                        if (i == 1)
                        {
                            var profiles = window.Controls["page-1"];
                            profiles.Controls.OfType<Button>().Single(item => item.Text == "Списки").PerformClick();
                            var editor = profiles.Controls.OfType<Panel>().Where(item => item.Visible)
                                .SelectMany(item => item.Controls.OfType<TextBox>()).Single();
                            Check(editor.Text.Contains("domain.example.abc"), "The initial list has no example before first engine launch.");
                            var group = editor.Parent.Controls.OfType<ComboBox>().Single();
                            group.SelectedIndex = 2;
                            Check(editor.Text.Contains("203.0.113.113/32"), "The initial IP list has no example before first engine launch.");
                            group.SelectedIndex = 0;
                            Capture(window, output, theme + "-lists");
                            profiles.Controls.OfType<Button>().Single(item => item.Text == "Параметры").PerformClick();
                        }
                    }
                    CheckVisibleText(window);
                }
                var homeTab = window.Controls.OfType<Button>().Single(item => item.Text == "Управление");
                homeTab.PerformClick();
                homeTab.Focus();
                Check(window.Controls["page-0"].Visible && homeTab.Focused, "Native tab focus is missing.");
                var home = window.Controls["page-0"];
                var picker = home.Controls.OfType<PanelCombo>().Single();
                var power = home.Controls.OfType<PanelButton>().Single(item => item.IconName == "power");
                Check(picker.Top == power.Top && picker.Height == power.Height, "Strategy and power are not aligned: " + picker.Height + "/" + power.Height);
                Check(picker.Detail("general.bat") == "9 / 12" && picker.AccessibleDescription.Contains("9 из 12"),
                    "Saved domain score is missing in the strategy selector.");
                picker.SelectedItem = "general (ALT).bat";
                Check(picker.AccessibleDescription.Contains("4 из 12"), "Score did not follow the selected strategy.");
                Capture(window, output, "dark-focus");
                var readout = home.Controls.OfType<SignalReadout>().Single();
                readout.UpdateState("4 из 12", true, false, true);
                Check(readout.IsPulsing, "The bounded terminal pulse did not start.");
                Capture(window, output, "terminal-pulse");
                var until = DateTime.UtcNow.AddSeconds(1);
                while (readout.IsPulsing && DateTime.UtcNow < until)
                {
                    Thread.Sleep(20);
                    Application.DoEvents();
                }
                Check(!readout.IsPulsing, "The signal animation did not settle.");
                readout.UpdateState("5 из 12", true, false, true);
                readout.UpdateState("4 из 12", true, false, false);
                Check(!readout.IsPulsing && readout.AccessibleDescription == "Идёт проверка", "Motion disable changed status feedback.");
                window.Controls.OfType<Button>().Single(item => item.Text == "Настройки").PerformClick();
                var effects = window.Controls["page-2"].Controls.OfType<CheckBox>()
                    .Single(item => item.Text == "Терминальные эффекты");
                effects.Checked = false;
                Check(!Settings.Load(settings).terminal_effects, "Motion preference was not saved.");
                homeTab.PerformClick();
                window.Scale(new SizeF(1.5f, 1.5f));
                Check(window.ClientSize == new Size(696, 653) || window.ClientSize == new Size(696, 652),
                    "Windows layout did not scale proportionally: " + window.ClientSize);
                CheckBounds(window, window.ClientRectangle);
                Capture(window, output, "scaled-layout");
                Console.WriteLine("Window: 464x435; scaled geometry: " + window.Size + ". Both themes and native focus verified.");
            }
            using (var reopened = new MainWindow(new string[0]))
                Check(reopened.BackColor == UiPalette.FromName("dark").Background &&
                    !reopened.Controls["page-2"].Controls.OfType<CheckBox>().Single(item => item.Text == "Терминальные эффекты").Checked,
                    "Theme or motion preference did not survive a fresh window.");
        }

        static void Shutdown(string otherPath, string output)
        {
            var package = new Package(AppDomain.CurrentDomain.BaseDirectory);
            var path = package.Engine;
            using (var own = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true }))
            using (var other = Process.Start(new ProcessStartInfo(otherPath) { UseShellExecute = false, CreateNoWindow = true }))
            {
                try
                {
                    Application.EnableVisualStyles();
                    using (var window = new MainWindow(new string[0]))
                    {
                        window.Show();
                        Application.DoEvents();
                        var home = window.Controls["page-0"];
                        Check(home.Controls.OfType<PanelButton>().Single(item => item.Text == "Выключить zapret").StopAction &&
                            home.Controls.OfType<Label>().Any(item => item.Text == "ВКЛЮЧЁН"), "The enabled engine is missing its stop treatment.");
                        Capture(window, output, "engine-on");
                        var tray = (NotifyIcon)typeof(MainWindow).GetField("tray",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(window);
                        tray.ContextMenuStrip.Items.Cast<ToolStripItem>().Single(item => item.Text == "Выход").PerformClick();
                        Check(own.WaitForExit(3000) && !other.HasExited && window.IsDisposed,
                            "Tray exit did not close the manager and only its exact installation engine.");
                    }
                }
                finally
                {
                    if (!own.HasExited) { own.Kill(); own.WaitForExit(); }
                    if (!other.HasExited) { other.Kill(); other.WaitForExit(); }
                }
            }
        }

        static void LayoutEditors(string output)
        {
            Application.EnableVisualStyles();
            using (var window = new MainWindow(new string[0]))
            {
                window.Show();
                Application.DoEvents();
                var home = AppDomain.CurrentDomain.BaseDirectory;
                var package = new Package(home);
                window.Controls.OfType<Button>().Single(item => item.Text == "Профили").PerformClick();
                var profiles = window.Controls["page-1"];
                var options = profiles.Controls.OfType<Panel>().Single(item => item.Visible && item.Controls.Count > 0);
                ShowEditor(window, options.Controls.OfType<Button>().Single(item => item.AccessibleName == "Изменить YouTube WS"),
                    output, "modal-youtube", dialog =>
                    {
                        dialog.Controls.OfType<ComboBox>().Single().SelectedIndex = 0;
                        dialog.AcceptButton.PerformClick();
                    });
                Check(File.ReadAllText(Path.Combine(package.Root, "utils", "youtube_ws.enabled")).Trim() == "mode=disabled" &&
                    options.Controls["profile-value-2"].Text == "Выключен", "YouTube WS save did not update UI.");
                ShowEditor(window, options.Controls.OfType<Button>().Single(item => item.AccessibleName == "Изменить Игровой фильтр"),
                    output, "modal-game", dialog =>
                    {
                        dialog.Controls.OfType<ComboBox>().Single().SelectedIndex = 1;
                        dialog.Controls.OfType<TextBox>().Single(item => item.AccessibleName == "Порты TCP").Text = "1024-2048";
                        dialog.Controls.OfType<TextBox>().Single(item => item.AccessibleName == "Порты UDP").Text = "3074";
                        dialog.AcceptButton.PerformClick();
                    });
                Check(File.ReadAllText(Path.Combine(package.Root, "utils", "game_filter.enabled")).Contains("udp=3074") &&
                    options.Controls["profile-value-0"].Text == "TCP и UDP", "Game filter save did not update UI.");
                ShowEditor(window, options.Controls.OfType<Button>().Single(item => item.AccessibleName == "Изменить VPN-исключения"),
                    output, "modal-vpn", dialog => dialog.CancelButton.PerformClick());
                ShowEditor(window, options.Controls.OfType<Button>().Single(item => item.AccessibleName == "Изменить IPSet"),
                    output, "modal-ipset", dialog =>
                    {
                        dialog.Controls.OfType<ComboBox>().Single().SelectedIndex = 1;
                        dialog.AcceptButton.PerformClick();
                    });
                Check(File.ReadAllText(Path.Combine(package.Root, "lists", "ipset-all.txt")) == "" &&
                    options.Controls["profile-value-1"].Text == "Все адреса", "IPSet save did not update UI.");
                profiles.Controls.OfType<Button>().Single(item => item.Text == "Списки").PerformClick();
                var lists = profiles.Controls.OfType<Panel>().Single(item => item.Visible && item.Controls.Count > 0);
                lists.Controls.OfType<TextBox>().Single().Text = "example.org";
                lists.Controls.OfType<Button>().Single(item => item.Text == "Сохранить список").PerformClick();
                Check(File.ReadAllText(Path.Combine(package.Root, "lists", "list-general-user.txt")).Trim() == "example.org",
                    "List editor did not save its data.");
                window.Controls.OfType<Button>().Single(item => item.Text == "Диагностика").PerformClick();
                var diagnostics = window.Controls["page-3"];
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var testState = typeof(MainWindow).GetField("tests", flags);
                var refresh = typeof(MainWindow).GetMethod("RefreshDiagnosticActions", flags);
                using (var cancellation = new CancellationTokenSource())
                {
                    testState.SetValue(window, cancellation);
                    refresh.Invoke(window, null);
                    var stop = diagnostics.Controls.OfType<PanelButton>().Single(item => item.Text == "Остановить проверку");
                    Check(stop.Visible && stop.Width == diagnostics.Width && stop.StopAction &&
                        !diagnostics.Controls.OfType<Button>().Any(item => item.Text.StartsWith("Проверить") && item.Visible),
                        "The stop action did not replace both test buttons.");
                    Capture(window, output, "diagnostics-running");
                    stop.PerformClick();
                    Check(cancellation.IsCancellationRequested, "The stop action did not cancel.");
                    testState.SetValue(window, null);
                    refresh.Invoke(window, null);
                }
                Check(!diagnostics.Controls.OfType<Button>().Any(item => item.Text == "Результаты"),
                    "The obsolete results button is still present.");
                ShowEditor(window, diagnostics.Controls.OfType<Button>().Single(item => item.Text == "Отчёт и журнал"),
                    output, "modal-report", dialog => dialog.CancelButton.PerformClick());
                Console.WriteLine("Filter dialogs, saved profile values, list editor and diagnostic dialogs verified.");
            }
        }

        static void ShowEditor(MainWindow window, Button button, string output, string name, Action<Form> interact)
        {
            Exception error = null;
            bool exercised = false;
            using (var timer = new System.Windows.Forms.Timer { Interval = 60 })
            {
                timer.Tick += (s, e) =>
                {
                    var dialog = Application.OpenForms.Cast<Form>().LastOrDefault(form => form != window && form.Visible);
                    if (dialog == null) return;
                    timer.Stop();
                    try
                    {
                        CheckBounds(dialog, dialog.ClientRectangle);
                        CheckVisibleText(dialog);
                        Capture(dialog, output, name);
                        interact(dialog);
                        exercised = true;
                    }
                    catch (Exception ex) { error = ex; }
                    finally { if (!dialog.IsDisposed && dialog.Visible) dialog.Close(); }
                };
                timer.Start();
                button.PerformClick();
            }
            if (error != null) throw new Exception(name, error);
            Check(exercised, "Dialog did not open: " + name);
        }

        static void LayoutStates(string output, bool online)
        {
            Application.EnableVisualStyles();
            using (var window = new MainWindow(new string[0]))
            {
                window.Show();
                var checkRelease = typeof(MainWindow).GetMethod("CheckRelease",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var check = (System.Threading.Tasks.Task)checkRelease.Invoke(window, new object[] { true });
                var control = window.Controls["page-0"];
                var preferences = window.Controls["page-2"];
                var power = control.Controls.OfType<PanelButton>().Single(item => item.Text == "Включить zapret");
                var update = preferences.Controls.OfType<PanelButton>().Single(item => item.Text == "Проверить обновления");
                Check(power.Enabled && !update.Enabled && preferences.Controls.OfType<Label>().Any(
                    item => item.Text.StartsWith("Проверяю")), "Release check blocked the power control or hid progress.");
                Capture(window, output, "state-partial");
                window.Controls.OfType<PanelButton>().Single(item => item.Text == "Настройки").PerformClick();
                Capture(window, output, "state-loading");

                var deadline = DateTime.UtcNow.AddSeconds(25);
                while ((!check.IsCompleted || !update.Enabled) && DateTime.UtcNow < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(20);
                }
                Check(check.IsCompleted && update.Enabled, "Update check stayed busy.");
                if (online)
                {
                    Check(preferences.Controls.OfType<Label>().Any(item => item.Text.StartsWith("Установлена") ||
                        item.Text.StartsWith("Доступно обновление")), "Live release check did not report a release.");
                    Capture(window, output, "state-success");
                }
                var error = typeof(MainWindow).GetMethod("ReleaseError",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                error.Invoke(window, new object[] { new WebException("Offline test") });
                Check(preferences.Controls.OfType<Label>().Any(item => item.Text.Contains("Повторите")) && update.Enabled,
                    "Update error did not leave a retry path.");
                Capture(window, output, "state-error");
                window.Controls.OfType<PanelButton>().Single(item => item.Text == "Управление").PerformClick();
                Check(Engine.IsAdmin || control.Controls.OfType<Label>().Any(item => item.Text.Contains("запросит права")),
                    "Standard users did not see the elevation requirement.");
                Capture(window, output, "state-permission");
            }
        }

        static void LayoutEmpty(string output)
        {
            Application.EnableVisualStyles();
            using (var window = new MainWindow(new string[0]))
            {
                window.Show();
                var control = window.Controls["page-0"];
                Check(!control.Controls.OfType<ComboBox>().Single().Enabled, "An empty installation allowed strategy selection.");
                var install = control.Controls.OfType<PanelButton>().Single(item => item.Text == "К установке");
                Capture(window, output, "state-empty");
                install.PerformClick();
                Check(window.Controls["page-2"].Visible && window.Controls["page-2"].Controls.OfType<PanelButton>()
                    .Any(item => item.Text == "Скачать zapret 2.0.0"), "Empty installation did not offer a download.");
            }
        }

        static void Capture(Form window, string output, string name)
        {
            using (var bitmap = new Bitmap(window.Width, window.Height))
            {
                window.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                bitmap.Save(Path.Combine(output, name + ".png"));
            }
        }

        static void CheckVisibleText(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if (!child.Visible) continue;
                var button = child as PanelButton;
                if (button != null)
                {
                    var width = TextRenderer.MeasureText(button.Text, button.Font,
                        new Size(Int32.MaxValue, Int32.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                    Check(button.Chrome || width.Width + (button.IconName == null ? 0 : 20) <= button.Width - 4,
                        "Clipped button text: " + button.Text);
                }
                CheckVisibleText(child);
            }
        }

        static void CheckBounds(Control parent, Rectangle area)
        {
            foreach (Control child in parent.Controls)
            {
                Check(area.Contains(child.Bounds), child.Text + " is outside " + area + ": " + child.Bounds);
                CheckBounds(child, child.ClientRectangle);
            }
        }
    }
}
