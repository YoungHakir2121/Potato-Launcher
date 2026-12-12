using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;

namespace PotatoLauncher.Services
{
    public static class ForgeInstallerService
    {
        public static string InstallClient(string javaPath, string gameDirectory, string minecraftVersion, string forgeVersion, Action<string> report)
        {
            if (string.IsNullOrWhiteSpace(javaPath) || !File.Exists(javaPath)) throw new FileNotFoundException("Java не найдена.", javaPath);\n            if (string.IsNullOrWhiteSpace(gameDirectory)) throw new ArgumentException("Не указана папка экземпляра.");
            if (!IsSafeVersion(minecraftVersion) || !IsSafeVersion(forgeVersion)) throw new ArgumentException("Некорректная версия Minecraft или Forge.");
            Directory.CreateDirectory(gameDirectory);
            string fullVersion = minecraftVersion + "-" + forgeVersion;
            string installerDir = Path.Combine(AppPaths.RuntimeDirectory, "installers");
            Directory.CreateDirectory(installerDir);
            string installer = Path.Combine(installerDir, "forge-" + fullVersion + "-installer.jar");
            string url = "https://maven.minecraftforge.net/net/minecraftforge/forge/" + Uri.EscapeDataString(fullVersion) + "/forge-" + Uri.EscapeDataString(fullVersion) + "-installer.jar";
            if (!File.Exists(installer) || new FileInfo(installer).Length < 10000)
            {
                report("Загрузка официального Forge Installer " + fullVersion + "...");
                NetworkDownloadService.DownloadInstaller(url, installer, 10000);
            }
            report("Установка Forge " + fullVersion + " в выбранный экземпляр...");
            var start = new ProcessStartInfo
            {
                FileName = javaPath,
                Arguments = "-jar \"" + installer + "\" --installClient \"" + gameDirectory + "\"",
                WorkingDirectory = gameDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            var output = new StringBuilder();
            using (var process = new Process { StartInfo = start })
            {
                process.OutputDataReceived += (s, e) => { if (e.Data != null) { lock (output) output.AppendLine(e.Data); report(e.Data); } };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) { lock (output) output.AppendLine(e.Data); report(e.Data); } };
                process.Start(); process.BeginOutputReadLine(); process.BeginErrorReadLine();
                if (!process.WaitForExit(900000)) { try { process.Kill(); } catch { } throw new TimeoutException("Forge Installer не завершился за 15 минут."); }
                process.WaitForExit();
                if (process.ExitCode != 0) throw new InvalidOperationException("Forge Installer завершился с кодом " + process.ExitCode + ".\n" + output);
            }
            string versions = Path.Combine(gameDirectory, "versions");
            string expected = Path.Combine(versions, fullVersion, fullVersion + ".json");
            if (!File.Exists(expected))
            {
                bool found = false;
                if (Directory.Exists(versions))
                    foreach (string dir in Directory.GetDirectories(versions, "*forge*"))
                        if (File.Exists(Path.Combine(dir, Path.GetFileName(dir) + ".json"))) { expected = Path.Combine(dir, Path.GetFileName(dir) + ".json"); found = true; break; }
                if (!found && !File.Exists(expected)) throw new InvalidDataException("Forge Installer завершился, но профиль Forge не найден.\n" + output);
            }
            return Path.GetFileName(Path.GetDirectoryName(expected));
        }
        private static bool IsSafeVersion(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 64) return false;
            foreach (char c in value) if (!(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' || c == '+')) return false;
            return true;
        }
    }
}
