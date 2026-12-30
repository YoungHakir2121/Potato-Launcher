using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace PotatoLauncher.Services
{
    public sealed class LoaderInstallResult
    {
        public string LoaderVersion { get; set; }
        public string InstallerVersion { get; set; }
        public string VersionId { get; set; }
        public string Message { get; set; }
    }

    /// <summary>Installs Fabric Loader into one isolated game directory using Fabric's official CLI installer.</summary>
    public static class FabricInstallerService
    {
        private const string MetaBase = "https://meta.fabricmc.net/v2/";

        public static LoaderInstallResult InstallClient(string javaPath, string gameDirectory, string minecraftVersion, string requestedLoaderVersion, Action<string> report)
        {
            if (string.IsNullOrWhiteSpace(javaPath) || !File.Exists(javaPath)) throw new FileNotFoundException("Java не найдена.", javaPath);
            if (string.IsNullOrWhiteSpace(gameDirectory)) throw new ArgumentException("Не указана папка экземпляра.");
            if (!IsSafeVersion(minecraftVersion)) throw new ArgumentException("Некорректная версия Minecraft.");
            Directory.CreateDirectory(gameDirectory);
            string loaderVersion = requestedLoaderVersion;
            if (string.IsNullOrWhiteSpace(loaderVersion)) loaderVersion = GetLatestLoader(minecraftVersion);
            if (!IsSafeVersion(loaderVersion)) throw new InvalidDataException("Fabric вернул некорректную версию Loader.");
            string installerVersion = GetLatestInstaller();
            if (!IsSafeVersion(installerVersion)) throw new InvalidDataException("Fabric вернул некорректную версию установщика.");
            string installerDirectory = Path.Combine(AppPaths.RuntimeDirectory, "installers");
            Directory.CreateDirectory(installerDirectory);
            string installerPath = Path.Combine(installerDirectory, "fabric-installer-" + installerVersion + ".jar");
            if (!File.Exists(installerPath) || new FileInfo(installerPath).Length < 10000) report("Загрузка официального Fabric Installer " + installerVersion + "...");
            string installerUrl = "https://maven.fabricmc.net/net/fabricmc/fabric-installer/" + installerVersion + "/fabric-installer-" + installerVersion + ".jar";
            NetworkDownloadService.DownloadInstaller(installerUrl, installerPath, 10000);
            report("Установка Fabric Loader " + loaderVersion + " для Minecraft " + minecraftVersion + "...");
            var start = new ProcessStartInfo
            {
                FileName = javaPath,
                Arguments = "-jar " + ProcessArgumentEscaping.Quote(installerPath) + " client -dir " + ProcessArgumentEscaping.Quote(gameDirectory) + " -mcversion " + ProcessArgumentEscaping.Quote(minecraftVersion) + " -loader " + ProcessArgumentEscaping.Quote(loaderVersion) + " -noprofile",
                WorkingDirectory = gameDirectory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            using (var process = new Process { StartInfo = start })
            {
                var output = new StringBuilder();
                process.OutputDataReceived += (s, e) => { if (e.Data != null) { lock (output) output.AppendLine(e.Data); report(e.Data); } };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) { lock (output) output.AppendLine(e.Data); report(e.Data); } };
                process.Start(); process.BeginOutputReadLine(); process.BeginErrorReadLine();
                if (!process.WaitForExit(600000)) { try { process.Kill(); } catch { } throw new TimeoutException("Fabric Installer не завершился за 10 минут."); }
                process.WaitForExit();
                if (process.ExitCode != 0) throw new InvalidOperationException("Fabric Installer завершился с кодом " + process.ExitCode + ".\n" + output.ToString());
            }
            string versionId = "fabric-loader-" + loaderVersion + "-" + minecraftVersion;
            string profile = Path.Combine(gameDirectory, "versions", versionId, versionId + ".json");
            if (!File.Exists(profile))
            {
                // Fabric installer naming can vary; locate the generated profile by its parent directory.
                string versions = Path.Combine(gameDirectory, "versions");
                if (Directory.Exists(versions))
                {
                    foreach (string dir in Directory.GetDirectories(versions, "fabric-loader-*"))
                    {
                        string candidate = Path.Combine(dir, Path.GetFileName(dir) + ".json");
                        if (File.Exists(candidate) && Path.GetFileName(dir).IndexOf(minecraftVersion, StringComparison.OrdinalIgnoreCase) >= 0) { versionId = Path.GetFileName(dir); profile = candidate; break; }
                    }
                }
            }
            if (!File.Exists(profile)) throw new InvalidDataException("Fabric сообщил об успехе, но профиль версии не найден. Проверь папку versions.");
            return new LoaderInstallResult { LoaderVersion = loaderVersion, InstallerVersion = installerVersion, VersionId = versionId, Message = "Fabric Loader установлен в экземпляр. Профиль: " + versionId };
        }

        private static string GetLatestLoader(string mc)
        {
            string json = DownloadText(MetaBase + "versions/loader/" + Uri.EscapeDataString(mc));
            var list = new JavaScriptSerializer().DeserializeObject(json) as System.Collections.IList;
            if (list == null || list.Count == 0) throw new InvalidOperationException("Fabric не публикует Loader для Minecraft " + mc + ".");
            foreach (var entry in list)
            {
                var obj = entry as Dictionary<string, object>; var loader = obj == null ? null : obj["loader"] as Dictionary<string, object>;
                if (loader != null && Convert.ToBoolean(loader.ContainsKey("stable") ? loader["stable"] : false)) return Convert.ToString(loader["version"]);
            }
            var first = list[0] as Dictionary<string, object>; return Convert.ToString(((Dictionary<string, object>)first["loader"])["version"]);
        }

        private static string GetLatestInstaller()
        {
            string json = DownloadText(MetaBase + "versions/installer");
            var list = new JavaScriptSerializer().DeserializeObject(json) as System.Collections.IList;
            if (list == null || list.Count == 0) throw new InvalidOperationException("Не удалось получить версии Fabric Installer.");
            foreach (var item in list)
            {
                var obj = item as Dictionary<string, object>; if (obj != null && Convert.ToBoolean(obj.ContainsKey("stable") ? obj["stable"] : false)) return Convert.ToString(obj["version"]);
            }
            return Convert.ToString(((Dictionary<string, object>)list[0])["version"]);
        }

        private static string DownloadText(string url)
        {
            return NetworkDownloadService.DownloadText(url);
        }
        private static bool IsSafeVersion(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 64) return false;
            foreach (char c in value) if (!(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' || c == '+')) return false;
            return true;
        }
        private static string Quote(string value) { return "\"" + (value ?? "").Replace("\"", "\\\"") + "\""; }
    }
}
