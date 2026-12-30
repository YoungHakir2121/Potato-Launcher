using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PotatoLauncher.Infrastructure.Storage;

public sealed record JavaRuntimeInfo(
    string ExecutablePath,
    int MajorVersion,
    string Architecture,
    bool IsX64,
    bool IsManaged);

public sealed record JavaRuntimeProgress(
    string Message,
    long BytesReceived = 0,
    long? TotalBytes = null);

/// <summary>
/// Locates a Java runtime by its reported major version and architecture. If none is
/// available, downloads a Temurin runtime from the Eclipse Adoptium API and verifies
/// the archive against the SHA-256 checksum in the provider metadata.
/// </summary>
// AI_AGENT_JAVA: Runtime discovery and installation start here.
// GetOrInstallAsync validates the preferred runtime or finds/downloads a compatible one;
// InspectAsync and ParseRuntimeProperties handle executable probes and cached metadata.
public sealed class JavaRuntimeManager
{
    private const long MaximumArchiveBytes = 512L * 1024 * 1024;
    private const long MaximumExpandedBytes = 2L * 1024 * 1024 * 1024;
    private const int MaximumArchiveEntries = 20000;

    private static readonly JsonSerializerOptions IndexJsonOptions = new();
    private readonly HttpClient _http;
    private readonly string _runtimeRoot;
    private readonly string _runtimeIndexPath;
    private readonly SemaphoreSlim _indexGate = new(1, 1);
    private readonly ConcurrentDictionary<string, InspectedRuntime> _inspectionCache =
        new(StringComparer.OrdinalIgnoreCase);
    private RuntimeIndexDocument? _runtimeIndex;

