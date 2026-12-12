namespace PotatoLauncher.Core.Models;

public sealed record VersionCatalogSnapshot(
    IReadOnlyList<VersionEntry> Entries,
    string? LatestReleaseId,
    string? LatestSnapshotId,
    DateTimeOffset? MojangUpdatedAtUtc,
    DateTimeOffset SavedAtUtc,
    string? StatusMessage)
{
    public static VersionCatalogSnapshot Empty { get; } = new(
        Array.Empty<VersionEntry>(), null, null, null, DateTimeOffset.MinValue, "Каталог ещё не загружен.");
}

public sealed record VersionSourceResult(
    VersionSource Source,
    IReadOnlyList<VersionEntry> Entries,
    string? LatestReleaseId = null,
    string? LatestSnapshotId = null,
    DateTimeOffset? UpdatedAtUtc = null);
