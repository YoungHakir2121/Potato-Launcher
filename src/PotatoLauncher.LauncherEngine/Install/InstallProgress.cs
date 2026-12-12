namespace PotatoLauncher.LauncherEngine.Install;

public sealed record InstallProgress(
    string Message,
    long BytesReceived = 0,
    long TotalBytes = 0,
    int CompletedFiles = 0,
    int TotalFiles = 0);

public sealed record InstalledMinecraftProfile(
    string VersionId,
    string GameDirectory,
    string JavaExecutable,
    string MainClass,
    IReadOnlyList<string> JvmArguments,
    IReadOnlyList<string> GameArguments,
    string NativeDirectory,
    string ClassPath);
