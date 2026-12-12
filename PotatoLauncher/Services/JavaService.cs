using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace PotatoLauncher.Services
{
    public static class JavaService
    {
        public static string FindJava()
        {
            var candidates = GetCandidates().Where(File.Exists).ToList();
            // On 64-bit Windows, prefer the native Program Files runtime over Program Files (x86).
            if (Environment.Is64BitOperatingSystem)
                candidates = candidates.OrderBy(x => x.IndexOf("(x86)", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0).ToList();
            // Prefer Java 8 for this legacy-focused launcher, then fall back to any detected runtime.
            foreach (string candidate in candidates)
            {
                try
                {
                    string version = GetVersion(candidate);
                    if (version.IndexOf("1.8.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        version.IndexOf("version \"8", StringComparison.OrdinalIgnoreCase) >= 0)
                        return candidate;
                }
                catch { }
            }
            return candidates.FirstOrDefault() ?? "";
        }

        public static string FindJavaForMajor(int major)
        {
            var candidates = GetCandidates().Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (string candidate in candidates)
            {
                try
                {
                    string details = GetVersion(candidate);
                    var match = System.Text.RegularExpressions.Regex.Match(details ?? "", @"(?:version ""|openjdk )(?:(?:1\.)?)(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    int found;
                    if (match.Success && int.TryParse(match.Groups[1].Value, out found) && found == major) return candidate;
                }
                catch { }
            }
            return "";
        }

        public static int GetMajorVersion(string javaPath)
        {
            string details = GetVersion(javaPath);
            var match = System.Text.RegularExpressions.Regex.Match(details ?? "", @"(?:version ""|openjdk )(?:(?:1\.)?)(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            int major;
            return match.Success && int.TryParse(match.Groups[1].Value, out major) ? major : 0;
        }

        public static string GetVersion(string javaPath)
        {
            if (string.IsNullOrWhiteSpace(javaPath) || !File.Exists(javaPath)) return "Java не найдена";
            var start = new ProcessStartInfo
            {
                FileName = javaPath,
                Arguments = "-version",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            var output = new System.Text.StringBuilder();
            using (var process = new Process { StartInfo = start })
            {
                process.OutputDataReceived += (sender, args) =>
                {
                    if (args.Data != null) lock (output) output.AppendLine(args.Data);
                };
                process.ErrorDataReceived += (sender, args) =>
                {
                    if (args.Data != null) lock (output) output.AppendLine(args.Data);
                };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (!process.WaitForExit(5000))
                {
                    try { process.Kill(); } catch { }
                    process.WaitForExit();
                    return "Проверка Java превысила лимит 5 секунд.";
                }
                process.WaitForExit();
                lock (output) return output.ToString().Trim();
            }
        }

        public static string GetArchitectureHint()
        {
            return Environment.Is64BitOperatingSystem
                ? "Windows 10 x64: предпочтительна Java 8 x64; x86 Java тоже запустится, но ограничена по памяти."
                : "Windows 10 x86: нужна Java x86. 64-битная Java не запустится.";
        }

        private static IEnumerable<string> GetCandidates()
        {
            var found = new List<string>();
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string part in path.Split(Path.PathSeparator))
            {
                try
                {
                    string dir = part.Trim().Trim('"');
                    if (dir.Length == 0) continue;
                    string candidate = Path.Combine(dir, "java.exe");
                    if (File.Exists(candidate)) found.Add(candidate);
                }
                catch { }
            }

            string[] roots = Environment.Is64BitOperatingSystem
                ? new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
                : new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) };
            foreach (string root in roots.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                foreach (string vendor in new[] { "Java", "Eclipse Adoptium", "Zulu", "Microsoft" })
                {
                    string folder = Path.Combine(root, vendor);
                    try
                    {
                        if (!Directory.Exists(folder)) continue;
                        foreach (string javaHome in Directory.GetDirectories(folder))
                        {
                            string candidate = Path.Combine(javaHome, "bin", "java.exe");
                            if (File.Exists(candidate)) found.Add(candidate);
                        }
                    }
                    catch { }
                }
            }
            return found.Distinct(StringComparer.OrdinalIgnoreCase);
        }
    }
}
