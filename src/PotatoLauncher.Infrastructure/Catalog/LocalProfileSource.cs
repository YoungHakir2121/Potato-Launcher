using System.Text.Json;
using System.Text.RegularExpressions;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Infrastructure.Catalog;

/// <summary>Discovers already-installed version profiles without depending on the Mojang network.</summary>
public sealed class LocalProfileSource : IVersionSource
{
    private static readonly Regex SafeId = new("^[A-Za-z0-9._-]{1,64}$", RegexOptions.Compiled);
    private readonly string _versionsDirectory;

    public VersionSource Source => VersionSource.LocalProfile;

    public LocalProfileSource(string versionsDirectory) =>
        _versionsDirectory = Path.GetFullPath(versionsDirectory);

    public Task<VersionSourceResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(_versionsDirectory))
            return Task.FromResult(new VersionSourceResult(Source, Array.Empty<VersionEntry>()));

        var entries = new List<VersionEntry>();

        foreach (var directory in Directory.EnumerateDirectories(_versionsDirectory))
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
                using var document = JsonDocument.Parse(File.ReadAllText(metadataPath),
                    new JsonDocumentOptions { MaxDepth = 32 });
                var root = document.RootElement;
                var rawType = root.TryGetProperty("type", out var typeValue) &&
                              typeValue.ValueKind == JsonValueKind.String
                    ? typeValue.GetString() ?? "unknown"
                    : "unknown";
                var jarPath = Path.Combine(directory, id + ".jar");
                var installed = File.Exists(jarPath);

                entries.Add(new VersionEntry(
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
                    installed ? null : "Профиль найден, но клиентский JAR отсутствует." ));
            }
            catch (JsonException)
            {
                // A damaged local profile must not prevent the rest of the catalog from loading.
            }
            catch (IOException)
            {
                // Files may be in use while Minecraft or another launcher is running.
            }
        }

        return Task.FromResult(new VersionSourceResult(Source, entries));
    }
}
