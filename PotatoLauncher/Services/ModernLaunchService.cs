using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace PotatoLauncher.Services
{
    /// <summary>Launcher for Mojang's modern version metadata, including inherited Fabric/Forge profiles.</summary>
    public static class ModernLaunchService
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        static ModernLaunchService()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        public static Process Launch(string gameRoot, string versionId, string javaPath, string username, string uuid, int memoryMb, Action<string> report)
        {
            if (string.IsNullOrWhiteSpace(javaPath) || !File.Exists(javaPath)) throw new FileNotFoundException("Java не найдена.", javaPath);
            string versionsRoot = Path.Combine(gameRoot, "versions");
            var chain = LoadChain(versionsRoot, versionId);
            var top = chain[0];
            var baseMeta = chain[chain.Count - 1];
            var javaVersion = Obj(baseMeta, "javaVersion");
            int requiredJava;
            if (int.TryParse(Get(javaVersion, "majorVersion"), out requiredJava))
            {
                string javaDetails = JavaService.GetVersion(javaPath);
                var match = System.Text.RegularExpressions.Regex.Match(javaDetails ?? "", @"(?:1\.)?(\d+)");
                int actualJava;
                if (match.Success && int.TryParse(match.Groups[1].Value, out actualJava) && actualJava < requiredJava)
                    throw new InvalidOperationException("Для Minecraft " + Get(baseMeta, "id") + " требуется Java " + requiredJava + ", а выбрана Java " + actualJava + ". Установи совместимую Java и выбери её в настройках.");
            }
            string assetsRoot = Path.Combine(gameRoot, "assets");
            string nativesRoot = Path.Combine(gameRoot, "versions", versionId, "natives");
            Directory.CreateDirectory(nativesRoot);

            var classpath = new List<string>();
            foreach (var meta in chain.AsEnumerable().Reverse())
            {
                string id = Get(meta, "id");
                string jar = Path.Combine(versionsRoot, id, id + ".jar");
                if (File.Exists(jar)) classpath.Add(jar);
                foreach (var lib in List(meta, "libraries"))
                {
                    var library = lib as Dictionary<string, object>;
                    if (library == null || !Allowed(library, false)) continue;
                    var downloads = Obj(library, "downloads");
                    var artifact = Obj(downloads, "artifact");
                    {
                        string rel = Get(artifact, "path");
                        if (string.IsNullOrEmpty(rel)) rel = MavenPath(Get(library, "name"));
                        string url = Get(artifact, "url");
                        if (string.IsNullOrEmpty(url) && !string.IsNullOrEmpty(rel)) url = Get(library, "url").TrimEnd('/') + "/" + rel;
                        if (!string.IsNullOrEmpty(rel))
                        {
                            string target = SafeCombine(Path.Combine(gameRoot, "libraries"), rel);
                            EnsureFile(url, target, Get(artifact, "sha1"), report);
                            if (File.Exists(target) && !classpath.Contains(target, StringComparer.OrdinalIgnoreCase)) classpath.Add(target);
                        }
                    }
                    var classifiers = Obj(downloads, "classifiers");
                    string nativeKey = NativeKey(library);
                    var nativeArtifact = Obj(classifiers, nativeKey);
                    if (nativeArtifact != null)
                    {
                        string rel = Get(nativeArtifact, "path");
                        string target = SafeCombine(Path.Combine(gameRoot, "libraries"), rel);
                        EnsureFile(Get(nativeArtifact, "url"), target, Get(nativeArtifact, "sha1"), report);
                        ExtractNativeJar(target, nativesRoot, List(Obj(library, "extract"), "exclude"));
                    }
                }
            }
            string mainClass = Get(top, "mainClass");
            if (string.IsNullOrEmpty(mainClass)) throw new InvalidDataException("В профиле отсутствует mainClass.");
            string assetIndex = Get(Obj(baseMeta, "assetIndex"), "id");
            string gameAssets = GetLegacyGameAssetsDirectory(gameRoot, assetsRoot, assetIndex);
            string loggingPath = "";
            var logging = Obj(baseMeta, "logging");
            var clientLogging = Obj(logging, "client");
            var loggingFile = Obj(clientLogging, "file");
            if (loggingFile != null)
            {
                string logId = Get(loggingFile, "id");
                if (!string.IsNullOrWhiteSpace(logId))
                {
                    loggingPath = SafeCombine(Path.Combine(gameRoot, "assets", "log_configs"), logId);
                    EnsureFile(Get(loggingFile, "url"), loggingPath, Get(loggingFile, "sha1"), report);
                }
            }
            string clientJar = Path.Combine(versionsRoot, Get(baseMeta, "id"), Get(baseMeta, "id") + ".jar");
            if (!File.Exists(clientJar)) throw new FileNotFoundException("Не найден клиентский JAR базовой версии. Сначала установи Minecraft.", clientJar);
            if (!classpath.Contains(clientJar, StringComparer.OrdinalIgnoreCase)) classpath.Insert(0, clientJar);

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                {"${natives_directory}", nativesRoot}, {"${launcher_name}", "PotatoLauncher"}, {"${launcher_version}", "0.10.1"},
                {"${classpath}", string.Join(Path.PathSeparator.ToString(), classpath)}, {"${classpath_separator}", Path.PathSeparator.ToString()},
                {"${library_directory}", Path.Combine(gameRoot, "libraries")}, {"${version_name}", Get(top, "id")},
                {"${game_directory}", gameRoot}, {"${assets_root}", assetsRoot}, {"${assets_index_name}", assetIndex},
                {"${game_assets}", gameAssets},
                {"${auth_player_name}", username}, {"${auth_uuid}", uuid}, {"${auth_access_token}", "0"}, {"${auth_session}", "0"},
                {"${user_type}", "legacy"}, {"${version_type}", Get(top, "type") == "" ? "release" : Get(top, "type")},
                {"${user_properties}", "{}"}, {"${clientid}", ""}, {"${auth_xuid}", ""}, {"${resolution_width}", "854"}, {"${resolution_height}", "480"},
                {"${path}", loggingPath}
            };
            var jvm = new List<string>();
            var game = new List<string>();
            var argsObj = Obj(top, "arguments");
            if (argsObj != null)
            {
                AddArguments(jvm, List(argsObj, "jvm"), values, true);
                AddArguments(game, List(argsObj, "game"), values, false);
            }
            else
            {
                // Some loader profiles inherit the old minecraftArguments format.
                string old = Get(top, "minecraftArguments");
                if (string.IsNullOrEmpty(old)) old = Get(baseMeta, "minecraftArguments");
                if (!string.IsNullOrEmpty(old)) game.AddRange(SplitLegacy(old).Select(x => Expand(x, values)));
            }
            if (!jvm.Any(x => x.Contains("${classpath}")))
            {
                jvm.Add("-Djava.library.path=" + nativesRoot);
                jvm.Add("-cp"); jvm.Add(string.Join(Path.PathSeparator.ToString(), classpath));
            }
            if (!jvm.Any(x => x.StartsWith("-Xmx", StringComparison.OrdinalIgnoreCase))) jvm.Add("-Xmx" + Math.Max(512, Math.Min(memoryMb, 2048)) + "M");
            if (!jvm.Any(x => x.StartsWith("-Xms", StringComparison.OrdinalIgnoreCase))) jvm.Add("-Xms256M");
            var command = new List<string>(jvm) { mainClass };
            command.AddRange(game);
            string arguments = string.Join(" ", command.Select(QuoteArg));
            report("Запуск профиля " + versionId + " с современными аргументами Minecraft...");
            var start = new ProcessStartInfo { FileName = javaPath, Arguments = arguments, WorkingDirectory = gameRoot, UseShellExecute = false, CreateNoWindow = false };
            return Process.Start(start);
        }

        public static int GetRequiredJavaMajor(string gameRoot, string versionId)
        {
            var chain = LoadChain(Path.Combine(gameRoot, "versions"), versionId);
            var java = Obj(chain[chain.Count - 1], "javaVersion");
            int major;
            return int.TryParse(Get(java, "majorVersion"), out major) ? major : 8;
        }

        private static List<Dictionary<string, object>> LoadChain(string root, string id)
        {
            var result = new List<Dictionary<string, object>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (!string.IsNullOrEmpty(id))
            {
                if (!seen.Add(id)) throw new InvalidDataException("Обнаружен цикл наследования версий: " + id);
                if (id.Length > 64 || id.Any(ch => !(char.IsLetterOrDigit(ch) || ch == '.' || ch == '_' || ch == '-')))
                    throw new InvalidDataException("Профиль содержит небезопасный ID версии.");
                string path = SafeCombine(root, Path.Combine(id, id + ".json"));
                if (!File.Exists(path)) throw new FileNotFoundException("Не найден JSON профиля версии: " + id, path);
                var meta = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                result.Add(meta);
                id = Get(meta, "inheritsFrom");
                if (result.Count > 12) throw new InvalidDataException("Слишком длинная цепочка наследования профиля.");
            }
            return result;
        }

        private static void AddArguments(List<string> target, List<object> source, Dictionary<string, string> values, bool jvm)
        {
            foreach (object item in source)
            {
                string value = item as string;
                if (value != null) { target.Add(Expand(value, values)); continue; }
                var obj = item as Dictionary<string, object>;
                if (obj == null || !Allowed(obj, true)) continue;
                object raw; if (!obj.TryGetValue("value", out raw)) continue;
                var one = raw as string; if (one != null) { target.Add(Expand(one, values)); continue; }
                var many = raw as IList; if (many != null) foreach (var part in many) if (part is string) target.Add(Expand((string)part, values));
            }
        }

        private static bool Allowed(Dictionary<string, object> item, bool evaluateFeatures)
        {
            var rules = List(item, "rules"); if (rules.Count == 0) return true;
            bool allowed = false;
            string osArch = Environment.Is64BitOperatingSystem ? "x86_64" : "x86";
            foreach (var raw in rules)
            {
                var rule = raw as Dictionary<string, object>; if (rule == null) continue;
                var os = Obj(rule, "os"); string name = Get(os, "name");
                bool match = string.IsNullOrEmpty(name) || string.Equals(name, "windows", StringComparison.OrdinalIgnoreCase);
                string arch = Get(os, "arch");
                if (match && !string.IsNullOrEmpty(arch))
                {
                    try { match = System.Text.RegularExpressions.Regex.IsMatch(osArch, arch); }
                    catch { match = false; }
                }
                string version = Get(os, "version");
                if (match && !string.IsNullOrEmpty(version))
                {
                    try { match = System.Text.RegularExpressions.Regex.IsMatch(Environment.OSVersion.Version.ToString(), version); }
                    catch { match = false; }
                }
                var features = Obj(rule, "features");
                if (match && evaluateFeatures && features != null)
                {
                    foreach (var feature in features)
                    {
                        if (!(feature.Value is bool) || (bool)feature.Value) { match = false; break; }
                    }
                }
                if (match) allowed = string.Equals(Get(rule, "action"), "allow", StringComparison.OrdinalIgnoreCase);
            }
            return allowed;
        }

        private static string NativeKey(Dictionary<string, object> lib)
        {
            var natives = Obj(lib, "natives"); string key = Get(natives, "windows");
            if (string.IsNullOrEmpty(key)) return "";
            object classifiers = Obj(Obj(lib, "downloads"), "classifiers");
            if (classifiers == null) return "";
            var dict = classifiers as Dictionary<string, object>;
            if (dict != null && dict.ContainsKey(key)) return key;
            string arch = Environment.Is64BitOperatingSystem ? "64" : "32";
            key = key.Replace("${arch}", arch);
            return dict != null && dict.ContainsKey(key) ? key : "";
        }

        private static void EnsureFile(string url, string path, string sha1, Action<string> report)
        {
            if (string.IsNullOrEmpty(url)) return;
            Uri downloadUri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out downloadUri) || downloadUri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("Разрешены только HTTPS-ссылки библиотек Minecraft.");
            if (!string.IsNullOrEmpty(sha1) && !System.Text.RegularExpressions.Regex.IsMatch(sha1, "^[0-9a-fA-F]{40}$"))
                throw new InvalidDataException("Некорректный SHA-1 библиотеки: " + Path.GetFileName(path));
            if (File.Exists(path) && (!string.IsNullOrEmpty(sha1) && Hash(path).Equals(sha1, StringComparison.OrdinalIgnoreCase))) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            report("Проверка библиотеки: " + Path.GetFileName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".potato-download";
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(downloadUri);
                request.UserAgent = "PotatoLauncher/0.60.0";
                request.AllowAutoRedirect = true;
                request.MaximumAutomaticRedirections = 5;
                request.Timeout = 120000;
                request.ReadWriteTimeout = 120000;
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.ResponseUri == null || response.ResponseUri.Scheme != Uri.UriSchemeHttps)
                        throw new WebException("Сервер библиотеки перенаправил загрузку на небезопасный HTTP-адрес.");
                    using (var input = response.GetResponseStream())
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[81920]; int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0) output.Write(buffer, 0, read);
                        output.Flush();
                    }
                }
                if (!string.IsNullOrEmpty(sha1) && !Hash(temporary).Equals(sha1, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-1 библиотеки не совпал: " + path);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) try { File.Delete(temporary); } catch { } }
        }

        private static void ExtractNativeJar(string jar, string destination, List<object> excludes)
        {
            const int maxEntries = 10000;
            const long maxEntryBytes = 64L * 1024L * 1024L;
            const long maxExpandedBytes = 256L * 1024L * 1024L;
            long expanded = 0;
            Directory.CreateDirectory(destination);
            using (var zip = ZipFile.OpenRead(jar))
            {
                if (zip.Entries.Count > maxEntries)
                    throw new InvalidDataException("Архив нативных библиотек содержит слишком много файлов.");
                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                    if (excludes.Any(x => entry.FullName.StartsWith(Convert.ToString(x), StringComparison.OrdinalIgnoreCase))) continue;
                    if (entry.Length < 0 || entry.Length > maxEntryBytes)
                        throw new InvalidDataException("Файл в архиве нативных библиотек превышает лимит 64 МБ.");
                    expanded += entry.Length;
                    if (expanded > maxExpandedBytes)
                        throw new InvalidDataException("Распакованный размер нативных библиотек превышает лимит 256 МБ.");
                    int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
                    if (unixType == 0xA000)
                        throw new InvalidDataException("Символические ссылки в архиве нативных библиотек запрещены.");
                    string name = Path.GetFileName(entry.FullName);
                    if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." ||
                        name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        throw new InvalidDataException("Архив нативных библиотек содержит недопустимое имя файла.");
                    string target = SafeCombine(destination, name);
                    entry.ExtractToFile(target, true);
                }
            }
        }
        private static string GetLegacyGameAssetsDirectory(string gameRoot, string assetsRoot, string assetIndex)
        {
            if (!string.IsNullOrWhiteSpace(assetIndex))
            {
                string indexPath = SafeCombine(Path.Combine(assetsRoot, "indexes"), assetIndex + ".json");
                if (File.Exists(indexPath))
                {
                    var index = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(indexPath));
                    if (IsTrue(index, "virtual"))
                        return SafeCombine(assetsRoot, Path.Combine("virtual", assetIndex));
                    if (IsTrue(index, "map_to_resources"))
                        return Path.Combine(gameRoot, "resources");
                }
            }
            return assetsRoot;
        }

        private static bool IsTrue(Dictionary<string, object> value, string key)
        {
            object raw;
            return value != null && value.TryGetValue(key, out raw) && raw is bool && (bool)raw;
        }

        private static string SafeCombine(string root, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
                throw new InvalidDataException("Метаданные содержат небезопасный путь библиотеки.");
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(Path.Combine(fullRoot, relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
            if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Путь библиотеки выходит за пределы папки игры.");
            return fullPath;
        }
        private static string MavenPath(string coordinate)
        {
            if (string.IsNullOrEmpty(coordinate)) return "";
            string[] p = coordinate.Split(':'); if (p.Length < 3) return "";
            string classifier = p.Length > 3 ? "-" + p[3] : "";
            return p[0].Replace('.', '/') + "/" + p[1] + "/" + p[2] + "/" + p[1] + "-" + p[2] + classifier + ".jar";
        }
        private static string Expand(string value, Dictionary<string, string> values) { foreach (var pair in values) value = value.Replace(pair.Key, pair.Value ?? ""); return value; }
        private static IEnumerable<string> SplitLegacy(string text) { return System.Text.RegularExpressions.Regex.Matches(text, "\\\"([^\\\"]*)\\\"|(\\S+)").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value); }
        private static string QuoteArg(string value) { if (value == null) return "\"\""; return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }
        private static string Hash(string path) { using (var sha = SHA1.Create()) using (var s = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant(); }
        private static Dictionary<string, object> Obj(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null; }
        private static string Get(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : ""; }
        private static List<object> List(Dictionary<string, object> d, string k) { object v; if (d == null || !d.TryGetValue(k, out v)) return new List<object>(); var a = v as IList; return a == null ? new List<object>() : a.Cast<object>().ToList(); }
    }
}
