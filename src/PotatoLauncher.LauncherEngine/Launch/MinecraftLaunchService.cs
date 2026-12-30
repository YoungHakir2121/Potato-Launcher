using System.Diagnostics;
using PotatoLauncher.Core.Models;
using PotatoLauncher.LauncherEngine.Install;
using PotatoLauncher.LauncherEngine.Loaders;

namespace PotatoLauncher.LauncherEngine.Launch;

// AI_AGENT_LAUNCH_FLOW: Resolve the loader profile, install, build arguments and start the process.
// Loader profile preparation is in Loaders/MinecraftLoaderService.cs.
// Process creation and ArgumentList-safe launch arguments are in MinecraftProcessLauncher.cs.
public sealed class MinecraftLaunchService
{
    private readonly Func<string, MinecraftInstallService> _installerFactory;
    private readonly MinecraftLoaderService _loaderService;
    private readonly MinecraftProcessLauncher _processLauncher;

    public MinecraftLaunchService(
        Func<string, MinecraftInstallService> installerFactory,
        MinecraftLoaderService loaderService,
        MinecraftProcessLauncher processLauncher)
    {
        _installerFactory = installerFactory ?? throw new ArgumentNullException(nameof(installerFactory));
        _loaderService = loaderService ?? throw new ArgumentNullException(nameof(loaderService));
        _processLauncher = processLauncher ?? throw new ArgumentNullException(nameof(processLauncher));
    }

    public async Task<int> GetRequiredJavaMajorAsync(
        VersionEntry baseVersion,
        GameInstance instance,
        string gameDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseVersion);
        ArgumentNullException.ThrowIfNull(instance);

        var profile = await ResolveInstallProfileAsync(instance, baseVersion, gameDirectory, cancellationToken);
        return await _installerFactory(gameDirectory).GetRequiredJavaMajorAsync(profile, cancellationToken);
    }

    public async Task<Process> InstallAndLaunchAsync(
        VersionEntry baseVersion,
        GameInstance instance,
        string gameDirectory,
        OfflineAccount account,
        string javaExecutable,
        int memoryMb,
        IProgress<InstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseVersion);
        ArgumentNullException.ThrowIfNull(instance);

        var installProfile = await ResolveInstallProfileAsync(instance, baseVersion, gameDirectory, cancellationToken);
        var installed = await _installerFactory(gameDirectory).InstallAsync(
            installProfile, account, javaExecutable, memoryMb, progress, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        var request = new LaunchRequest(
            installed.JavaExecutable,
            installed.GameDirectory,
            installed.MainClass,
            installed.JvmArguments,
            installed.GameArguments);

        return _processLauncher.Start(request);
    }

    private Task<VersionEntry> ResolveInstallProfileAsync(
        GameInstance instance,
        VersionEntry baseVersion,
        string gameDirectory,
        CancellationToken cancellationToken)
    {
        return instance.Loader switch
        {
            MinecraftLoaderKind.Vanilla => Task.FromResult(baseVersion),
            MinecraftLoaderKind.Fabric or MinecraftLoaderKind.Quilt =>
                _loaderService.PrepareProfileAsync(
                    instance.Loader,
                    instance.MinecraftVersionId,
                    instance.LoaderVersion ?? throw new InvalidDataException("У экземпляра отсутствует версия загрузчика."),
                    gameDirectory,
                    cancellationToken),
            _ => throw new NotSupportedException($"Загрузчик {instance.Loader} пока не поддерживается.")
        };
    }
}
