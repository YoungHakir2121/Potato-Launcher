using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PotatoLauncher.Services
{
    public sealed class GraphicsPatchResult
    {
        public string OptionsPath { get; set; }
        public string BackupPath { get; set; }
        public int ChangedSettings { get; set; }
        public string Notes { get; set; }
    }

    /// <summary>
    /// Writes only options known to the selected historical version family.
    /// It never edits Minecraft jars, native libraries, drivers or system files.
    /// </summary>
    public static class LegacyGraphicsPatchService
    {
        public static GraphicsPatchResult Apply(string gameDirectory, string version, string profile)
        {
            if (string.IsNullOrWhiteSpace(gameDirectory))
                throw new ArgumentException("Укажите папку игры.", "gameDirectory");

            string root = Environment.ExpandEnvironmentVariables(gameDirectory.Trim().Trim('"'));
            Directory.CreateDirectory(root);
            string optionsPath = Path.Combine(root, "options.txt");
            if (profile == "default")
                return new GraphicsPatchResult { OptionsPath = optionsPath, ChangedSettings = 0, Notes = "Настройки не изменялись." };

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var originalLines = File.Exists(optionsPath)
                ? File.ReadAllLines(optionsPath, Encoding.UTF8).ToList()
                : new List<string>();
            foreach (string line in originalLines)
            {
                int split = line.IndexOf(':');
                if (split > 0)
                    values[line.Substring(0, split)] = line.Substring(split + 1);
            }

            string family = GetFamily(version);
            int changed = 0;
            Action<string, string> set = (key, value) =>
            {
                if (!values.ContainsKey(key) || !string.Equals(values[key], value, StringComparison.OrdinalIgnoreCase))
                    changed++;
                values[key] = value;
            };

            // Pre-Classic/Classic did not share the later options.txt graphics schema.
            if (family == "preclassic" || family == "classic")
            {
                return new GraphicsPatchResult
                {
                    OptionsPath = optionsPath,
                    ChangedSettings = 0,
                    Notes = "Для Pre-Classic/Classic автоматическая запись графических ключей отключена: формат настроек отличается. Используй минимальное разрешение и настройки внутри клиента, если они доступны."
                };
            }

            // viewDistance is the historical 0=Far, 1=Normal, 2=Short, 3=Tiny selector.
            set("viewDistance", profile == "max" ? "3" : "2");
            // fancyGraphics first appeared in later Infdev builds; don't inject it into early Indev.
            if (family != "indev") set("fancyGraphics", "false");
            set("bobView", "false");
            set("anaglyph3d", "false");

            // The fpsLimit selector existed in Beta 1.6.5; older Alpha/Indev builds may ignore it.
            if (family == "beta" || family == "release")
                set("fpsLimit", profile == "max" ? "0" : "1"); // 0=max FPS, 1=balanced

            // Clouds toggle was introduced after Beta 1.7.3 (b1.9-pre5); don't inject it into earlier clients.
            if (IsAtLeastBeta19Pre5(version) || family == "release")
                set("clouds", "false");

            // VSync option exists in Release 1.3.1 and newer, not in Beta 1.7.3.
            if (IsReleaseAtLeast(version, 1, 3, 1))
                set("enableVsync", "false");

            string backupPath = null;
            if (File.Exists(optionsPath))
            {
                backupPath = optionsPath + ".potato-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                File.Copy(optionsPath, backupPath, false);
            }

            // Preserve unknown keys and values. Known keys are normalized once; this avoids
            // destroying key bindings or unrelated user options in old options.txt files.
            var output = new List<string>();
            var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in originalLines)
            {
                int split = line.IndexOf(':');
                if (split <= 0) { output.Add(line); continue; }
                string key = line.Substring(0, split);
                if (!values.ContainsKey(key)) { output.Add(line); continue; }
                if (emitted.Add(key)) output.Add(key + ":" + values[key]);
            }
            foreach (var pair in values)
                if (emitted.Add(pair.Key)) output.Add(pair.Key + ":" + pair.Value);

            File.WriteAllLines(optionsPath, output, new UTF8Encoding(false));
            return new GraphicsPatchResult
            {
                OptionsPath = optionsPath,
                BackupPath = backupPath,
                ChangedSettings = changed,
                Notes = "Применены только ключи, подходящие выбранному поколению Minecraft. Это настройка клиента, а не патч драйвера."
            };
        }

        private static string GetFamily(string version)
        {
            if (version.StartsWith("rd-", StringComparison.OrdinalIgnoreCase)) return "preclassic";
            if (version.StartsWith("c", StringComparison.OrdinalIgnoreCase)) return "classic";
            if (version.StartsWith("in-", StringComparison.OrdinalIgnoreCase)) return "indev";
            if (version.StartsWith("inf-", StringComparison.OrdinalIgnoreCase)) return "infdev";
            if (version.StartsWith("a", StringComparison.OrdinalIgnoreCase)) return "alpha";
            if (version.StartsWith("b", StringComparison.OrdinalIgnoreCase)) return "beta";
            return "release";
        }

        private static bool IsAtLeastBeta19Pre5(string version)
        {
            // Current bundled beta choices are earlier than b1.9-pre5; retained for future catalog entries.
            return version.StartsWith("b1.9", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsReleaseAtLeast(string version, int major, int minor, int patch)
        {
            Version parsed;
            return Version.TryParse(version, out parsed) && parsed >= new Version(major, minor, patch);
        }
    }
}
