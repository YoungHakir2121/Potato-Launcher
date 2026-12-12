using System.Diagnostics;
using PotatoLauncher.Core.Models;
using PotatoLauncher.LauncherEngine.Install;
using PotatoLauncher.LauncherEngine.Loaders;

namespace PotatoLauncher.LauncherEngine.Launch;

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

        var installProfile = instance.Loader switch
        {
            MinecraftLoaderKind.Vanilla => baseVersion,
            MinecraftLoaderKind.Fabric or MinecraftLoaderKind.Quilt =>
                await _loaderService.PrepareProfileAsync(
                    instance.Loader,
                    instance.MinecraftVersionId,
                    instance.LoaderVersion ?? throw new InvalidDataException("У экземпляра отсутствует версия загрузчика."),
                    gameDirectory,
                    cancellationToken),
            _ => throw new NotSupportedException($"Загрузчик {instance.Loader} пока не поддерживается.")
        };

        var installed = await _installerFactory(gameDirectory).InstallAsync(
            installProfile, account, javaExecutable, memoryMb, progress, cancellationToken);

        var request = new LaunchRequest(
            installed.JavaExecutable,
            installed.GameDirectory,
            installed.MainClass,
            installed.JvmArguments,
            installed.GameArguments);

        return _processLauncher.Start(request);
    }
}
