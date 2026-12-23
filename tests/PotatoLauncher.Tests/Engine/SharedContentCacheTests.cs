using System.Net;
using System.Security.Cryptography;
using PotatoLauncher.LauncherEngine.Install;
using Xunit;

namespace PotatoLauncher.Tests.Engine;

public sealed class SharedContentCacheTests
{
    [Fact]
    public async Task EnsureFileAsync_ReusesVerifiedObjectAcrossTwoInstances()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var bytes = Enumerable.Range(0, 4096).Select(x => (byte)(x % 251)).ToArray();
            var sha1 = Hash(bytes);
            var handler = new CountingHandler((request, _) =>
                Task.FromResult(Ok(bytes, request)));
            using var http = new HttpClient(handler);
            var cache = new SharedContentCache(http, Path.Combine(root, "cache"), new DownloadScheduler(2));

            var first = Path.Combine(root, "instances", "one", "game", "libraries", "sample.jar");
            var second = Path.Combine(root, "instances", "two", "game", "libraries", "sample.jar");

            await cache.EnsureFileAsync(new Uri("https://cdn.test/sample.jar"), first, sha1,
                bytes.Length, null, "first library", CancellationToken.None);
            await cache.EnsureFileAsync(new Uri("https://cdn.test/sample.jar"), second, sha1,
                bytes.Length, null, "second library", CancellationToken.None);

