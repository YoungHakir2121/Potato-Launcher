using System.Diagnostics;

namespace PotatoLauncher.LauncherEngine.Launch;

/// <summary>
/// Starts the game with ArgumentList so user-controlled paths and arguments are never
/// concatenated into a manually quoted command line.
/// </summary>
public sealed class MinecraftProcessLauncher
{
    public Process Start(LaunchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var java = Path.GetFullPath(request.JavaExecutable);
        var gameDirectory = Path.GetFullPath(request.GameDirectory);

        if (!File.Exists(java))
            throw new FileNotFoundException("Выбранный Java runtime не найден.", java);
        if (!Directory.Exists(gameDirectory))
            throw new DirectoryNotFoundException("Каталог Minecraft не найден: " + gameDirectory);
        if (string.IsNullOrWhiteSpace(request.MainClass))
            throw new InvalidDataException("В метаданных Minecraft отсутствует mainClass.");

        var startInfo = new ProcessStartInfo
        {
            FileName = java,
            WorkingDirectory = gameDirectory,
            UseShellExecute = false,
            CreateNoWindow = false
        };

        foreach (var argument in request.JvmArguments)
            startInfo.ArgumentList.Add(argument);

        startInfo.ArgumentList.Add(request.MainClass);

        foreach (var argument in request.GameArguments)
            startInfo.ArgumentList.Add(argument);

        var process = Process.Start(startInfo);
        return process ?? throw new InvalidOperationException("Windows не вернула процесс Minecraft после запуска Java.");
    }
}
