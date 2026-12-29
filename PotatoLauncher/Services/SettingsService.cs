using System;
using System.IO;
using System.Web.Script.Serialization;
using PotatoLauncher.Models;

namespace PotatoLauncher.Services
{
    public static class SettingsService
    {
        public static LauncherSettings Load()
        {
            try
            {
                string path = AppPaths.SettingsFile;
                if (!File.Exists(path))
                {
                    // One-time import of settings from the earlier non-portable releases.
                    string legacy = AppPaths.GetLegacySettingsFile();
                    if (!string.Equals(path, legacy, StringComparison.OrdinalIgnoreCase) && File.Exists(legacy))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        File.Copy(legacy, path, false);
                    }
                }
                if (!File.Exists(path)) return new LauncherSettings();
                try
                {
                    return new JavaScriptSerializer().Deserialize<LauncherSettings>(File.ReadAllText(path)) ?? new LauncherSettings();
                }
                catch
                {
                    // Preserve a damaged settings file for diagnosis instead of silently discarding it.
                    try
                    {
                        string backup = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
                        File.Copy(path, backup, false);
                    }
                    catch { }
                    return new LauncherSettings();
                }
            }
            catch { return new LauncherSettings(); }
        }

        public static void Save(LauncherSettings settings)
        {
            Directory.CreateDirectory(AppPaths.Root);
            // A unique temp name avoids races when two saves overlap (e.g. rapid UI events).
            string temp = AppPaths.SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(settings));
            if (File.Exists(AppPaths.SettingsFile)) File.Replace(temp, AppPaths.SettingsFile, null);
            else File.Move(temp, AppPaths.SettingsFile);
        }
    }
}
