namespace PotatoLauncher.Models
{
    public class LauncherSettings
    {
        public string PlayerName { get; set; } = "Player";
        public string JavaPath { get; set; } = "";
        public string Java8Path { get; set; } = "";
        public string Java17Path { get; set; } = "";
        public string Java21Path { get; set; } = "";
        public string Java25Path { get; set; } = "";
        public int PreferredJavaMajor { get; set; } = 8;
        public int MemoryMb { get; set; } = 768;
        public string AccountType { get; set; } = "Offline";
        public string OfflineUuid { get; set; } = "";
        public string SelectedVersion { get; set; } = "b1.7.3";
        public string GraphicsProfile { get; set; } = "max";
        public string GameDirectory { get; set; } = "";
        public string SelectedInstance { get; set; } = "";
    }
}
