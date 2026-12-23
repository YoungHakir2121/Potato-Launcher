using System.Net;
using System.Text;
using System.Text.Json;
using PotatoLauncher.Core.Models;
using PotatoLauncher.LauncherEngine.Loaders;
using Xunit;

namespace PotatoLauncher.Tests.Engine;

public sealed class MinecraftLoaderServiceTests
{
    [Fact]
    public async Task GetVersionsAsync_ReadsStableFabricLoaderVersions()
    {
        var json = """
            [
              { "loader": { "version": "0.16.8", "stable": false } },
              { "loader": { "version": "0.16.9", "stable": true } }
            ]
            """;
        using var http = new HttpClient(new FakeHandler(request =>
        {
            Assert.Equal(
                "https://meta.fabricmc.net/v2/versions/loader/1.21.1",
                request.RequestUri!.AbsoluteUri);
            return Response(Encoding.UTF8.GetBytes(json), request);
        }));

        var service = new MinecraftLoaderService(http);
        var versions = await service.GetVersionsAsync(MinecraftLoaderKind.Fabric, "1.21.1");

        Assert.Equal(2, versions.Count);
        Assert.Equal("0.16.9", versions[1].Version);
        Assert.True(versions[1].Stable);
        Assert.Equal("0.16.9",
            await service.GetLatestVersionAsync(MinecraftLoaderKind.Fabric, "1.21.1"));
    }

    [Fact]
    public async Task PrepareProfileAsync_WritesValidatedFabricLaunchProfileToInstance()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var json = """
                {
                  "id": "fabric-loader-0.16.9-1.20.1",
                  "inheritsFrom": "1.20.1",
                  "type": "release",
                  "mainClass": "net.fabricmc.loader.impl.launch.knot.KnotClient",
                  "libraries": [
                    { "name": "net.fabricmc:fabric-loader:0.16.9", "url": "https://maven.fabricmc.net/" }
                  ]
                }
                """;
            using var http = new HttpClient(new FakeHandler(request =>
            {
                Assert.Equal(
                    "https://meta.fabricmc.net/v2/versions/loader/1.20.1/0.16.9/profile/json",
                    request.RequestUri!.AbsoluteUri);
                return Response(Encoding.UTF8.GetBytes(json), request);
            }));

            var service = new MinecraftLoaderService(http);
            var instanceGame = Path.Combine(root, "instances", Guid.NewGuid().ToString("N"), "game");
            var profile = await service.PrepareProfileAsync(
                MinecraftLoaderKind.Fabric, "1.20.1", "0.16.9", instanceGame);

            var profilePath = Path.Combine(
                instanceGame, "versions", "fabric-loader-0.16.9-1.20.1",
                "fabric-loader-0.16.9-1.20.1.json");

            Assert.True(File.Exists(profilePath));
            Assert.Equal("fabric-loader-0.16.9-1.20.1", profile.Id);
            Assert.Equal(VersionSource.Mojang, profile.Source);
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(profilePath));
            Assert.Equal("1.20.1", document.RootElement.GetProperty("inheritsFrom").GetString());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task PrepareProfileAsync_UsesCachedProfileWithoutNetwork()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            const string id = "fabric-loader-0.16.9-1.20.1";
            var gameDirectory = Path.Combine(root, "game");
            var profileDirectory = Path.Combine(gameDirectory, "versions", id);
            Directory.CreateDirectory(profileDirectory);
            await File.WriteAllTextAsync(
                Path.Combine(profileDirectory, id + ".json"),
                """
                {
                  "id": "fabric-loader-0.16.9-1.20.1",
                  "inheritsFrom": "1.20.1",
                  "type": "release",
                  "mainClass": "net.fabricmc.loader.impl.launch.knot.KnotClient",
                  "libraries": []
                }
                """);

            using var http = new HttpClient(new FakeHandler(_ =>
                throw new InvalidOperationException("Network access must not be used for a cached profile.")));
            var service = new MinecraftLoaderService(http);

            var profile = await service.PrepareProfileAsync(
                MinecraftLoaderKind.Fabric, "1.20.1", "0.16.9", gameDirectory);

            Assert.Equal(id, profile.Id);
            Assert.True(profile.IsInstallable);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task PrepareProfileAsync_RejectsProfileForDifferentMinecraftVersion()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var json = """
                {
                  "id": "fabric-loader-0.16.9-1.20.1",
                  "inheritsFrom": "1.19.4",
                  "mainClass": "net.fabricmc.loader.impl.launch.knot.KnotClient",
                  "libraries": []
                }
                """;
            using var http = new HttpClient(new FakeHandler(request =>
                Response(Encoding.UTF8.GetBytes(json), request)));

            var service = new MinecraftLoaderService(http);
            await Assert.ThrowsAsync<InvalidDataException>(() => service.PrepareProfileAsync(
                MinecraftLoaderKind.Fabric,
                "1.20.1",
                "0.16.9",
                Path.Combine(root, "game")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static HttpResponseMessage Response(byte[] bytes, HttpRequestMessage request) =>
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

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
