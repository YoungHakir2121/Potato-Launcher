using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;
using PotatoLauncher.Core.Services;

namespace PotatoLauncher.Infrastructure.Storage;

public sealed record LegacyMigrationResult(
    IReadOnlyList<string> GameDirectories,
    IReadOnlyList<string> Messages);

/// <summary>
/// Non-destructively imports data from the 0.61 application. Existing game folders are
/// referenced in-place by the new instance records; no saves, settings or game files
/// are moved or deleted during migration.
/// </summary>
// AI_AGENT_MIGRATION: Start at MigrateAsync for legacy 0.x account and instance import.
// Unsupported loader manifests are intentionally left untouched and reported by Messages.
public sealed class LegacyDataMigrationService
{
    private const int MaximumSettingsBytes = 128 * 1024;
    private const int MaximumInstanceManifestBytes = 64 * 1024;
    private static readonly System.Text.RegularExpressions.Regex SafeVersionId =
        new("^[A-Za-z0-9._-]{1,64}$", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex SafeLoaderVersion =
        new("^[A-Za-z0-9._+\\-]{1,128}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public async Task<LegacyMigrationResult> MigrateAsync(
        LauncherPaths paths,
        string applicationDirectory,
        IAccountStore accountStore,
        IInstanceStore instanceStore,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(accountStore);
        ArgumentNullException.ThrowIfNull(instanceStore);

        var messages = new List<string>();
        var legacyRoots = GetLegacyRoots(paths, applicationDirectory);
        var settings = ReadLegacySettings(legacyRoots, messages);

        var accounts = await accountStore.LoadAsync(cancellationToken);
        if (accounts.Count == 0 && settings is not null)
        {
            var migratedAccount = CreateLegacyAccount(settings);
            if (migratedAccount is not null)
            {
                await accountStore.SaveAsync([migratedAccount], cancellationToken);
                messages.Add($"Imported the offline profile '{migratedAccount.Name}'.");
            }
        }

        var instances = (await instanceStore.LoadAsync(cancellationToken)).ToList();
        var knownDirectories = new HashSet<string>(
            instances.Where(x => !string.IsNullOrWhiteSpace(x.GameDirectory))
                .Select(x => NormalizePath(x.GameDirectory!)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var legacyRoot in legacyRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var legacyInstancesRoot = Path.Combine(legacyRoot, "instances");
            foreach (var instanceDirectory in SafeEnumerateDirectories(legacyInstancesRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var manifestPath = Path.Combine(instanceDirectory, "potato-instance.json");
                if (!File.Exists(manifestPath))
                    continue;

                try
                {
                    if (new FileInfo(manifestPath).Length > MaximumInstanceManifestBytes)
                        throw new InvalidDataException("Legacy instance manifest exceeds 64 KiB.");

                    using var document = JsonDocument.Parse(
                        await File.ReadAllBytesAsync(manifestPath, cancellationToken),
                        new JsonDocumentOptions { MaxDepth = 32 });
                    var root = document.RootElement;
                    var version = ReadString(root, "minecraftVersion");
                    if (string.IsNullOrWhiteSpace(version) || !SafeVersionId.IsMatch(version))
                        throw new InvalidDataException("Legacy instance has an invalid Minecraft version ID.");

                    var loaderText = (ReadString(root, "loader") ?? "vanilla").Trim().ToLowerInvariant();
                    var loader = loaderText switch
                    {
                        "vanilla" or "" => MinecraftLoaderKind.Vanilla,
                        "fabric" => MinecraftLoaderKind.Fabric,
                        "quilt" => MinecraftLoaderKind.Quilt,
                        _ => (MinecraftLoaderKind?)null
                    };
                    if (loader is null)
                    {
                        messages.Add(
                            $"Kept legacy instance '{Path.GetFileName(instanceDirectory)}' in place; loader '{loaderText}' is not supported by the current launcher.");
                        continue;
                    }

                    var loaderVersion = ReadString(root, "loaderVersion");
                    if (loader != MinecraftLoaderKind.Vanilla &&
                        (string.IsNullOrWhiteSpace(loaderVersion) || !SafeLoaderVersion.IsMatch(loaderVersion)))
                    {
                        messages.Add(
                            $"Kept legacy instance '{Path.GetFileName(instanceDirectory)}' in place; its loader version could not be validated.");
                        continue;
                    }

                    var fullGameDirectory = NormalizePath(instanceDirectory);
                    if (!knownDirectories.Add(fullGameDirectory))
                        continue;

                    var id = Guid.TryParse(Path.GetFileName(instanceDirectory), out var legacyId)
                        ? legacyId
                        : StableIdFromPath(fullGameDirectory);
                    if (instances.Any(x => x.Id == id))
                    {
                        messages.Add(
                            $"Kept legacy instance '{Path.GetFileName(instanceDirectory)}' in place; its ID conflicts with an existing instance.");
                        continue;
                    }

                    var name = SanitizeInstanceName(ReadString(root, "name"), Path.GetFileName(instanceDirectory));
                    var migrated = new GameInstance(
                        id,
                        name,
                        version,
                        loader.Value,
                        loader == MinecraftLoaderKind.Vanilla ? null : loaderVersion,
                        DateTimeOffset.UtcNow,
                        null,
                        fullGameDirectory,
                        FindLegacyMemory(settings));

                    await instanceStore.SaveAsync(migrated, cancellationToken);
                    instances.Add(migrated);
                    messages.Add($"Imported legacy instance '{name}' without moving its game files.");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
                {
                    messages.Add($"Could not import legacy instance '{Path.GetFileName(instanceDirectory)}': {ex.Message}. Its files were left untouched.");
                }
            }
        }

        // Older non-modpack installs used one shared game directory. Keep that folder
        // in place and expose it as a new Vanilla instance instead of copying multi-GB worlds.
        foreach (var gameDirectory in GetLegacyGameDirectories(paths, legacyRoots, settings))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullGameDirectory = NormalizePath(gameDirectory);
            if (!knownDirectories.Add(fullGameDirectory))
                continue;

            var version = ResolveLegacyVersion(fullGameDirectory, settings?.SelectedVersion);
            if (version is null)
            {
                messages.Add($"Found legacy game data at '{fullGameDirectory}', but no usable local Minecraft profile was identified. The files were left untouched.");
                continue;
            }

            var id = StableIdFromPath(fullGameDirectory);
            if (instances.Any(x => x.Id == id))
                continue;

            var migrated = new GameInstance(
                id,
                "Legacy game",
                version,
                MinecraftLoaderKind.Vanilla,
                null,
                DateTimeOffset.UtcNow,
                FindLegacyJavaPath(settings),
                fullGameDirectory,
                FindLegacyMemory(settings));

            await instanceStore.SaveAsync(migrated, cancellationToken);
            instances.Add(migrated);
            messages.Add($"Imported the existing game folder for Minecraft {version}; saves and configuration remain in their original location.");
        }

        var gameDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            NormalizePath(paths.GameDirectory)
        };
        foreach (var instance in instances)
        {
            var path = string.IsNullOrWhiteSpace(instance.GameDirectory)
                ? Path.Combine(paths.InstancesDirectory, instance.Id.ToString("N"), "game")
                : instance.GameDirectory;
            gameDirectories.Add(NormalizePath(path));
        }

        return new LegacyMigrationResult(gameDirectories.ToArray(), messages);
    }

    private static IReadOnlyList<string> GetLegacyRoots(LauncherPaths paths, string applicationDirectory)
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var portableRoot = Path.Combine(applicationDirectory, "data");

        if (File.Exists(Path.Combine(applicationDirectory, "portable.flag")))
            Add(paths.Root);
        Add(portableRoot);
        Add(Path.Combine(local, "PotatoLauncher"));
        Add(Path.Combine(roaming, "PotatoLauncher"));
        Add(paths.Root);
        return roots;

        void Add(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                var normalized = NormalizePath(path);
                if (seen.Add(normalized))
                    roots.Add(normalized);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Invalid optional legacy roots are ignored; the rest of the migration continues.
            }
        }
    }