    public JavaRuntimeManager(HttpClient http, string runtimeRoot)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _runtimeRoot = Path.GetFullPath(runtimeRoot);
        _runtimeIndexPath = Path.Combine(_runtimeRoot, "detected-runtimes.json");
        Directory.CreateDirectory(_runtimeRoot);
    }

    public async Task<JavaRuntimeInfo> GetOrInstallAsync(
        int requiredMajor,
        string? preferredExecutable,
        IProgress<JavaRuntimeProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (requiredMajor <= 0)
            requiredMajor = 8;

        if (!string.IsNullOrWhiteSpace(preferredExecutable))
        {
            var preferred = await InspectAsync(preferredExecutable, cancellationToken);
            EnsureCompatible(preferred, requiredMajor);
            return preferred;
        }

        var index = await LoadRuntimeIndexAsync(cancellationToken);
        if (index is { ScanComplete: true } &&
            DateTimeOffset.UtcNow - index.ScannedAtUtc < TimeSpan.FromHours(24))
        {
            var indexNeedsRefresh = false;
            foreach (var entry in index.Runtimes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsIndexEntryCurrent(entry))
                {
                    indexNeedsRefresh = true;
                    continue;
                }

                var candidate = new JavaRuntimeInfo(
                    entry.ExecutablePath, entry.MajorVersion, entry.Architecture,
                    entry.IsX64, IsUnderDirectory(entry.ExecutablePath, _runtimeRoot));
                if (IsCompatible(candidate, requiredMajor))
                    return candidate;
            }

            if (!indexNeedsRefresh)
            {
                // A complete scan is reused for 24 hours; do not enumerate Program Files,
                // JAVA_HOME and PATH again for each new game instance.
                return await DownloadAsync(requiredMajor, progress, cancellationToken);
            }
        }

        var discovered = new List<RuntimeIndexEntry>();
        JavaRuntimeInfo? compatibleRuntime = null;
        // Enumerating Program Files and PATH is synchronous filesystem work. Do it on
        // a worker thread; the normal path reuses the 24-hour persisted runtime index.
        var candidates = await Task.Run(() => EnumerateCandidates().ToArray(), cancellationToken);
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var runtime = await InspectAsync(candidate, cancellationToken);
                discovered.Add(CreateIndexEntry(runtime));
                if (compatibleRuntime is null &&
                    IsCompatible(runtime, requiredMajor))
                    compatibleRuntime = runtime;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // A stale JAVA_HOME/PATH entry or an unrelated java.exe must not
                // prevent trying the remaining installed runtimes.
            }
        }

        await SaveRuntimeIndexAsync(discovered, scanComplete: true, cancellationToken);
        if (compatibleRuntime is not null)
            return compatibleRuntime;

        return await DownloadAsync(requiredMajor, progress, cancellationToken);
    }

    public async Task<JavaRuntimeInfo> InspectAsync(
        string executablePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Select a Java executable.", nameof(executablePath));

        var fullPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(executablePath.Trim()));
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The selected Java executable does not exist.", fullPath);

        var fileInfo = new FileInfo(fullPath);
        var length = fileInfo.Length;
        var lastWriteTicks = fileInfo.LastWriteTimeUtc.Ticks;
        if (_inspectionCache.TryGetValue(fullPath, out var cached) &&
            cached.Length == length && cached.LastWriteUtcTicks == lastWriteTicks)
            return cached.Runtime;

        var probePath = fullPath;
        if (string.Equals(Path.GetFileName(fullPath), "javaw.exe", StringComparison.OrdinalIgnoreCase))
        {
            var consoleJava = Path.Combine(Path.GetDirectoryName(fullPath)!, "java.exe");
            if (File.Exists(consoleJava))
                probePath = consoleJava;
        }

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = probePath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        process.StartInfo.ArgumentList.Add("-XshowSettings:properties");
        process.StartInfo.ArgumentList.Add("-version");

        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Windows could not start the selected Java executable.");

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));

            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch (InvalidOperationException) { }
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("Java did not return its version information within 12 seconds.");
            }

            var output = (await stdoutTask) + Environment.NewLine + (await stderrTask);
            if (process.ExitCode != 0)
                throw new InvalidDataException("The selected Java executable returned an error while reporting its version.");

            var properties = ParseRuntimeProperties(output);
            var runtime = new JavaRuntimeInfo(
                fullPath,
                properties.MajorVersion,
                properties.Architecture,
                IsX64Architecture(properties.Architecture),
                IsUnderDirectory(fullPath, _runtimeRoot));
            _inspectionCache[fullPath] = new InspectedRuntime(length, lastWriteTicks, runtime);
            return runtime;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException("The selected file could not be started as a Java runtime.", ex);
        }
    }

    /// <summary>Parses the stable properties emitted by java -XshowSettings:properties -version.</summary>
    public static (int MajorVersion, string Architecture) ParseRuntimeProperties(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        var versionMatch = Regex.Match(
            output,
            @"java\.specification\.version\s*=\s*(?<value>[^\s]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var architectureMatch = Regex.Match(
            output,
            @"os\.arch\s*=\s*(?<value>[^\s]+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        if (!versionMatch.Success || !architectureMatch.Success)
            throw new InvalidDataException("Java did not report java.specification.version and os.arch properties.");

        var version = versionMatch.Groups["value"].Value.Trim('"');
        var components = version.Split('.', StringSplitOptions.RemoveEmptyEntries);
        int major;
        if (components.Length > 1 && components[0] == "1")
        {
            if (!int.TryParse(components[1], out major))
                throw new InvalidDataException("Java reported an unrecognized version string.");
        }
        else if (!int.TryParse(components[0], out major))
        {
            throw new InvalidDataException("Java reported an unrecognized version string.");
        }

        return (major, architectureMatch.Groups["value"].Value.Trim());
    }

    public static bool IsCompatible(JavaRuntimeInfo runtime, int requiredMajor) =>
        runtime is not null && runtime.IsX64 && runtime.MajorVersion == requiredMajor;

    private async Task<JavaRuntimeInfo> DownloadAsync(
        int requiredMajor,
        IProgress<JavaRuntimeProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new JavaRuntimeProgress($"Searching Eclipse Adoptium for Java {requiredMajor}…"));

        var packageInfo = await FindPackageAsync(requiredMajor, "jre", cancellationToken)
            ?? await FindPackageAsync(requiredMajor, "jdk", cancellationToken);

        if (packageInfo is null)
            throw new InvalidOperationException(
                $"Eclipse Adoptium does not currently offer a Windows x64 Java {requiredMajor} package.");

        var archivePath = Path.Combine(_runtimeRoot, ".temurin-" + Guid.NewGuid().ToString("N") + ".zip");
        var extractionRoot = Path.Combine(_runtimeRoot, ".extract-" + Guid.NewGuid().ToString("N"));
        try
        {
            progress?.Report(new JavaRuntimeProgress($"Downloading Java {requiredMajor} from Eclipse Adoptium…"));
            await DownloadAndVerifyAsync(packageInfo.Value.Link, packageInfo.Value.Sha256, archivePath, progress, cancellationToken);

            var javaExecutable = await Task.Run(() =>
            {
                Directory.CreateDirectory(extractionRoot);
                progress?.Report(new JavaRuntimeProgress($"Verifying and extracting Java {requiredMajor}…"));
                ExtractArchiveSafely(archivePath, extractionRoot, cancellationToken);

                return Directory
                    .EnumerateFiles(extractionRoot, "java.exe", SearchOption.AllDirectories)
                    .FirstOrDefault(path => string.Equals(
                        Path.GetFileName(Path.GetDirectoryName(path)),
                        "bin",
                        StringComparison.OrdinalIgnoreCase));
            }, cancellationToken);

            if (javaExecutable is null)
                throw new InvalidDataException("The verified Adoptium archive did not contain bin/java.exe.");

            var runtimeHome = Directory.GetParent(Path.GetDirectoryName(javaExecutable)!)!.FullName;
            var finalHome = Path.Combine(
                _runtimeRoot,
                $"temurin-{requiredMajor}-win-x64-{packageInfo.Value.Sha256[..8]}");

            if (Directory.Exists(finalHome))
            {
                var existing = Path.Combine(finalHome, "bin", "javaw.exe");
                if (!File.Exists(existing))
                    existing = Path.Combine(finalHome, "bin", "java.exe");
                if (!File.Exists(existing))
                    throw new IOException($"The managed Java directory already exists but is incomplete: {finalHome}");
                return await InspectAndEnsureAsync(existing, requiredMajor, cancellationToken);
            }

            Directory.Move(runtimeHome, finalHome);
            var launchExecutable = Path.Combine(finalHome, "bin", "javaw.exe");
            if (!File.Exists(launchExecutable))
                launchExecutable = Path.Combine(finalHome, "bin", "java.exe");

            var installed = await InspectAndEnsureAsync(launchExecutable, requiredMajor, cancellationToken);
            await AddRuntimeToIndexAsync(installed, cancellationToken);
            progress?.Report(new JavaRuntimeProgress($"Java {requiredMajor} is ready."));
            return installed;
        }
        finally
        {
            TryDeleteFile(archivePath);
            TryDeleteDirectory(extractionRoot);
        }
    }

    private async Task<(Uri Link, string Sha256)?> FindPackageAsync(
        int major,
        string imageType,
        CancellationToken cancellationToken)
    {
        var requestUri = new Uri(
            $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?architecture=x64&image_type={imageType}&os=windows&vendor=eclipse");

        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.UserAgent.ParseAdd("PotatoLauncher/2.0");
        using var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("Eclipse Adoptium metadata redirected outside HTTPS.");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is > 4 * 1024 * 1024)
            throw new InvalidDataException("Eclipse Adoptium package metadata exceeds 4 MiB.");
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (bytes.Length > 4 * 1024 * 1024)
            throw new InvalidDataException("Eclipse Adoptium package metadata exceeds 4 MiB.");
        using var document = JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Eclipse Adoptium returned an unexpected package metadata format.");

        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("binary", out var binary))
                continue;

            // The endpoint query already constrains OS, architecture, JVM and vendor.
            // These response properties are optional in Adoptium's current schema; validate
            // them when present, but do not reject a valid asset because an optional field is absent.
            var returnedImageType = ReadString(binary, "image_type");
            if (returnedImageType is not null &&
                !string.Equals(returnedImageType, imageType, StringComparison.OrdinalIgnoreCase))
                continue;
            var architecture = ReadString(binary, "architecture");
            var operatingSystem = ReadString(binary, "os");
            var implementation = ReadString(binary, "jvm_impl");
            if ((architecture is not null && !string.Equals(architecture, "x64", StringComparison.OrdinalIgnoreCase)) ||
                (operatingSystem is not null && !string.Equals(operatingSystem, "windows", StringComparison.OrdinalIgnoreCase)) ||
                (implementation is not null && !string.Equals(implementation, "hotspot", StringComparison.OrdinalIgnoreCase)))
                continue;

            if (!binary.TryGetProperty("package", out var package))
                continue;

            var checksum = ReadString(package, "checksum");
            var linkText = ReadString(package, "link");
            if (checksum is null || checksum.Length != 64 || !checksum.All(Uri.IsHexDigit) ||
                !Uri.TryCreate(linkText, UriKind.Absolute, out var link) ||
                link.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(link.Host, "github.com", StringComparison.OrdinalIgnoreCase))
                continue;

            return (link, checksum.ToLowerInvariant());
        }

        return null;
    }

    private async Task DownloadAndVerifyAsync(
        Uri downloadUri,
        string expectedSha256,
        string destination,
        IProgress<JavaRuntimeProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, downloadUri);
        request.Headers.UserAgent.ParseAdd("PotatoLauncher/2.0");
        using var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("The Java download redirected outside HTTPS.");

        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength is > MaximumArchiveBytes)
            throw new InvalidDataException("The Java runtime archive exceeds the 512 MiB download limit.");

        using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            long received = 0;
            while (true)
            {
                var count = await source.ReadAsync(buffer.AsMemory(0, 128 * 1024), cancellationToken);
                if (count == 0)
                    break;

                received += count;
                if (received > MaximumArchiveBytes)
                    throw new InvalidDataException("The Java runtime archive exceeds the 512 MiB download limit.");

                hash.AppendData(buffer, 0, count);
                await target.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                progress?.Report(new JavaRuntimeProgress(
                    contentLength is > 0
                        ? $"Downloading Java: {received / 1024 / 1024} / {contentLength.Value / 1024 / 1024} MiB"
                        : $"Downloading Java: {received / 1024 / 1024} MiB",
                    received,
                    contentLength));
            }

            await target.FlushAsync(cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                $"Java runtime SHA-256 verification failed. Expected {expectedSha256}, received {actual}.");
    }

    private async Task<RuntimeIndexDocument?> LoadRuntimeIndexAsync(CancellationToken cancellationToken)
    {
        if (_runtimeIndex is not null)
            return _runtimeIndex;

        await _indexGate.WaitAsync(cancellationToken);
        try
        {
            if (_runtimeIndex is not null)
                return _runtimeIndex;
            if (!File.Exists(_runtimeIndexPath))
                return null;

            var info = new FileInfo(_runtimeIndexPath);
            if (info.Length > 512 * 1024)
                return null;

            try
            {
                await using var stream = new FileStream(
                    _runtimeIndexPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                _runtimeIndex = await JsonSerializer.DeserializeAsync<RuntimeIndexDocument>(
                    stream, IndexJsonOptions, cancellationToken);
                return _runtimeIndex;
            }
            catch (JsonException)
            {
                return null;
            }
        }
        finally
        {
            _indexGate.Release();
        }
    }

    private static bool IsIndexEntryCurrent(RuntimeIndexEntry entry)
    {
        try
        {
            if (!File.Exists(entry.ExecutablePath))
                return false;
            var info = new FileInfo(entry.ExecutablePath);
            return info.Length == entry.Length &&
                   info.LastWriteTimeUtc.Ticks == entry.LastWriteUtcTicks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static RuntimeIndexEntry CreateIndexEntry(JavaRuntimeInfo runtime)
    {
        var info = new FileInfo(runtime.ExecutablePath);
        return new RuntimeIndexEntry(
            runtime.ExecutablePath, runtime.MajorVersion, runtime.Architecture,
            runtime.IsX64, info.Length, info.LastWriteTimeUtc.Ticks);
    }

    private async Task SaveRuntimeIndexAsync(
        IEnumerable<RuntimeIndexEntry> runtimes,
        bool scanComplete,
        CancellationToken cancellationToken)
    {
        await _indexGate.WaitAsync(cancellationToken);
        try
        {
            var unique = runtimes
                .GroupBy(x => x.ExecutablePath, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Last())
                .ToArray();
            var document = new RuntimeIndexDocument(DateTimeOffset.UtcNow, unique, scanComplete);
            var temporary = _runtimeIndexPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var stream = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    16 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await JsonSerializer.SerializeAsync(stream, document, IndexJsonOptions, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }
                File.Move(temporary, _runtimeIndexPath, true);
                _runtimeIndex = document;
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
        finally
        {
            _indexGate.Release();
        }
    }

    private async Task AddRuntimeToIndexAsync(
        JavaRuntimeInfo runtime,
        CancellationToken cancellationToken)
    {
        var current = await LoadRuntimeIndexAsync(cancellationToken);
        var entries = current?.Runtimes.ToList() ?? [];
        entries.RemoveAll(x => string.Equals(
            x.ExecutablePath, runtime.ExecutablePath, StringComparison.OrdinalIgnoreCase));
        entries.Add(CreateIndexEntry(runtime));
        await SaveRuntimeIndexAsync(entries, current?.ScanComplete ?? false, cancellationToken);
    }

    private sealed record InspectedRuntime(long Length, long LastWriteUtcTicks, JavaRuntimeInfo Runtime);
    public sealed record RuntimeIndexDocument(
        DateTimeOffset ScannedAtUtc,
        RuntimeIndexEntry[] Runtimes,
        bool ScanComplete = true);
    public sealed record RuntimeIndexEntry(
        string ExecutablePath,
        int MajorVersion,
        string Architecture,
        bool IsX64,
        long Length,
        long LastWriteUtcTicks);

    private async Task<JavaRuntimeInfo> InspectAndEnsureAsync(
        string executablePath,
        int requiredMajor,
        CancellationToken cancellationToken)
    {
        var runtime = await InspectAsync(executablePath, cancellationToken);
        EnsureCompatible(runtime, requiredMajor);
        return runtime;
    }

    private static void EnsureCompatible(JavaRuntimeInfo runtime, int requiredMajor)
    {
        if (!runtime.IsX64)
            throw new InvalidOperationException(
                $"The selected Java runtime is {runtime.Architecture}, but this launcher requires 64-bit x64 Java.");
        if (runtime.MajorVersion != requiredMajor)
            throw new InvalidOperationException(
                $"This Minecraft version requires Java {requiredMajor}; the selected runtime is Java {runtime.MajorVersion}.");
    }

    private IEnumerable<string> EnumerateCandidates()
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddHome(string? home)
        {
            if (string.IsNullOrWhiteSpace(home))
                return;
            try
            {
                var fullHome = Path.GetFullPath(Environment.ExpandEnvironmentVariables(home.Trim().Trim('"')));
                AddExecutable(Path.Combine(fullHome, "bin", "javaw.exe"));
                AddExecutable(Path.Combine(fullHome, "bin", "java.exe"));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Ignore malformed environment variables and inaccessible folders.
            }
        }

        void AddExecutable(string path)
        {
            if (File.Exists(path))
                candidates.Add(Path.GetFullPath(path));
        }

        AddHome(_runtimeRoot);
        foreach (var child in SafeDirectories(_runtimeRoot, 100))
            AddHome(child);

        AddHome(Environment.GetEnvironmentVariable("JAVA_HOME"));
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                AddExecutable(Path.Combine(directory, "javaw.exe"));
                AddExecutable(Path.Combine(directory, "java.exe"));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Continue through PATH even when one entry is malformed.
            }
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localPrograms = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        foreach (var root in new[]
                 {
                     Path.Combine(programFiles, "Java"),
                     Path.Combine(programFiles, "Eclipse Adoptium"),
                     Path.Combine(programFiles, "Microsoft"),
                     Path.Combine(programFiles, "Amazon Corretto"),
                     Path.Combine(programFiles, "Zulu"),
                     Path.Combine(programFilesX86, "Java"),
                     Path.Combine(localPrograms, "Eclipse Adoptium"),
                     Path.Combine(localPrograms, "Microsoft"),
                     Path.Combine(localPrograms, "Java")
                 })
        {
            foreach (var child in SafeDirectories(root, 100))
                AddHome(child);
        }

        return candidates;
    }

    private static IReadOnlyList<string> SafeDirectories(string path, int maximum)
    {
        if (!Directory.Exists(path))
            return Array.Empty<string>();

        try
        {
            return Directory.EnumerateDirectories(path).Take(maximum).ToArray();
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

    private static bool IsX64Architecture(string architecture) =>
        string.Equals(architecture, "amd64", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(architecture, "x86_64", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnderDirectory(string path, string root)
    {
        var fullPath = Path.GetFullPath(path);
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static void ExtractArchiveSafely(
        string archivePath, string destinationRoot, CancellationToken cancellationToken)
    {
        var fullRoot = Path.GetFullPath(destinationRoot).TrimEnd(Path.DirectorySeparatorChar) +
                       Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(archivePath);

        if (archive.Entries.Count > MaximumArchiveEntries)
            throw new InvalidDataException("The Java runtime archive contains too many entries.");

        long expandedBytes = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            expandedBytes = checked(expandedBytes + entry.Length);
            if (expandedBytes > MaximumExpandedBytes)
                throw new InvalidDataException("The Java runtime archive expands beyond the 2 GiB safety limit.");

            var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(relative))
                throw new InvalidDataException("The Java archive contains a rooted path.");

            var target = Path.GetFullPath(Path.Combine(destinationRoot, relative));
            if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The Java archive contains a path outside its extraction folder.");

            if (entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                entry.FullName.EndsWith("\\", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }

    private static bool StringEquals(JsonElement element, string property, string expected) =>
        string.Equals(ReadString(element, property), expected, StringComparison.OrdinalIgnoreCase);

    private static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
