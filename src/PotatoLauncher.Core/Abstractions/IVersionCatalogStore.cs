using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Core.Abstractions;

public interface IVersionCatalogStore
{
    Task<VersionCatalogSnapshot?> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(VersionCatalogSnapshot snapshot, CancellationToken cancellationToken = default);
}
