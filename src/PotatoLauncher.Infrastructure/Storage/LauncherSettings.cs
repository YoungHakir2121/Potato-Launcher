namespace PotatoLauncher.Infrastructure.Storage;

public sealed record LauncherSettings(bool LowResourceMode)
{
    public static LauncherSettings Default => new(
        MemoryRecommendationService.IsLowResourceMachine());
}
