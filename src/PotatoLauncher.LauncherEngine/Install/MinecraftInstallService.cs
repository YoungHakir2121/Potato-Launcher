using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;

namespace PotatoLauncher.LauncherEngine.Install;

/// <summary>Installs Mojang metadata, client jar, libraries, natives and assets.</summary>
// AI_AGENT_INSTALLER: Metadata inheritance and download installation live here.
// Java rules are read in GetRequiredJavaMajorAsync; file installation starts in InstallAsync.
// Shared checksum/cache behavior is in SharedContentCache.cs and DownloadScheduler.cs.
public sealed class MinecraftInstallService
{
    private const int MaxMetadataBytes = 8 * 1024 * 1024;
    private const int MaxSingleDownloadBytes = 1024 * 1024 * 1024;
    private const int MaxInheritanceDepth = 16;

    private readonly HttpClient _http;
    private readonly IVersionCatalogStore _catalogStore;
    private readonly string _gameRoot;
    private readonly string _versionsRoot;
    private readonly string _librariesRoot;
    private readonly string _assetsRoot;
    private readonly SharedContentCache? _sharedContentCache;
    private readonly DownloadScheduler _downloadScheduler;

    public MinecraftInstallService(
        HttpClient http,
        IVersionCatalogStore catalogStore,
        string gameRoot,
        SharedContentCache? sharedContentCache = null,
        DownloadScheduler? downloadScheduler = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _catalogStore = catalogStore ?? throw new ArgumentNullException(nameof(catalogStore));
        _gameRoot = Path.GetFullPath(gameRoot);
        _versionsRoot = Path.Combine(_gameRoot, "versions");
        _librariesRoot = Path.Combine(_gameRoot, "libraries");
        _assetsRoot = Path.Combine(_gameRoot, "assets");
        _sharedContentCache = sharedContentCache;
        _downloadScheduler = downloadScheduler ?? new DownloadScheduler(1);
    }

    public async Task<int> GetRequiredJavaMajorAsync(
        VersionEntry version,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (!version.IsInstallable)
            throw new NotSupportedException(version.AvailabilityMessage ?? "The selected Minecraft profile is not installable.");

        var snapshot = await _catalogStore.LoadAsync(cancellationToken) ?? VersionCatalogSnapshot.Empty;
        var chain = await LoadMetadataChainAsync(version, snapshot, cancellationToken);
        return ReadJavaMajor(chain);
    }

