using PotatoLauncher.Infrastructure.Storage;
using Xunit;

namespace PotatoLauncher.Tests.Storage;

public sealed class LauncherSettingsStoreTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Store_RoundTripsLowResourcePreference(bool lowResource)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "settings.json");
            var store = new LauncherSettingsStore(path);
            await store.SaveAsync(new LauncherSettings(lowResource));

            var restored = await store.LoadAsync();

            Assert.NotNull(restored);
            Assert.Equal(lowResource, restored.LowResourceMode);
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    [Fact]
    public async Task Store_DamagedJsonUsesDefaultPathWithoutThrowing()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "settings.json");
            await File.WriteAllTextAsync(path, "{ not valid json");
            var store = new LauncherSettingsStore(path);

            var settings = await store.LoadAsync();

            Assert.Null(settings);
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "PotatoLauncherTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTemporaryDirectory(string path)
    {
        if (!Directory.Exists(path))
            return;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); }
            catch (FileNotFoundException) { }
        }
        Directory.Delete(path, true);
    }
}
