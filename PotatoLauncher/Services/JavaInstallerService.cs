using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;

namespace PotatoLauncher.Services
{
    public static class JavaInstallerService
    {
        public static string InstallJava8(Action<string> report) { return InstallJava(8, report); }

        public static string InstallJava(int major, Action<string> report)
        {
            if (major != 8 && major != 17 && major != 21 && major != 25) throw new ArgumentOutOfRangeException("major", "Поддерживаются Java 8, 17, 21 и 25.");
            if (major >= 17 && !Environment.Is64BitOperatingSystem)
                throw new PlatformNotSupportedException("Java 17/21/25 для этой сборки Adoptium требует 64-битную Windows. На 32-битной Windows доступна Java 8.");
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string architecture = Environment.Is64BitOperatingSystem ? "x64" : "x86";
            string packageType = major == 8 ? "jre" : "jdk"; // Temurin 17/21/25 distributions are provided as JDKs.
            string url = "https://api.adoptium.net/v3/binary/latest/" + major + "/ga/windows/" + architecture + "/" + packageType + "/hotspot/normal/eclipse";
            string root = Path.Combine(AppPaths.RuntimeDirectory, "java" + major);
            string temp = Path.Combine(Path.GetTempPath(), "potato-java-" + major + "-" + Guid.NewGuid().ToString("N") + ".zip");
            Directory.CreateDirectory(root);
            try
            {
                report?.Invoke("Скачивание Java " + major + " " + architecture + " с Eclipse Adoptium…");
                using (var client = new WebClient())
                {
                    client.Headers[HttpRequestHeader.UserAgent] = "PotatoLauncher/0.61.0";
                    client.DownloadFile(url, temp);
                }
                report?.Invoke("Распаковка Java " + major + "…");
                string staging = root + ".new";
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                Directory.CreateDirectory(staging);
                ExtractSafe(temp, staging);
                string java = Directory.GetFiles(staging, "java.exe", SearchOption.AllDirectories)
                    .FirstOrDefault(p => p.IndexOf(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) >= 0);
                if (string.IsNullOrEmpty(java))
                    throw new InvalidDataException("В архиве Java не найден bin\\java.exe.");

                // Keep the previous runtime until the replacement has been extracted and validated.
                string backup = root + ".old";
                if (Directory.Exists(backup)) Directory.Delete(backup, true);
                bool movedOld = false;
                try
                {
                    if (Directory.Exists(root))
                    {
                        Directory.Move(root, backup);
                        movedOld = true;
                    }
                    Directory.Move(staging, root);
                    string installedJava = Directory.GetFiles(root, "java.exe", SearchOption.AllDirectories)
                        .FirstOrDefault(p => p.IndexOf(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (string.IsNullOrEmpty(installedJava))
                        throw new InvalidDataException("После установки не найден bin\\java.exe.");
                    try { if (Directory.Exists(backup)) Directory.Delete(backup, true); } catch { /* Keep the backup if cleanup is temporarily blocked. */ }
                    report?.Invoke("Java " + major + " установлена локально.");
                    return installedJava;
                }
                catch
                {
                    if (Directory.Exists(root)) Directory.Delete(root, true);
                    if (movedOld && Directory.Exists(backup)) Directory.Move(backup, root);
                    throw;
                }
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        private static void ExtractSafe(string archive, string destination)
        {
            string fullRoot = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using (ZipArchive zip = ZipFile.OpenRead(archive))
            {
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(destination, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Архив Java содержит недопустимый путь.");
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }
                    string parent = Path.GetDirectoryName(target);
                    if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                    using (Stream input = entry.Open())
                    using (FileStream output = File.Create(target)) input.CopyTo(output);
                }
            }
        }
    }
}
