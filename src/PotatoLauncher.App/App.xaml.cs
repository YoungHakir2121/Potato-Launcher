using System.IO;
using System.Net.Http;
using System.Windows;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Services;
using PotatoLauncher.Infrastructure.Catalog;
using PotatoLauncher.Infrastructure.Storage;
using PotatoLauncher.LauncherEngine.Install;
using PotatoLauncher.LauncherEngine.Launch;
using PotatoLauncher.LauncherEngine.Loaders;
using PotatoLauncher.App.ViewModels;

namespace PotatoLauncher.App;

public partial class App : Application
{
    private HttpClient? _httpClient;
    private HttpClient? _javaHttpClient;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            var paths = LauncherPaths.Create(AppContext.BaseDirectory);
            Directory.CreateDirectory(paths.Root);
            Directory.CreateDirectory(paths.GameDirectory);
            Directory.CreateDirectory(paths.InstancesDirectory);
            Directory.CreateDirectory(paths.LogsDirectory);

            _httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            _javaHttpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var javaRuntimeManager = new JavaRuntimeManager(_javaHttpClient, paths.JavaRuntimesDirectory);

            var catalogStore = new JsonVersionCatalogStore(paths.CatalogFile);
            var accountStore = new JsonAccountStore(paths.AccountsFile);
            var instanceStore = new JsonInstanceStore(paths.InstancesDirectory);

            // Import old 0.61 settings, offline account, installed game folders and
            // supported Vanilla/Fabric/Quilt instances without moving or deleting originals.
            var migration = await new LegacyDataMigrationService().MigrateAsync(
                paths, AppContext.BaseDirectory, accountStore, instanceStore);

            var localVersionRoots = migration.GameDirectories
                .Select(x => Path.Combine(x, "versions"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var sources = new IVersionSource[]
            {
                new MojangManifestSource(_httpClient),
                new HistoricalArchiveSource(),
                new LocalProfileSource(localVersionRoots)
            };
            var catalog = new VersionCatalogService(sources, catalogStore);

            var loaderService = new MinecraftLoaderService(_httpClient);
            var launcher = new MinecraftLaunchService(
                gameRoot => new MinecraftInstallService(_httpClient, catalogStore, gameRoot),
                loaderService,
                new MinecraftProcessLauncher());

            var viewModel = new MainViewModel(
                catalog,
                accountStore,
                new OfflineAccountService(),
                launcher,
                javaRuntimeManager,
                instanceStore,
                paths.InstancesDirectory,
                loaderService);

            var window = new MainWindow { DataContext = viewModel };
            MainWindow = window;
            window.Show();

            await viewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Не удалось запустить Potato Launcher 2.0.\n\n" + ex.Message,
                "Potato Launcher",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _httpClient?.Dispose();
        _javaHttpClient?.Dispose();
        base.OnExit(e);
    }
}
