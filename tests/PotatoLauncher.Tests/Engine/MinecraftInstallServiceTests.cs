using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;
using PotatoLauncher.LauncherEngine.Install;
using Xunit;

namespace PotatoLauncher.Tests.Engine;

public sealed class MinecraftInstallServiceTests
{
    [Fact]
    public async Task InstallAsync_DownloadsClient_VerifiesHash_AndBuildsOfflineArguments()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var clientBytes = Encoding.UTF8.GetBytes("sample-client-jar");
            var sha1 = Convert.ToHexString(SHA1.HashData(clientBytes)).ToLowerInvariant();
            var usernameToken = "$" + "{auth_player_name}";
            var uuidToken = "$" + "{auth_uuid}";
            var metadata = JsonSerializer.Serialize(new
            {
                id = "1.0",
                type = "release",
                mainClass = "net.minecraft.client.main.Main",
                downloads = new
                {
                    client = new
                    {
                        url = "https://cdn.test/client.jar",
                        sha1,
                        size = clientBytes.Length
                    }
                },
                arguments = new
                {
                    jvm = new[] { "-Dtest=true" },
                    game = new[] { "--username", usernameToken, "--uuid", uuidToken }
                }
            });

            using var http = new HttpClient(new FakeHandler(request =>
            {
                if (request.RequestUri!.AbsoluteUri == "https://meta.test/1.0.json")
                    return Response(Encoding.UTF8.GetBytes(metadata), request);
                if (request.RequestUri.AbsoluteUri == "https://cdn.test/client.jar")
                    return Response(clientBytes, request);
                return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request };
            }));

            var installer = new MinecraftInstallService(http, new FakeStore(), Path.Combine(root, "game"));
            var account = new OfflineAccount(
                Guid.NewGuid(), "Steve", "5627dd98-e6be-3c21-b8a8-e92344183641",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            var java = Path.Combine(root, "java.exe");
            await File.WriteAllTextAsync(java, "test executable");

            var version = new VersionEntry(
                "1.0", "Minecraft 1.0", VersionKind.Release, "release", VersionSource.Mojang,
                new Uri("https://meta.test/1.0.json"), null, DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow, 1, false, true, null);

            var result = await installer.InstallAsync(version, account, java, 1536);

            var installedClient = Path.Combine(root, "game", "versions", "1.0", "1.0.jar");
            Assert.True(File.Exists(installedClient));
            Assert.Equal(sha1, Convert.ToHexString(SHA1.HashData(await File.ReadAllBytesAsync(installedClient))).ToLowerInvariant());
            Assert.Equal("net.minecraft.client.main.Main", result.MainClass);
            Assert.Contains("-Dtest=true", result.JvmArguments);
            Assert.Contains("-Xmx1536M", result.JvmArguments);
            Assert.Contains("--username", result.GameArguments);
            Assert.Contains("Steve", result.GameArguments);
            Assert.Contains("5627dd98e6be3c21b8a8e92344183641", result.GameArguments);
            Assert.Contains("-cp", result.JvmArguments);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task InstallAsync_RejectsHashMismatch_AndDoesNotPublishCorruptJar()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var clientBytes = Encoding.UTF8.GetBytes("bad-client");
            var metadata = JsonSerializer.Serialize(new
            {
                id = "1.0",
                type = "release",
                mainClass = "test.Main",
                downloads = new
                {
                    client = new
                    {
                        url = "https://cdn.test/client.jar",
                        sha1 = new string('0', 40),
                        size = clientBytes.Length
                    }
                }
            });

            using var http = new HttpClient(new FakeHandler(request =>
            {
                if (request.RequestUri!.AbsoluteUri == "https://meta.test/1.0.json")
                    return Response(Encoding.UTF8.GetBytes(metadata), request);
                if (request.RequestUri.AbsoluteUri == "https://cdn.test/client.jar")
                    return Response(clientBytes, request);
                return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request };
            }));

            var installer = new MinecraftInstallService(http, new FakeStore(), Path.Combine(root, "game"));
            var java = Path.Combine(root, "java.exe");
            await File.WriteAllTextAsync(java, "test executable");
            var account = new OfflineAccount(Guid.NewGuid(), "Steve",
                "5627dd98-e6be-3c21-b8a8-e92344183641", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            var version = new VersionEntry(
                "1.0", "Minecraft 1.0", VersionKind.Release, "release", VersionSource.Mojang,
                new Uri("https://meta.test/1.0.json"), null, null, null, null, false, true, null);

            await Assert.ThrowsAsync<IOException>(() => installer.InstallAsync(version, account, java));

            Assert.False(File.Exists(Path.Combine(root, "game", "versions", "1.0", "1.0.jar")));
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "game", "versions", "1.0"), "*.download"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static HttpResponseMessage Response(byte[] data, HttpRequestMessage request) =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(data),
            RequestMessage = request
        };

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "PotatoLauncherTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class FakeStore : IVersionCatalogStore
    {
        public Task<VersionCatalogSnapshot?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<VersionCatalogSnapshot?>(VersionCatalogSnapshot.Empty);

        public Task SaveAsync(VersionCatalogSnapshot snapshot, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
