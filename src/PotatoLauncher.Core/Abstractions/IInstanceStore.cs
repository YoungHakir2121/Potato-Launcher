using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Core.Abstractions;

public interface IInstanceStore
{
    Task<IReadOnlyList<GameInstance>> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(GameInstance instance, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid instanceId, CancellationToken cancellationToken = default);
}
