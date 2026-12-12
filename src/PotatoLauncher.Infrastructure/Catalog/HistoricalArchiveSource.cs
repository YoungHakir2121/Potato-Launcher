using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Infrastructure.Catalog;

/// <summary>
/// Explicitly lists legacy identifiers that existed in the previous UI. They are discoverable,
/// but not offered for installation until a verified metadata source/installer is implemented.
/// </summary>
public sealed class HistoricalArchiveSource : IVersionSource
{
    private static readonly (string Id, string Name)[] Entries =
    [
        ("rd-132211", "Pre-Classic · rd-132211"),
        ("c0.30_01c", "Classic · c0.30_01c"),
        ("in-20100223", "Indev · in-20100223"),
        ("inf-20100618", "Infdev · inf-20100618")
    ];

    public VersionSource Source => VersionSource.HistoricalArchive;

    public Task<VersionSourceResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = Entries.Select(x => new VersionEntry(
            x.Id,
            x.Name,
            VersionKind.Historical,
            "historical",
            VersionSource.HistoricalArchive,
            null,
            null,
            null,
            null,
            null,
            false,
            false,
            "Исторический профиль найден в старом списке Potato Launcher. Проверенный установщик пока не подключён."))
            .ToArray();

        return Task.FromResult(new VersionSourceResult(Source, result));
    }
}
