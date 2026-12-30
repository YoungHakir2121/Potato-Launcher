using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Infrastructure.Storage;

/// <summary>Persists one validated manifest per instance using atomic replacement.</summary>
// AI_AGENT_PERSISTENCE: Instance JSON validation and atomic save/delete logic live here.
// Read the manifest with LoadAsync, write with SaveAsync, and remove with DeleteAsync.
// Keep validation in sync with GameInstance and the UI's instance operations.
public sealed class JsonInstanceStore : IInstanceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Regex SafeIdentifier = new(
        "^[A-Za-z0-9._+\\-]{1,128}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly string _instancesRoot;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonInstanceStore(string instancesRoot) =>
        _instancesRoot = Path.GetFullPath(instancesRoot);

    public async Task<IReadOnlyList<GameInstance>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!Directory.Exists(_instancesRoot))
                return Array.Empty<GameInstance>();

            var instances = new List<GameInstance>();
            foreach (var directory in Directory.EnumerateDirectories(_instancesRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!Guid.TryParse(Path.GetFileName(directory), out var directoryId))
                    continue;

                var manifest = Path.Combine(directory, "instance.json");
                if (!File.Exists(manifest))
                    continue;

                var info = new FileInfo(manifest);
                if (info.Length > 64 * 1024)
                    throw new InvalidDataException($"Манифест экземпляра слишком большой: {manifest}");

                await using var stream = new FileStream(
                    manifest, FileMode.Open, FileAccess.Read, FileShare.Read,
                    16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var instance = await JsonSerializer.DeserializeAsync<GameInstance>(
                    stream, JsonOptions, cancellationToken)
                    ?? throw new InvalidDataException($"Пустой манифест экземпляра: {manifest}");

                Validate(instance);
                if (instance.Id != directoryId)
                    throw new InvalidDataException($"ID экземпляра не совпадает с именем каталога: {manifest}");

                instances.Add(instance);
            }

            return instances
                .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(x => x.CreatedAtUtc)
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(GameInstance instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        Validate(instance);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.Combine(_instancesRoot, instance.Id.ToString("N"));
            Directory.CreateDirectory(directory);

            var destination = Path.Combine(directory, "instance.json");
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var stream = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    16 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await JsonSerializer.SerializeAsync(stream, instance, JsonOptions, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }

                File.Move(temporary, destination, true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(Guid instanceId, CancellationToken cancellationToken = default)
    {
        if (instanceId == Guid.Empty)
            throw new ArgumentException("У экземпляра должен быть непустой GUID.", nameof(instanceId));

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.Combine(_instancesRoot, instanceId.ToString("N"));
            if (!Directory.Exists(directory))
                return;

            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                Directory.Delete(directory, true);
            }, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void Validate(GameInstance instance)
    {
        if (instance.Id == Guid.Empty)
            throw new InvalidDataException("У экземпляра должен быть непустой GUID.");
        if (string.IsNullOrWhiteSpace(instance.Name) || instance.Name.Length > 48 ||
            instance.Name.Any(char.IsControl) || !string.Equals(instance.Name, instance.Name.Trim(), StringComparison.Ordinal))
            throw new InvalidDataException("Имя экземпляра должно содержать от 1 до 48 символов без управляющих символов.");
        if (!SafeIdentifier.IsMatch(instance.MinecraftVersionId))
            throw new InvalidDataException("Некорректный ID версии Minecraft.");

        if (instance.JavaExecutable is { Length: > 2048 } ||
            (instance.JavaExecutable is not null && instance.JavaExecutable.Any(char.IsControl)))
            throw new InvalidDataException("The selected Java executable path is invalid.");

        if (instance.GameDirectory is { Length: > 2048 } ||
            (instance.GameDirectory is not null &&
             (instance.GameDirectory.Any(char.IsControl) || !Path.IsPathFullyQualified(instance.GameDirectory))))
            throw new InvalidDataException("The instance game directory must be a valid absolute path.");

        if (instance.MemoryMb is < 512 or > 32768)
            throw new InvalidDataException("Instance memory must be between 512 MiB and 32768 MiB.");

        if (instance.Loader == MinecraftLoaderKind.Vanilla)
        {
            if (!string.IsNullOrWhiteSpace(instance.LoaderVersion))
                throw new InvalidDataException("Vanilla-экземпляр не должен иметь версию загрузчика.");
        }
        else if (instance.Loader is MinecraftLoaderKind.Fabric or MinecraftLoaderKind.Quilt)
        {
            if (string.IsNullOrWhiteSpace(instance.LoaderVersion) || !SafeIdentifier.IsMatch(instance.LoaderVersion))
                throw new InvalidDataException("Некорректная версия загрузчика.");
        }
        else
        {
            throw new InvalidDataException("Неизвестный тип загрузчика.");
        }
    }
}
