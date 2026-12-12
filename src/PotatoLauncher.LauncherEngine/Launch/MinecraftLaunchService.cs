using System.Diagnostics;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;
using PotatoLauncher.LauncherEngine.Install;

namespace PotatoLauncher.LauncherEngine.Launch;

public sealed class MinecraftLaunchService
{
    private readonly MinecraftInstallService _installer;
    private readonly MinecraftProcessLauncher _processLauncher;

    public MinecraftLaunchService(
        MinecraftInstallService installer,
        MinecraftProcessLauncher processLauncher)
    {
        _installer = installer;
        _processLauncher = processLauncher;
    }

    public async Task<Process> InstallAndLaunchAsync(
        VersionEntry version,
        OfflineAccount account,
        string javaExecutable,
        int memoryMb,
        IProgress<InstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var installed = await _installer.InstallAsync(
            version, account, javaExecutable, memoryMb, progress, cancellationToken);

        var request = new LaunchRequest(
            installed.JavaExecutable,
            installed.GameDirectory,
            installed.MainClass,
            installed.JvmArguments,
            installed.GameArguments);

        return _processLauncher.Start(request);
    }
}
