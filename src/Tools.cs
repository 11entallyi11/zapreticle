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
        static readonly string[] YouTubeValues = { "disabled", "ws-disorder", "ws-disorder2", "ws-fake" };
        ComboBox userGroup;
        TextBox listEditor;
        string loadedList;
        bool changingList;
        CancellationTokenSource tests;

        void BuildSettings(Panel panel)
        {
            CheckAt(panel, "Автозапуск менеджера в трее", 0, settings.auto_start, value =>
            {
                if (busy) throw new InvalidOperationException("Дождитесь завершения операции.");
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue(StartupValue, "\"" + Application.ExecutablePath + "\" --startup");
                    else
                    {
                        var registered = key.GetValue(StartupValue) as string;
                        if (registered != null && registered.IndexOf("ZapretTrayManager.exe", StringComparison.OrdinalIgnoreCase) >= 0)
                            key.DeleteValue(StartupValue, false);
                    }
                }
                settings.auto_start = value;
                settings.Save(package.State);
                Notice("Настройка автозапуска сохранена.");
            });
            CheckAt(panel, "Автовключение Zapret с правами администратора", 33, settings.auto_enable, value =>
            {
                EnsureEditable();
                settings.auto_enable = value;
                settings.Save(package.State);
            });
            CheckAt(panel, "Ставить обновления, когда Zapret выключен", 66, settings.auto_update, value =>
            {
                if (busy) throw new InvalidOperationException("Дождитесь завершения операции.");
                settings.auto_update = value;
                settings.Save(package.State);
            });
            LabelAt(panel, "Параметры стратегии", 0, 110, 416, 27, 11, white, true);
            ButtonAt(panel, "YouTube WS", 0, 145, 202, 39, EditYouTube);
            ButtonAt(panel, "Игровой фильтр", 214, 145, 202, 39, EditGame);
            ButtonAt(panel, "VPN-исключения", 0, 193, 202, 39, EditVpn);
            ButtonAt(panel, "IPSet", 214, 193, 202, 39, EditIpSet);
        }

        void CheckAt(Panel panel, string text, int y, bool initial, Action<bool> save)
        {
            bool restoring = false;
            var check = new CheckBox { Text = text, AccessibleName = text, Checked = initial,
                ForeColor = white, BackColor = surface, Padding = new Padding(9, 0, 0, 0),
                Bounds = new Rectangle(0, y, 416, 29) };
            check.CheckedChanged += (s, e) =>
            {
                if (restoring) return;
                try { save(check.Checked); }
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
            if (!Package.IsReady(package.Root)) throw new InvalidOperationException("Сначала установите Zapret 2.");
        }

        void ChangedStrategySettings()
        {
            Notice(engine.Running ? "Сохранено. Перезапустите Zapret, чтобы применить изменения." : "Настройки сохранены.");
        }

        Form Dialog(string title, int height)
        {
            return new Form { Text = title, ClientSize = new Size(398, height),
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = background,
                ForeColor = white, Font = Font, AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96) };
        }

        void SaveDialog(Form dialog, int y, Action save)
        {
            var button = ButtonAt(dialog, "Сохранить", 16, y, 176, 35, () => { save(); dialog.Close(); });
            SetPrimary(button, true);
            dialog.AcceptButton = button;
            var cancel = ButtonAt(dialog, "Отмена", 206, y, 176, 35, () => dialog.Close());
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
                LabelAt(dialog, "Режим обработки видео YouTube", 16, 10, 366, 25, 10, white);
                var combo = ComboAt(dialog, "Режим YouTube WS", 16, 45, 366);
                combo.Items.AddRange(new[] { "Выключен", "WS Disorder (по умолчанию)", "WS Disorder 2", "WS Fake" });
                combo.SelectedIndex = Math.Max(0, Array.IndexOf(YouTubeValues, value));
                SaveDialog(dialog, 95, () =>
                {
                    Package.WriteText(path, "mode=" + YouTubeValues[combo.SelectedIndex] + "\r\n");
                    ChangedStrategySettings();
                });
                dialog.ShowDialog(this);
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
                LabelAt(dialog, "Режим", 16, 8, 366, 24, 10, white);
                var combo = ComboAt(dialog, "Режим игрового фильтра", 16, 37, 366);
                combo.Items.AddRange(new[] { "Выключен", "TCP и UDP", "Только TCP", "Только UDP" });
                combo.SelectedIndex = Math.Max(0, Array.IndexOf(modes, mode));
                LabelAt(dialog, "Порты TCP", 16, 75, 366, 24, 10, white);
                var tcp = EditAt(dialog, "Порты TCP", 16, 102, 366, 25, SettingValue(lines, "tcp", "1024-65535"));
                LabelAt(dialog, "Порты UDP", 16, 133, 366, 24, 10, white);
                var udp = EditAt(dialog, "Порты UDP", 16, 160, 366, 25, SettingValue(lines, "udp", "1024-65535"));
                SaveDialog(dialog, 199, () =>
                {
                    if (!ValidPorts(tcp.Text.Trim()) || !ValidPorts(udp.Text.Trim()))
                        throw new InvalidDataException("Укажите порты от 1 до 65535 через запятую. Пример: 80,443,1024-65535.");
                    Package.WriteText(path, "mode=" + modes[combo.SelectedIndex] + "\r\ntcp=" + tcp.Text.Trim() +
                        "\r\nudp=" + udp.Text.Trim() + "\r\n");
                    ChangedStrategySettings();
                });
                dialog.ShowDialog(this);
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
                LabelAt(dialog, "Отметьте интерфейсы, которые Zapret должен пропускать", 16, 9, 366, 38, 9, white);
                var list = new CheckedListBox { Bounds = new Rectangle(16, 51, 366, 146),
                    BackColor = surface, ForeColor = white, CheckOnClick = true, AccessibleName = "Сетевые интерфейсы" };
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
                dialog.ShowDialog(this);
            }
        }

        string ListPath(string file) { return Path.Combine(package.Root, "lists", file); }

        void EditIpSet()
        {
            EnsureEditable();
            string path = ListPath("ipset-all.txt");
            string backup = path + ".backup";
            string active = File.Exists(path) ? File.ReadAllText(path) : "";
            using (var dialog = Dialog("IPSet", 146))
            {
                LabelAt(dialog, "Список адресов игрового фильтра", 16, 10, 366, 25, 10, white);
                var combo = ComboAt(dialog, "Режим IPSet", 16, 45, 366);
                combo.Items.AddRange(new[] { "Список Flowseal", "Все адреса", "Пустой список" });
                combo.SelectedIndex = active.Trim().Length == 0 ? 1 : active.Trim() == "203.0.113.113/32" ? 2 : 0;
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
                dialog.ShowDialog(this);
            }
        }

        TextBox EditAt(Control parent, string name, int x, int y, int width, int height, string value = "", bool multiline = false)
        {
            var box = new TextBox { AccessibleName = name, Multiline = multiline, Text = value, BackColor = surface,
                ForeColor = white, BorderStyle = BorderStyle.FixedSingle, ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None,
                Bounds = new Rectangle(x, y, width, height) };
            parent.Controls.Add(box);
            return box;
        }

        void BuildLists(Panel panel)
        {
            userGroup = ComboAt(panel, "Тип пользовательского списка", 0, 1, 416);
            userGroup.Items.AddRange(new[] { "Домены для обработки", "Исключённые домены", "Исключённые IP-адреса" });
            listEditor = EditAt(panel, "Пользовательские записи", 0, 38, 416, 164, "", true);
            userGroup.SelectedIndexChanged += (s, e) =>
            {
                if (changingList) return;
                if (listEditor.Modified && MessageBox.Show(this, "Перейти к другому списку без сохранения правок?",
                    Caption, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    changingList = true;
                    userGroup.SelectedIndex = Array.IndexOf(UserListNames, loadedList);
                    changingList = false;
                    return;
                }
                Guard(LoadUserList);
            };
            userGroup.SelectedIndex = 0;
            var save = ButtonAt(panel, "Сохранить список", 0, 216, 205, 36, () =>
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
            ButtonAt(panel, "Открыть папку", 214, 216, 202, 36, () =>
            {
                EnsureEditable();
                Process.Start(ListPath(""));
            });
        }

        void LoadUserList()
        {
            if (userGroup.SelectedIndex < 0) return;
            loadedList = UserListNames[userGroup.SelectedIndex];
            var path = ListPath(loadedList);
            listEditor.Text = File.Exists(path) ? File.ReadAllText(path) : "";
            listEditor.Modified = false;
        }

        void BuildTools(Panel panel)
        {
            LabelAt(panel, "Проверка доступности", 0, 0, 416, 28, 12, white, true);
            LabelAt(panel, "HTTPS-проверка адресов из targets.txt", 0, 30, 416, 26, 9, muted);
            var current = ButtonAt(panel, "Проверить текущую", 0, 65, 202, 38, null);
            current.Click += async (s, e) => await Run(() => TestStrategies(false));
            var all = ButtonAt(panel, "Проверить все", 214, 65, 202, 38, null);
            all.Click += async (s, e) => await Run(() => TestStrategies(true));
            ButtonAt(panel, "Остановить проверку", 0, 113, 202, 37, () => { if (tests != null) tests.Cancel(); });
            ButtonAt(panel, "Результаты", 214, 113, 202, 37, ShowResults);
            LabelAt(panel, "Система", 0, 169, 416, 26, 12, white, true);
            ButtonAt(panel, "Отчёт и журнал", 0, 205, 202, 39, ShowDiagnostics);
            ButtonAt(panel, "Сброс сети Windows", 214, 205, 202, 39, ResetNetwork);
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
            if (!Package.IsReady(package.Root)) throw new InvalidOperationException("Сначала установите Zapret 2.");
            if (all && !adminAtLaunch) throw new InvalidOperationException("Для проверки всех стратегий перезапустите менеджер от администратора.");
            if (!all && !engine.Ready) throw new InvalidOperationException("Сначала включите Zapret на главной вкладке.");
            var urls = File.ReadLines(Utility("targets.txt"))
                .Select(line => Regex.Match(line, @"^\s*\w+\s*=\s*""(https?://[^""]+)"""))
                .Where(match => match.Success).Select(match => new Uri(match.Groups[1].Value)).Distinct().ToArray();
            if (urls.Length == 0) throw new InvalidDataException("В targets.txt нет HTTP-адресов.");
            bool wasRunning = engine.Running;
            var scores = new List<string>();
            using (tests = new CancellationTokenSource())
            {
                var token = tests.Token;
                try
                {
                    foreach (var strategy in all ? package.Strategies() : new[] { settings.selected })
                    {
                        token.ThrowIfCancellationRequested();
                        if (all)
                        {
                            engine.Stop();
                            engine.Start(strategy, settings);
                            await Task.Delay(1300, token);
                        }
                        Notice("Проверяю " + Path.GetFileNameWithoutExtension(strategy) + "…");
                        if (!engine.Ready)
                        {
                            scores.Add(strategy + " — ошибка запуска");
                            continue;
                        }
                        var results = await Task.WhenAll(urls.Select(uri => Probe(uri, token)));
                        token.ThrowIfCancellationRequested();
                        scores.Add(strategy + " — " + results.Count(result => result) + " из " + urls.Length);
                    }
                    Notice("Проверка завершена. Итоги доступны в «Результатах».");
                }
                catch (OperationCanceledException) { Notice("Проверка остановлена."); }
                finally
                {
                    tests = null;
                    if (all)
                    {
                        engine.Stop();
                        if (wasRunning) engine.Start(settings.selected, settings);
                    }
                    if (scores.Count > 0)
                        Package.WriteText(Path.Combine(package.State, "strategy-results.txt"), String.Join("\r\n", scores));
                }
            }
        }

        void ShowResults()
        {
            var path = Path.Combine(package.State, "strategy-results.txt");
            ShowText("Результаты проверки", File.Exists(path) ? File.ReadAllText(path) : "Пока нет результатов.");
        }

        void ShowDiagnostics()
        {
            var report = new StringBuilder();
            report.AppendLine("Zapret Tray Manager 2");
            report.AppendLine("Папка: " + package.Root);
            report.AppendLine("Релиз Flowseal: " + (Package.ReadVersion(package.Root) == null ? "—" : Package.ReadVersion(package.Root).ToString()));
            report.AppendLine("Файлы Zapret 2: " + (Package.IsReady(package.Root) ? "На месте" : "Требуется установка"));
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
                var box = EditAt(dialog, title, 16, 14, 366, 267, content, true);
                box.ReadOnly = true;
                ButtonAt(dialog, "Копировать", 16, 288, 180, 34, () => Clipboard.SetText(content));
                var close = ButtonAt(dialog, "Закрыть", 202, 288, 180, 34, () => dialog.Close());
                close.DialogResult = DialogResult.Cancel;
                dialog.CancelButton = close;
                dialog.ShowDialog(this);
            }
        }

        void ResetNetwork()
        {
            if (busy || engine.Running || Engine.OtherEngineRunning())
                throw new InvalidOperationException("Остановите Zapret и дождитесь завершения операций.");
            if (!adminAtLaunch) throw new InvalidOperationException("Для сброса сети перезапустите менеджер от администратора.");
            if (MessageBox.Show(this, "Сбросить Winsock и кэш DNS? Для применения изменений может потребоваться перезагрузка.",
                Caption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            using (var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                "/d /c netsh winsock reset && ipconfig /flushdns") { CreateNoWindow = true, UseShellExecute = false }))
            {
                process.WaitForExit();
                if (process.ExitCode != 0) throw new IOException("Windows завершила сброс с ошибкой " + process.ExitCode + ".");
            }
            Notice("Winsock сброшен, кэш DNS очищен.");
        }
    }
}
