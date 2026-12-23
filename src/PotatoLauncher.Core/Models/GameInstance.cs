namespace PotatoLauncher.Core.Models;

public enum MinecraftLoaderKind
{
    Vanilla,
    Fabric,
    Quilt
}

public sealed record GameInstance(
    Guid Id,
    string Name,
    string MinecraftVersionId,
    MinecraftLoaderKind Loader,
    string? LoaderVersion,
    DateTimeOffset CreatedAtUtc,
    string? JavaExecutable = null,
    string? GameDirectory = null,
    int? MemoryMb = null);
