namespace PotatoLauncher.LauncherEngine.Launch;

public sealed record LaunchRequest(
    string JavaExecutable,
    string GameDirectory,
    string MainClass,
    IReadOnlyList<string> JvmArguments,
    IReadOnlyList<string> GameArguments);
