using System.IO;
using System.Net.Http;
using System.Windows;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Services;
using PotatoLauncher.Infrastructure.Catalog;
using PotatoLauncher.Infrastructure.Storage;
using PotatoLauncher.App.ViewModels;

namespace PotatoLauncher.App;

public partial class App : Application
{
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

            var httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(30)
            };

            var sources = new IVersionSource[]
            {
                new MojangManifestSource(httpClient),
                new HistoricalArchiveSource(),
                new LocalProfileSource(Path.Combine(paths.GameDirectory, "versions"))
            };

            var catalog = new VersionCatalogService(
                sources,
                new JsonVersionCatalogStore(paths.CatalogFile));

            var viewModel = new MainViewModel(
                catalog,
                new JsonAccountStore(paths.AccountsFile),
                new OfflineAccountService());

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
}
