using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ZapretTrayManager
{
    internal static class SelfUpdate
    {
        const string Repository = "11entallyi11/zapreticle";
        const string Asset = "zapreticle.exe";
        const string Prefix = ".zapreticle-update-";

        internal static Task<Release> Find(Version current, CancellationToken token)
        {
            return Task.Run(() =>
            {
                var request = Package.Request("https://api.github.com/repos/" + Repository + "/releases/latest");
                request.Accept = "application/vnd.github+json";
                try
                {
                    using (token.Register(request.Abort))
                    using (var response = request.GetResponse())
                        return Parse(Package.ReadMetadata(response.GetResponseStream()), current);
                }
                catch (WebException ex)
                {
                    int status;
                    using (var response = ex.Response as HttpWebResponse)
                        status = response == null ? 0 : (int)response.StatusCode;
                    token.ThrowIfCancellationRequested();
                    if (status != 403 && status != 429 && status < 500) throw;
                    try { return FindOnWebsite(current, token); }
                    catch (WebException fallback)
                    {
                        if (fallback.Response != null) fallback.Response.Dispose();
                        token.ThrowIfCancellationRequested();
                        throw new IOException("Не удалось проверить обновление через GitHub. Откройте страницу релизов zapret.icle в браузере.", fallback);
                    }
                }
            }, token);
        }

        internal static Release FindOnWebsite(Version current, CancellationToken token)
        {
            string path = "/" + Repository;
            string tag = Package.LatestWebsiteTag(path, token);
            Version version = ReadVersion(tag);
            return version <= current ? null : Package.WebsiteAsset(path, tag, version, Asset, token);
        }

        static Version ReadVersion(string tag)
        {
            Version version;
            if (!Regex.IsMatch(tag, @"\Av?\d+\.\d+\.\d+\z") || !Version.TryParse(tag.TrimStart('v'), out version))
                throw new InvalidDataException("Ожидался стабильный релиз zapret.icle.");
            return version;
        }

        internal static Release Parse(string json, Version current)
        {
            var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            string tag = Convert.ToString(data["tag_name"]);
            Version version = ReadVersion(tag);
            if (Convert.ToBoolean(data["draft"]) || Convert.ToBoolean(data["prerelease"]))
                throw new InvalidDataException("Ожидался стабильный релиз zapret.icle.");
            if (version <= current) return null;
            string url = "https://github.com/" + Repository + "/releases/download/" + tag + "/" + Asset;
            var asset = ((IEnumerable)data["assets"]).OfType<Dictionary<string, object>>().SingleOrDefault(item =>
                Equals(item["name"], Asset) && Equals(item["browser_download_url"], url));
            object checksum;
            if (asset == null || !asset.TryGetValue("digest", out checksum) ||
                !Regex.IsMatch(Convert.ToString(checksum), @"\Asha256:[a-f0-9]{64}\z", RegexOptions.IgnoreCase))
                throw new InvalidDataException("В релизе отсутствует zapreticle.exe с SHA-256.");
            long length = Convert.ToInt64(asset["size"]);
            if (length <= 0 || length > 64L * 1024 * 1024) throw new InvalidDataException("Некорректный размер обновления.");
            return new Release { Version = version, Url = url, Digest = Convert.ToString(checksum).Substring(7), Length = length };
        }

        internal static void Schedule(string incoming, Release release)
        {
            string target = Application.ExecutablePath;
            if (FileVersionInfo.GetVersionInfo(incoming).ProductVersion != release.Version.ToString())
                throw new InvalidDataException("Версия EXE отличается от тега GitHub.");
            string stem = Path.Combine(Path.GetDirectoryName(target), Prefix + Guid.NewGuid().ToString("N"));
            try
            {
                File.Move(incoming, stem + ".new");
                File.Copy(target, stem + ".exe");
                string parameters;
                using (var process = Process.GetCurrentProcess())
                    parameters = "--apply-update " + process.Id + " \"" + target + "\" " + release.Digest;
                Launch(stem + ".exe", parameters);
            }
            catch { Delete(stem + ".new"); Delete(stem + ".exe"); throw; }
        }

        internal static bool HandleStartup(string[] args)
        {
            if (args.Length == 4 && args[0] == "--apply-update")
            {
                try { Apply(args); }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Обновление zapret.icle", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                return true;
            }
            Guid id;
            int process;
            if (args.Length == 3 && args[0] == "--update-cleanup" &&
                Guid.TryParseExact(args[1], "N", out id) && Int32.TryParse(args[2], out process))
            {
                string stem = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Prefix + id.ToString("N"));
                Task.Run(() =>
                {
                    if (!WaitForExit(process, 5000)) return;
                    Delete(stem + ".exe");
                    Delete(stem + ".bak");
                });
            }
            return false;
        }

        static void Apply(string[] args)
        {
            string helper = Application.ExecutablePath;
            string name = Path.GetFileNameWithoutExtension(helper);
            string target = Path.GetFullPath(args[2]);
            Guid id;
            int process;
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name.Substring(Prefix.Length), "N", out id) ||
                !Int32.TryParse(args[1], out process) || !Regex.IsMatch(args[3], @"\A[a-f0-9]{64}\z", RegexOptions.IgnoreCase) ||
                !String.Equals(Path.GetDirectoryName(helper), Path.GetDirectoryName(target), StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetExtension(target), ".exe", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(helper, target, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Некорректное задание обновления.");

            string stem = Path.Combine(Path.GetDirectoryName(helper), name);
            if (!WaitForExit(process, 30000)) throw new IOException("Менеджер ещё работает. Обновление не применено.");
            Package.VerifyArchive(stem + ".new", new Release { Digest = args[3] });
            File.Replace(stem + ".new", target, stem + ".bak");
            try
            {
                using (var current = Process.GetCurrentProcess())
                    Launch(target, "--update-cleanup " + id.ToString("N") + " " + current.Id);
            }
            catch
            {
                File.Replace(stem + ".bak", target, null);
                Launch(target, "");
                throw;
            }
        }

        static bool WaitForExit(int id, int milliseconds)
        {
            try { using (var process = Process.GetProcessById(id)) return process.WaitForExit(milliseconds); }
            catch (ArgumentException) { return true; }
        }

        static void Launch(string file, string args)
        {
            using (Process.Start(new ProcessStartInfo(file, args) {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file)
            })) { }
        }

        static void Delete(string file)
        {
            try { File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
