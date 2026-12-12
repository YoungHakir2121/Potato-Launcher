using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;

namespace PotatoLauncher.Infrastructure.Catalog;

/// <summary>Downloads and validates the official Mojang v2 version manifest.</summary>
public sealed class MojangManifestSource : IVersionSource
{
    public static readonly Uri DefaultManifestUri =
        new("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json");

    private const int MaxManifestBytes = 8 * 1024 * 1024;
    private const int MaxAttempts = 3;
    private static readonly Regex SafeId = new("^[A-Za-z0-9._-]{1,64}$", RegexOptions.Compiled);
    private static readonly Regex Sha1Pattern = new("^[a-fA-F0-9]{40}$", RegexOptions.Compiled);
    private readonly HttpClient _httpClient;
    private readonly Uri _manifestUri;

    public VersionSource Source => VersionSource.Mojang;

    public MojangManifestSource(HttpClient httpClient, Uri? manifestUri = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _manifestUri = manifestUri ?? DefaultManifestUri;

        if (_manifestUri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Mojang manifest URL must use HTTPS.", nameof(manifestUri));
    }

    public async Task<VersionSourceResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        var json = await DownloadManifestAsync(cancellationToken);
        return ParseManifest(json, DateTimeOffset.UtcNow);
    }

    public static VersionSourceResult ParseManifest(string json, DateTimeOffset fetchedAtUtc)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("versions", out var versionsElement) ||
            versionsElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Mojang manifest does not contain a versions array.");

        string? latestRelease = ReadLatestId(root, "release");
        string? latestSnapshot = ReadLatestId(root, "snapshot");
        var entries = new List<VersionEntry>();

        foreach (var item in versionsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var id = ReadString(item, "id");
            var rawType = ReadString(item, "type");
            if (string.IsNullOrWhiteSpace(id) || !SafeId.IsMatch(id) || string.IsNullOrWhiteSpace(rawType))
                continue;

            Uri? metadataUri = null;
            var url = ReadString(item, "url");
            if (Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) &&
                parsedUri.Scheme == Uri.UriSchemeHttps)
                metadataUri = parsedUri;

            var sha1 = ReadString(item, "sha1");
            if (!Sha1Pattern.IsMatch(sha1 ?? string.Empty))
                sha1 = null;

            entries.Add(new VersionEntry(
                id,
                id,
                MapKind(rawType),
                rawType,
                VersionSource.Mojang,
                metadataUri,
                sha1,
                ReadDate(item, "releaseTime"),
                ReadDate(item, "time"),
                ReadInt(item, "complianceLevel"),
                false,
                metadataUri is not null,
                metadataUri is null ? "Нет проверенной HTTPS-ссылки на метаданные версии." : null));
        }

        if (entries.Count == 0)
            throw new InvalidDataException("Mojang manifest contains no valid version entries.");

        var ids = entries.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (latestRelease is not null && !ids.Contains(latestRelease))
            throw new InvalidDataException("Mojang latest.release refers to a missing version.");
        if (latestSnapshot is not null && !ids.Contains(latestSnapshot))
            throw new InvalidDataException("Mojang latest.snapshot refers to a missing version.");

        return new VersionSourceResult(
            VersionSource.Mojang,
            entries,
            latestRelease,
            latestSnapshot,
            fetchedAtUtc);
    }

    private async Task<string> DownloadManifestAsync(CancellationToken cancellationToken)
    {
        Exception? lastError = null;

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var request = new HttpRequestMessage(HttpMethod.Get, _manifestUri);
            request.Headers.UserAgent.ParseAdd("PotatoLauncher/2.0");

            try
            {
                using var response = await _httpClient.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                if (ShouldRetry(response.StatusCode) && attempt < MaxAttempts - 1)
                {
                    await Task.Delay(GetRetryDelay(response, attempt), cancellationToken);
                    continue;
                }

                response.EnsureSuccessStatusCode();

                if (response.Content.Headers.ContentLength is > MaxManifestBytes)
                    throw new InvalidDataException("Mojang manifest exceeds the 8 MiB size limit.");

                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var output = new MemoryStream();
                var buffer = new byte[32 * 1024];

                while (true)
                {
                    var read = await input.ReadAsync(buffer, cancellationToken);
                    if (read == 0)
                        break;

                    if (output.Length + read > MaxManifestBytes)
                        throw new InvalidDataException("Mojang manifest exceeds the 8 MiB size limit.");

                    output.Write(buffer, 0, read);
                }

                return System.Text.Encoding.UTF8.GetString(output.ToArray());
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested && attempt < MaxAttempts - 1)
            {
                lastError = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken);
            }
            catch (HttpRequestException ex) when (attempt < MaxAttempts - 1)
            {
                lastError = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken);
            }
            catch (IOException ex) when (attempt < MaxAttempts - 1)
            {
                lastError = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken);
            }
        }

        throw new HttpRequestException("Could not download the Mojang version manifest after three attempts.", lastError);
    }

    private static bool ShouldRetry(HttpStatusCode status) =>
        status == HttpStatusCode.RequestTimeout ||
        (int)status == 429 ||
        (int)status >= 500;

    private static TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
            return TimeSpan.FromSeconds(Math.Clamp(delta.TotalSeconds, 0.25, 10));

        if (retryAfter?.Date is { } date)
            return TimeSpan.FromSeconds(Math.Clamp((date - DateTimeOffset.UtcNow).TotalSeconds, 0.25, 10));

        return TimeSpan.FromMilliseconds(500 * (attempt + 1));
    }

    private static string? ReadLatestId(JsonElement root, string key)
    {
        if (!root.TryGetProperty("latest", out var latest) ||
            latest.ValueKind != JsonValueKind.Object ||
            !latest.TryGetProperty(key, out var value) ||
            value.ValueKind != JsonValueKind.String)
            return null;

        var id = value.GetString();
        return !string.IsNullOrWhiteSpace(id) && SafeId.IsMatch(id) ? id : null;
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static DateTimeOffset? ReadDate(JsonElement element, string property)
    {
        var value = ReadString(element, property);
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;
    }

    private static int? ReadInt(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    private static VersionKind MapKind(string rawType) => rawType switch
    {
        "release" => VersionKind.Release,
        "snapshot" => VersionKind.Snapshot,
        "old_beta" => VersionKind.OldBeta,
        "old_alpha" => VersionKind.OldAlpha,
        _ => VersionKind.Unknown
    };
}
