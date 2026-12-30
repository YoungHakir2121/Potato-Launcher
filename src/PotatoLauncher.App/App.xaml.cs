using System.IO;
using System.Net.Http;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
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

    // AI_AGENT_ENTRYPOINT: Startup composition and dependency wiring live here.
    // Change UI shell behavior in MainWindow.xaml; change initialization flow in InitializeAsync.
    // Legacy migration, catalogs, Java, storage and launcher services are constructed below.
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var startupClock = Stopwatch.StartNew();
        var performanceOutputPath = GetPerformanceOutputPath(e.Args);
        double? firstFrameMilliseconds = null;
        double? cachedContentReadyMilliseconds = null;

        try
        {
            // Show the shell before portable/legacy directory scans so disk work never
            // prevents the user from seeing a responsive window on a mechanical HDD.
            var window = new MainWindow();
            window.ContentRendered += (_, _) =>
            {
                firstFrameMilliseconds ??= startupClock.Elapsed.TotalMilliseconds;
            };
            MainWindow = window;
            window.Show();
            await Task.Yield();

            var paths = LauncherPaths.Create(AppContext.BaseDirectory);
            Directory.CreateDirectory(paths.Root);
            Directory.CreateDirectory(paths.GameDirectory);
            Directory.CreateDirectory(paths.InstancesDirectory);
            Directory.CreateDirectory(paths.LogsDirectory);

            _httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            _javaHttpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var javaRuntimeManager = new JavaRuntimeManager(_javaHttpClient, paths.JavaRuntimesDirectory);

            var settingsStore = new LauncherSettingsStore(paths.SettingsFile);
            var settings = await settingsStore.LoadAsync();
            if (settings is null)
            {
                settings = LauncherSettings.Default;
                await settingsStore.SaveAsync(settings);
            }
            var downloadScheduler = new DownloadScheduler(settings.LowResourceMode ? 1 : 3);
            var sharedContentCache = new SharedContentCache(
                _httpClient, paths.SharedContentCacheDirectory, downloadScheduler);

            var catalogStore = new JsonVersionCatalogStore(paths.CatalogFile);
            var accountStore = new JsonAccountStore(paths.AccountsFile);
            var instanceStore = new JsonInstanceStore(paths.InstancesDirectory);

            // Legacy migration enumerates old per-instance directories. Run it away from
            // the dispatcher; original folders are only referenced, never moved or deleted.
            var migration = await Task.Run(
                () => new LegacyDataMigrationService().MigrateAsync(
                    paths, AppContext.BaseDirectory, accountStore, instanceStore));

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
                gameRoot => new MinecraftInstallService(
                    _httpClient, catalogStore, gameRoot, sharedContentCache, downloadScheduler),
                loaderService,
                new MinecraftProcessLauncher());

            var physicalMemory = MemoryRecommendationService.GetSystemMemory();
            var viewModel = new MainViewModel(
                catalog,
                accountStore,
                new OfflineAccountService(),
                launcher,
                javaRuntimeManager,
                instanceStore,
                paths.InstancesDirectory,
                loaderService,
                settingsStore,
                settings,
                downloadScheduler,
                sharedContentCache,
                physicalMemory);

            viewModel.CachedDataReady += (_, _) =>
            {
                cachedContentReadyMilliseconds ??= startupClock.Elapsed.TotalMilliseconds;
            };
            window.DataContext = viewModel;
            await viewModel.InitializeAsync();

            if (performanceOutputPath is not null)
            {
                using var process = Process.GetCurrentProcess();
                process.Refresh();
                var report = new
                {
                    CapturedAtUtc = DateTimeOffset.UtcNow,
                    ApplicationVersion = typeof(App).Assembly.GetName().Version?.ToString(),
                    OperatingSystem = RuntimeInformation.OSDescription,
                    ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                    LogicalProcessorCount = Environment.ProcessorCount,
                    PhysicalMemoryTotalBytes = physicalMemory.TotalBytes,
                    PhysicalMemoryAvailableAtStartupBytes = physicalMemory.AvailableBytes,
                    LowResourceMode = settings.LowResourceMode,
                    FirstFrameMilliseconds = firstFrameMilliseconds,
                    CachedContentReadyMilliseconds = cachedContentReadyMilliseconds,
                    TotalStartupMilliseconds = startupClock.Elapsed.TotalMilliseconds,
                    PrivateBytes = process.PrivateMemorySize64,
                    WorkingSetBytes = process.WorkingSet64,
                    ManagedHeapBytes = GC.GetTotalMemory(forceFullCollection: false)
                };

                await WritePerformanceReportAsync(performanceOutputPath, report);
            }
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

    private static string? GetPerformanceOutputPath(IEnumerable<string> arguments)
    {
        const string prefix = "--performance-output=";
        var argument = arguments.FirstOrDefault(x =>
            x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if (argument is null)
            return null;

        var value = argument[prefix.Length..].Trim().Trim('"');
        return string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(value);
    }

    private static async Task WritePerformanceReportAsync<T>(string outputPath, T report)
    {
        var directory = Path.GetDirectoryName(outputPath)
            ?? throw new InvalidOperationException("Performance report path has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporary = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(
                temporary,
                JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, outputPath, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (MainWindow?.DataContext is MainViewModel viewModel)
            viewModel.Dispose();
        _httpClient?.Dispose();
        _javaHttpClient?.Dispose();
        base.OnExit(e);
    }
}
