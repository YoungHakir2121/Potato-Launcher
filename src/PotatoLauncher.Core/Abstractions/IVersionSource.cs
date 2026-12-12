using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Core.Abstractions;

public interface IVersionSource
{
    VersionSource Source { get; }

    Task<VersionSourceResult> LoadAsync(CancellationToken cancellationToken = default);
}
