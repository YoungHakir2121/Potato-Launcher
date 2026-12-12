namespace PotatoLauncher.Infrastructure.Storage;

public static class JavaRuntimeLocator
{
    public static string? Find()
    {
        var candidates = new List<string>();
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
        {
            candidates.Add(Path.Combine(javaHome, "bin", "javaw.exe"));
            candidates.Add(Path.Combine(javaHome, "bin", "java.exe"));
        }

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            candidates.Add(Path.Combine(directory, "javaw.exe"));
            candidates.Add(Path.Combine(directory, "java.exe"));
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach (var root in new[]
                 {
                     Path.Combine(programFiles, "Java"),
                     Path.Combine(programFiles, "Eclipse Adoptium"),
                     Path.Combine(programFiles, "Microsoft"),
                     Path.Combine(programFilesX86, "Java")
                 })
        {
            if (!Directory.Exists(root))
                continue;

            foreach (var runtimeDirectory in Directory.EnumerateDirectories(root).Take(20))
            {
                candidates.Add(Path.Combine(runtimeDirectory, "bin", "javaw.exe"));
                candidates.Add(Path.Combine(runtimeDirectory, "bin", "java.exe"));
            }
        }

        return candidates.FirstOrDefault(File.Exists);
    }
}
