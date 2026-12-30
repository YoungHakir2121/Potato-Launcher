using System;
using System.IO;

namespace PotatoLauncher.Services
{
    /// <summary>Centralized storage layout. A portable.flag beside the EXE enables zero-profile portable mode.</summary>
    public static class AppPaths
    {
        private static readonly string BaseDirectory = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly string PortableRoot = Path.Combine(BaseDirectory, "data");
        private static readonly string UserRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PotatoLauncher");

        public static bool IsPortable { get; private set; }
        public static string Root { get; private set; }
        public static string SettingsFile { get { return Path.Combine(Root, "settings.json"); } }
        public static string GameDirectory { get { return Path.Combine(Root, "game"); } }
        public static string RuntimeDirectory { get { return Path.Combine(Root, "runtime"); } }
        public static string LogsDirectory { get { return Path.Combine(Root, "logs"); } }

        static AppPaths()
        {
            bool requested = File.Exists(Path.Combine(BaseDirectory, "portable.flag"));
            if (requested)
            {
                try
                {
                    Directory.CreateDirectory(PortableRoot);
                    string probe = Path.Combine(PortableRoot, ".write-test");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                    Root = PortableRoot;
                    IsPortable = true;
                    return;
                }
                catch { /* USB / Program Files may be read-only; use per-user storage safely. */ }
            }
            Root = UserRoot;
            IsPortable = false;
            Directory.CreateDirectory(Root);
        }

        public static string GetLegacySettingsFile()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PotatoLauncher", "settings.json");
        }
    }
}
