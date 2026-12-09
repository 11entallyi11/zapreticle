using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ZapretTrayManager
{
    internal sealed class Release
    {
        internal Version Version;
        internal string Url;
        internal string Digest;
        internal long Length;
    }

    internal sealed class Package
    {
        internal static readonly Version Baseline = new Version(2, 0, 0);
        const string Repository = "https://github.com/Flowseal/zapret-discord-youtube";
        const string RepoPath = "/Flowseal/zapret-discord-youtube";
        const string Api = "https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/";
        const long ArchiveLimit = 64 * 1024 * 1024;
        internal readonly string Root;
        internal string State { get { return Path.Combine(Root, ".tray-manager"); } }
        string Recovery { get { return Root + ".recovery"; } }

        internal Package(string home)
        {
            Root = Path.Combine(home, "zapret");
        }

        internal static Version ReadVersion(string root)
        {
            string service = Path.Combine(root, "service.bat");
            if (!File.Exists(service)) return null;
            var match = Regex.Match(File.ReadAllText(service),
                @"^set ""LOCAL_VERSION=(\d+\.\d+\.\d+)""\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            Version result;
            return match.Success && Version.TryParse(match.Groups[1].Value, out result) ? result : null;
        }

        internal string Engine { get { return Path.Combine(Root, "bin", "winws2.exe"); } }

        internal static bool IsReady(string root)
        {
            Version version = ReadVersion(root);
            return version != null && version >= Baseline &&
                new[] { "bin/winws2.exe", "bin/WinDivert.dll", "bin/WinDivert64.sys", "bin/cygwin1.dll",
                    "lua/zapret-lib.lua", "lua/zapret-antidpi.lua", "lua/blobs.lua", "general.bat",
                    "lists/list-general.txt", "utils/targets.txt" }.All(file => File.Exists(Path.Combine(root, file)));
        }

        internal string[] Strategies()
        {
            if (!IsReady(Root)) return new string[0];
            return Directory.GetFiles(Root, "general*.bat").Select(Path.GetFileName)
                .Where(name => Regex.IsMatch(name, @"\Ageneral(?: \([A-Za-z0-9 _.-]+\))?\.bat\z", RegexOptions.IgnoreCase))
                .OrderBy(name => name.Length).ThenBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal static HttpWebRequest Request(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "ZapretTrayManager/2.0";
            request.Timeout = 18000;
            request.ReadWriteTimeout = 18000;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return request;
        }

        internal static Task<Release> FindRelease(bool initial)
        {
            if (initial) return Task.FromResult(new Release {
                Version = Baseline,
                Url = Repository + "/releases/download/2.0.0/zapret-discord-youtube-2.0.0.zip",
                Digest = "d684dd566ff286a4c4fc5615e06455058859f01e98142e2853468a9509ac3d70",
                Length = 1795254
            });
            return Task.Run(() =>
            {
                var request = Request(Api + "latest");
                request.Accept = "application/vnd.github+json";
                request.Headers["X-GitHub-Api-Version"] = "2022-11-28";
                try
                {
                    using (var response = request.GetResponse())
                        return ParseRelease(ReadMetadata(response.GetResponseStream()));
                }
                catch (WebException error)
                {
                    using (var response = error.Response as HttpWebResponse)
                    {
                        if (response != null && response.StatusCode != HttpStatusCode.Forbidden &&
                            (int)response.StatusCode != 429 && (int)response.StatusCode < 500) throw;
                    }
                    return ReleaseFromWebsite();
                }
            });
        }

        static Version SupportedVersion(string tag)
        {
            Version version;
            if (!Regex.IsMatch(tag, @"\Av?\d+\.\d+\.\d+\z") ||
                !Version.TryParse(tag.TrimStart('v'), out version) || version < Baseline)
                throw new InvalidDataException("GitHub вернул неподдерживаемый релиз Flowseal.");
            return version;
        }

        static string AssetName(Version version)
        {
            return "zapret-discord-youtube-" + version + ".zip";
        }

        internal static Release ReleaseFromWebsite()
        {
            string tag = LatestWebsiteTag(RepoPath, CancellationToken.None);
            var version = SupportedVersion(tag);
            return WebsiteAsset(RepoPath, tag, version, AssetName(version), CancellationToken.None);
        }

        internal static string LatestWebsiteTag(string repoPath, CancellationToken token)
        {
            var request = Request("https://github.com" + repoPath + "/releases/latest");
            request.AllowAutoRedirect = false;
            using (token.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                Uri target;
                string path = repoPath + "/releases/tag/";
                if ((int)response.StatusCode < 300 || (int)response.StatusCode >= 400 ||
                    !Uri.TryCreate(request.RequestUri, response.Headers[HttpResponseHeader.Location], out target) ||
                    target.Scheme != Uri.UriSchemeHttps || target.Host != "github.com" ||
                    !target.AbsolutePath.StartsWith(path, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("GitHub не указал адрес стабильного релиза.");
                return target.AbsolutePath.Substring(path.Length);
            }
        }

        internal static Release WebsiteAsset(string repoPath, string tag, Version version, string name, CancellationToken token)
        {
            string assetPath = repoPath + "/releases/download/" + tag + "/" + name;
            string page;
            var request = Request("https://github.com" + repoPath + "/releases/expanded_assets/" + tag);
            using (token.Register(request.Abort))
            using (var response = request.GetResponse())
                page = ReadMetadata(response.GetResponseStream());
            var section = Regex.Matches(page, @"<li\b[^>]*>.*?</li>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
                .Cast<Match>().SingleOrDefault(item =>
                    item.Value.IndexOf("href=\"" + assetPath + "\"", StringComparison.OrdinalIgnoreCase) >= 0);
            var digest = section == null ? Match.Empty : Regex.Match(section.Value, @"\bsha256:([0-9a-f]{64})\b", RegexOptions.IgnoreCase);
            if (!digest.Success) throw new InvalidDataException("На странице релиза отсутствует контрольная сумма SHA-256 для " + name + ".");
            return new Release { Version = version, Url = "https://github.com" + assetPath, Digest = digest.Groups[1].Value };
        }

        internal static string ReadMetadata(Stream stream)
        {
            const int limit = 2 * 1024 * 1024;
            var result = new StringBuilder();
            var buffer = new char[4096];
            using (var reader = new StreamReader(stream))
            {
                int count;
                while ((count = reader.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (result.Length + count > limit) throw new InvalidDataException("Слишком большой ответ GitHub.");
                    result.Append(buffer, 0, count);
                }
            }
            return result.ToString();
        }

        internal static Release ParseRelease(string json)
        {
            var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            var tag = Convert.ToString(data["tag_name"]);
            if (Convert.ToBoolean(data["draft"]) || Convert.ToBoolean(data["prerelease"]))
                throw new InvalidDataException("GitHub вернул неподдерживаемый релиз Flowseal.");
            var version = SupportedVersion(tag);
            var name = AssetName(version);
            var url = Repository + "/releases/download/" + tag + "/" + name;
            var assets = (IEnumerable)data["assets"];
            var asset = assets.OfType<Dictionary<string, object>>().SingleOrDefault(
                item => Equals(item["name"], name) && Equals(item["browser_download_url"], url));
            object digest;
            if (asset == null || !asset.TryGetValue("digest", out digest) ||
                !Regex.IsMatch(Convert.ToString(digest), @"\Asha256:[0-9a-f]{64}\z", RegexOptions.IgnoreCase))
                throw new InvalidDataException("У ZIP релиза отсутствует контрольная сумма SHA-256.");
            var size = Convert.ToInt64(asset["size"]);
            if (size <= 0 || size > ArchiveLimit)
                throw new InvalidDataException("Недопустимый размер ZIP релиза.");
            return new Release { Version = version, Url = url, Digest = Convert.ToString(digest).Substring(7), Length = size };
        }

        internal static void VerifyArchive(string file, Release release)
        {
            using (var sha = SHA256.Create())
            using (var zip = File.OpenRead(file))
            {
                if (zip.Length <= 0 || zip.Length > ArchiveLimit ||
                    (release.Length != 0 && zip.Length != release.Length) || !String.Equals(
                    BitConverter.ToString(sha.ComputeHash(zip)).Replace("-", ""), release.Digest,
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("ZIP не прошёл проверку SHA-256.");
            }
        }

        internal Task<string> Download(Release release, CancellationToken cancellation = default(CancellationToken))
        {
            return Task.Run(() =>
            {
                string path = Path.Combine(Path.GetDirectoryName(Root), ".zapret-download-" + Guid.NewGuid().ToString("N") + ".zip");
                try
                {
                    var request = Request(release.Url);
                    using (cancellation.Register(request.Abort))
                    using (var response = request.GetResponse())
                    using (var source = response.GetResponseStream())
                    using (var output = File.Create(path))
                    {
                        byte[] buffer = new byte[65536];
                        int count;
                        while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (output.Length + count > (release.Length == 0 ? ArchiveLimit : release.Length))
                                throw new InvalidDataException("Получено больше данных, чем указано в релизе.");
                            output.Write(buffer, 0, count);
                        }
                    }
                    VerifyArchive(path, release);
                    return path;
                }
                catch { File.Delete(path); throw; }
            });
        }

        static void Extract(string archive, string stage)
        {
            long total = 0;
            using (var zip = ZipFile.OpenRead(archive))
            {
                if (zip.Entries.Count > 2500) throw new InvalidDataException("Слишком много файлов в ZIP.");
                foreach (var entry in zip.Entries)
                {
                    var name = entry.FullName.Replace('\\', '/').TrimEnd('/');
                    if (name.Split('/').Any(part => part.Length == 0 || part == "." || part == ".." ||
                        part.EndsWith(".") || part.EndsWith(" ") || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        Regex.IsMatch(part, @"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|\z)", RegexOptions.IgnoreCase)))
                        throw new InvalidDataException("Недопустимый путь в ZIP.");
                    if (entry.Name.Length == 0) continue;
                    if (entry.Length > 256L * 1024 * 1024 - total)
                        throw new InvalidDataException("Распакованный ZIP слишком велик.");
                    total += entry.Length;
                    string target = Path.Combine(stage, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    entry.ExtractToFile(target);
                }
            }
        }

        static void CopyLocalFile(string from, string to)
        {
            if (!File.Exists(from)) return;
            if ((File.GetAttributes(from) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Локальная настройка является ссылкой: " + from);
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            File.Copy(from, to, true);
        }

        void KeepLocalData(string payload)
        {
            foreach (var relative in new[] {
                ".tray-manager/settings.json", ".tray-manager/test-results.json", ".tray-manager/strategy-results.txt",
                ".tray-manager/diagnostics.txt", ".tray-manager/lifecycle.log", ".tray-manager/last-winws-error.txt",
                ".tray-manager/licenses/Syncopate-LICENSE.txt", ".tray-manager/licenses/Phosphor-LICENSE.txt",
                "lists/list-general-user.txt", "lists/list-exclude-user.txt", "lists/ipset-exclude-user.txt",
                "utils/game_filter.enabled", "utils/youtube_ws.enabled" })
                CopyLocalFile(Path.Combine(Root, relative), Path.Combine(payload, relative));

            // Flowseal represents the IPSet mode using the active file and its sibling backup.
            string previous = Path.Combine(Root, "lists", "ipset-all.txt");
            if (File.Exists(previous) && File.Exists(previous + ".backup") && new FileInfo(previous).Length < 32)
                CopyLocalFile(previous, Path.Combine(payload, "lists", "ipset-all.txt"));
        }

        internal void Recover()
        {
            if (!Directory.Exists(Recovery)) return;
            if (!Directory.Exists(Root))
            {
                Directory.Move(Recovery, Root);
                return;
            }
            Directory.Move(Recovery, Root + ".backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") +
                "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        }

        internal void Install(string archive, Release release)
        {
            VerifyArchive(archive, release);
            string stage = Root + ".stage-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(stage);
            try
            {
                Extract(archive, stage);
                var candidates = new[] { stage }.Concat(Directory.GetDirectories(stage))
                    .Where(dir => IsReady(dir) && ReadVersion(dir) == release.Version).ToArray();
                if (candidates.Length != 1)
                    throw new InvalidDataException("В ZIP нет единственной полной сборки zapret " + release.Version + ".");
                string payload = candidates[0];
                Recover();
                KeepLocalData(payload);
                var state = Path.Combine(payload, ".tray-manager");
                Directory.CreateDirectory(state);
                File.WriteAllText(Path.Combine(state, "installed-release.txt"), release.Version.ToString());
                if (Directory.Exists(Root)) Directory.Move(Root, Recovery);
                try { Directory.Move(payload, Root); }
                catch
                {
                    if (Directory.Exists(Recovery) && !Directory.Exists(Root))
                        Directory.Move(Recovery, Root);
                    throw;
                }
                // If this rename is interrupted, the original directory stays in .recovery.
                try { Recover(); }
                catch (IOException) { }
            }
            finally
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
            }
        }

        internal static void WriteText(string path, string value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, value, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
    }
}
