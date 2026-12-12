using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PotatoLauncher.Services
{
    public sealed class InstallResult
    {
        public string VersionId { get; set; }
        public string VersionDirectory { get; set; }
        public string Message { get; set; }
    }

    public sealed class InstallProgress
    {
        public string Message { get; set; }
        public long BytesReceived { get; set; }
        public long TotalBytes { get; set; }
        public double BytesPerSecond { get; set; }
    }

    public static class LegacyInstallerService
    {
        private const string ManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        static LegacyInstallerService()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        public static InstallResult Install(string gameRoot, string versionId, Action<string> report)
        {
            return Install(gameRoot, versionId, report, CancellationToken.None, null);
        }

        public static InstallResult Install(string gameRoot, string versionId, Action<string> report,
            CancellationToken cancellationToken, Action<InstallProgress> progress)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(gameRoot)) throw new ArgumentException("Не указана папка игры.");
            if (string.IsNullOrWhiteSpace(versionId) || versionId.Length > 64 ||
                versionId.Any(c => !(char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-')))
                throw new ArgumentException("Некорректный идентификатор версии Minecraft.");
            Directory.CreateDirectory(gameRoot);
            string versionsRoot = Path.Combine(gameRoot, "versions");
            string versionDir = Path.Combine(versionsRoot, versionId);
            EnsureInside(gameRoot, versionDir);
            Directory.CreateDirectory(versionDir);
            string installMarker = Path.Combine(versionDir, "potato-install.json");
            report("Получение официального списка версий…");
            var manifest = GetCachedManifest(cancellationToken);
            ValidateManifest(manifest);
            var versions = GetList(manifest, "versions");
            var entry = versions.FirstOrDefault(v => GetString(v, "id") == versionId);
            if (entry == null) throw new InvalidOperationException("Версия " + versionId + " отсутствует в официальном историческом каталоге Mojang.");

            string jsonUrl = GetString(entry, "url");
            string metadataSha1 = GetString(entry, "sha1");
            if (!IsSha1(metadataSha1) || !IsOfficialMetadataUrl(jsonUrl))
                throw new InvalidDataException("Каталог Mojang содержит некорректную ссылку или SHA-1 метаданных версии.");
            string jsonPath = Path.Combine(versionDir, versionId + ".json");
            Download(jsonUrl, jsonPath, metadataSha1, report, "Загрузка метаданных…", cancellationToken, progress);
            var meta = ReadJson(jsonPath);
            ValidateVersionMetadata(meta, versionId);
            string clientPath = Path.Combine(versionDir, versionId + ".jar");
            var downloads = GetObject(meta, "downloads");
            var client = GetObject(downloads, "client");
            if (client == null) client = GetObject(GetObject(GetObject(meta, "mainJar"), "downloads"), "artifact");
            if (client == null) throw new InvalidOperationException("В метаданных версии нет клиентского JAR. Эта историческая сборка не поддерживается автоматической установкой.");
            Download(GetString(client, "url"), clientPath, GetString(client, "sha1"), report, "Загрузка Minecraft " + versionId + "…", cancellationToken, progress);

            string librariesRoot = Path.Combine(gameRoot, "libraries");
            string nativesRoot = Path.Combine(gameRoot, "versions", versionId, "natives");
            Directory.CreateDirectory(librariesRoot);
            Directory.CreateDirectory(nativesRoot);
            var classpath = new List<string> { clientPath };
            string arch = Environment.Is64BitOperatingSystem ? "64" : "32";
            foreach (var library in GetList(meta, "libraries"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!AllowedByRules(library)) continue;
                string artifactPath = null;
                var downloadsObj = GetObject(library, "downloads");
                var artifact = GetObject(downloadsObj, "artifact");
                if (artifact != null)
                {
                    string relative = GetString(artifact, "path");
                    artifactPath = SafeCombine(librariesRoot, relative);
                    Download(GetString(artifact, "url"), artifactPath, GetString(artifact, "sha1"), report, "Библиотека: " + Path.GetFileName(artifactPath), cancellationToken, progress);
                    classpath.Add(artifactPath);
                }

                var natives = GetObject(library, "natives");
                string nativeKey = natives == null ? null : GetString(natives, "windows");
                if (!string.IsNullOrEmpty(nativeKey))
                {
                    var classifiers = GetObject(downloadsObj, "classifiers");
                    string classifierName = nativeKey.Replace("${arch}", arch);
                    var native = GetObject(classifiers, classifierName);
                    if (native != null)
                    {
                        string nativePath = SafeCombine(librariesRoot, GetString(native, "path"));
                        Download(GetString(native, "url"), nativePath, GetString(native, "sha1"), report, "Нативная библиотека…", cancellationToken, progress);
                        ExtractNatives(nativePath, nativesRoot, cancellationToken);
                    }
                }
            }

            string assetIndexId = GetString(GetObject(meta, "assetIndex"), "id");
            string assetsRoot = Path.Combine(gameRoot, "assets");
            if (!string.IsNullOrEmpty(assetIndexId))
            {
                var assetIndex = GetObject(meta, "assetIndex");
                string indexPath = SafeCombine(Path.Combine(assetsRoot, "indexes"), assetIndexId + ".json");
                Download(GetString(assetIndex, "url"), indexPath, GetString(assetIndex, "sha1"), report, "Загрузка индекса ресурсов…", cancellationToken, progress);
                var index = ReadJson(indexPath);
                var objects = GetObject(index, "objects");
                if (objects != null)
                {
                    // Asset objects are independent; a small concurrency cap improves network-bound installs
                    // without creating excessive CPU, memory, or socket pressure on low-end PCs.
                    var uniqueAssets = objects.Cast<KeyValuePair<string, object>>()
                        .GroupBy(pair => GetString(pair.Value as Dictionary<string, object>, "hash"))
                        .Where(group => !string.IsNullOrEmpty(group.Key))
                        .Select(group => group.First());
                    Parallel.ForEach(uniqueAssets, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = cancellationToken }, pair =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var item = pair.Value as Dictionary<string, object>;
                        if (item == null) return;
                        string hash = GetString(item, "hash");
                        if (!IsSha1(hash)) throw new InvalidDataException("Индекс ресурсов содержит некорректный SHA-1: " + pair.Key);
                        string objectPath = Path.Combine(assetsRoot, "objects", hash.Substring(0, 2), hash);
                        Download("https://resources.download.minecraft.net/" + hash.Substring(0, 2) + "/" + hash, objectPath, hash, report, "Ресурс: " + pair.Key, cancellationToken, progress);
                    });

                    // Older Minecraft releases still read resources from legacy folders,
                    // although modern Mojang metadata stores every object in assets/objects.
                    bool virtualAssets = GetBoolean(index, "virtual");
                    bool mapToResources = GetBoolean(index, "map_to_resources");
                    if (virtualAssets || mapToResources)
                    {
                        foreach (var pair in objects.Cast<KeyValuePair<string, object>>())
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var item = pair.Value as Dictionary<string, object>;
                            if (item == null) continue;
                            string hash = GetString(item, "hash");
                            if (!IsSha1(hash))
                                throw new InvalidDataException("Индекс ресурсов содержит некорректный SHA-1: " + pair.Key);

                            string objectPath = Path.Combine(assetsRoot, "objects", hash.Substring(0, 2), hash);
                            if (!File.Exists(objectPath))
                                throw new FileNotFoundException("Не найден загруженный ресурс Minecraft: " + pair.Key, objectPath);

                            if (virtualAssets)
                                CopyLegacyAsset(objectPath, Path.Combine(assetsRoot, "virtual", assetIndexId), pair.Key, hash);
                            if (mapToResources)
                                CopyLegacyAsset(objectPath, Path.Combine(gameRoot, "resources"), pair.Key, hash);
                        }
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            string markerTemporary = installMarker + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(markerTemporary, Json.Serialize(new Dictionary<string, object>
            {
                { "installed", true }, { "version", versionId }, { "installedUtc", DateTime.UtcNow.ToString("o") }
            }), Encoding.UTF8);
            if (File.Exists(installMarker)) File.Replace(markerTemporary, installMarker, null);
            else File.Move(markerTemporary, installMarker);
            return new InstallResult { VersionId = versionId, VersionDirectory = versionDir, Message = "Клиент и доступные зависимости установлены." };
        }

        public static Process Launch(string gameRoot, string versionId, string javaPath, string username, string uuid, int memoryMb)
        {
            if (string.IsNullOrWhiteSpace(javaPath) || !File.Exists(javaPath)) throw new FileNotFoundException("Не найдена Java. Нажми «Найти Java».", javaPath);
            string versionDir = Path.Combine(gameRoot, "versions", versionId);
            string jsonPath = Path.Combine(versionDir, versionId + ".json");
            string jarPath = Path.Combine(versionDir, versionId + ".jar");
            if (!File.Exists(jsonPath) || !File.Exists(jarPath)) throw new InvalidOperationException("Сначала установи выбранную версию.");
            var meta = ReadJson(jsonPath);
            var cp = new List<string> { jarPath };
            foreach (var lib in GetList(meta, "libraries"))
            {
                if (!AllowedByRules(lib)) continue;
                var artifact = GetObject(GetObject(lib, "downloads"), "artifact");
                if (artifact == null) continue;
                string p = SafeCombine(Path.Combine(gameRoot, "libraries"), GetString(artifact, "path"));
                if (File.Exists(p)) cp.Add(p);
            }
            string nativesDir = Path.Combine(versionDir, "natives");
            string mainClass = GetString(meta, "mainClass");
            if (string.IsNullOrEmpty(mainClass)) throw new InvalidOperationException("В метаданных отсутствует mainClass.");

            var args = new StringBuilder();
            args.Append("-Xms256M -Xmx").Append(Math.Max(512, Math.Min(memoryMb, 1536))).Append("M ");
            args.Append("-Djava.library.path=").Append(Quote(nativesDir)).Append(' ');
            args.Append("-cp ").Append(Quote(string.Join(Path.PathSeparator.ToString(), cp))).Append(' ');
            args.Append(Quote(mainClass));
            string gameArgs = GetString(meta, "minecraftArguments");
            if (string.IsNullOrWhiteSpace(gameArgs) && GetObject(meta, "arguments") != null)
                throw new NotSupportedException("Эта версия использует современный формат аргументов Minecraft. Поддержка запуска таких версий и модлоадеров будет добавлена отдельно; импорт сборки уже выполнен.");
            if (!string.IsNullOrWhiteSpace(gameArgs))
            {
                string token = "0";
                string expanded = gameArgs.Replace("${auth_player_name}", username)
                    .Replace("${auth_uuid}", uuid).Replace("${auth_access_token}", token).Replace("${auth_session}", token)
                    .Replace("${user_type}", "legacy").Replace("${version_name}", versionId)
                    .Replace("${game_directory}", Quote(gameRoot)).Replace("${assets_root}", Quote(Path.Combine(gameRoot, "assets")))
                    .Replace("${assets_index_name}", GetString(GetObject(meta, "assetIndex"), "id"))
                    .Replace("${game_assets}", Quote(GetLegacyGameAssetsDirectory(gameRoot, meta)));
                args.Append(' ').Append(expanded);
            }
            else
            {
                args.Append(" --username ").Append(Quote(username))
                    .Append(" --version ").Append(Quote(versionId))
                    .Append(" --gameDir ").Append(Quote(gameRoot))
                    .Append(" --assetsDir ").Append(Quote(Path.Combine(gameRoot, "assets")))
                    .Append(" --uuid ").Append(Quote(uuid)).Append(" --accessToken 0 --userType legacy");
                string assetIndex = GetString(GetObject(meta, "assetIndex"), "id");
                if (!string.IsNullOrEmpty(assetIndex)) args.Append(" --assetIndex ").Append(Quote(assetIndex));
            }
            var start = new ProcessStartInfo
            {
                FileName = javaPath,
                Arguments = args.ToString(),
                WorkingDirectory = gameRoot,
                UseShellExecute = false,
                CreateNoWindow = false
            };
            return Process.Start(start);
        }

        private static string GetLegacyGameAssetsDirectory(string gameRoot, Dictionary<string, object> meta)
        {
            string assetIndexId = GetString(GetObject(meta, "assetIndex"), "id");
            if (!string.IsNullOrWhiteSpace(assetIndexId))
            {
                string indexPath = Path.Combine(gameRoot, "assets", "indexes", assetIndexId + ".json");
                if (File.Exists(indexPath))
                {
                    var index = ReadJson(indexPath);
                    if (GetBoolean(index, "virtual"))
                        return Path.Combine(gameRoot, "assets", "virtual", assetIndexId);
                    if (GetBoolean(index, "map_to_resources"))
                        return Path.Combine(gameRoot, "resources");
                }
            }
            return Path.Combine(gameRoot, "assets");
        }

        private static void CopyLegacyAsset(string source, string destinationRoot, string relativePath, string expectedHash)
        {
            string target = SafeCombine(destinationRoot, relativePath);
            string directory = Path.GetDirectoryName(target);
            if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(target) && Hash(target).Equals(expectedHash, StringComparison.OrdinalIgnoreCase)) return;
            File.Copy(source, target, true);
        }

        private static bool AllowedByRules(Dictionary<string, object> lib)
        {
            var rules = GetList(lib, "rules");
            if (rules.Count == 0) return true;
            bool allowed = false;
            string osArch = Environment.Is64BitOperatingSystem ? "x86_64" : "x86";
            foreach (var rule in rules)
            {
                var os = GetObject(rule, "os");
                string name = GetString(os, "name");
                bool matches = string.IsNullOrEmpty(name) || string.Equals(name, "windows", StringComparison.OrdinalIgnoreCase);
                string arch = GetString(os, "arch");
                if (matches && !string.IsNullOrEmpty(arch))
                {
                    try { matches = System.Text.RegularExpressions.Regex.IsMatch(osArch, arch); }
                    catch { matches = false; }
                }
                string version = GetString(os, "version");
                if (matches && !string.IsNullOrEmpty(version))
                {
                    try { matches = System.Text.RegularExpressions.Regex.IsMatch(Environment.OSVersion.Version.ToString(), version); }
                    catch { matches = false; }
                }
                var features = GetObject(rule, "features");
                if (matches && features != null)
                {
                    foreach (var feature in features)
                    {
                        if (!(feature.Value is bool) || (bool)feature.Value) { matches = false; break; }
                    }
                }
                if (matches) allowed = string.Equals(GetString(rule, "action"), "allow", StringComparison.OrdinalIgnoreCase);
            }
            return allowed;
        }

        private static void ExtractNatives(string zipPath, string destination, CancellationToken cancellationToken)
        {
            const int maxEntries = 10000;
            const long maxExpandedBytes = 256L * 1024L * 1024L;
            const long maxEntryBytes = 64L * 1024L * 1024L;
            long expandedBytes = 0;
            Directory.CreateDirectory(destination);
            string fullDestination = Path.GetFullPath(destination);

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                if (archive.Entries.Count > maxEntries)
                    throw new InvalidDataException("Архив нативных библиотек содержит слишком много файлов.");

                foreach (var entry in archive.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase) ||
                        entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;

                    if (entry.Length < 0 || entry.Length > maxEntryBytes)
                        throw new InvalidDataException("Файл в архиве нативных библиотек превышает допустимый размер.");

                    expandedBytes += entry.Length;
                    if (expandedBytes > maxExpandedBytes)
                        throw new InvalidDataException("Распакованный размер нативных библиотек превышает лимит 256 МБ.");

                    // Native jars are flattened intentionally, but reject dot names and links explicitly.
                    int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
                    if (unixType == 0xA000)
                        throw new InvalidDataException("Символические ссылки в архиве нативных библиотек запрещены.");

                    string name = Path.GetFileName(entry.FullName);
                    if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." ||
                        name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        throw new InvalidDataException("Архив нативных библиотек содержит недопустимое имя файла.");

                    string target = SafeCombine(fullDestination, name);
                    entry.ExtractToFile(target, true);
                }
            }
        }

        private static void Download(string url, string path, string sha1, Action<string> report, string message,
            CancellationToken cancellationToken, Action<InstallProgress> progress)
        {
            Uri downloadUri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out downloadUri) || downloadUri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("Разрешены только HTTPS-ссылки загрузки Minecraft.");
            if (!string.IsNullOrEmpty(sha1) && !IsSha1(sha1))
                throw new InvalidDataException("Метаданные содержат некорректную контрольную сумму SHA-1 для " + Path.GetFileName(path) + ".");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (File.Exists(path) && !string.IsNullOrEmpty(sha1) && Hash(path).Equals(sha1, StringComparison.OrdinalIgnoreCase)) return;
            cancellationToken.ThrowIfCancellationRequested();
            report(message);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".potato-download";
            try
            {
                Exception lastError = null;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (File.Exists(temporary)) File.Delete(temporary);
                        DownloadHttpsToFile(downloadUri, temporary, cancellationToken, message, progress);
                        if (!string.IsNullOrEmpty(sha1) && !Hash(temporary).Equals(sha1, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Проверка SHA-1 не пройдена: " + Path.GetFileName(path));
                        lastError = null;
                        break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (InvalidDataException) { throw; }
                    catch (WebException ex)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        lastError = ex;
                        var response = ex.Response as HttpWebResponse;
                        int status = response == null ? 0 : (int)response.StatusCode;
                        if (status != 0 && status != 408 && status != 429 && status < 500) throw;
                    }
                    catch (IOException ex) { cancellationToken.ThrowIfCancellationRequested(); lastError = ex; }
                    if (attempt < 2)
                    {
                        cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(1 << attempt));
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }
                if (lastError != null) throw new IOException("Не удалось загрузить файл после трёх попыток: " + Path.GetFileName(path), lastError);
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) try { File.Delete(temporary); } catch { }
            }
        }

        private static Dictionary<string, object> GetCachedManifest(CancellationToken cancellationToken)
        {
            string cacheDirectory = Path.Combine(AppPaths.Root, "cache");
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(cacheDirectory);
            string cachePath = Path.Combine(cacheDirectory, "version_manifest_v2.json");
            if (File.Exists(cachePath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath) < TimeSpan.FromHours(6))
            {
                try
                {
                    var cached = ReadJson(cachePath);
                    ValidateManifest(cached);
                    return cached;
                }
                catch { try { File.Delete(cachePath); } catch { } }
            }
            Uri uri;
            if (!Uri.TryCreate(ManifestUrl, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("Недопустимый адрес каталога версий.");
            string temporary = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                DownloadWithRetry(uri, temporary, cancellationToken, "Каталог версий Minecraft");
                var parsed = ReadJson(temporary);
                ValidateManifest(parsed);
                if (File.Exists(cachePath)) File.Replace(temporary, cachePath, null);
                else File.Move(temporary, cachePath);
                return parsed;
            }
            finally { if (File.Exists(temporary)) try { File.Delete(temporary); } catch { } }
        }

        private static void DownloadWithRetry(Uri uri, string destination, CancellationToken cancellationToken, string message)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (File.Exists(destination)) File.Delete(destination);
                    DownloadHttpsToFile(uri, destination, cancellationToken, message, null);
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (WebException ex)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    last = ex;
                    var response = ex.Response as HttpWebResponse;
                    int status = response == null ? 0 : (int)response.StatusCode;
                    if (status != 0 && status != 408 && status != 429 && status < 500) throw;
                }
                catch (IOException ex) { cancellationToken.ThrowIfCancellationRequested(); last = ex; }
                if (attempt < 2)
                {
                    cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(1 << attempt));
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            throw new IOException("Не удалось загрузить каталог Mojang после трёх попыток.", last);
        }

        private static void ValidateManifest(Dictionary<string, object> manifest)
        {
            if (manifest == null || GetObject(manifest, "latest") == null)
                throw new InvalidDataException("Ответ Mojang не является корректным version manifest v2.");
            var versions = GetList(manifest, "versions");
            if (versions.Count < 1) throw new InvalidDataException("Каталог Mojang не содержит версий Minecraft.");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var version in versions)
            {
                string id = GetString(version, "id");
                string url = GetString(version, "url");
                string sha1 = GetString(version, "sha1");
                if (string.IsNullOrWhiteSpace(id) || id.Length > 64 ||
                    id.Any(ch => !(char.IsLetterOrDigit(ch) || ch == '.' || ch == '_' || ch == '-')) || !ids.Add(id))
                    throw new InvalidDataException("Каталог Mojang содержит пустой, повторяющийся или небезопасный ID версии.");
                if (!IsOfficialMetadataUrl(url) || !IsSha1(sha1))
                    throw new InvalidDataException("Каталог Mojang содержит недопустимый URL или SHA-1 для версии " + id + ".");
            }
        }

        private static void ValidateVersionMetadata(Dictionary<string, object> meta, string expectedId)
        {
            if (meta == null || !string.Equals(GetString(meta, "id"), expectedId, StringComparison.Ordinal))
                throw new InvalidDataException("JSON метаданных не соответствует выбранному ID версии.");
            var client = GetObject(GetObject(meta, "downloads"), "client");
            if (client == null) client = GetObject(GetObject(GetObject(meta, "mainJar"), "downloads"), "artifact");
            if (client == null || !IsHttpsUrl(GetString(client, "url")) || !IsSha1(GetString(client, "sha1")))
                throw new InvalidDataException("Метаданные версии не содержат корректный HTTPS-клиент и SHA-1.");
            var assetIndex = GetObject(meta, "assetIndex");
            if (assetIndex != null)
            {
                string assetId = GetString(assetIndex, "id");
                if (string.IsNullOrWhiteSpace(assetId) || assetId.Length > 64 ||
                    assetId.Any(ch => !(char.IsLetterOrDigit(ch) || ch == '.' || ch == '_' || ch == '-')) ||
                    !IsHttpsUrl(GetString(assetIndex, "url")) || !IsSha1(GetString(assetIndex, "sha1")))
                    throw new InvalidDataException("Метаданные версии содержат некорректный индекс ресурсов.");
            }
        }

        private static bool IsHttpsUrl(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps;
        }

        private static bool IsOfficialMetadataUrl(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
            return string.Equals(uri.Host, "piston-meta.mojang.com", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(uri.Host, "launchermeta.mojang.com", StringComparison.OrdinalIgnoreCase);
        }

        private static void DownloadHttpsToFile(Uri uri, string destination, CancellationToken cancellationToken,
            string message, Action<InstallProgress> progress)
        {
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.UserAgent = "PotatoLauncher/0.60.0";
            request.AllowAutoRedirect = true;
            request.MaximumAutomaticRedirections = 5;
            request.Timeout = 120000;
            request.ReadWriteTimeout = 120000;
            using (cancellationToken.Register(() => { try { request.Abort(); } catch { } }))
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                if (response.ResponseUri == null || response.ResponseUri.Scheme != Uri.UriSchemeHttps)
                    throw new WebException("Сервер перенаправил загрузку на небезопасный HTTP-адрес.");
                using (var input = response.GetResponseStream())
                using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] buffer = new byte[81920];
                    int read;
                    long received = 0;
                    long total = response.ContentLength;
                    var stopwatch = Stopwatch.StartNew();
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, read);
                        received += read;
                        if (progress != null && !string.IsNullOrEmpty(message))
                            progress(new InstallProgress { Message = message, BytesReceived = received, TotalBytes = total,
                                BytesPerSecond = stopwatch.Elapsed.TotalSeconds > 0 ? received / stopwatch.Elapsed.TotalSeconds : 0 });
                    }
                    output.Flush();
                }
            }
        }

        private static string SafeCombine(string root, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
                throw new InvalidDataException("Метаданные содержат недопустимый относительный путь.");
            string normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(Path.Combine(fullRoot, normalized));
            if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Путь из метаданных выходит за пределы каталога игры.");
            return fullPath;
        }

        private static void EnsureInside(string root, string path)
        {
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullPath = Path.GetFullPath(path);
            if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Путь установки выходит за пределы папки игры.");
        }

        private static bool IsSha1(string value)
        {
            return !string.IsNullOrEmpty(value) && value.Length == 40 &&
                value.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));
        }

        private static string Hash(string path)
        {
            using (var sha = SHA1.Create())
            using (var stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        private static Dictionary<string, object> GetJson(string url)
        {
            using (var client = new WebClient())
            {
                client.Headers[HttpRequestHeader.UserAgent] = "PotatoLauncher/0.60.0";
                return Json.Deserialize<Dictionary<string, object>>(client.DownloadString(url));
            }
        }
        private static Dictionary<string, object> ReadJson(string path) { return Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path)); }
        private static Dictionary<string, object> GetObject(Dictionary<string, object> d, string key) { object v; return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null; }
        private static List<Dictionary<string, object>> GetList(Dictionary<string, object> d, string key)
        {
            object value; var result = new List<Dictionary<string, object>>();
            if (d == null || !d.TryGetValue(key, out value)) return result;
            var list = value as System.Collections.ArrayList;
            if (list == null) return result;
            foreach (var item in list) { var obj = item as Dictionary<string, object>; if (obj != null) result.Add(obj); }
            return result;
        }
        private static bool GetBoolean(Dictionary<string, object> d, string key)
        {
            object value;
            return d != null && d.TryGetValue(key, out value) && value is bool && (bool)value;
        }
        private static string GetString(Dictionary<string, object> d, string key)
        {
            object value; return d != null && d.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : "";
        }
        private static string Quote(string value) { return "\"" + (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""; }
    }
}
