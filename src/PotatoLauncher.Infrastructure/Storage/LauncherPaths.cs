namespace PotatoLauncher.Infrastructure.Storage;

public sealed class LauncherPaths
{
    public string Root { get; }
    public string CatalogFile => Path.Combine(Root, "catalog", "mojang-and-local.json");
    public string GameDirectory => Path.Combine(Root, "game");
    public string InstancesDirectory => Path.Combine(Root, "instances");
    public string AccountsFile => Path.Combine(Root, "accounts.json");
    public string LogsDirectory => Path.Combine(Root, "logs");
    public string JavaRuntimesDirectory => Path.Combine(Root, "runtimes", "java");
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string SharedContentCacheDirectory => Path.Combine(Root, "cache", "objects");

    private LauncherPaths(string root) => Root = root;

    public string InstanceDirectory(Guid instanceId) =>
        Path.Combine(InstancesDirectory, instanceId.ToString("N"));

    public string InstanceGameDirectory(Guid instanceId) =>
        Path.Combine(InstanceDirectory(instanceId), "game");

    public static LauncherPaths Create(string applicationDirectory)
    {
        var portableMarker = Path.Combine(applicationDirectory, "portable.flag");
        if (File.Exists(portableMarker))
        {
            var portableRoot = Path.Combine(applicationDirectory, "data");
            try
            {
                Directory.CreateDirectory(portableRoot);
                var probe = Path.Combine(portableRoot, ".write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return new LauncherPaths(portableRoot);
            }
            catch (UnauthorizedAccessException)
            {
                // Fall back to the per-user profile when the portable directory is read-only.
            }
            catch (IOException)
            {
                // Fall back to the per-user profile when the portable directory is unavailable.
            }
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new LauncherPaths(Path.Combine(local, "PotatoLauncher2"));
    }
}
