using PotatoLauncher.Core.Models;
using PotatoLauncher.Infrastructure.Storage;
using Xunit;

namespace PotatoLauncher.Tests.Instances;

public sealed class JsonInstanceStoreTests
{
    [Fact]
    public async Task Store_RoundTripsInstances_AndKeepsGameRootsSeparate()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var instancesRoot = Path.Combine(root, "instances");
            var store = new JsonInstanceStore(instancesRoot);
            var vanilla = new GameInstance(
                Guid.NewGuid(), "Vanilla", "1.21.1",
                MinecraftLoaderKind.Vanilla, null, DateTimeOffset.UtcNow);
            var fabric = new GameInstance(
                Guid.NewGuid(), "Fabric test", "1.20.1",
                MinecraftLoaderKind.Fabric, "0.16.9", DateTimeOffset.UtcNow);

            await store.SaveAsync(vanilla);
            await store.SaveAsync(fabric);

            var loaded = await store.LoadAsync();

            Assert.Equal(2, loaded.Count);
            Assert.Contains(loaded, x => x == vanilla);
            Assert.Contains(loaded, x => x == fabric);

            var vanillaGame = Path.Combine(instancesRoot, vanilla.Id.ToString("N"), "game");
            var fabricGame = Path.Combine(instancesRoot, fabric.Id.ToString("N"), "game");
            Assert.NotEqual(Path.GetFullPath(vanillaGame), Path.GetFullPath(fabricGame));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Store_RejectsPathTraversalInMinecraftVersionId()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var store = new JsonInstanceStore(Path.Combine(root, "instances"));
            var invalid = new GameInstance(
                Guid.NewGuid(), "Unsafe", "../outside",
                MinecraftLoaderKind.Vanilla, null, DateTimeOffset.UtcNow);

            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(invalid));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "PotatoLauncherTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
