using System.Text.Json;
using System.Text.Json.Serialization;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Infrastructure.Storage;

public sealed class JsonVersionCatalogStore : IVersionCatalogStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _filePath;

    public JsonVersionCatalogStore(string filePath) =>
        _filePath = Path.GetFullPath(filePath);

    public async Task<VersionCatalogSnapshot?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
            return null;

        try
        {
            await using var stream = new FileStream(
                _filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                32 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

            return await JsonSerializer.DeserializeAsync<VersionCatalogSnapshot>(
                stream, JsonOptions, cancellationToken);
        }
        catch (JsonException)
        {
            PreserveDamagedFile();
            return null;
        }
    }

    public async Task SaveAsync(VersionCatalogSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(_filePath)
            ?? throw new InvalidOperationException("Catalog path has no parent directory.");
        Directory.CreateDirectory(directory);

        var temporary = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                32 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, snapshot, JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporary, _filePath, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private void PreserveDamagedFile()
    {
        try
        {
            var backup = _filePath + ".corrupt-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
            File.Copy(_filePath, backup, false);
        }
        catch (IOException)
        {
            // The original remains untouched and can still be inspected manually.
        }
        catch (UnauthorizedAccessException)
        {
            // The original remains untouched and can still be inspected manually.
        }
    }
}
