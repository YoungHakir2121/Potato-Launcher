using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Core.Services;

/// <summary>
/// Combines independent version sources. A refresh replaces only the source being refreshed,
/// so a Mojang response can never erase local or historical entries.
/// </summary>
// AI_AGENT_CATALOG: Merge/replace behavior is implemented here.
// Mojang parsing is in Infrastructure/Catalog/MojangManifestSource.cs;
// historical entries in HistoricalArchiveSource.cs and local profiles in LocalProfileSource.cs.
public sealed class VersionCatalogService
{
    private readonly IReadOnlyList<IVersionSource> _sources;
    private readonly IVersionCatalogStore _store;
    private readonly TimeProvider _timeProvider;

    public VersionCatalogService(
        IEnumerable<IVersionSource> sources,
        IVersionCatalogStore store,
        TimeProvider? timeProvider = null)
    {
        _sources = sources.ToArray();
        _store = store;
        _timeProvider = timeProvider ?? TimeProvider.System;

        if (_sources.Count(x => x.Source == VersionSource.Mojang) != 1)
            throw new ArgumentException("Exactly one Mojang version source must be registered.", nameof(sources));

        if (_sources.GroupBy(x => x.Source).Any(g => g.Count() > 1))
            throw new ArgumentException("Only one provider per version source can be registered.", nameof(sources));
    }

    public async Task<VersionCatalogSnapshot> LoadAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await _store.LoadAsync(cancellationToken) ?? VersionCatalogSnapshot.Empty;
        var entries = snapshot.Entries.ToList();
        var diagnostics = new List<string>();

        foreach (var source in _sources.Where(x => x.Source != VersionSource.Mojang))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = await source.LoadAsync(cancellationToken);
                if (result.Source != source.Source)
                    throw new InvalidDataException("Version provider returned a mismatched source.");

                entries = ReplaceSource(entries, result.Source, result.Entries);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                diagnostics.Add($"{source.Source}: {ex.Message}");
            }
        }

        var updated = snapshot with
        {
            Entries = SortAndDeduplicate(entries),
            SavedAtUtc = _timeProvider.GetUtcNow(),
            StatusMessage = diagnostics.Count == 0
                ? snapshot.StatusMessage
                : "Некоторые локальные источники не удалось обновить: " + string.Join("; ", diagnostics)
        };

        await _store.SaveAsync(updated, cancellationToken);
        return updated;
    }

    public async Task<VersionCatalogSnapshot> RefreshMojangAsync(CancellationToken cancellationToken = default)
    {
        var source = _sources.Single(x => x.Source == VersionSource.Mojang);
        var result = await source.LoadAsync(cancellationToken);

        ValidateMojangResult(result);

        // Do not alter the persisted snapshot until a complete, valid manifest has been parsed.
        var current = await _store.LoadAsync(cancellationToken) ?? VersionCatalogSnapshot.Empty;
        var merged = ReplaceSource(current.Entries, VersionSource.Mojang, result.Entries);

        var updated = current with
        {
            Entries = SortAndDeduplicate(merged),
            LatestReleaseId = result.LatestReleaseId,
            LatestSnapshotId = result.LatestSnapshotId,
            MojangUpdatedAtUtc = result.UpdatedAtUtc ?? _timeProvider.GetUtcNow(),
            SavedAtUtc = _timeProvider.GetUtcNow(),
            StatusMessage = $"Официальный каталог Mojang обновлён: {result.Entries.Count} записей."
        };

        await _store.SaveAsync(updated, cancellationToken);
        return updated;
    }

    private static void ValidateMojangResult(VersionSourceResult result)
    {
        if (result.Source != VersionSource.Mojang)
            throw new InvalidDataException("Expected a Mojang manifest result.");

        if (result.Entries.Count == 0)
            throw new InvalidDataException("Mojang manifest contains no usable versions.");

        if (result.Entries.Any(x => x.Source != VersionSource.Mojang))
            throw new InvalidDataException("Mojang provider returned entries from another source.");

        var ids = result.Entries.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (result.LatestReleaseId is not null && !ids.Contains(result.LatestReleaseId))
            throw new InvalidDataException("latest.release does not reference an entry in the manifest.");

        if (result.LatestSnapshotId is not null && !ids.Contains(result.LatestSnapshotId))
            throw new InvalidDataException("latest.snapshot does not reference an entry in the manifest.");
    }

    private static List<VersionEntry> ReplaceSource(
        IEnumerable<VersionEntry> existing,
        VersionSource source,
        IEnumerable<VersionEntry> replacement)
    {
        var result = existing.Where(x => x.Source != source).ToList();
        result.AddRange(replacement);
        return result;
    }

    private static IReadOnlyList<VersionEntry> SortAndDeduplicate(IEnumerable<VersionEntry> entries)
    {
        var unique = new Dictionary<string, VersionEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
                continue;

            unique[$"{entry.Source}:{entry.Id}"] = entry;
        }

        return unique.Values
            .OrderBy(x => x.Source)
            .ThenBy(x => x.Kind)
            .ThenByDescending(x => x.ReleaseTimeUtc ?? DateTimeOffset.MinValue)
            .ThenBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