    public async Task<InstalledMinecraftProfile> InstallAsync(
        VersionEntry version,
        OfflineAccount account,
        string javaExecutable,
        int memoryMb = 2048,
        IProgress<InstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(account);

        if (!File.Exists(javaExecutable))
            throw new FileNotFoundException("Java runtime не найден. Установи Java или укажи javaw.exe.", javaExecutable);
        if (!version.IsInstallable)
            throw new NotSupportedException(version.AvailabilityMessage ?? "Для выбранной версии нет проверенного установщика.");
        if (version.MetadataUri is not null && version.MetadataUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("Ссылки на метаданные должны использовать HTTPS.");

        // LocalProfile entries may have no remote URL. They are launchable when the
        // corresponding version JSON already exists in this game's versions directory.
        if (version.MetadataUri is null &&
            !File.Exists(Path.Combine(_versionsRoot, version.Id, version.Id + ".json")))
            throw new FileNotFoundException(
                $"Локальные метаданные Minecraft {version.Id} отсутствуют; подключение к сети требуется для их загрузки.");

        Directory.CreateDirectory(_versionsRoot);
        Directory.CreateDirectory(_librariesRoot);
        Directory.CreateDirectory(_assetsRoot);

        var snapshot = await _catalogStore.LoadAsync(cancellationToken) ?? VersionCatalogSnapshot.Empty;
        var chain = await LoadMetadataChainAsync(version, snapshot, cancellationToken);
        var top = chain[0];
        var baseMetadata = chain[^1];
        var baseId = RequiredString(baseMetadata.Root, "id");

        progress?.Report(new InstallProgress($"Подготовка Minecraft {version.Id}…"));

        var clientDownload = GetObject(GetObject(baseMetadata.Root, "downloads"), "client");
        if (clientDownload is null)
            throw new InvalidDataException($"В метаданных {baseId} отсутствует downloads.client.");

        var aggregate = progress is null ? null : new InstallProgressAggregator(progress);
        var clientPath = Path.Combine(_versionsRoot, baseId, baseId + ".jar");
        await DownloadObjectAsync(clientDownload.Value, clientPath, progress,
            $"Клиент Minecraft {baseId}", aggregate, cancellationToken);

        var classPath = new List<string>();
        var nativeArchives = new List<(string Path, JsonElement Library)>();

        foreach (var metadata in chain.AsEnumerable().Reverse())
        {
            cancellationToken.ThrowIfCancellationRequested();

            var libraries = GetArray(metadata.Root, "libraries")
                .Where(IsLibraryAllowed)
                .ToArray();
            var installedLibraries = new LibraryInstallResult[libraries.Length];

            await _downloadScheduler.RunBoundedAsync(
                Enumerable.Range(0, libraries.Length),
                async (index, token) =>
                {
                    var library = libraries[index];
                    var downloads = GetObject(library, "downloads");
                    var artifact = GetObject(downloads, "artifact");
                    string? libraryTarget = null;

                    if (artifact is not null)
                    {
                        var libraryPath = ReadString(artifact.Value, "path")
                            ?? MavenPath(RequiredString(library, "name"));
                        libraryTarget = SafeCombine(_librariesRoot, libraryPath);
                        await DownloadObjectAsync(
                            artifact.Value, libraryTarget, progress,
                            $"Библиотека {Path.GetFileName(libraryTarget)}", aggregate, token);
                    }
                    else
                    {
                        // Fabric/Quilt Maven roots may not publish a trusted SHA-1.
                        // Such files still use bounded streaming downloads, but are not
                        // admitted to the content-addressed shared cache.
                        var repository = ReadString(library, "url");
                        if (Uri.TryCreate(repository, UriKind.Absolute, out var repositoryUri) &&
                            repositoryUri.Scheme == Uri.UriSchemeHttps)
                        {
                            var libraryPath = MavenPath(RequiredString(library, "name"));
                            libraryTarget = SafeCombine(_librariesRoot, libraryPath);
                            var urlPath = libraryPath.Replace(Path.DirectorySeparatorChar, '/');
                            var artifactUri = new Uri(repositoryUri.ToString().TrimEnd('/') + "/" + urlPath);
                            await DownloadUriAsync(
                                artifactUri, libraryTarget, null, null, progress,
                                $"Библиотека {Path.GetFileName(libraryTarget)}", aggregate, token);
                        }
                    }

                    string? nativeTarget = null;
                    var nativeKey = GetNativeKey(library);
                    if (nativeKey is not null)
                    {
                        var classifiers = GetObject(downloads, "classifiers");
                        var nativeArtifact = GetObject(classifiers, nativeKey);
                        var nativeRelativePath = nativeArtifact is null
                            ? null
                            : ReadString(nativeArtifact.Value, "path");
                        if (!string.IsNullOrWhiteSpace(nativeRelativePath))
                        {
                            nativeTarget = SafeCombine(_librariesRoot, nativeRelativePath);
                            await DownloadObjectAsync(
                                nativeArtifact!.Value, nativeTarget, progress,
                                $"Нативная библиотека {Path.GetFileName(nativeTarget)}", aggregate, token);
                        }
                    }

                    installedLibraries[index] = new LibraryInstallResult(
                        libraryTarget,
                        nativeTarget,
                        nativeTarget is null ? default : library.Clone());
                },
                cancellationToken);

            // Preserve metadata order in the final classpath even though downloads run concurrently.
            foreach (var installedLibrary in installedLibraries)
            {
                if (installedLibrary.LibraryTarget is { } libraryTarget &&
                    libraryTarget.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) &&
                    !classPath.Contains(libraryTarget, StringComparer.OrdinalIgnoreCase))
                    classPath.Add(libraryTarget);

                if (installedLibrary.NativeTarget is { } nativeTarget)
                    nativeArchives.Add((nativeTarget, installedLibrary.LibraryMetadata));
            }
        }

        if (!classPath.Contains(clientPath, StringComparer.OrdinalIgnoreCase))
            classPath.Insert(0, clientPath);

        var nativeDirectory = Path.Combine(_versionsRoot, version.Id, "natives");
        Directory.CreateDirectory(nativeDirectory);
        foreach (var (archive, library) in nativeArchives)
            ExtractNatives(archive, nativeDirectory, GetArray(GetObject(library, "extract"), "exclude"));

        var assetIndex = GetObject(baseMetadata.Root, "assetIndex");
        if (assetIndex is not null)
            await InstallAssetsAsync(assetIndex.Value, progress, aggregate, cancellationToken);

        await InstallLoggingAsync(baseMetadata.Root, progress, aggregate, cancellationToken);

        var mainClass = FindMainClass(top.Root, chain);
        var requiredJava = ReadJavaMajor(chain);
        var actualJava = TryReadJavaMajor(javaExecutable);
        if (actualJava > 0 && requiredJava > 0 && actualJava < requiredJava)
            throw new InvalidOperationException($"Minecraft {version.Id} требует Java {requiredJava}, выбранная Java — {actualJava}.");

        var arguments = BuildArguments(chain, _gameRoot, version.Id, top.Root, baseMetadata.Root,
            nativeDirectory, string.Join(Path.PathSeparator, classPath), memoryMb, account);

        progress?.Report(new InstallProgress($"Minecraft {version.Id} установлен и готов к запуску."));
        return new InstalledMinecraftProfile(
            version.Id, _gameRoot, Path.GetFullPath(javaExecutable), mainClass,
            arguments.Jvm, arguments.Game, nativeDirectory, string.Join(Path.PathSeparator, classPath));
    }

