using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Core.Abstractions;

public interface IAccountStore
{
    Task<IReadOnlyList<OfflineAccount>> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(IReadOnlyList<OfflineAccount> accounts, CancellationToken cancellationToken = default);
}
