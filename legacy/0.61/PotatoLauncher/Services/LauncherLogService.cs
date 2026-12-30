using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PotatoLauncher.Services
{
    /// <summary>Best-effort local diagnostics with a small rotating log and no network telemetry.</summary>
    public static class LauncherLogService
    {
        private const long MaxLogBytes = 2L * 1024L * 1024L;
        private static readonly object Sync = new object();

        public static string LogFilePath
        {
            get { return Path.Combine(AppPaths.LogsDirectory, "launcher.log"); }
        }

        public static void Info(string message) { Write("INFO", message); }
        public static void Warn(string message) { Write("WARN", message); }
        public static void Error(string message, Exception exception)
        {
            string details = exception == null ? "" : exception.ToString();
            Write("ERROR", (message ?? "Ошибка") + (string.IsNullOrEmpty(details) ? "" : Environment.NewLine + details));
        }

        public static void Write(string level, string message)
        {
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(AppPaths.LogsDirectory);
                    string path = LogFilePath;
                    if (File.Exists(path) && new FileInfo(path).Length >= MaxLogBytes)
                    {
                        string previous = path + ".1";
                        if (File.Exists(previous)) File.Delete(previous);
                        File.Move(path, previous);
                    }

                    string safeMessage = Redact(message ?? "");
                    string line = DateTime.UtcNow.ToString("o") + " [" + (level ?? "INFO") + "] " +
                        safeMessage + Environment.NewLine;
                    File.AppendAllText(path, line, new UTF8Encoding(false));
                }
            }
            catch
            {
                // Logging must never prevent installation or game startup.
            }
        }

        private static string Redact(string value)
        {
            value = Regex.Replace(value, @"(?i)(access[_-]?token|refresh[_-]?token|client[_-]?secret)(\s*[=:]\s*)[^\s,;]+",
                "$1$2<redacted>");
            return value;
        }
    }
}