            Assert.Equal(1, handler.RequestCount);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(first));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(second));
            Assert.True(File.Exists(cache.GetObjectPath(sha1)));

            var usage = await cache.InspectAsync();
            Assert.Equal(1, usage.ObjectCount);
            Assert.Equal(bytes.Length, usage.Bytes);
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    [Fact]
    public async Task EnsureFileAsync_RepairsCorruptedCachedObject()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var expected = System.Text.Encoding.UTF8.GetBytes("expected verified bytes");
            var sha1 = Hash(expected);
            var handler = new CountingHandler((request, _) =>
                Task.FromResult(Ok(expected, request)));
            using var http = new HttpClient(handler);
            var cache = new SharedContentCache(http, Path.Combine(root, "cache"), new DownloadScheduler(1));
            var objectPath = cache.GetObjectPath(sha1);
            Directory.CreateDirectory(Path.GetDirectoryName(objectPath)!);
            await File.WriteAllTextAsync(objectPath, "corrupt");
            File.SetAttributes(objectPath, FileAttributes.ReadOnly);

            var destination = Path.Combine(root, "instance", "libraries", "sample.jar");
            await cache.EnsureFileAsync(new Uri("https://cdn.test/sample.jar"), destination, sha1,
                expected.Length, null, "repair", CancellationToken.None);

            Assert.Equal(1, handler.RequestCount);
            Assert.Equal(expected, await File.ReadAllBytesAsync(objectPath));
            Assert.Equal(expected, await File.ReadAllBytesAsync(destination));
            Assert.True((File.GetAttributes(objectPath) & FileAttributes.ReadOnly) != 0);
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    [Fact]
    public async Task EnsureFileAsync_CoalescesConcurrentRequestsForSameSha1()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes("one shared library requested by multiple instances");
            var sha1 = Hash(bytes);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new CountingHandler(async (request, cancellationToken) =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
                return Ok(bytes, request);
            });
            using var http = new HttpClient(handler);
            var cache = new SharedContentCache(http, Path.Combine(root, "cache"), new DownloadScheduler(3));

            var first = cache.EnsureFileAsync(
                new Uri("https://cdn.test/shared.jar"),
                Path.Combine(root, "instance-one", "libraries", "shared.jar"),
                sha1, bytes.Length, null, "first request", CancellationToken.None);

            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var second = cache.EnsureFileAsync(
                new Uri("https://cdn.test/shared.jar"),
                Path.Combine(root, "instance-two", "libraries", "shared.jar"),
                sha1, bytes.Length, null, "second request", CancellationToken.None);

            await Task.Delay(50);
            release.TrySetResult();
            await Task.WhenAll(first, second);

            Assert.Equal(1, handler.RequestCount);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(
                Path.Combine(root, "instance-one", "libraries", "shared.jar")));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(
                Path.Combine(root, "instance-two", "libraries", "shared.jar")));
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    [Fact]
    public async Task EnsureFileAsync_CancellationRemovesTemporaryDownload()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new CountingHandler(async (_, cancellationToken) =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("The delay should be cancelled.");
            });
            using var http = new HttpClient(handler);
            var cache = new SharedContentCache(http, Path.Combine(root, "cache"), new DownloadScheduler(1));
            var bytes = System.Text.Encoding.UTF8.GetBytes("cancel me");
            var sha1 = Hash(bytes);
            var destination = Path.Combine(root, "instance", "library.jar");
            using var cancellation = new CancellationTokenSource();

            var operation = cache.EnsureFileAsync(
                new Uri("https://cdn.test/library.jar"), destination, sha1,
                bytes.Length, null, "cancel", cancellation.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);

            Assert.False(File.Exists(cache.GetObjectPath(sha1)));
            Assert.False(File.Exists(destination));
            var cacheDirectory = Path.GetDirectoryName(cache.GetObjectPath(sha1))!;
            Assert.Empty(Directory.GetFiles(cacheDirectory, "*.download"));
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    [Fact]
    public async Task EnsureFileAsync_FailedNetworkLeavesNoPublishedObject()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var handler = new CountingHandler((_, _) =>
                Task.FromException<HttpResponseMessage>(new HttpRequestException("offline")));
            using var http = new HttpClient(handler);
            var cache = new SharedContentCache(http, Path.Combine(root, "cache"), new DownloadScheduler(1));
            var expected = System.Text.Encoding.UTF8.GetBytes("not downloaded");
            var sha1 = Hash(expected);

            await Assert.ThrowsAsync<IOException>(() => cache.EnsureFileAsync(
                new Uri("https://cdn.test/offline.jar"),
                Path.Combine(root, "instance", "offline.jar"),
                sha1, expected.Length, null, "offline", CancellationToken.None));

            Assert.Equal(3, handler.RequestCount);
            Assert.False(File.Exists(cache.GetObjectPath(sha1)));
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    [Fact]
    public async Task DeleteInstanceDirectoryAsync_DoesNotDamageAnotherInstanceOrSharedObject()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes("keep this shared file available");
            var sha1 = Hash(bytes);
            var handler = new CountingHandler((request, _) =>
                Task.FromResult(Ok(bytes, request)));
            using var http = new HttpClient(handler);
            var cache = new SharedContentCache(http, Path.Combine(root, "cache"), new DownloadScheduler(2));
            var firstRoot = Path.Combine(root, "instances", "one");
            var secondRoot = Path.Combine(root, "instances", "two");
            var first = Path.Combine(firstRoot, "game", "libraries", "shared.jar");
            var second = Path.Combine(secondRoot, "game", "libraries", "shared.jar");

            await cache.EnsureFileAsync(new Uri("https://cdn.test/shared.jar"), first, sha1,
                bytes.Length, null, "first", CancellationToken.None);
            await cache.EnsureFileAsync(new Uri("https://cdn.test/shared.jar"), second, sha1,
                bytes.Length, null, "second", CancellationToken.None);

            await cache.DeleteInstanceDirectoryAsync(firstRoot);

            Assert.False(Directory.Exists(firstRoot));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(second));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(cache.GetObjectPath(sha1)));
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    [Fact]
    public async Task PruneUnusedAsync_LeavesRecentlyUsedOrLinkedObjects()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes("retained");
            var sha1 = Hash(bytes);
            var handler = new CountingHandler((request, _) =>
                Task.FromResult(Ok(bytes, request)));
            using var http = new HttpClient(handler);
            var cache = new SharedContentCache(http, Path.Combine(root, "cache"), new DownloadScheduler(1));
            var destination = Path.Combine(root, "instance", "libraries", "retained.jar");
            await cache.EnsureFileAsync(new Uri("https://cdn.test/retained.jar"), destination,
                sha1, bytes.Length, null, "retain", CancellationToken.None);

            var removed = await cache.PruneUnusedAsync(TimeSpan.Zero);

            if (File.Exists(cache.GetObjectPath(sha1)))
                Assert.Equal(0, removed);
            else
                Assert.Equal(bytes.Length, removed); // Copy fallback leaves the instance-owned copy independent.

            Assert.True(File.Exists(destination));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(destination));
        }
        finally
        {
            DeleteTemporaryDirectory(root);
        }
    }

    private static void DeleteTemporaryDirectory(string path)
    {
        if (!Directory.Exists(path))
            return;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); }
            catch (FileNotFoundException) { }
        }
        Directory.Delete(path, true);
    }

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA1.HashData(bytes)).ToLowerInvariant();

    private static HttpResponseMessage Ok(byte[] bytes, HttpRequestMessage request) =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
            RequestMessage = request
        };

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "PotatoLauncherTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class CountingHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int _requestCount;
        public int RequestCount => Volatile.Read(ref _requestCount);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            return await respond(request, cancellationToken);
        }
    }
}
