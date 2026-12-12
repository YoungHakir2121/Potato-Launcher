using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace PotatoLauncher.Services
{
    public sealed class ModpackImportResult
    {
        public string InstanceName { get; set; }
        public string InstanceDirectory { get; set; }
        public string MinecraftVersion { get; set; }
        public string Loader { get; set; }
        public string LoaderVersion { get; set; }
        public int DownloadedFiles { get; set; }
        public int CopiedOverrides { get; set; }
        public string Message { get; set; }
    }

    /// <summary>Imports Modrinth .mrpack and CurseForge export ZIPs into isolated portable instances.</summary>
    public static class ModpackImportService
    {
        private const int MaxArchiveEntries = 50000;
        private const long MaxExpandedArchiveBytes = 2L * 1024 * 1024 * 1024;
        private const long MaxSingleEntryBytes = 512L * 1024 * 1024;
        private const long MaxManifestBytes = 16L * 1024 * 1024;

        public static ModpackImportResult Import(string archivePath, string instancesRoot, string instanceName, Action<string> report)
        {
            if (!File.Exists(archivePath)) throw new FileNotFoundException("Архив сборки не найден.", archivePath);
            instanceName = Sanitize(instanceName);
            if (instanceName.Length == 0) throw new InvalidOperationException("Не удалось определить название сборки.");
            string destination = Path.Combine(instancesRoot, instanceName);
            if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
                throw new IOException("Сборка с таким именем уже существует: " + destination);
            Directory.CreateDirectory(destination);

            try
            {
                using (var zip = ZipFile.OpenRead(archivePath))
                {
                    ValidateArchive(zip);
                    var mrpackEntry = zip.GetEntry("modrinth.index.json");
                    var curseEntry = zip.GetEntry("manifest.json");
                    if (mrpackEntry != null) return ImportModrinth(zip, mrpackEntry, destination, instanceName, report);
                    if (curseEntry != null) return ImportCurseForge(zip, curseEntry, destination, instanceName, report);
                    throw new InvalidDataException("Неизвестный формат сборки. Поддерживаются Modrinth .mrpack и CurseForge export .zip.");
                }
            }
            catch
            {
                try { if (Directory.Exists(destination)) Directory.Delete(destination, true); } catch { }
                throw;
            }
        }

        private static ModpackImportResult ImportModrinth(ZipArchive zip, ZipArchiveEntry indexEntry, string dest, string name, Action<string> report)
        {
            var serializer = new JavaScriptSerializer();
            Dictionary<string, object> index;
            using (var reader = new StreamReader(indexEntry.Open(), Encoding.UTF8))
                index = serializer.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
            var dependencies = GetObject(index, "dependencies");
            string mc = GetString(dependencies, "minecraft");
            if (string.IsNullOrWhiteSpace(mc)) throw new InvalidDataException("В modrinth.index.json не указана версия Minecraft.");
            string loaderKey = dependencies.Keys.FirstOrDefault(k => k == "fabric-loader" || k == "forge" || k == "quilt-loader" || k == "neoforge");
            string loader = string.IsNullOrEmpty(loaderKey) ? "vanilla" : loaderKey.Replace("-loader", "");
            string loaderVersion = string.IsNullOrEmpty(loaderKey) ? "" : GetString(dependencies, loaderKey);
            int downloaded = 0;
            foreach (var file in GetList(index, "files"))
            {
                var fileObject = file as Dictionary<string, object>;
                if (fileObject == null) continue;
                string path = GetString(fileObject, "path");
                if (string.IsNullOrWhiteSpace(path)) continue;
                var env = GetObject(fileObject, "env");
                if (env != null && string.Equals(GetString(env, "client"), "unsupported", StringComparison.OrdinalIgnoreCase)) continue;
                var downloads = GetList(fileObject, "downloads");
                if (downloads.Count == 0) continue;
                string url = Convert.ToString(downloads[0]);
                string target = SafeTarget(dest, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                var hashes = GetObject(fileObject, "hashes");
                string sha1 = GetString(hashes, "sha1");
                string sha512 = GetString(hashes, "sha512");
                if (string.IsNullOrEmpty(sha1) && string.IsNullOrEmpty(sha512))
                    throw new InvalidDataException("Файл сборки не содержит SHA-1/SHA-512: " + path);
                Uri downloadUri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out downloadUri) || downloadUri.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidDataException("Разрешены только HTTPS-ссылки модпака: " + path);
                bool validExisting = File.Exists(target) &&
                    (!string.IsNullOrEmpty(sha1) ? Hash(target, false).Equals(sha1, StringComparison.OrdinalIgnoreCase) :
                    Hash(target, true).Equals(sha512, StringComparison.OrdinalIgnoreCase));
                if (!validExisting)
                {
                    report("Загрузка и проверка файла сборки: " + Path.GetFileName(path));
                    string temporary = target + ".potato-download";
                    try
                    {
                        if (File.Exists(temporary)) File.Delete(temporary);
                        using (var wc = new WebClient()) { wc.Headers[HttpRequestHeader.UserAgent] = "PotatoLauncher/0.61.0"; wc.DownloadFile(downloadUri, temporary); }
                        bool valid = !string.IsNullOrEmpty(sha1)
                            ? Hash(temporary, false).Equals(sha1, StringComparison.OrdinalIgnoreCase)
                            : Hash(temporary, true).Equals(sha512, StringComparison.OrdinalIgnoreCase);
                        if (!valid) throw new InvalidDataException("Хэш файла сборки не совпал: " + path);
                        if (File.Exists(target)) File.Replace(temporary, target, null);
                        else File.Move(temporary, target);
                    }
                    finally { if (File.Exists(temporary)) try { File.Delete(temporary); } catch { } }
                }
                downloaded++;
            }
            int overrides = ExtractPrefix(zip, "overrides/", dest);
            overrides += ExtractPrefix(zip, "client-overrides/", dest);
            WriteInstanceInfo(dest, name, mc, loader, loaderVersion);
            return new ModpackImportResult { InstanceName = name, InstanceDirectory = dest, MinecraftVersion = mc, Loader = loader, LoaderVersion = loaderVersion, DownloadedFiles = downloaded, CopiedOverrides = overrides,
                Message = "Импорт Modrinth завершён. Файлов загружено: " + downloaded + "; файлов overrides: " + overrides + ". Загрузчик: " + loader + (string.IsNullOrEmpty(loaderVersion) ? "" : " " + loaderVersion) + "." };
        }

        private static ModpackImportResult ImportCurseForge(ZipArchive zip, ZipArchiveEntry manifestEntry, string dest, string name, Action<string> report)
        {
            var serializer = new JavaScriptSerializer();
            Dictionary<string, object> manifest;
            using (var reader = new StreamReader(manifestEntry.Open(), Encoding.UTF8))
                manifest = serializer.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
            var minecraft = GetObject(manifest, "minecraft");
            string mc = GetString(minecraft, "version");
            if (string.IsNullOrWhiteSpace(mc)) throw new InvalidDataException("В manifest.json не указана версия Minecraft.");
            string loader = "vanilla";
            string loaderVersion = "";
            foreach (var item in GetList(minecraft, "modLoaders"))
            {
                string id = GetString(item as Dictionary<string, object>, "id");
                if (!string.IsNullOrEmpty(id))
                {
                    int split = id.IndexOf('-');
                    loader = split > 0 ? id.Substring(0, split) : id;
                    loaderVersion = split > 0 ? id.Substring(split + 1) : "";
                    break;
                }
            }
            int overrides = ExtractPrefix(zip, "overrides/", dest);
            File.WriteAllText(Path.Combine(dest, "curseforge-manifest.json"), new JavaScriptSerializer().Serialize(manifest), Encoding.UTF8);
            WriteInstanceInfo(dest, name, mc, loader, loaderVersion);
            int listedMods = GetList(manifest, "files").Count;
            return new ModpackImportResult { InstanceName = name, InstanceDirectory = dest, MinecraftVersion = mc, Loader = loader, LoaderVersion = loaderVersion, DownloadedFiles = 0, CopiedOverrides = overrides,
                Message = "Импорт CurseForge завершён: overrides скопированы (" + overrides + " файлов). В manifest перечислено " + listedMods + " модов. Список сохранён; загрузка файлов CurseForge требует API-ключ и пока не выполняется." };
        }

        private static void ValidateArchive(ZipArchive zip)
        {
            if (zip.Entries.Count > MaxArchiveEntries)
                throw new InvalidDataException("В архиве слишком много файлов (лимит 50 000).");
            long total = 0;
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (entry.Length > MaxSingleEntryBytes)
                    throw new InvalidDataException("Файл в архиве превышает лимит 512 МБ: " + entry.FullName);
                if (entry.FullName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                    entry.FullName.Equals("modrinth.index.json", StringComparison.OrdinalIgnoreCase))
                {
                    if (entry.Length > MaxManifestBytes)
                        throw new InvalidDataException("Манифест модпака превышает лимит 16 МБ.");
                }
                if (entry.Length > MaxExpandedArchiveBytes - total)
                    throw new InvalidDataException("Распакованный архив превышает лимит 2 ГБ.");
                total += entry.Length;
            }
        }

        private static int ExtractPrefix(ZipArchive zip, string prefix, string dest)
        {
            int count = 0;
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || entry.FullName.EndsWith("/")) continue;
                string relative = entry.FullName.Substring(prefix.Length);
                if (relative.Length == 0) continue;
                string target = SafeTarget(dest, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                entry.ExtractToFile(target, true);
                count++;
            }
            return count;
        }

        private static string SafeTarget(string root, string relative)
        {
            relative = relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(relative)) throw new InvalidDataException("Путь в архиве недопустим.");
            string fullRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(Path.Combine(root, relative));
            if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Обнаружен небезопасный путь в архиве: " + relative);
            return full;
        }

        private static void WriteInstanceInfo(string dest, string name, string mc, string loader, string loaderVersion)
        {
            string json = new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "name", name }, { "minecraftVersion", mc }, { "loader", loader }, { "loaderVersion", loaderVersion }, { "createdUtc", DateTime.UtcNow.ToString("o") } });
            File.WriteAllText(Path.Combine(dest, "potato-instance.json"), json, Encoding.UTF8);
        }
        private static string Sanitize(string value)
        {
            value = value ?? "";
            foreach (char c in Path.GetInvalidFileNameChars()) value = value.Replace(c, '_');
            return value.Trim().Trim('.');
        }
        private static string Hash(string path, bool sha512)
        {
            using (var algorithm = sha512 ? (HashAlgorithm)SHA512.Create() : SHA1.Create())
            using (var stream = File.OpenRead(path))
                return BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        private static Dictionary<string, object> GetObject(Dictionary<string, object> d, string key) { object v; return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null; }
        private static string GetString(Dictionary<string, object> d, string key) { object v; return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : ""; }
        private static List<object> GetList(Dictionary<string, object> d, string key) { object v; if (d == null || !d.TryGetValue(key, out v)) return new List<object>(); var list = v as System.Collections.IList; return list == null ? new List<object>() : list.Cast<object>().ToList(); }
    }
}
