namespace PotatoLauncher.Core.Models;

public sealed record OfflineAccount(
    Guid Id,
    string Name,
    string Uuid,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastUsedAtUtc);
