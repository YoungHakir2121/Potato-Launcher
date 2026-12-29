using PotatoLauncher.Core.Models;
using PotatoLauncher.Infrastructure.Catalog;
using Xunit;

namespace PotatoLauncher.Tests.Catalog;

public sealed class MojangManifestSourceTests
{
    [Fact]
    public void ParseManifest_MapsKnownTypesAndRetainsUnknownFutureTypes()
    {
        const string json = """
        {
          "latest": { "release": "1.21.4", "snapshot": "25w01a" },
          "versions": [
            { "id": "1.21.4", "type": "release", "url": "https://example.test/release.json", "time": "2025-01-01T00:00:00+00:00", "releaseTime": "2025-01-01T00:00:00+00:00", "sha1": "0123456789012345678901234567890123456789", "complianceLevel": 1 },
            { "id": "25w01a", "type": "snapshot", "url": "https://example.test/snapshot.json" },
            { "id": "b1.7.3", "type": "old_beta", "url": "https://example.test/beta.json" },
            { "id": "a1.2.6", "type": "old_alpha", "url": "https://example.test/alpha.json" },
            { "id": "future-1", "type": "experimental_future_type", "url": "https://example.test/future.json" }
          ]
        }
        """;

        var result = MojangManifestSource.ParseManifest(json, DateTimeOffset.UtcNow);

        Assert.Equal(5, result.Entries.Count);
        Assert.Equal("1.21.4", result.LatestReleaseId);
        Assert.Equal("25w01a", result.LatestSnapshotId);
        Assert.Equal(VersionKind.Release, result.Entries.Single(x => x.Id == "1.21.4").Kind);
        Assert.Equal(VersionKind.Snapshot, result.Entries.Single(x => x.Id == "25w01a").Kind);
        Assert.Equal(VersionKind.OldBeta, result.Entries.Single(x => x.Id == "b1.7.3").Kind);
        var alpha = result.Entries.Single(x => x.Id == "a1.2.6");
        Assert.Equal(VersionKind.OldAlpha, alpha.Kind);
        Assert.True(alpha.IsInstallable);
        Assert.Equal(VersionKind.Unknown, result.Entries.Single(x => x.Id == "future-1").Kind);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "versions": [] }""")]
    [InlineData("not-json")]
    public void ParseManifest_RejectsEmptyOrMalformedCatalog(string json)
    {
        Assert.ThrowsAny<Exception>(() => MojangManifestSource.ParseManifest(json, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void ParseManifest_DoesNotAcceptNonHttpsMetadataUri()
    {
        const string json = """
        {
          "versions": [
            { "id": "1.0", "type": "release", "url": "http://example.test/version.json" }
          ]
        }
        """;

        var result = MojangManifestSource.ParseManifest(json, DateTimeOffset.UtcNow);

        Assert.Single(result.Entries);
        Assert.False(result.Entries[0].IsInstallable);
        Assert.Null(result.Entries[0].MetadataUri);
    }
}