    private static LegacySettings? ReadLegacySettings(
        IEnumerable<string> roots,
        ICollection<string> messages)
    {
        foreach (var root in roots)
        {
            var settingsPath = Path.Combine(root, "settings.json");
            if (!File.Exists(settingsPath))
                continue;

            try
            {
                var info = new FileInfo(settingsPath);
                if (info.Length > MaximumSettingsBytes)
                    throw new InvalidDataException("Legacy settings exceed 128 KiB.");

                using var document = JsonDocument.Parse(File.ReadAllBytes(settingsPath));
                var json = document.RootElement;
                if (json.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Legacy settings are not a JSON object.");

                return new LegacySettings(
                    ReadString(json, "PlayerName"),
                    ReadString(json, "OfflineUuid"),
                    ReadString(json, "JavaPath"),
                    ReadString(json, "Java8Path"),
                    ReadString(json, "Java17Path"),
                    ReadString(json, "Java21Path"),
                    ReadString(json, "Java25Path"),
                    ReadString(json, "GameDirectory"),
                    ReadString(json, "SelectedVersion"),
                    ReadInt(json, "PreferredJavaMajor"),
                    ReadInt(json, "MemoryMb"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                messages.Add($"Legacy settings at '{settingsPath}' could not be read: {ex.Message}. The original file was left untouched.");
            }
        }

        return null;
    }

    private static OfflineAccount? CreateLegacyAccount(LegacySettings settings)
    {
        var name = settings.PlayerName?.Trim();
        if (string.IsNullOrWhiteSpace(name) ||
            !new OfflineAccountService().IsValidName(name) ||
            string.IsNullOrWhiteSpace(settings.OfflineUuid))
            return null;

        var expectedUuid = OfflineAccountService.CreateJavaOfflineUuid(name);
        if (!string.Equals(NormalizeUuid(settings.OfflineUuid), NormalizeUuid(expectedUuid), StringComparison.OrdinalIgnoreCase))
            return null;

        var now = DateTimeOffset.UtcNow;
        return new OfflineAccount(Guid.NewGuid(), name, expectedUuid, now, now);
    }

    private static IEnumerable<string> GetLegacyGameDirectories(
        LauncherPaths paths,
        IEnumerable<string> roots,
        LegacySettings? settings)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings?.GameDirectory))
        {
            try
            {
                var configured = Environment.ExpandEnvironmentVariables(settings.GameDirectory);
                if (!Path.IsPathFullyQualified(configured))
                    throw new ArgumentException("Legacy custom game directory must be absolute.");
                var custom = NormalizePath(configured);
                if (Directory.Exists(custom))
                    candidates.Add(custom);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Continue with the documented default locations.
            }
        }

        candidates.AddRange(roots.Select(root => Path.Combine(root, "game")));
        candidates.Add(paths.GameDirectory);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (!Directory.Exists(candidate) || !Directory.Exists(Path.Combine(candidate, "versions")))
                continue;
            string normalized;
            try { normalized = NormalizePath(candidate); }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { continue; }
            if (seen.Add(normalized))
                yield return normalized;
        }
    }

    private static string? ResolveLegacyVersion(string gameDirectory, string? configuredVersion)
    {
        if (!string.IsNullOrWhiteSpace(configuredVersion) && SafeVersionId.IsMatch(configuredVersion))
        {
            var configuredJson = Path.Combine(gameDirectory, "versions", configuredVersion, configuredVersion + ".json");
            if (File.Exists(configuredJson))
                return configuredVersion;
        }

        var candidates = new List<(string Id, DateTime LastWriteUtc)>();
        foreach (var directory in SafeEnumerateDirectories(Path.Combine(gameDirectory, "versions")))
        {
            var id = Path.GetFileName(directory);
            if (!SafeVersionId.IsMatch(id))
                continue;
            var metadata = Path.Combine(directory, id + ".json");
            if (!File.Exists(metadata))
                continue;
            try { candidates.Add((id, File.GetLastWriteTimeUtc(metadata))); }
            catch (IOException) { }
        }

        return candidates.OrderByDescending(x => x.LastWriteUtc).Select(x => x.Id).FirstOrDefault();
    }

    private static int? FindLegacyMemory(LegacySettings? settings) =>
        settings?.MemoryMb is >= 512 and <= 32768 ? settings.MemoryMb : null;

    private static string? FindLegacyJavaPath(LegacySettings? settings)
    {
        if (settings is null)
            return null;

        var preferred = settings.PreferredJavaMajor switch
        {
            8 => settings.Java8Path,
            17 => settings.Java17Path,
            21 => settings.Java21Path,
            25 => settings.Java25Path,
            _ => null
        };

        foreach (var candidate in new[] { preferred, settings.JavaPath, settings.Java8Path, settings.Java17Path, settings.Java21Path, settings.Java25Path })
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;
            try
            {
                var configured = Environment.ExpandEnvironmentVariables(candidate.Trim());
                if (!Path.IsPathFullyQualified(configured))
                    continue;
                var expanded = Path.GetFullPath(configured);
                if (File.Exists(expanded))
                    return expanded;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Ignore unusable Java paths; JavaRuntimeManager will discover or install a valid runtime.
            }
        }

        return null;
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int ReadInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.TryGetInt32(out var number)
            ? number
            : 0;

    private static string SanitizeInstanceName(string? value, string fallback)
    {
        var name = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        name = new string(name.Where(ch => !char.IsControl(ch)).ToArray());
        if (name.Length > 48)
            name = name[..48];
        return string.IsNullOrWhiteSpace(name) ? "Imported instance" : name;
    }

    private static string NormalizeUuid(string value) =>
        new(value.Where(Uri.IsHexDigit).Select(char.ToLowerInvariant).ToArray());

    private static string NormalizePath(string path) => Path.GetFullPath(
        Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));

    private static Guid StableIdFromPath(string path)
    {
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes("PotatoLauncher.LegacyInstance:" + path.ToUpperInvariant()));
        return new Guid(bytes);
    }

    private static IReadOnlyList<string> SafeEnumerateDirectories(string path)
    {
        if (!Directory.Exists(path))
            return Array.Empty<string>();

        try
        {
            return Directory.EnumerateDirectories(path).ToArray();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private sealed record LegacySettings(
        string? PlayerName,
        string? OfflineUuid,
        string? JavaPath,
        string? Java8Path,
        string? Java17Path,
        string? Java21Path,
        string? Java25Path,
        string? GameDirectory,
        string? SelectedVersion,
        int PreferredJavaMajor,
        int MemoryMb);
}
