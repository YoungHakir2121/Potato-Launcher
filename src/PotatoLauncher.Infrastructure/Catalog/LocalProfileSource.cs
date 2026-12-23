using System.Text.Json;
using System.Text.RegularExpressions;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Infrastructure.Catalog;

/// <summary>Discovers already-installed version profiles across the launcher and imported instance roots.</summary>
public sealed class LocalProfileSource : IVersionSource
{
    private static readonly Regex SafeId = new("^[A-Za-z0-9._-]{1,64}$", RegexOptions.Compiled);
    private readonly string[] _versionsDirectories;

    public VersionSource Source => VersionSource.LocalProfile;

    public LocalProfileSource(string versionsDirectory)
        : this([versionsDirectory])
    {
    }

    public LocalProfileSource(IEnumerable<string> versionsDirectories)
    {
        ArgumentNullException.ThrowIfNull(versionsDirectories);
        _versionsDirectories = versionsDirectories
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public Task<VersionSourceResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entries = new Dictionary<string, VersionEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var versionsDirectory in _versionsDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(versionsDirectory))
                continue;

            string[] profileDirectories;
            try
            {
                profileDirectories = Directory.EnumerateDirectories(versionsDirectory).ToArray();
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var directory in profileDirectories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var id = Path.GetFileName(directory);
                if (!SafeId.IsMatch(id))
                    continue;

                var metadataPath = Path.Combine(directory, id + ".json");
                if (!File.Exists(metadataPath))
                    continue;

                try
                {
                    using var document = JsonDocument.Parse(
                        File.ReadAllText(metadataPath),
                        new JsonDocumentOptions { MaxDepth = 32 });
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object ||
                        (root.TryGetProperty("id", out var declaredId) &&
                         declaredId.ValueKind == JsonValueKind.String &&
                         !string.Equals(declaredId.GetString(), id, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    var rawType = root.TryGetProperty("type", out var typeValue) &&
                                  typeValue.ValueKind == JsonValueKind.String
                        ? typeValue.GetString() ?? "unknown"
                        : "unknown";
                    var jarPath = Path.Combine(directory, id + ".jar");
                    var installed = File.Exists(jarPath);

                    entries[id] = new VersionEntry(
                        id,
                        id,
                        VersionKind.Local,
                        rawType,
                        Source,
                        null,
                        null,
                        null,
                        null,
                        null,
                        true,
                        installed,
                        installed ? null : "Профиль найден локально; при запуске недостающие файлы будут проверены.");
                }
                catch (JsonException)
                {
                    // A damaged local profile must not prevent the rest of the catalog from loading.
                }
                catch (IOException)
                {
                    // Files may be in use while Minecraft or another launcher is running.
                }
                catch (UnauthorizedAccessException)
                {
                    // Ignore inaccessible profiles and continue reading other instance roots.
                }
            }
        }

        return Task.FromResult(new VersionSourceResult(Source, entries.Values.ToArray()));
    }
}
