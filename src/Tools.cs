using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ZapretTrayManager
{
    internal sealed partial class MainWindow
    {
        static readonly string[] UserListNames = { "list-general-user.txt", "list-exclude-user.txt", "ipset-exclude-user.txt" };
        static readonly string[] UserListDefaults = {
            "# Пример домена\r\ndomain.example.abc\r\n", "domain.example.abc\r\n", "203.0.113.113/32\r\n"
        };
        static readonly string[] YouTubeValues = { "disabled", "ws-disorder", "ws-disorder2", "ws-fake" };
        ComboBox userGroup;
        TextBox listEditor;
        string loadedList;
        bool changingList;
        CancellationTokenSource tests;
        readonly Dictionary<string, string> strategyScores = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Label strategyResult;
        string testingStrategy;
        int testTotal, testPosition;
        Button testCurrent, testAll, cancelTest, resetNetwork;
        Label diagnosticHint, currentTest;
        Panel profileOptions, profileLists;
        Button showOptions, showLists;
        readonly Label[] profileValues = new Label[4];

        static string StartupCommand(string path) { return "\"" + path + "\" --startup"; }

        static string PreviousStartupCommand()
        {
            return StartupCommand(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ZapretTrayManager.exe"));
        }

        void MigrateStartupCommand()
        {
            if (!settings.auto_start) return;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (key != null && String.Equals(key.GetValue(StartupValue) as string,
                        PreviousStartupCommand(), StringComparison.OrdinalIgnoreCase))
                        key.SetValue(StartupValue, StartupCommand(Application.ExecutablePath));
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }

        void BuildSettings(Panel panel)
        {
            MonoLabel(panel, "ЦВЕТОВАЯ ПАЛИТРА", 0, 0, UiMetrics.ContentWidth, 20, Tone.Muted);
            lightTheme = ButtonAt(panel, "Светлая", 0, 24, 139, UiMetrics.ActionHeight, () => ChangeTheme("light"));
            darkTheme = ButtonAt(panel, "Тёмная", 147, 24, 139, UiMetrics.ActionHeight, () => ChangeTheme("dark"));
            Rule(panel, 0, 70, UiMetrics.ContentWidth, 1);
            CheckAt(panel, "Автозапуск менеджера в трее", 76, settings.auto_start, value =>
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue(StartupValue, StartupCommand(Application.ExecutablePath));
                    else
                    {
                        var registered = key.GetValue(StartupValue) as string;
                        if (String.Equals(registered, StartupCommand(Application.ExecutablePath), StringComparison.OrdinalIgnoreCase) ||
                            String.Equals(registered, PreviousStartupCommand(), StringComparison.OrdinalIgnoreCase))
                            key.DeleteValue(StartupValue, false);
                    }
                }
                settings.auto_start = value;
                settings.Save(package.State);
                Notice("Настройка автозапуска сохранена.");
            });
            CheckAt(panel, "Автовключение с правами админа", 104, settings.auto_enable, value =>
            {
                EnsureEditable();
                settings.auto_enable = value;
                settings.Save(package.State);
            });
            CheckAt(panel, "Терминальные эффекты", 132, settings.terminal_effects, value =>
            {
                settings.terminal_effects = value;
                try { settings.Save(package.State); }
                catch { settings.terminal_effects = !value; throw; }
                if (!value) { FinishIntro(); FinishPageReveal(); }
                UpdateReticleMotion();
            });
            CheckAt(panel, "При закрытии скрывать в трей", 160, settings.close_to_tray, value =>
            {
                settings.close_to_tray = value;
                try { settings.Save(package.State); }
                catch { settings.close_to_tray = !value; throw; }
            });
            Rule(panel, 0, 190, UiMetrics.ContentWidth, 1);
            updateStatus = LabelAt(panel, "Обновления Flowseal", 0, 192, UiMetrics.ContentWidth, 18, UiMetrics.CaptionSize, muted);
            managerUpdate = ButtonAt(panel, "Проверить обновление программы", 0, 211, UiMetrics.ContentWidth, UiMetrics.ActionHeight, null);
            managerUpdate.Click += async (s, e) => await Run(UpdateManager);
            update = ButtonAt(panel, "Проверить обновления", 0, 249, UiMetrics.ContentWidth, UiMetrics.ActionHeight, null);
            update.Click += async (s, e) => await UpdateClick();
            SetPrimary(update, true);
        }

        void BuildProfiles(Panel panel)
        {
            Rule(panel, 0, 34, UiMetrics.ContentWidth, 1);
            const int half = UiMetrics.ContentWidth / 2;
            showOptions = TabAt(panel, "Параметры", 0, 0, half, 34, () => ShowProfilePage(false));
            showLists = TabAt(panel, "Списки", half, 0, half, 34, () => ShowProfilePage(true));
            profileOptions = new InstrumentPanel { Bounds = new Rectangle(0, 48, UiMetrics.ContentWidth, 224) };
            profileLists = new InstrumentPanel { Bounds = profileOptions.Bounds };
            panel.Controls.Add(profileOptions);
            panel.Controls.Add(profileLists);
            AddProfileRow(0, "Игровой фильтр", EditGame);
            AddProfileRow(1, "IPSet", EditIpSet);
            AddProfileRow(2, "YouTube WS", EditYouTube);
            AddProfileRow(3, "VPN-исключения", EditVpn);
            BuildLists(profileLists);
            ShowProfilePage(false);
        }

        void AddProfileRow(int index, string text, Action action)
        {
            int y = 52 * index;
            LabelAt(profileOptions, text, 0, y + 1, 188, 23, UiMetrics.BodySize, white, true);
            profileValues[index] = LabelAt(profileOptions, "—", 0, y + 24, 188, 20, UiMetrics.CaptionSize, muted);
            profileValues[index].Name = "profile-value-" + index;
            profileValues[index].AccessibleName = text + " · текущий режим";
            var edit = ButtonAt(profileOptions, "Изменить", 198, y + 8, 88, UiMetrics.ActionHeight, action);
            edit.AccessibleName = "Изменить " + text;
            Rule(profileOptions, 0, y + 51, UiMetrics.ContentWidth, 1);
        }

        void RefreshProfileSummaries()
        {
            if (mountedVersion == null || busy) return;
            profileValues[2].Text = ReadProfileValue(() =>
            {
                var mode = SettingValue(ReadUtility("youtube_ws.enabled"), "mode", "ws-disorder");
                return mode == "disabled" ? "Выключен" : mode;
            });
            profileValues[0].Text = ReadProfileValue(ReadGameMode);
            profileValues[3].Text = "Исключений: " + (settings.vpn_exclude ?? new string[0]).Length;
            profileValues[1].Text = ReadProfileValue(() =>
            {
                var path = ListPath("ipset-all.txt");
                return File.Exists(path) ? IpSetModes[IpSetMode(File.ReadAllText(path))] : "—";
            });
        }

        string ReadGameMode()
        {
            var lines = ReadUtility("game_filter.enabled");
            var mode = SettingValue(lines, "mode", lines.FirstOrDefault() ?? "disabled").Trim().ToLowerInvariant();
            return mode == "all" ? "TCP и UDP" : mode == "tcp" ? "Только TCP" : mode == "udp" ? "Только UDP" : "Выключен";
        }

        static string ReadProfileValue(Func<string> read)
        {
            try { return read(); }
            catch (IOException) { return "Недоступно"; }
            catch (UnauthorizedAccessException) { return "Недоступно"; }
        }

        string[] ReadUtility(string name)
        {
            var path = Utility(name);
            return File.Exists(path) ? File.ReadAllLines(path) : new string[0];
        }

        void ShowProfilePage(bool lists)
        {
            var next = lists ? profileLists : profileOptions;
            bool animate = pages[1].Visible && !next.Visible;
            if (animate) FinishPageReveal();
            profileOptions.Visible = !lists;
            profileLists.Visible = lists;
            SetPrimary(showOptions, !lists);
            SetPrimary(showLists, lists);
            showOptions.AccessibleDescription = lists ? "" : "Текущий раздел профилей";
            showLists.AccessibleDescription = lists ? "Текущий раздел профилей" : "";
            if (lists && !listEditor.Modified) Guard(LoadUserList);
            if (animate) PlayPageReveal(next);
        }

        void CheckAt(Panel panel, string text, int y, bool initial, Action<bool> save)
        {
            bool restoring = false;
            var check = new PanelCheckBox(() => palette) { Text = text, AccessibleName = text, Checked = initial,
                ForeColor = white, BackColor = surface,
                Bounds = new Rectangle(0, y, UiMetrics.ContentWidth, 27), Font = new Font(UiMetrics.BodyFont, UiMetrics.BodySize) };
            check.CheckedChanged += (s, e) =>
            {
                if (restoring) return;
                try
                {
                    if (busy) throw new InvalidOperationException("Дождитесь завершения операции.");
                    save(check.Checked);
                }
                catch (Exception ex)
                {
                    restoring = true;
                    check.Checked = !check.Checked;
                    restoring = false;
                    Report(ex);
                }
            };
            panel.Controls.Add(check);
        }

        void EnsureEditable()
        {
            if (busy) throw new InvalidOperationException("Дождитесь завершения операции.");
            if (!Package.IsReady(package.Root)) throw new InvalidOperationException("Сначала установите zapret 2.");
        }

        void ChangedStrategySettings()
        {
            RefreshProfileSummaries();
            Notice(engine.Running ? "Сохранено. Перезапустите zapret, чтобы применить изменения." : "Настройки сохранены.");
        }

        Form Dialog(string title, int height)
        {
            return new Form { Text = title, ClientSize = new Size(UiMetrics.WindowWidth, height),
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.None,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = background,
                ForeColor = white, Font = Font, AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96) };
        }

        void ShowPanelDialog(Form dialog)
        {
            const int header = 52;
            dialog.ClientSize = new Size(dialog.ClientSize.Width, dialog.ClientSize.Height + header);
            foreach (Control child in dialog.Controls) child.Top += header;
            var title = LabelAt(dialog, dialog.Text, 16, 8, 240, 36, 16, white, true);
            title.Font = new Font(UiMetrics.DisplayFont, 16, FontStyle.Bold);
            title.MouseDown += (s, e) => BeginDrag(dialog, e);
            var close = (PanelButton)ButtonAt(dialog, "Закрыть", 262, 8, 32, 36, () => dialog.DialogResult = DialogResult.Cancel);
            close.Chrome = true;
            close.IconName = "x";
            close.Font = new Font(UiMetrics.BodyFont, 14);
            Rule(dialog, 16, 47, 278, 1);
            dialog.Paint += (s, e) =>
            {
                using (var border = new Pen(palette.Stroke))
                    e.Graphics.DrawRectangle(border, 0, 0, dialog.ClientSize.Width - 1, dialog.ClientSize.Height - 1);
            };
            WithDimmedWindow(owner => dialog.ShowDialog(owner));
        }

        DialogResult ShowPanelMessage(string message, MessageBoxButtons buttons, MessageBoxIcon icon,
            MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
        {
            return WithDimmedWindow(owner => MessageBox.Show(owner, message, Caption, buttons, icon, defaultButton));
        }

        DialogResult WithDimmedWindow(Func<Form, DialogResult> show)
        {
            using (var shade = new DialogShade(Bounds))
            {
                modalDepth++;
                try
                {
                    FinishIntro();
                    FinishPageReveal();
                    UpdateReticleMotion();
                    shade.Show(this);
                    return show(shade);
                }
                finally
                {
                    shade.Hide();
                    modalDepth--;
                    if (!IsDisposed && Visible) Activate();
                    UpdateReticleMotion();
                }
            }
        }

        void SaveDialog(Form dialog, int y, Action save)
        {
            var button = ButtonAt(dialog, "Сохранить", 16, y, 135, 35, () =>
            {
                EnsureEditable();
                save();
                dialog.Close();
            });
            SetPrimary(button, true);
            dialog.AcceptButton = button;
            var cancel = ButtonAt(dialog, "Отмена", 159, y, 135, 35, () => dialog.Close());
            cancel.DialogResult = DialogResult.Cancel;
            dialog.CancelButton = cancel;
        }

        string Utility(string name) { return Path.Combine(package.Root, "utils", name); }

        void EditYouTube()
        {
            EnsureEditable();
            string path = Utility("youtube_ws.enabled");
            string value = File.Exists(path) ? File.ReadAllText(path).Trim().Replace("mode=", "") : "ws-disorder";
            using (var dialog = Dialog("YouTube WS", 147))
            {
                LabelAt(dialog, "Режим обработки видео YouTube", 16, 10, 278, 25, 10, white);
                var combo = ComboAt(dialog, "Режим YouTube WS", 16, 45, 278);
                combo.Items.AddRange(new[] { "Выключен", "WS Disorder (по умолчанию)", "WS Disorder 2", "WS Fake" });
                combo.SelectedIndex = Math.Max(0, Array.IndexOf(YouTubeValues, value));
                SaveDialog(dialog, 95, () =>
                {
                    Package.WriteText(path, "mode=" + YouTubeValues[combo.SelectedIndex] + "\r\n");
                    ChangedStrategySettings();
                });
                ShowPanelDialog(dialog);
            }
        }

        void EditGame()
        {
            EnsureEditable();
            string path = Utility("game_filter.enabled");
            var lines = File.Exists(path) ? File.ReadAllLines(path) : new string[0];
            var modes = new[] { "disabled", "all", "tcp", "udp" };
            string mode = SettingValue(lines, "mode", lines.FirstOrDefault(line => modes.Contains(line.Trim())) ?? "disabled");
            using (var dialog = Dialog("Игровой фильтр", 249))
            {
                LabelAt(dialog, "Режим", 16, 8, 278, 24, 10, white);
                var combo = ComboAt(dialog, "Режим игрового фильтра", 16, 37, 278);
                combo.Items.AddRange(new[] { "Выключен", "TCP и UDP", "Только TCP", "Только UDP" });
                combo.SelectedIndex = Math.Max(0, Array.IndexOf(modes, mode));
                LabelAt(dialog, "Порты TCP", 16, 75, 278, 24, 10, white);
                var tcp = EditAt(dialog, "Порты TCP", 16, 102, 278, 25, SettingValue(lines, "tcp", "1024-65535"));
                LabelAt(dialog, "Порты UDP", 16, 133, 278, 24, 10, white);
                var udp = EditAt(dialog, "Порты UDP", 16, 160, 278, 25, SettingValue(lines, "udp", "1024-65535"));
                SaveDialog(dialog, 199, () =>
                {
                    if (!ValidPorts(tcp.Text.Trim()) || !ValidPorts(udp.Text.Trim()))
                        throw new InvalidDataException("Укажите порты от 1 до 65535 через запятую. Пример: 80,443,1024-65535.");
                    Package.WriteText(path, "mode=" + modes[combo.SelectedIndex] + "\r\ntcp=" + tcp.Text.Trim() +
                        "\r\nudp=" + udp.Text.Trim() + "\r\n");
                    ChangedStrategySettings();
                });
                ShowPanelDialog(dialog);
            }
        }

        static string SettingValue(string[] lines, string key, string fallback)
        {
            var prefix = key + "=";
            var line = lines.FirstOrDefault(item => item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            return line == null ? fallback : line.Substring(prefix.Length).Trim();
        }

        static bool ValidPorts(string text)
        {
            if (!Regex.IsMatch(text, @"\A\d{1,5}(?:-\d{1,5})?(?:,\d{1,5}(?:-\d{1,5})?)*\z")) return false;
            return text.Split(',').All(range =>
            {
                var ports = range.Split('-').Select(Int32.Parse).ToArray();
                return ports[0] > 0 && ports.Last() <= 65535 && ports[0] <= ports.Last();
            });
        }

        void EditVpn()
        {
            EnsureEditable();
            var adapters = NetworkInterface.GetAllNetworkInterfaces().OrderBy(item => item.Name).ToArray();
            using (var dialog = Dialog("VPN-исключения", 263))
            {
                LabelAt(dialog, "Отметьте интерфейсы, которые zapret должен пропускать", 16, 9, 278, 38, 9, white);
                var list = new CheckedListBox { Bounds = new Rectangle(16, 51, 278, 146),
                    BackColor = palette.Input, ForeColor = white, CheckOnClick = true, AccessibleName = "Сетевые интерфейсы" };
                dialog.Controls.Add(list);
                var selected = settings.vpn_exclude ?? new string[0];
                foreach (var adapter in adapters) list.Items.Add(adapter.Name, selected.Contains(adapter.Id, StringComparer.OrdinalIgnoreCase));
                SaveDialog(dialog, 212, () =>
                {
                    // Keep the IDs of disconnected VPNs so their exclusions survive until they reconnect.
                    settings.vpn_exclude = selected.Except(adapters.Select(adapter => adapter.Id), StringComparer.OrdinalIgnoreCase)
                        .Concat(list.CheckedIndices.Cast<int>().Select(index => adapters[index].Id)).ToArray();
                    settings.Save(package.State);
                    ChangedStrategySettings();
                });
                ShowPanelDialog(dialog);
            }
        }

        string ListPath(string file) { return Path.Combine(package.Root, "lists", file); }

        static readonly string[] IpSetModes = { "Список Flowseal", "Все адреса", "Пустой список" };
        static int IpSetMode(string value)
        {
            var active = value.Trim();
            return active.Length == 0 ? 1 : active == "203.0.113.113/32" ? 2 : 0;
        }

        void EditIpSet()
        {
            EnsureEditable();
            string path = ListPath("ipset-all.txt");
            string backup = path + ".backup";
            string active = File.Exists(path) ? File.ReadAllText(path) : "";
            using (var dialog = Dialog("IPSet", 146))
            {
                LabelAt(dialog, "Список адресов игрового фильтра", 16, 10, 278, 25, 10, white);
                var combo = ComboAt(dialog, "Режим IPSet", 16, 45, 278);
                combo.Items.AddRange(IpSetModes);
                combo.SelectedIndex = IpSetMode(active);
                SaveDialog(dialog, 95, () =>
                {
                    if (!String.IsNullOrWhiteSpace(active) && active.Trim() != "203.0.113.113/32")
                        Package.WriteText(backup, active);
                    string value = "";
                    if (combo.SelectedIndex == 2) value = "203.0.113.113/32\r\n";
                    if (combo.SelectedIndex == 0)
                    {
                        if (!File.Exists(backup)) throw new FileNotFoundException("Резервная копия IPSet отсутствует.");
                        value = File.ReadAllText(backup);
                    }
                    Package.WriteText(path, value);
                    ChangedStrategySettings();
                });
                ShowPanelDialog(dialog);
            }
        }

        TextBox EditAt(Control parent, string name, int x, int y, int width, int height, string value = "", bool multiline = false)
        {
            var box = new TextBox { AccessibleName = name, Multiline = multiline, Text = value, BackColor = palette.Input,
                ForeColor = white, BorderStyle = BorderStyle.FixedSingle, ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None,
                Bounds = new Rectangle(x, y, width, height) };
            parent.Controls.Add(box);
            return box;
        }

        void BuildLists(Panel panel)
        {
            userGroup = ComboAt(panel, "Тип пользовательского списка", 0, 0, UiMetrics.ContentWidth);
            userGroup.Items.AddRange(new[] { "Домены для обработки", "Исключённые домены", "Исключённые IP-адреса" });
            listEditor = EditAt(panel, "Пользовательские записи", 0, 40, UiMetrics.ContentWidth, 132, "", true);
            listEditor.Font = new Font(UiMetrics.DataFont, UiMetrics.BodySize);
            userGroup.SelectedIndexChanged += (s, e) =>
            {
                if (changingList) return;
                if (listEditor.Modified && ShowPanelMessage("Перейти к другому списку без сохранения правок?",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    changingList = true;
                    userGroup.SelectedIndex = Array.IndexOf(UserListNames, loadedList);
                    changingList = false;
                    return;
                }
                Guard(LoadUserList);
            };
            userGroup.SelectedIndex = 0;
            var save = ButtonAt(panel, "Сохранить список", 0, 184, 139, UiMetrics.ActionHeight, () =>
            {
                EnsureEditable();
                string text = listEditor.Text;
                if (String.IsNullOrWhiteSpace(text)) text = "# Пустой пользовательский список\r\n";
                else if (!text.EndsWith("\n", StringComparison.Ordinal)) text += "\r\n";
                Package.WriteText(ListPath(loadedList), text);
                listEditor.Modified = false;
                ChangedStrategySettings();
            });
            SetPrimary(save, true);
            ButtonAt(panel, "Открыть папку", 147, 184, 139, UiMetrics.ActionHeight, () =>
            {
                EnsureEditable();
                Process.Start(ListPath(""));
            });
        }

        void LoadUserList()
        {
            int index = userGroup.SelectedIndex;
            if (index < 0) return;
            loadedList = UserListNames[index];
            var path = ListPath(loadedList);
            if (File.Exists(path)) listEditor.Text = File.ReadAllText(path);
            else if (mountedVersion != null || Package.IsReady(package.Root))
                listEditor.Text = UserListDefaults[index];
            else listEditor.Text = "";
            listEditor.Modified = false;
        }

        void BuildTools(Panel panel)
        {
            MonoLabel(panel, "ПРОВЕРКА ДОСТУПНОСТИ", 0, 0, UiMetrics.ContentWidth, 20, Tone.Muted);
            diagnosticHint = LabelAt(panel, "", 0, 24, UiMetrics.ContentWidth, 36, UiMetrics.BodySize, muted);
            testCurrent = ButtonAt(panel, "Проверить текущую", 0, 64, UiMetrics.ContentWidth, UiMetrics.ActionHeight, null);
            SetPrimary(testCurrent, true);
            testCurrent.Click += async (s, e) => await Run(() => TestStrategies(false));
            testAll = ButtonAt(panel, "Проверить все", 0, 106, UiMetrics.ContentWidth, UiMetrics.ActionHeight, null);
            testAll.Click += async (s, e) =>
            {
                if (adminAtLaunch) await Run(() => TestStrategies(true));
                else
                {
                    SwitchPage(0, admin);
                    Notice("Для проверки всех стратегий нужны права администратора.");
                }
            };
            currentTest = FlushText(panel, "", 0, 64, UiMetrics.ContentWidth, UiMetrics.ActionHeight,
                UiMetrics.BodySize, Tone.Text);
            currentTest.Name = "current-test";
            cancelTest = ButtonAt(panel, "Остановить проверку", 0, 106, UiMetrics.ContentWidth, UiMetrics.ActionHeight, () =>
            {
                if (tests == null) return;
                tests.Cancel();
                RefreshDiagnosticActions();
            });
            ((PanelButton)cancelTest).StopAction = true;
            Rule(panel, 0, 155, UiMetrics.ContentWidth, 1);
            MonoLabel(panel, "СИСТЕМА", 0, 165, UiMetrics.ContentWidth, 20, Tone.Muted);
            ButtonAt(panel, "Отчёт и журнал", 0, 190, UiMetrics.ContentWidth, UiMetrics.ActionHeight, ShowDiagnostics);
            resetNetwork = ButtonAt(panel, "Сброс сети Windows", 0, 232, UiMetrics.ContentWidth, UiMetrics.ActionHeight, null);
            resetNetwork.Click += async (s, e) => await Run(ResetNetwork);
            ((PanelButton)resetNetwork).Danger = true;
        }

        void RefreshDiagnosticActions()
        {
            testCurrent.Enabled = engine.Ready && !busy;
            testAll.Enabled = mountedVersion != null && !busy;
            testCurrent.Visible = tests == null;
            testAll.Visible = tests == null;
            currentTest.Visible = tests != null;
            string name = testingStrategy == null ? "Подготовка стратегии…" :
                (testTotal > 1 ? testPosition + "/" + testTotal + " · " : "") + testingStrategy;
            if (currentTest.Text != name)
            {
                currentTest.Text = name;
                currentTest.AccessibleName = name;
                toolTips.SetToolTip(currentTest, name);
            }
            cancelTest.Enabled = tests != null && !tests.IsCancellationRequested;
            cancelTest.Visible = tests != null;
            cancelTest.Text = tests != null && tests.IsCancellationRequested ? "Останавливаю проверку…" : "Остановить проверку";
            cancelTest.AccessibleName = cancelTest.Text;
            resetNetwork.Enabled = !busy && !engine.Running;
            diagnosticHint.Text = tests != null ? "Идёт проверка HTTPS…" :
                mountedVersion == null ? "Установите zapret в настройках." :
                engine.Ready ? "Проверяются HTTPS-адреса из targets.txt." : "Включите zapret для проверки текущей стратегии.";
        }

        static async Task<bool> Probe(Uri uri, CancellationToken token)
        {
            var request = WebRequest.CreateHttp(uri);
            request.Proxy = null;
            request.Method = "GET";
            request.AllowAutoRedirect = false;
            request.UserAgent = "ZapretTrayManager/2.0";
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                using (timeout.Token.Register(request.Abort))
                {
                    try { using (await request.GetResponseAsync()) return true; }
                    catch (WebException ex)
                    {
                        using (var response = ex.Response as HttpWebResponse)
                            return response != null && response.StatusCode != HttpStatusCode.ServiceUnavailable &&
                                response.StatusCode != HttpStatusCode.Forbidden;
                    }
                }
            }
        }

        async Task TestStrategies(bool all)
        {
            if (!Package.IsReady(package.Root)) throw new InvalidOperationException("Сначала установите zapret 2.");
            if (all && !adminAtLaunch) throw new InvalidOperationException("Для проверки всех стратегий перезапустите менеджер от администратора.");
            if (!all && !engine.Ready) throw new InvalidOperationException("Сначала включите zapret на главной вкладке.");
            var domains = File.ReadLines(Utility("targets.txt"))
                .Select(line => Regex.Match(line, @"^\s*\w+\s*=\s*""(https?://[^""]+)"""))
                .Where(match => match.Success).Select(match => new Uri(match.Groups[1].Value))
                .Distinct().GroupBy(uri => uri.IdnHost, StringComparer.OrdinalIgnoreCase).ToArray();
            if (domains.Length == 0) throw new InvalidDataException("В targets.txt нет HTTP-адресов.");
            bool wasRunning = engine.Running;
            bool scoresChanged = false;
            var list = all ? package.Strategies() : new[] { settings.selected };
            testTotal = list.Length;
            testPosition = 0;
            using (tests = new CancellationTokenSource())
            {
                RefreshDiagnosticActions();
                var token = tests.Token;
                try
                {
                    foreach (var strategy in list)
                    {
                        token.ThrowIfCancellationRequested();
                        testingStrategy = strategy;
                        testPosition++;
                        RefreshDiagnosticActions();
                        RefreshStrategyScore();
                        UpdateHomeContext();
                        if (all)
                        {
                            engine.Stop();
                            engine.Start(strategy, settings);
                            await Task.Delay(1300, token);
                        }
                        Notice("Проверяю " + Path.GetFileNameWithoutExtension(strategy) + "…");
                        if (!engine.Ready)
                        {
                            strategyScores[strategy] = "ошибка запуска";
                            scoresChanged = true;
                            continue;
                        }
                        var results = await Task.WhenAll(domains.Select(async domain =>
                            (await Task.WhenAll(domain.Select(uri => Probe(uri, token)))).Any(result => result)));
                        token.ThrowIfCancellationRequested();
                        strategyScores[strategy] = results.Count(result => result) + " из " + domains.Length;
                        scoresChanged = true;
                    }
                    Notice("Проверка завершена. Итоги показаны рядом со стратегией.");
                    if (!exitRequested) SwitchPage(0, strategies);
                }
                catch (OperationCanceledException) { Notice("Проверка остановлена."); }
                finally
                {
                    tests = null;
                    testingStrategy = null;
                    try
                    {
                        if (all)
                        {
                            engine.Stop();
                            if (wasRunning && !exitRequested) engine.Start(settings.selected, settings);
                        }
                    }
                    finally
                    {
                        if (scoresChanged)
                        {
                            RankStrategies(package.Strategies());
                            Package.WriteText(Path.Combine(package.State, "strategy-results.txt"),
                                String.Join("\r\n", strategyScores.Select(score => score.Key + " — " + score.Value)));
                        }
                    }
                }
            }
        }

        internal static string[] SortStrategies(string[] list, IDictionary<string, string> scores)
        {
            return list.Select(name =>
            {
                string text;
                scores.TryGetValue(name, out text);
                int passed, total;
                bool measured = TryParseScore(text, out passed, out total);
                return new { Name = name, Rank = measured ? 1 : text == null ? 0 : -1,
                    Ratio = measured ? (decimal)passed / total : 0m, Passed = passed };
            }).OrderByDescending(item => item.Rank).ThenByDescending(item => item.Ratio)
                .ThenByDescending(item => item.Passed).Select(item => item.Name).ToArray();
        }

        static bool TryParseScore(string value, out int passed, out int total)
        {
            passed = total = 0;
            if (value == null) return false;
            var fields = value.Split(new[] { " из " }, StringSplitOptions.None);
            return fields.Length == 2 && Int32.TryParse(fields[0], out passed) &&
                Int32.TryParse(fields[1], out total) && passed >= 0 && total > 0 && total >= passed;
        }

        void LoadStrategyScores()
        {
            strategyScores.Clear();
            var path = Path.Combine(package.State, "strategy-results.txt");
            if (!File.Exists(path)) return;
            try
            {
                foreach (var line in File.ReadLines(path))
                {
                    var fields = line.Split(new[] { " — " }, 2, StringSplitOptions.None);
                    if (fields.Length == 2 && Regex.IsMatch(fields[1], @"\A(?:\d+ из \d+|ошибка запуска)\z"))
                        strategyScores[fields[0]] = fields[1];
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        string StrategyScore(string name, bool compact)
        {
            string value;
            if (name == null || !strategyScores.TryGetValue(name, out value)) return compact ? "—" : "не проверена";
            if (value == "ошибка запуска") return compact ? "Сбой" : "Проверка: не удалось запустить стратегию";
            return compact ? value.Replace(" из ", " / ") : "Проверку прошли " + value + " доменов";
        }

        void RefreshStrategyScore()
        {
            var selected = strategies.SelectedItem as string;
            bool checking = selected != null && selected == testingStrategy;
            string description = selected == null ? (Equals(updateStatus.Tag, Tone.Warning) ?
                "Загрузка не удалась. Повторите в настройках." : "Пакет Flowseal ещё не установлен.") : checking ?
                "Проверяю домены…" : StrategyScore(selected, false);
            string compact = selected == null ? "" : checking ? "проверяется…" : StrategyScore(selected, true);
            strategyResult.Text = compact == "—" ? description : compact.Replace(" / ", "/");
            if (strategies.AccessibleDescription != description) strategies.AccessibleDescription = description;
        }

        void ShowDiagnostics()
        {
            var report = new StringBuilder();
            report.AppendLine(ProductIdentity.Name);
            report.AppendLine("Папка: " + package.Root);
            report.AppendLine("Релиз Flowseal: " + (Package.ReadVersion(package.Root) == null ? "—" : Package.ReadVersion(package.Root).ToString()));
            report.AppendLine("Файлы zapret 2: " + (Package.IsReady(package.Root) ? "На месте" : "Требуется установка"));
            report.AppendLine("Права администратора: " + (adminAtLaunch ? "Да" : "Нет"));
            report.AppendLine("Стратегия: " + settings.selected);
            report.AppendLine("Движок менеджера: " + (engine.Ready ? "Запущен" : "Выключен"));
            report.AppendLine();
            foreach (var name in new[] { "BFE", "zapret", "WinDivert", "WinDivert14", "GoodbyeDPI", "winws2" })
            {
                using (var service = new ServiceController(name))
                {
                    try { report.AppendLine(name + ": " + service.Status); }
                    catch (InvalidOperationException) { report.AppendLine(name + ": не найдена или нет доступа"); }
                }
            }
            try
            {
                if (File.Exists(engine.Log)) report.AppendLine("\r\nПоследний запуск:\r\n" + File.ReadAllText(engine.Log));
            }
            catch (IOException) { report.AppendLine("Журнал занят работающим winws2."); }
            ShowText("Отчёт и журнал", report.ToString());
        }

        void ShowText(string title, string content)
        {
            using (var dialog = Dialog(title, 335))
            {
                var box = EditAt(dialog, title, 16, 14, 278, 267, content, true);
                box.ReadOnly = true;
                ButtonAt(dialog, "Копировать", 16, 288, 135, 34, () => Clipboard.SetText(content));
                var close = ButtonAt(dialog, "Закрыть", 159, 288, 135, 34, () => dialog.Close());
                close.DialogResult = DialogResult.Cancel;
                dialog.CancelButton = close;
                ShowPanelDialog(dialog);
            }
        }

        async Task ResetNetwork()
        {
            if (engine.Running || Engine.OtherEngineRunning())
                throw new InvalidOperationException("Остановите zapret и дождитесь завершения операций.");
            if (!adminAtLaunch) throw new InvalidOperationException("Для сброса сети перезапустите менеджер от администратора.");
            if (ShowPanelMessage("Сбросить Winsock и кэш DNS? Для применения изменений может потребоваться перезагрузка.",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Notice("Сбрасываю Winsock и кэш DNS…");
            await Task.Run(() =>
            {
                using (var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    "/d /c netsh winsock reset && ipconfig /flushdns") { CreateNoWindow = true, UseShellExecute = false }))
                {
                    process.WaitForExit();
                    if (process.ExitCode != 0) throw new IOException("Windows завершила сброс с ошибкой " + process.ExitCode + ".");
                }
            });
            Notice("Winsock сброшен, кэш DNS очищен.");
        }
    }
}
