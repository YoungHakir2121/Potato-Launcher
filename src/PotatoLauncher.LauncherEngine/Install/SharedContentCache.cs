using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PotatoLauncher.LauncherEngine.Install;

public sealed record SharedCacheUsage(int ObjectCount, long Bytes);

/// <summary>
/// SHA-1-addressed immutable store for artifacts whose trusted Minecraft metadata
/// supplies a SHA-1 and optional expected length. Saves are streamed, verified and
/// atomically published. Per-object gates coalesce concurrent instance requests.
/// </summary>
// AI_AGENT_CACHE: Object storage and instance cleanup start here.
// EnsureFileAsync verifies/trusts downloads; DeleteInstanceDirectoryAsync safely removes
// instance links; PruneUnusedAsync removes only old, unreferenced cache objects.
public sealed class SharedContentCache
{
    private const long MaximumDownloadBytes = 1024L * 1024 * 1024;
    private const int BufferSize = 64 * 1024;
    // Fixed lock striping bounds memory regardless of how many unique Minecraft assets
    // are encountered during a long launcher session.
    private static readonly SemaphoreSlim[] ObjectLocks =
        Enumerable.Range(0, 257).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private readonly HttpClient _http;
    private readonly DownloadScheduler _scheduler;
    private readonly string _objectsRoot;

