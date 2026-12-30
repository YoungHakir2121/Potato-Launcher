namespace PotatoLauncher.Core.Models;

// AI_AGENT_MODEL: Instance persistence shape and loader modes start here.
// To add a loader, update MinecraftLoaderKind, JsonInstanceStore validation,
// MinecraftLoaderService and MinecraftLaunchService.ResolveInstallProfileAsync together.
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