    private async Task<List<LoadedMetadata>> LoadMetadataChainAsync(
        VersionEntry selected, VersionCatalogSnapshot catalog, CancellationToken cancellationToken)
    {
        var result = new List<LoadedMetadata>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var currentId = selected.Id;
        Uri? currentUri = selected.MetadataUri;
        string? expectedHash = selected.MetadataSha1;

        for (var depth = 0; depth < MaxInheritanceDepth; depth++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(currentId))
                throw new InvalidDataException($"Обнаружен цикл inheritsFrom в версии {currentId}.");

            var localJson = Path.Combine(_versionsRoot, currentId, currentId + ".json");
            if (!File.Exists(localJson))
            {
                if (currentUri is null)
                {
                    var catalogEntry = catalog.Entries.FirstOrDefault(x =>
                        string.Equals(x.Id, currentId, StringComparison.OrdinalIgnoreCase) &&
                        x.Source == VersionSource.Mojang);
                    currentUri = catalogEntry?.MetadataUri;
                    expectedHash = catalogEntry?.MetadataSha1;
                }

                if (currentUri is null || currentUri.Scheme != Uri.UriSchemeHttps)
                    throw new FileNotFoundException($"Не найдены проверенные метаданные родительской версии {currentId}.");

                await DownloadMetadataToFileAsync(currentUri, expectedHash, localJson, cancellationToken);
            }

            await using var metadataStream = new FileStream(
                localJson, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var document = await JsonDocument.ParseAsync(
                metadataStream, new JsonDocumentOptions { MaxDepth = 64 }, cancellationToken);
            var root = document.RootElement.Clone();
            var declaredId = ReadString(root, "id");
            if (declaredId is not null && !string.Equals(declaredId, currentId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"ID метаданных ({declaredId}) не совпадает с запрошенной версией ({currentId}).");

            result.Add(new LoadedMetadata(currentId, root));
            var parentId = ReadString(root, "inheritsFrom");
            if (string.IsNullOrWhiteSpace(parentId))
                return result;

            if (!SafeId(parentId))
                throw new InvalidDataException("Недопустимый ID родительской версии.");

            currentId = parentId;
            currentUri = null;
            expectedHash = null;
        }

        throw new InvalidDataException($"Цепочка наследования превышает {MaxInheritanceDepth} профилей.");
    }

    private async Task DownloadMetadataToFileAsync(
        Uri uri, string? expectedSha1, string destination, CancellationToken cancellationToken)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("Minecraft metadata must be downloaded over HTTPS.");
        if (!string.IsNullOrWhiteSpace(expectedSha1) &&
            (expectedSha1.Length != 40 || !expectedSha1.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Mojang metadata contains an invalid SHA-1.");

        var directory = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException("Metadata destination has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            await _downloadScheduler.RunAsync(async token =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd("PotatoLauncher/2.0");
                using var response = await _http.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                EnsureHttpsResponse(response);
                if (response.Content.Headers.ContentLength is > MaxMetadataBytes)
                    throw new InvalidDataException("Minecraft metadata exceeds the 8 MiB limit.");

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                var buffer = new byte[32 * 1024];
                var received = 0;
                await using (var input = await response.Content.ReadAsStreamAsync(token))
                await using (var output = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    32 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    while (true)
                    {
                        var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), token);
                        if (read == 0)
                            break;
                        received += read;
                        if (received > MaxMetadataBytes)
                            throw new InvalidDataException("Minecraft metadata exceeds the 8 MiB limit.");
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), token);
                    }
                    await output.FlushAsync(token);
                }

