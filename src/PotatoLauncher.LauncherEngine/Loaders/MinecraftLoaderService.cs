using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PotatoLauncher.Core.Models;

namespace PotatoLauncher.LauncherEngine.Loaders;

/// <summary>
/// Reads official Fabric/Quilt metadata and stores a Mojang-compatible launch profile
/// inside the target instance. The regular Minecraft installer then resolves inheritsFrom.
/// </summary>
// AI_AGENT_LOADERS: Add or fix Fabric/Quilt behavior here.
// Profile requests and validation are in PrepareProfileAsync;
// latest-version selection is in GetLatestVersionAsync.
public sealed class MinecraftLoaderService
{
    private const int MaxMetadataBytes = 8 * 1024 * 1024;
    private static readonly Regex SafeToken = new(
        "^[A-Za-z0-9._+\\-]{1,128}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly HttpClient _http;

    public MinecraftLoaderService(HttpClient http) =>
        _http = http ?? throw new ArgumentNullException(nameof(http));

    public async Task<IReadOnlyList<LoaderVersion>> GetVersionsAsync(
        MinecraftLoaderKind loader,
        string minecraftVersion,
        CancellationToken cancellationToken = default)
    {
        ValidateLoader(loader);
        ValidateToken(minecraftVersion, "версия Minecraft");

        var uri = BuildVersionsUri(loader, minecraftVersion);
        using var document = await GetJsonAsync(uri, cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Сервис загрузчика вернул неожиданный формат списка версий.");

        var results = new List<LoaderVersion>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var loaderInfo = GetProperty(item, "loader");
            var version = ReadString(loaderInfo, "version");
            if (string.IsNullOrWhiteSpace(version) || !SafeToken.IsMatch(version) || !seen.Add(version))
                continue;

            results.Add(new LoaderVersion(version, ReadBoolean(loaderInfo, "stable")));
            if (results.Count >= 100)
                break;
        }

        return results;
    }

    public async Task<string> GetLatestVersionAsync(
        MinecraftLoaderKind loader,
        string minecraftVersion,
        CancellationToken cancellationToken = default)
    {
        var versions = await GetVersionsAsync(loader, minecraftVersion, cancellationToken);
        return versions.FirstOrDefault(x => x.Stable)?.Version
            ?? versions.FirstOrDefault()?.Version
            ?? throw new InvalidDataException($"Для {loader} и Minecraft {minecraftVersion} нет доступных версий.");
    }

    public async Task<VersionEntry> PrepareProfileAsync(
        MinecraftLoaderKind loader,
        string minecraftVersion,
        string loaderVersion,
        string gameDirectory,
        CancellationToken cancellationToken = default)
    {
        ValidateLoader(loader);
        ValidateToken(minecraftVersion, "версия Minecraft");
        ValidateToken(loaderVersion, "версия загрузчика");

        var profileUri = BuildProfileUri(loader, minecraftVersion, loaderVersion);
        var expectedPrefix = loader == MinecraftLoaderKind.Fabric ? "fabric-loader-" : "quilt-loader-";
        var expectedId = expectedPrefix + loaderVersion + "-" + minecraftVersion;
        var versionsDirectory = Path.Combine(Path.GetFullPath(gameDirectory), "versions", expectedId);
        Directory.CreateDirectory(versionsDirectory);
        var destination = Path.Combine(versionsDirectory, expectedId + ".json");

        // A previously installed loader profile is sufficient for an offline launch.
        if (File.Exists(destination))
        {
            try
            {
                using var cached = JsonDocument.Parse(await File.ReadAllTextAsync(destination, cancellationToken));
                ValidateProfile(cached.RootElement, expectedId, minecraftVersion);
                return CreateProfileEntry(loader, minecraftVersion, loaderVersion, expectedId, profileUri);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                // A stale or damaged cached profile is refreshed below. The old file is
                // left untouched until a fully validated replacement has been received.
            }
        }

        using var document = await GetJsonAsync(profileUri, cancellationToken);
        ValidateProfile(document.RootElement, expectedId, minecraftVersion);

        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            var bytes = Encoding.UTF8.GetBytes(document.RootElement.GetRawText());
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            File.Move(temporary, destination, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }

        return CreateProfileEntry(loader, minecraftVersion, loaderVersion, expectedId, profileUri);
    }

    private static void ValidateProfile(JsonElement root, string expectedId, string minecraftVersion)
    {
        var id = ReadString(root, "id");
        var inheritsFrom = ReadString(root, "inheritsFrom");
        var mainClass = ReadString(root, "mainClass");
        var libraries = GetProperty(root, "libraries");

        if (!string.Equals(id, expectedId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ID профиля загрузчика не соответствует запрошенной версии.");
        if (!string.Equals(inheritsFrom, minecraftVersion, StringComparison.Ordinal))
            throw new InvalidDataException("Профиль загрузчика наследует не выбранную версию Minecraft.");
        if (string.IsNullOrWhiteSpace(mainClass))
            throw new InvalidDataException("Профиль загрузчика не содержит mainClass.");
        if (libraries.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Профиль загрузчика не содержит корректный список libraries.");
    }

    private static VersionEntry CreateProfileEntry(
        MinecraftLoaderKind loader,
        string minecraftVersion,
        string loaderVersion,
        string id,
        Uri profileUri)
    {
        var display = loader == MinecraftLoaderKind.Fabric ? "Fabric" : "Quilt";
        return new VersionEntry(
            id,
            $"{display} {loaderVersion} · Minecraft {minecraftVersion}",
            VersionKind.Local,
            loader.ToString().ToLowerInvariant(),
            VersionSource.Mojang,
            profileUri,
            null,
            null,
            null,
            null,
            true,
            true,
            null);
    }

    private async Task<JsonDocument> GetJsonAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("PotatoLauncher/2.0");
        using var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("Сервис загрузчика перенаправил запрос за пределы HTTPS.");
        if (response.Content.Headers.ContentLength is > MaxMetadataBytes)
            throw new InvalidDataException("Метаданные загрузчика превышают 8 MiB.");

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (bytes.Length > MaxMetadataBytes)
            throw new InvalidDataException("Метаданные загрузчика превышают 8 MiB.");

        try
        {
            return JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Сервис загрузчика вернул некорректный JSON.", ex);
        }
    }

    private static Uri BuildVersionsUri(MinecraftLoaderKind loader, string minecraftVersion)
    {
        var escapedVersion = Uri.EscapeDataString(minecraftVersion);
        return loader switch
        {
            MinecraftLoaderKind.Fabric => new Uri($"https://meta.fabricmc.net/v2/versions/loader/{escapedVersion}"),
            MinecraftLoaderKind.Quilt => new Uri($"https://meta.quiltmc.org/v3/versions/loader/{escapedVersion}"),
            _ => throw new NotSupportedException("Для Vanilla список загрузчиков не требуется.")
        };
    }

    private static Uri BuildProfileUri(
        MinecraftLoaderKind loader, string minecraftVersion, string loaderVersion)
    {
        var game = Uri.EscapeDataString(minecraftVersion);
        var selectedLoader = Uri.EscapeDataString(loaderVersion);
        return loader switch
        {
            MinecraftLoaderKind.Fabric => new Uri($"https://meta.fabricmc.net/v2/versions/loader/{game}/{selectedLoader}/profile/json"),
            MinecraftLoaderKind.Quilt => new Uri($"https://meta.quiltmc.org/v3/versions/loader/{game}/{selectedLoader}/profile/json"),
            _ => throw new NotSupportedException("Vanilla не использует loader profile.")
        };
    }

    private static JsonElement GetProperty(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            ? value
            : default;

    private static string? ReadString(JsonElement element, string property)
    {
        var value = GetProperty(element, property);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static bool ReadBoolean(JsonElement element, string property)
    {
        var value = GetProperty(element, property);
        return value.ValueKind == JsonValueKind.True;
    }

    private static void ValidateLoader(MinecraftLoaderKind loader)
    {
        if (loader is not (MinecraftLoaderKind.Fabric or MinecraftLoaderKind.Quilt))
            throw new NotSupportedException($"Загрузчик {loader} пока не поддерживается.");
    }

    private static void ValidateToken(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || !SafeToken.IsMatch(value))
            throw new InvalidDataException($"Некорректное значение: {label}.");
    }
}
