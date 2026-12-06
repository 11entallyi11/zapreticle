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
            using (var window = new MainWindow(new string[0]))
            {
                window.Show();
                Application.DoEvents();
                Check(window.Size == new Size(464, 435), "Wrong window size: " + window.Size);
                string[] tabs = { "Главная", "Настройки", "Списки", "Диагностика" };
                CheckBounds(window, window.ClientRectangle);
                for (int i = 0; i < tabs.Length; i++)
                {
                    var button = window.Controls.OfType<Button>().Single(item => item.Text == tabs[i]);
                    button.PerformClick();
                    Application.DoEvents();
                    Check(window.Controls.OfType<Panel>().Count(panel => panel.Visible) == 1, "Wrong page visibility.");
                    using (var bitmap = new Bitmap(window.Width, window.Height))
                    {
                        window.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                        bitmap.Save(Path.Combine(output, "layout-" + i + ".png"));
                    }
                }
                Console.WriteLine("Window: " + window.Size + ", client: " + window.ClientSize + ". All control bounds verified.");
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
