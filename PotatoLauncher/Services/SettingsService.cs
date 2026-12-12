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
                return new JavaScriptSerializer().Deserialize<LauncherSettings>(File.ReadAllText(path)) ?? new LauncherSettings();
            }
            catch { return new LauncherSettings(); }
        }

        public static void Save(LauncherSettings settings)
        {
            Directory.CreateDirectory(AppPaths.Root);
            string temp = AppPaths.SettingsFile + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(settings));
            if (File.Exists(AppPaths.SettingsFile)) File.Replace(temp, AppPaths.SettingsFile, null);
            else File.Move(temp, AppPaths.SettingsFile);
        }
    }
}