                if (!string.IsNullOrWhiteSpace(expectedSha1))
                {
                    var actual = Convert.ToHexString(hash.GetHashAndReset());
                    if (!actual.Equals(expectedSha1, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Metadata SHA-1 mismatch for {uri}.");
                }

                File.Move(temporary, destination, true);
            }, cancellationToken);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private async Task InstallAssetsAsync(
        JsonElement assetIndex, IProgress<InstallProgress>? progress,
        InstallProgressAggregator? aggregate, CancellationToken cancellationToken)
    {
        var indexId = RequiredString(assetIndex, "id");
        var indexPath = SafeCombine(Path.Combine(_assetsRoot, "indexes"), indexId + ".json");
        await DownloadObjectAsync(assetIndex, indexPath, progress, $"Индекс ресурсов {indexId}", aggregate, cancellationToken);

        await using var indexStream = new FileStream(
            indexPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var indexDocument = await JsonDocument.ParseAsync(
            indexStream, new JsonDocumentOptions { MaxDepth = 32 }, cancellationToken);
        var objects = GetObject(indexDocument.RootElement, "objects");
        if (objects is null)
            throw new InvalidDataException($"Индекс ресурсов {indexId} не содержит objects.");

        var entryCount = objects.Value.EnumerateObject().Count();
        var batchSize = Math.Clamp(_downloadScheduler.MaximumConcurrency * 4, 4, 32);
        foreach (var batch in EnumerateAssetObjects(objects.Value).Chunk(batchSize))
        {
            await _downloadScheduler.RunBoundedAsync(
                batch,
                async (asset, token) =>
                {
                    var objectPath = Path.Combine(_assetsRoot, "objects", asset.Hash[..2], asset.Hash);
                    var uri = new Uri($"https://resources.download.minecraft.net/{asset.Hash[..2]}/{asset.Hash}");
                    await DownloadUriAsync(
                        uri, objectPath, asset.Hash, asset.Size, progress,
                        $"Minecraft assets ({asset.Ordinal}/{entryCount})", aggregate, token);
                },
                cancellationToken);
        }

        if (ReadBoolean(indexDocument.RootElement, "virtual"))
        {
            var virtualRoot = Path.Combine(_assetsRoot, "virtual", "legacy");
            Directory.CreateDirectory(virtualRoot);
            foreach (var item in EnumerateAssetObjects(objects.Value))
            {
                var hash = item.Hash;
                var source = Path.Combine(_assetsRoot, "objects", hash[..2], hash);
                var target = SafeCombine(virtualRoot, item.Name);
                if (_sharedContentCache is not null)
                    await _sharedContentCache.CreateReadOnlyReferenceAsync(
                        source, target, hash, item.Size, cancellationToken);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (!File.Exists(target))
                        File.Copy(source, target, true);
                }
            }
        }

        if (ReadBoolean(indexDocument.RootElement, "map_to_resources"))
        {
            var resourcesRoot = Path.Combine(_gameRoot, "resources");
            Directory.CreateDirectory(resourcesRoot);
            foreach (var item in EnumerateAssetObjects(objects.Value))
            {
                var hash = item.Hash;
                var source = Path.Combine(_assetsRoot, "objects", hash[..2], hash);
                var target = SafeCombine(resourcesRoot, item.Name);
                if (_sharedContentCache is not null)
                    await _sharedContentCache.CreateReadOnlyReferenceAsync(
                        source, target, hash, item.Size, cancellationToken);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (!File.Exists(target))
                        File.Copy(source, target, true);
                }
            }
        }
    }

    private async Task InstallLoggingAsync(
        JsonElement baseMetadata, IProgress<InstallProgress>? progress,
        InstallProgressAggregator? aggregate, CancellationToken cancellationToken)
    {
        var logging = GetObject(GetObject(baseMetadata, "logging"), "client");
        var file = GetObject(logging, "file");
        if (file is null)
            return;

        var id = ReadString(file.Value, "id");
        var uri = ReadHttpsUri(file.Value, "url");
        if (string.IsNullOrWhiteSpace(id) || uri is null)
            return;

        var destination = SafeCombine(Path.Combine(_assetsRoot, "log_configs"), id);
        await DownloadUriAsync(uri, destination, ReadString(file.Value, "sha1"),
            ReadInt64(file.Value, "size"), progress, "Конфигурация логирования", aggregate, cancellationToken);
    }

    private async Task DownloadObjectAsync(
        JsonElement element, string destination, IProgress<InstallProgress>? progress,
        string label, InstallProgressAggregator? aggregate, CancellationToken cancellationToken)
    {
        var uri = ReadHttpsUri(element, "url");
        if (uri is null)
            throw new InvalidDataException($"Для файла «{label}» отсутствует корректная HTTPS-ссылка.");

        await DownloadUriAsync(uri, destination, ReadString(element, "sha1"),
            ReadInt64(element, "size"), progress, label, aggregate, cancellationToken);
    }

    private async Task DownloadUriAsync(
        Uri uri, string destination, string? expectedSha1, long? expectedSize,
        IProgress<InstallProgress>? progress, string label,
        InstallProgressAggregator? aggregate, CancellationToken cancellationToken)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("Разрешены только HTTPS-загрузки.");
        if (expectedSize is < 0 or > MaxSingleDownloadBytes)
            throw new InvalidDataException($"Недопустимый размер файла: {label}.");

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var scope = aggregate?.BeginFile(label, expectedSize);
        var fileProgress = scope is null ? progress : aggregate!.CreateFileProgress(scope);
        try
        {
            if (_sharedContentCache is not null && !string.IsNullOrWhiteSpace(expectedSha1))
            {
                await _sharedContentCache.EnsureFileAsync(
                    uri, destination, expectedSha1, expectedSize, fileProgress, label, cancellationToken);
            }
            else if (!await IsValidFileAsync(destination, expectedSha1, expectedSize, cancellationToken))
            {
                await _downloadScheduler.RunAsync(
                    ct => DownloadDirectAsync(uri, destination, expectedSha1, expectedSize, fileProgress, label, ct),
                    cancellationToken);
            }

            if (scope is not null)
                aggregate!.CompleteFile(scope);
        }
        catch
        {
            throw;
        }
    }

    private async Task DownloadDirectAsync(
        Uri uri, string destination, string? expectedSha1, long? expectedSize,
        IProgress<InstallProgress>? progress, string label, CancellationToken cancellationToken)
    {
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            Exception? lastError = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    progress?.Report(new InstallProgress($"Загрузка: {label}"));
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.UserAgent.ParseAdd("PotatoLauncher/2.0");
                    using var response = await _http.SendAsync(
                        request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                    response.EnsureSuccessStatusCode();
                    EnsureHttpsResponse(response);

                    if (response.Content.Headers.ContentLength is > MaxSingleDownloadBytes)
                        throw new InvalidDataException($"Файл «{label}» превышает лимит 1 GiB.");

                    await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
                    await using (var output = new FileStream(
                        temporary, FileMode.Create, FileAccess.Write, FileShare.None,
                        128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
                        try
                        {
                            long received = 0;
                            while (true)
                            {
                                var read = await input.ReadAsync(buffer.AsMemory(0, 128 * 1024), cancellationToken);
                                if (read == 0)
                                    break;
                                received += read;
                                if (received > MaxSingleDownloadBytes ||
                                    (expectedSize.HasValue && received > expectedSize.Value))
                                    throw new InvalidDataException($"Размер файла «{label}» больше ожидаемого.");

                                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                                progress?.Report(new InstallProgress($"Загрузка: {label}", received, expectedSize ?? 0));
                            }
                            await output.FlushAsync(cancellationToken);
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(buffer);
                        }
                    }

                    if (expectedSize.HasValue && new FileInfo(temporary).Length != expectedSize.Value)
                        throw new InvalidDataException($"Размер файла «{label}» не совпадает с метаданными.");

                    await VerifyFileSha1Async(temporary, expectedSha1, cancellationToken);
                    File.Move(temporary, destination, true);
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException)
                {
                    lastError = ex;
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                    if (attempt < 2)
                        await Task.Delay(TimeSpan.FromMilliseconds(400 * (attempt + 1)), cancellationToken);
                }
            }

            throw new IOException($"Не удалось загрузить «{label}» после трёх попыток.", lastError);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static async Task<bool> IsValidFileAsync(
        string path, string? sha1, long? size, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return false;
        if (size.HasValue && new FileInfo(path).Length != size.Value)
            return false;

        if (!string.IsNullOrWhiteSpace(sha1))
        {
            await using var stream = File.OpenRead(path);
            var hash = await SHA1.HashDataAsync(stream, cancellationToken);
            return Convert.ToHexString(hash).Equals(sha1, StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private static async Task VerifyFileSha1Async(string path, string? expected, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(expected))
            return;
        if (expected.Length != 40 || !expected.All(Uri.IsHexDigit))
            throw new InvalidDataException("В метаданных содержится некорректный SHA-1.");

        await using var stream = File.OpenRead(path);
        var hash = await SHA1.HashDataAsync(stream, cancellationToken);
        if (!Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-1 не совпал для скачанного файла {Path.GetFileName(path)}.");
    }

    private static void VerifySha1(byte[] data, string? expected, string subject)
    {
        if (string.IsNullOrWhiteSpace(expected))
            return;
        if (expected.Length != 40 || !expected.All(Uri.IsHexDigit))
            throw new InvalidDataException("В метаданных содержится некорректный SHA-1.");

        var actual = Convert.ToHexString(SHA1.HashData(data));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-1 не совпал для {subject}.");
    }

    private static void EnsureHttpsResponse(HttpResponseMessage response)
    {
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("HTTPS-загрузка перенаправлена на небезопасный адрес.");
    }

    private static void ExtractNatives(string archivePath, string destination, IEnumerable<JsonElement> excludes)
    {
        var excludedPatterns = excludes
            .Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString()!)
            .ToArray();
        var root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(archivePath);

        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.Length == 0 || entry.FullName.EndsWith("/", StringComparison.Ordinal))
                continue;
            if (excludedPatterns.Any(pattern => GlobMatch(entry.FullName, pattern)))
                continue;

            var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(relative))
                throw new InvalidDataException("Архив natives содержит абсолютный путь.");

            var target = Path.GetFullPath(Path.Combine(destination, relative));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Архив natives пытается выйти за пределы каталога.");

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, true);
        }
    }

    private static bool GlobMatch(string value, string pattern)
    {
        var regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern)
            .Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(
            value, regex, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private static string? GetNativeKey(JsonElement library)
    {
        var natives = GetObject(library, "natives");
        if (natives is null)
            return null;
        var key = ReadString(natives.Value, "windows");
        if (string.IsNullOrWhiteSpace(key))
            return null;

        var arch = Environment.Is64BitOperatingSystem ? "64" : "32";
        return key.Replace("$" + "{arch}", arch, StringComparison.Ordinal);
    }

    private static bool IsLibraryAllowed(JsonElement library)
    {
        var rules = GetArray(library, "rules").ToArray();
        if (rules.Length == 0)
            return true;

        var allowed = false;
        foreach (var rule in rules)
            if (RuleMatches(rule))
                allowed = string.Equals(ReadString(rule, "action"), "allow", StringComparison.OrdinalIgnoreCase);
        return allowed;
    }

    private static bool RuleMatches(JsonElement rule)
    {
        var os = GetObject(rule, "os");
        if (os is not null)
        {
            var name = ReadString(os.Value, "name");
            if (name is not null && !string.Equals(name, "windows", StringComparison.OrdinalIgnoreCase))
                return false;

            var arch = ReadString(os.Value, "arch");
            if (arch is not null)
            {
                var actual = Environment.Is64BitOperatingSystem ? "x86_64" : "x86";
                if (!string.Equals(arch, actual, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }

        var features = GetObject(rule, "features");
        if (features is not null && features.Value.EnumerateObject().Any(x =>
            x.Value.ValueKind == JsonValueKind.True))
            return false;

        return true;
    }

    private static (List<string> Jvm, List<string> Game) BuildArguments(
        IReadOnlyList<LoadedMetadata> chain,
        string gameRoot,
        string versionId,
        JsonElement top,
        JsonElement baseMetadata,
        string nativesDirectory,
        string classPath,
        int memoryMb,
        OfflineAccount account)
    {
        var assetIndex = GetObject(baseMetadata, "assetIndex");
        var assetIndexId = assetIndex is null ? "" : ReadString(assetIndex.Value, "id") ?? "";
        var assetsRoot = Path.Combine(gameRoot, "assets");
        var gameAssets = Path.Combine(assetsRoot, "virtual", "legacy");
        var logging = GetObject(GetObject(baseMetadata, "logging"), "client");
        var loggingFile = GetObject(logging, "file");
        var loggingPath = loggingFile is null
            ? ""
            : Path.Combine(assetsRoot, "log_configs", ReadString(loggingFile.Value, "id") ?? "");

        var prefix = "$" + "{";
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [prefix + "natives_directory}"] = nativesDirectory,
            [prefix + "launcher_name}"] = "PotatoLauncher",
            [prefix + "launcher_version}"] = "2.0",
            [prefix + "classpath}"] = classPath,
            [prefix + "classpath_separator}"] = Path.PathSeparator.ToString(),
            [prefix + "library_directory}"] = Path.Combine(gameRoot, "libraries"),
            [prefix + "version_name}"] = versionId,
            [prefix + "game_directory}"] = gameRoot,
            [prefix + "assets_root}"] = assetsRoot,
            [prefix + "assets_index_name}"] = assetIndexId,
            [prefix + "game_assets}"] = gameAssets,
            [prefix + "auth_player_name}"] = account.Name,
            [prefix + "auth_uuid}"] = account.Uuid.Replace("-", "", StringComparison.Ordinal),
            [prefix + "auth_access_token}"] = "0",
            [prefix + "auth_session}"] = "0",
            [prefix + "user_type}"] = "legacy",
            [prefix + "version_type}"] = ReadString(top, "type") ?? "release",
            [prefix + "user_properties}"] = "{}",
            [prefix + "clientid}"] = "",
            [prefix + "auth_xuid}"] = "",
            [prefix + "resolution_width}"] = "854",
            [prefix + "resolution_height}"] = "480",
            [prefix + "path}"] = loggingPath
        };

        var jvm = new List<string>();
        var game = new List<string>();
        foreach (var metadata in chain.AsEnumerable().Reverse())
        {
            var args = GetObject(metadata.Root, "arguments");
            if (args is not null)
            {
                AddArguments(jvm, GetArray(args.Value, "jvm"), values);
                AddArguments(game, GetArray(args.Value, "game"), values);
            }
            else if (game.Count == 0)
            {
                var legacy = ReadString(metadata.Root, "minecraftArguments");
                if (!string.IsNullOrWhiteSpace(legacy))
                    game.AddRange(SplitLegacyArguments(legacy).Select(x => Expand(x, values)));
            }
        }

        if (!jvm.Any(x => x.StartsWith("-Xmx", StringComparison.OrdinalIgnoreCase)))
            jvm.Add("-Xmx" + Math.Clamp(memoryMb, 512, 32768) + "M");
        if (!jvm.Any(x => x.StartsWith("-Xms", StringComparison.OrdinalIgnoreCase)))
            jvm.Add("-Xms256M");
        if (!jvm.Any(x => x.StartsWith("-Djava.library.path=", StringComparison.OrdinalIgnoreCase)))
            jvm.Add("-Djava.library.path=" + nativesDirectory);
        if (!jvm.Contains("-cp") && !jvm.Contains("-classpath"))
        {
            jvm.Add("-cp");
            jvm.Add(classPath);
        }

        return (jvm, game);
    }

    private static void AddArguments(
        List<string> output, IEnumerable<JsonElement> arguments, IReadOnlyDictionary<string, string> values)
    {
        foreach (var argument in arguments)
        {
            if (argument.ValueKind == JsonValueKind.String)
            {
                output.Add(Expand(argument.GetString() ?? "", values));
                continue;
            }
            if (argument.ValueKind != JsonValueKind.Object)
                continue;
            if (!ArgumentRulesMatch(GetArray(argument, "rules")))
                continue;
            if (!argument.TryGetProperty("value", out var value))
                continue;

            if (value.ValueKind == JsonValueKind.String)
                output.Add(Expand(value.GetString() ?? "", values));
            else if (value.ValueKind == JsonValueKind.Array)
                output.AddRange(value.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => Expand(x.GetString() ?? "", values)));
        }
    }

    private static bool ArgumentRulesMatch(IEnumerable<JsonElement> rules)
    {
        var ruleArray = rules.ToArray();
        if (ruleArray.Length == 0)
            return true;
        var allowed = false;
        foreach (var rule in ruleArray)
            if (RuleMatches(rule))
                allowed = string.Equals(ReadString(rule, "action"), "allow", StringComparison.OrdinalIgnoreCase);
        return allowed;
    }

    private static string Expand(string value, IReadOnlyDictionary<string, string> replacements)
    {
        foreach (var pair in replacements)
            value = value.Replace(pair.Key, pair.Value, StringComparison.Ordinal);
        return value;
    }

    private static IEnumerable<string> SplitLegacyArguments(string value)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var character in value)
        {
            if (character == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (char.IsWhiteSpace(character) && !quoted)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(character);
        }
        if (current.Length > 0)
            result.Add(current.ToString());
        return result;
    }

    private static string FindMainClass(JsonElement top, IReadOnlyList<LoadedMetadata> chain)
    {
        var main = ReadString(top, "mainClass");
        if (!string.IsNullOrWhiteSpace(main))
            return main;
        foreach (var item in chain.Skip(1))
        {
            main = ReadString(item.Root, "mainClass");
            if (!string.IsNullOrWhiteSpace(main))
                return main;
        }
        throw new InvalidDataException("В метаданных профиля отсутствует mainClass.");
    }

    private static int ReadJavaMajor(IEnumerable<LoadedMetadata> chain)
    {
        foreach (var item in chain)
        {
            var java = GetObject(item.Root, "javaVersion");
            if (java is not null && java.Value.TryGetProperty("majorVersion", out var major) &&
                major.TryGetInt32(out var value))
                return value;
        }
        return 0;
    }

    private static int TryReadJavaMajor(string executable)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = executable,
                ArgumentList = { "-version" },
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            });
            if (process is null)
                return 0;

            var errorTask = process.StandardError.ReadToEndAsync();
            var outputTask = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill(true);
                return 0;
            }

            var output = errorTask.GetAwaiter().GetResult() + outputTask.GetAwaiter().GetResult();
            var match = System.Text.RegularExpressions.Regex.Match(output, "version \"(?<number>[^\"]+)\"");
            if (!match.Success)
                return 0;

            var pieces = match.Groups["number"].Value.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (pieces.Length == 0 || !int.TryParse(pieces[0], out var major))
                return 0;
            if (major == 1)
                return pieces.Length > 1 && int.TryParse(pieces[1], out var oldMajor) ? oldMajor : 0;
            return major;
        }
        catch
        {
            return 0;
        }
    }

    private static string MavenPath(string coordinate)
    {
        var parts = coordinate.Split('@', 2);
        var extension = parts.Length == 2 ? parts[1] : "jar";
        var segments = parts[0].Split(':');
        if (segments.Length < 3)
            throw new InvalidDataException($"Некорректная Maven-координата: {coordinate}");

        var group = segments[0].Replace('.', Path.DirectorySeparatorChar);
        var artifact = segments[1];
        var version = segments[2];
        var classifier = segments.Length > 3 ? "-" + segments[3] : "";
        return Path.Combine(group, artifact, version, artifact + "-" + version + classifier + "." + extension);
    }

    private static bool SafeId(string value) =>
        value.Length is > 0 and <= 64 &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    private static string SafeCombine(string root, string relative)
    {
        relative = relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(relative))
            throw new InvalidDataException("Метаданные содержат абсолютный путь.");

        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Путь файла выходит за пределы каталога Minecraft.");
        return full;
    }

    private static void SaveTextAtomically(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, text, Encoding.UTF8);
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static JsonElement? GetObject(JsonElement? element, string property)
    {
        if (element is null || element.Value.ValueKind != JsonValueKind.Object ||
            !element.Value.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Object)
            return null;
        return value;
    }

    private static JsonElement? GetObject(JsonElement element, string property) =>
        GetObject((JsonElement?)element, property);

    private static IEnumerable<JsonElement> GetArray(JsonElement? element, string property)
    {
        if (element is null || element.Value.ValueKind != JsonValueKind.Object ||
            !element.Value.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
            return [];
        return Enumerate(value);
        
        static IEnumerable<JsonElement> Enumerate(JsonElement array)
        {
            foreach (var item in array.EnumerateArray())
                yield return item;
        }
    }

    private static IEnumerable<JsonElement> GetArray(JsonElement element, string property) =>
        GetArray((JsonElement?)element, property);

    private static string? ReadString(JsonElement? element, string property) =>
        element is not null ? ReadString(element.Value, property) : null;

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string RequiredString(JsonElement element, string property) =>
        ReadString(element, property) ?? throw new InvalidDataException($"В метаданных отсутствует поле {property}.");

    private static long? ReadInt64(JsonElement? element, string property) =>
        element is not null ? ReadInt64(element.Value, property) : null;

    private static long? ReadInt64(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        value.TryGetInt64(out var number) ? number : null;

    private static bool ReadBoolean(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.True;

    private static Uri? ReadHttpsUri(JsonElement element, string property)
    {
        var url = ReadString(element, property);
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri
            : null;
    }

    private sealed record LoadedMetadata(string Id, JsonElement Root);
    private sealed record LibraryInstallResult(
        string? LibraryTarget,
        string? NativeTarget,
        JsonElement LibraryMetadata);

    private sealed record AssetObject(string Name, string Hash, long? Size, int Ordinal);

    private static IEnumerable<AssetObject> EnumerateAssetObjects(JsonElement objects)
    {
        var ordinal = 0;
        foreach (var item in objects.EnumerateObject())
        {
            var hash = ReadString(item.Value, "hash");
            if (string.IsNullOrWhiteSpace(hash) || hash.Length != 40 || !hash.All(Uri.IsHexDigit))
                throw new InvalidDataException($"Asset index contains an invalid hash for {item.Name}.");

            yield return new AssetObject(item.Name, hash.ToLowerInvariant(),
                ReadInt64(item.Value, "size"), ++ordinal);
        }
    }
}
