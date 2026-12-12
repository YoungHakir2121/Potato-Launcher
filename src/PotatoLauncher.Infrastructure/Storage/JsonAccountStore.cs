using System.Text.Json;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Infrastructure.Storage;

public sealed class JsonAccountStore : IAccountStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _filePath;

    public JsonAccountStore(string filePath) => _filePath = Path.GetFullPath(filePath);

    public async Task<IReadOnlyList<OfflineAccount>> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath))
            return Array.Empty<OfflineAccount>();

        try
        {
            await using var stream = new FileStream(
                _filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

            return await JsonSerializer.DeserializeAsync<List<OfflineAccount>>(stream, Options, cancellationToken)
                ?? [];
        }
        catch (JsonException)
        {
            try
            {
                File.Copy(_filePath,
                    _filePath + ".corrupt-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss"), false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            return Array.Empty<OfflineAccount>();
        }
    }

    public async Task SaveAsync(IReadOnlyList<OfflineAccount> accounts, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(_filePath)
            ?? throw new InvalidOperationException("Account path has no parent directory.");
        Directory.CreateDirectory(directory);

        var temporary = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                16 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, accounts, Options, cancellationToken);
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
}