    public SharedContentCache(HttpClient http, string root, DownloadScheduler scheduler)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _objectsRoot = Path.Combine(Path.GetFullPath(root), "sha1");
        Directory.CreateDirectory(_objectsRoot);
    }

    public string GetObjectPath(string sha1)
    {
        ValidateSha1(sha1);
        var normalized = sha1.ToLowerInvariant();
        return Path.Combine(_objectsRoot, normalized[..2], normalized);
    }

    public async Task EnsureFileAsync(
        Uri uri,
        string destination,
        string sha1,
        long? expectedSize,
        IProgress<InstallProgress>? progress,
        string label,
        CancellationToken cancellationToken)
    {
        ValidateSha1(sha1);
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("Shared cache accepts HTTPS sources only.");
        if (expectedSize is < 0 or > MaximumDownloadBytes)
            throw new InvalidDataException($"Invalid expected length for {label}.");

        var normalizedHash = sha1.ToLowerInvariant();
        var objectPath = GetObjectPath(normalizedHash);
        var fullDestination = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDestination)!);

        var objectGate = GetObjectGate(normalizedHash);
        await objectGate.WaitAsync(cancellationToken);
        try
        {
            var objectExists = File.Exists(objectPath);
            var objectIsValid = objectExists &&
                await IsValidAsync(objectPath, normalizedHash, expectedSize, cancellationToken);

            if (objectIsValid)
            {
                if (File.Exists(fullDestination))
                {
                    if (AreSameFile(objectPath, fullDestination))
                        return;

                    // A valid copy fallback is independently usable. Do not copy it again
                    // on every launch when hardlinks are unavailable or volumes differ.
                    if (await IsValidAsync(fullDestination, normalizedHash, expectedSize, cancellationToken))
                        return;
                }

                await MaterializeAsync(
                    objectPath, fullDestination, normalizedHash, expectedSize, cancellationToken);
                return;
            }

            if (objectExists)
                DeleteReadOnlyFile(objectPath);

            Directory.CreateDirectory(Path.GetDirectoryName(objectPath)!);
            var destinationIsValid = await IsValidAsync(
                fullDestination, normalizedHash, expectedSize, cancellationToken);

            if (destinationIsValid)
            {
                await _scheduler.RunAsync(
                    ct => CopyAndVerifyAsync(fullDestination, objectPath, normalizedHash, expectedSize, ct),
                    cancellationToken);
                MakeReadOnly(objectPath);
                await MaterializeAsync(
                    objectPath, fullDestination, normalizedHash, expectedSize, cancellationToken);
                return;
            }

            await _scheduler.RunAsync(
                ct => DownloadAndPublishAsync(uri, objectPath, normalizedHash, expectedSize, progress, label, ct),
                cancellationToken);
            await MaterializeAsync(
                objectPath, fullDestination, normalizedHash, expectedSize, cancellationToken);
        }
        finally
        {
            objectGate.Release();
        }
    }

    public async Task CreateReadOnlyReferenceAsync(
        string source,
        string destination,
        string sha1,
        long? expectedSize,
        CancellationToken cancellationToken = default)
    {
        ValidateSha1(sha1);
        var normalizedHash = sha1.ToLowerInvariant();
        var objectGate = GetObjectGate(normalizedHash);
        await objectGate.WaitAsync(cancellationToken);
        try
        {
            var fullSource = Path.GetFullPath(source);
            var fullDestination = Path.GetFullPath(destination);
            if (!await IsValidAsync(fullSource, normalizedHash, expectedSize, cancellationToken))
                throw new InvalidDataException("A verified source asset is required before creating a shared reference.");

            if (await IsValidAsync(fullDestination, normalizedHash, expectedSize, cancellationToken))
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(fullDestination)!);
            await MaterializeAsync(
                fullSource, fullDestination, normalizedHash, expectedSize, cancellationToken);
        }
        finally
        {
            objectGate.Release();
        }
    }

    /// <summary>
    /// Deletes one instance tree while detaching any cached hard links under their
    /// per-object gate, then restores the canonical cache object's read-only attribute.
    /// </summary>
    public async Task DeleteInstanceDirectoryAsync(
        string instanceDirectory,
        CancellationToken cancellationToken = default)
    {
        var fullRoot = Path.GetFullPath(instanceDirectory);
        if (!Directory.Exists(fullRoot))
            return;

        if (IsSameOrBelow(fullRoot, _objectsRoot) || IsSameOrBelow(_objectsRoot, fullRoot))
            throw new InvalidOperationException("The shared content cache cannot be deleted as an instance.");

        var canonicalByIdentity = new Dictionary<FileIdentity, string>();
        if (OperatingSystem.IsWindows() && Directory.Exists(_objectsRoot))
        {
            foreach (var cacheFile in Directory.EnumerateFiles(_objectsRoot, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var hash = Path.GetFileName(cacheFile);
                if (hash.Length != 40 || !hash.All(Uri.IsHexDigit))
                    continue;
                try
                {
                    if (GetLinkCount(cacheFile) <= 1)
                        continue;
                    var identity = TryGetFileIdentity(cacheFile);
                    if (identity is not null)
                        canonicalByIdentity.TryAdd(identity.Value, cacheFile);
                }
                catch (IOException)
                {
                    // Ignore objects that are transiently unavailable during a cleanup.
                }
                catch (UnauthorizedAccessException)
                {
                    // Objects without readable file identity are not assumed to be safe links.
                }
            }
        }

        foreach (var file in Directory.EnumerateFiles(fullRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(file))
                continue;

            var identity = OperatingSystem.IsWindows() ? TryGetFileIdentity(file) : null;
            if (identity is not null && canonicalByIdentity.TryGetValue(identity.Value, out var canonical))
            {
                var objectGate = GetObjectGate(Path.GetFileName(canonical));
                await objectGate.WaitAsync(cancellationToken);
                try
                {
                    if (File.Exists(file))
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                        File.Delete(file);
                    }
                    if (File.Exists(canonical))
                        MakeReadOnly(canonical);
                }
                finally
                {
                    objectGate.Release();
                }
            }
            else if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0)
            {
                // If Windows could not identify the file, do not make a possibly shared
                // object writable. Refuse deletion rather than weaken cache immutability.
                if (OperatingSystem.IsWindows() && identity is null)
                    throw new IOException(
                        $"Cannot safely identify read-only instance file '{file}'; refusing to delete it.");

                // This is an instance-owned read-only file or a copy on a non-Windows volume.
                File.SetAttributes(file, FileAttributes.Normal);
            }
        }

        Directory.Delete(fullRoot, recursive: true);
    }

    public Task<SharedCacheUsage> InspectAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_objectsRoot))
            return Task.FromResult(new SharedCacheUsage(0, 0));

        var count = 0;
        long bytes = 0;
        foreach (var path in Directory.EnumerateFiles(_objectsRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (name.Length != 40 || !name.All(Uri.IsHexDigit))
                continue;
            try
            {
                var info = new FileInfo(path);
                bytes = checked(bytes + info.Length);
                count++;
            }
            catch (IOException)
            {
                // A cache object may be in the process of atomic replacement.
            }
            catch (UnauthorizedAccessException)
            {
                // Continue reporting readable cache objects.
            }
        }

        return Task.FromResult(new SharedCacheUsage(count, bytes));
    }

    /// <summary>
    /// Removes only old cache objects with no external hard links. An instance-local
    /// hard link increments the NTFS link count, so deleting an instance cannot make
    /// another instance lose its shared bytes.
    /// </summary>
    public async Task<long> PruneUnusedAsync(
        TimeSpan minimumAge,
        CancellationToken cancellationToken = default)
    {
        if (minimumAge < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(minimumAge));
        if (!Directory.Exists(_objectsRoot))
            return 0;

        long removedBytes = 0;
        var cutoff = DateTime.UtcNow - minimumAge;
        foreach (var path in Directory.EnumerateFiles(_objectsRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hash = Path.GetFileName(path);
            if (hash.Length != 40 || !hash.All(Uri.IsHexDigit))
                continue;

            var objectGate = GetObjectGate(hash);
            await objectGate.WaitAsync(cancellationToken);
            try
            {
                if (!File.Exists(path))
                    continue;

                var info = new FileInfo(path);
                if (info.LastWriteTimeUtc > cutoff || GetLinkCount(path) > 1)
                    continue;

                var length = info.Length;
                DeleteReadOnlyFile(path);
                if (!File.Exists(path))
                    removedBytes = checked(removedBytes + length);
            }
            catch (IOException)
            {
                // Never fail a cleanup because another process has the object open.
            }
            catch (UnauthorizedAccessException)
            {
                // Preserve objects whose access rights prevent safe removal.
            }
            finally
            {
                objectGate.Release();
            }
        }

        return removedBytes;
    }

    private async Task DownloadAndPublishAsync(
        Uri uri,
        string objectPath,
        string sha1,
        long? expectedSize,
        IProgress<InstallProgress>? progress,
        string label,
        CancellationToken cancellationToken)
    {
        var temporary = objectPath + "." + Guid.NewGuid().ToString("N") + ".download";
        Exception? lastError = null;
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    progress?.Report(new InstallProgress($"Downloading shared object: {label}"));
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.UserAgent.ParseAdd("PotatoLauncher/2.0");
                    using var response = await _http.SendAsync(
                        request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                    response.EnsureSuccessStatusCode();
                    if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                        throw new InvalidDataException("Shared object download redirected outside HTTPS.");
                    if (response.Content.Headers.ContentLength is > MaximumDownloadBytes)
                        throw new InvalidDataException($"Shared object {label} exceeds 1 GiB.");

                    using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
                        System.Security.Cryptography.HashAlgorithmName.SHA1);
                    long received = 0;
                    var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                    try
                    {
                        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
                        await using (var output = new FileStream(
                            temporary, FileMode.Create, FileAccess.Write, FileShare.None,
                            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                        {
                            while (true)
                            {
                                var read = await input.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken);
                                if (read == 0)
                                    break;
                                received += read;
                                if (received > MaximumDownloadBytes ||
                                    (expectedSize.HasValue && received > expectedSize.Value))
                                    throw new InvalidDataException($"Shared object {label} is larger than expected.");
                                hash.AppendData(buffer, 0, read);
                                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                                progress?.Report(new InstallProgress($"Downloading shared object: {label}", received, expectedSize ?? 0));
                            }

                            await output.FlushAsync(cancellationToken);
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }

                    if (expectedSize.HasValue && received != expectedSize.Value)
                        throw new InvalidDataException($"Shared object {label} has an unexpected length.");

                    var actual = Convert.ToHexString(hash.GetHashAndReset());
                    if (!actual.Equals(sha1, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"SHA-1 verification failed for shared object {label}.");

                    File.Move(temporary, objectPath, true);
                    MakeReadOnly(objectPath);
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException)
                {
                    lastError = ex;
                    TryDeleteFile(temporary);
                    if (attempt < 2)
                        await Task.Delay(TimeSpan.FromMilliseconds(350 * (attempt + 1)), cancellationToken);
                }
            }

            throw new IOException($"Could not download shared object '{label}' after three attempts.", lastError);
        }
        finally
        {
            TryDeleteFile(temporary);
        }
    }

    private static async Task CopyAndVerifyAsync(
        string source, string destination, string sha1, long? expectedSize, CancellationToken cancellationToken)
    {
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
                System.Security.Cryptography.HashAlgorithmName.SHA1);
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            long copied = 0;
            try
            {
                await using (var input = new FileStream(
                    source, FileMode.Open, FileAccess.Read, FileShare.Read,
                    BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var output = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    while (true)
                    {
                        var read = await input.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken);
                        if (read == 0)
                            break;
                        copied += read;
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }
                    await output.FlushAsync(cancellationToken);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            if ((expectedSize.HasValue && copied != expectedSize.Value) ||
                !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha1, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("An instance-local file failed verification before it could enter the shared cache.");

            File.Move(temporary, destination, true);
        }
        finally
        {
            TryDeleteFile(temporary);
        }
    }

    private async Task MaterializeAsync(
        string source,
        string destination,
        string sha1,
        long? expectedSize,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".cache";
        var linked = false;
        try
        {
            var sameVolume = string.Equals(
                Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase);
            linked = OperatingSystem.IsWindows() && sameVolume &&
                     CreateHardLink(temporary, source, IntPtr.Zero);

            if (!linked)
            {
                using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
                    System.Security.Cryptography.HashAlgorithmName.SHA1);
                var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                long copied = 0;
                try
                {
                    await using (var input = new FileStream(
                        source, FileMode.Open, FileAccess.Read, FileShare.Read,
                        BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    await using (var output = new FileStream(
                        temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        while (true)
                        {
                            var read = await input.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken);
                            if (read == 0)
                                break;
                            copied += read;
                            hash.AppendData(buffer, 0, read);
                            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        }
                        await output.FlushAsync(cancellationToken);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                if ((expectedSize.HasValue && copied != expectedSize.Value) ||
                    !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha1, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("A materialized cache copy failed SHA-1 or length verification.");
            }

            MakeReadOnly(temporary);
            if (File.Exists(destination))
                DeleteReadOnlyFile(destination);
            File.Move(temporary, destination, true);
        }
        finally
        {
            TryDeleteFile(temporary);
            // Creating a temporary hardlink changes the file attribute of every link.
            // If publication failed, restore the canonical cache object's immutability.
            if (linked && File.Exists(source))
                MakeReadOnly(source);
        }
    }

    private static async Task<bool> IsValidAsync(
        string path, string sha1, long? expectedSize, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return false;
        var info = new FileInfo(path);
        if (info.Length > MaximumDownloadBytes ||
            (expectedSize.HasValue && info.Length != expectedSize.Value))
            return false;

        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA1);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken);
                if (read == 0)
                    break;
                hash.AppendData(buffer, 0, read);
            }
            return Convert.ToHexString(hash.GetHashAndReset()).Equals(sha1, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool AreSameFile(string firstPath, string secondPath)
    {
        if (!OperatingSystem.IsWindows() ||
            !File.Exists(firstPath) || !File.Exists(secondPath))
            return false;

        var first = TryGetFileIdentity(firstPath);
        var second = TryGetFileIdentity(secondPath);
        return first.HasValue && second.HasValue && first.Value == second.Value;
    }

    private static FileIdentity? TryGetFileIdentity(string path)
    {
        try
        {
            using var handle = File.OpenHandle(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(handle, out var information)
                ? new FileIdentity(information.VolumeSerialNumber, information.FileIndexHigh, information.FileIndexLow)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsSameOrBelow(string path, string parent)
    {
        var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullParent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(fullParent, StringComparison.OrdinalIgnoreCase);
    }

    private static int GetLinkCount(string path)
    {
        if (!OperatingSystem.IsWindows())
            return 1;

        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return GetFileInformationByHandle(handle, out var information)
            ? checked((int)information.NumberOfLinks)
            : int.MaxValue;
    }

    private static SemaphoreSlim GetObjectGate(string sha1)
    {
        var index = (StringComparer.OrdinalIgnoreCase.GetHashCode(sha1) & int.MaxValue) % ObjectLocks.Length;
        return ObjectLocks[index];
    }

    private static void ValidateSha1(string sha1)
    {
        if (sha1.Length != 40 || !sha1.All(Uri.IsHexDigit))
            throw new InvalidDataException("Shared cache requires a valid SHA-1 from trusted metadata.");
    }

    private static void MakeReadOnly(string path)
    {
        if (File.Exists(path))
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
    }

    private static void DeleteReadOnlyFile(string path)
    {
        if (!File.Exists(path))
            return;
        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteEmptyDirectories(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (directory is not null && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFileName, string existingFileName, IntPtr securityAttributes);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FileIdentity(uint VolumeSerialNumber, uint FileIndexHigh, uint FileIndexLow);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle handle, out ByHandleFileInformation information);
}
