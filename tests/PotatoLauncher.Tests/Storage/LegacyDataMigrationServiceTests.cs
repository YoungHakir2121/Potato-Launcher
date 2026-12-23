using System.Text.Json;
using PotatoLauncher.Core.Services;
using PotatoLauncher.Infrastructure.Catalog;
using PotatoLauncher.Infrastructure.Storage;
using Xunit;

namespace PotatoLauncher.Tests.Storage;

public sealed class LegacyDataMigrationServiceTests
{
    [Fact]
    public async Task Migration_ImportsOfflineAccountAndLegacyGameWithoutMovingOriginalFiles()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var applicationDirectory = Path.Combine(root, "app");
            var dataDirectory = Path.Combine(applicationDirectory, "data");
            Directory.CreateDirectory(dataDirectory);
            await File.WriteAllTextAsync(Path.Combine(applicationDirectory, "portable.flag"), "enabled");

            var settingsPath = Path.Combine(dataDirectory, "settings.json");
            var legacyUuid = OfflineAccountService.CreateJavaOfflineUuid("Steve");
            await File.WriteAllTextAsync(settingsPath, JsonSerializer.Serialize(new
            {
                PlayerName = "Steve",
                OfflineUuid = legacyUuid,
                JavaPath = "",
                Java8Path = "",
                Java17Path = "",
                Java21Path = "",
                Java25Path = "",
                PreferredJavaMajor = 17,
                MemoryMb = 1536,
                GameDirectory = "",
                SelectedVersion = "1.20.1"
            }));

            var gameDirectory = Path.Combine(dataDirectory, "game");
            var versionDirectory = Path.Combine(gameDirectory, "versions", "1.20.1");
            Directory.CreateDirectory(versionDirectory);
            var metadataPath = Path.Combine(versionDirectory, "1.20.1.json");
            await File.WriteAllTextAsync(metadataPath, """
                {
                  "id": "1.20.1",
                  "type": "release",
                  "mainClass": "net.minecraft.client.main.Main",
                  "javaVersion": { "majorVersion": 17 }
                }
                """);

            var paths = LauncherPaths.Create(applicationDirectory);
            var accounts = new JsonAccountStore(paths.AccountsFile);
            var instances = new JsonInstanceStore(paths.InstancesDirectory);
            var result = await new LegacyDataMigrationService().MigrateAsync(
                paths, applicationDirectory, accounts, instances);

            var account = Assert.Single(await accounts.LoadAsync());
            Assert.Equal("Steve", account.Name);
            Assert.Equal(legacyUuid, account.Uuid);

            var instance = Assert.Single(await instances.LoadAsync());
            Assert.Equal("1.20.1", instance.MinecraftVersionId);
            Assert.Equal(1536, instance.MemoryMb);
            Assert.Equal(Path.GetFullPath(gameDirectory), instance.GameDirectory);
            Assert.Contains(Path.GetFullPath(gameDirectory), result.GameDirectories);

            Assert.True(File.Exists(settingsPath));
            Assert.True(File.Exists(metadataPath));

            var catalog = await new LocalProfileSource(
                result.GameDirectories.Select(x => Path.Combine(x, "versions"))).LoadAsync();
            var localProfile = Assert.Single(catalog.Entries);
            Assert.Equal("1.20.1", localProfile.Id);
            Assert.False(localProfile.IsInstalled);
            Assert.True(localProfile.IsInstallable);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Migration_ImportsSupportedLegacyLoaderInstanceAndLeavesForgeUntouched()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var applicationDirectory = Path.Combine(root, "app");
            var dataDirectory = Path.Combine(applicationDirectory, "data");
            var instancesDirectory = Path.Combine(dataDirectory, "instances");
            Directory.CreateDirectory(instancesDirectory);
            await File.WriteAllTextAsync(Path.Combine(applicationDirectory, "portable.flag"), "enabled");

            var fabricDirectory = Path.Combine(instancesDirectory, "FabricPack");
            Directory.CreateDirectory(Path.Combine(fabricDirectory, "versions", "1.20.1"));
            await File.WriteAllTextAsync(
                Path.Combine(fabricDirectory, "potato-instance.json"),
                """
                {
                  "name": "Fabric Pack",
                  "minecraftVersion": "1.20.1",
                  "loader": "fabric",
                  "loaderVersion": "0.16.9"
                }
                """);
            await File.WriteAllTextAsync(
                Path.Combine(fabricDirectory, "versions", "1.20.1", "1.20.1.json"),
                """{"id":"1.20.1","type":"release","javaVersion":{"majorVersion":17}}""");

            var forgeDirectory = Path.Combine(instancesDirectory, "OldForgePack");
            Directory.CreateDirectory(Path.Combine(forgeDirectory, "saves"));
            await File.WriteAllTextAsync(
                Path.Combine(forgeDirectory, "potato-instance.json"),
                """{"name":"Old Forge Pack","minecraftVersion":"1.20.1","loader":"forge","loaderVersion":"47.2.0"}""");

            var paths = LauncherPaths.Create(applicationDirectory);
            var accounts = new JsonAccountStore(paths.AccountsFile);
            var instances = new JsonInstanceStore(paths.InstancesDirectory);
            var result = await new LegacyDataMigrationService().MigrateAsync(
                paths, applicationDirectory, accounts, instances);

            var imported = Assert.Single(await instances.LoadAsync());
            Assert.Equal("Fabric Pack", imported.Name);
            Assert.Equal(PotatoLauncher.Core.Models.MinecraftLoaderKind.Fabric, imported.Loader);
            Assert.Equal("0.16.9", imported.LoaderVersion);
            Assert.Equal(Path.GetFullPath(fabricDirectory), imported.GameDirectory);
            Assert.True(File.Exists(Path.Combine(forgeDirectory, "potato-instance.json")));
            Assert.True(Directory.Exists(Path.Combine(forgeDirectory, "saves")));
            Assert.Contains(result.Messages, x => x.Contains("loader 'forge'", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(Path.GetFullPath(fabricDirectory), result.GameDirectories);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(), "PotatoLauncherTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
