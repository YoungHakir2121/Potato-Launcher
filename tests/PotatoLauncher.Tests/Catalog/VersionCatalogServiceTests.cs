using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;
using PotatoLauncher.Core.Services;
using Xunit;

namespace PotatoLauncher.Tests.Catalog;

public sealed class VersionCatalogServiceTests
{
    [Fact]
    public async Task MojangRefresh_ReplacesOnlyMojangEntries_AndPreservesHistoricalAndLocal()
    {
        var oldMojang = Entry("1.20.1", VersionSource.Mojang, VersionKind.Release);
        var historical = Entry("rd-132211", VersionSource.HistoricalArchive, VersionKind.Historical);
        var local = Entry("custom-profile", VersionSource.LocalProfile, VersionKind.Local);
        var store = new FakeStore(new VersionCatalogSnapshot(
            [oldMojang, historical, local], "1.20.1", null, DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow, "cached"));

        var refreshed = Entry("1.21.4", VersionSource.Mojang, VersionKind.Release);
        var source = new FakeSource(new VersionSourceResult(
            VersionSource.Mojang, [refreshed], "1.21.4", null, DateTimeOffset.UtcNow));
        var service = new VersionCatalogService([source], store);

        var result = await service.RefreshMojangAsync();

        Assert.Contains(result.Entries, x => x.Source == VersionSource.Mojang && x.Id == "1.21.4");
        Assert.DoesNotContain(result.Entries, x => x.Source == VersionSource.Mojang && x.Id == "1.20.1");
        Assert.Contains(result.Entries, x => x.Source == VersionSource.HistoricalArchive && x.Id == "rd-132211");
        Assert.Contains(result.Entries, x => x.Source == VersionSource.LocalProfile && x.Id == "custom-profile");
        Assert.Equal("1.21.4", result.LatestReleaseId);
    }

    [Fact]
    public async Task EmptyManifest_DoesNotOverwriteTheLastGoodSnapshot()
    {
        var previous = Entry("1.20.1", VersionSource.Mojang, VersionKind.Release);
        var original = new VersionCatalogSnapshot(
            [previous], "1.20.1", null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "last good");
        var store = new FakeStore(original);
        var source = new FakeSource(new VersionSourceResult(VersionSource.Mojang, []));
        var service = new VersionCatalogService([source], store);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.RefreshMojangAsync());

        Assert.Equal(0, store.SaveCount);
        Assert.Same(original, store.Snapshot);
    }

    [Fact]
    public async Task LatestReleaseMustReferenceAnEntryInTheManifest()
    {
        var store = new FakeStore(null);
        var source = new FakeSource(new VersionSourceResult(
            VersionSource.Mojang,
            [Entry("1.20.1", VersionSource.Mojang, VersionKind.Release)],
            "missing-version"));
        var service = new VersionCatalogService([source], store);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.RefreshMojangAsync());

        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public async Task LoadMergesHistoricalAndLocalProvidersWithoutDiscardingCachedMojang()
    {
        var cached = Entry("1.21.1", VersionSource.Mojang, VersionKind.Release);
        var store = new FakeStore(new VersionCatalogSnapshot(
            [cached], "1.21.1", null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "cached"));

        var sources = new IVersionSource[]
        {
            new FakeSource(new VersionSourceResult(VersionSource.Mojang, [])),
            new FakeSource(new VersionSourceResult(
                VersionSource.HistoricalArchive,
                [Entry("c0.30_01c", VersionSource.HistoricalArchive, VersionKind.Historical)])),
            new FakeSource(new VersionSourceResult(
                VersionSource.LocalProfile,
                [Entry("local-1", VersionSource.LocalProfile, VersionKind.Local)]))
        };

        var service = new VersionCatalogService(sources, store);
        var result = await service.LoadAsync();

        Assert.Contains(result.Entries, x => x.Id == "1.21.1" && x.Source == VersionSource.Mojang);
        Assert.Contains(result.Entries, x => x.Id == "c0.30_01c" && x.Source == VersionSource.HistoricalArchive);
        Assert.Contains(result.Entries, x => x.Id == "local-1" && x.Source == VersionSource.LocalProfile);
    }

    [Fact]
    public async Task CachedStartup_LoadsOfflineWithoutCallingMojang()
    {
        var cached = Entry("1.21.1", VersionSource.Mojang, VersionKind.Release);
        var store = new FakeStore(new VersionCatalogSnapshot(
            [cached], "1.21.1", null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "cached"));

        var mojang = new FakeSource(new VersionSourceResult(VersionSource.Mojang, []));
        var local = new FakeSource(new VersionSourceResult(
            VersionSource.LocalProfile,
            [Entry("installed-local", VersionSource.LocalProfile, VersionKind.Local)]));
        var service = new VersionCatalogService([mojang, local], store);

        var snapshot = await service.LoadAsync();

        Assert.Equal(0, mojang.CallCount);
        Assert.Contains(snapshot.Entries, x => x.Id == "1.21.1" && x.Source == VersionSource.Mojang);
        Assert.Contains(snapshot.Entries, x => x.Id == "installed-local" && x.Source == VersionSource.LocalProfile);
    }

    private static VersionEntry Entry(string id, VersionSource source, VersionKind kind) =>
        new(id, id, kind, kind.ToString(), source, null, null, null, null, null,
            source == VersionSource.LocalProfile, false, null);

    private sealed class FakeSource(VersionSourceResult result) : IVersionSource
    {
        public VersionSource Source => result.Source;
        public int CallCount { get; private set; }

        public Task<VersionSourceResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(result);
        }
    }

    private sealed class FakeStore(VersionCatalogSnapshot? snapshot) : IVersionCatalogStore
    {
        public VersionCatalogSnapshot? Snapshot { get; private set; } = snapshot;
        public int SaveCount { get; private set; }

        public Task<VersionCatalogSnapshot?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Snapshot);

        public Task SaveAsync(VersionCatalogSnapshot value, CancellationToken cancellationToken = default)
        {
            Snapshot = value;
            SaveCount++;
            return Task.CompletedTask;
        }
    }
}
