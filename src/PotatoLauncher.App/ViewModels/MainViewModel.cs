using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using PotatoLauncher.Infrastructure.Storage;
using PotatoLauncher.App.Commands;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;
using PotatoLauncher.Core.Services;
using PotatoLauncher.LauncherEngine.Install;
using PotatoLauncher.LauncherEngine.Launch;
using PotatoLauncher.LauncherEngine.Loaders;

namespace PotatoLauncher.App.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    // AI_AGENT_UI_LOGIC: WPF commands and UI state live here.
    // Start with InitializeAsync (startup), LaunchSelectedAsync (install/start),
    // CreateInstanceAsync (instance creation), and DeleteSelectedInstanceAsync (cleanup).
    // Persistence interfaces are in PotatoLauncher.Core.Abstractions; implementations are in Infrastructure.
    private readonly VersionCatalogService _catalog;
    private readonly IAccountStore _accountStore;
    private readonly OfflineAccountService _accountService;
    private readonly MinecraftLaunchService _minecraftLauncher;
    private readonly IInstanceStore _instanceStore;
    private readonly string _instancesRoot;
    private readonly MinecraftLoaderService _loaderService;
    private readonly JavaRuntimeManager _javaRuntimeManager;
    private readonly LauncherSettingsStore _settingsStore;
    private readonly DownloadScheduler _downloadScheduler;
    private readonly SharedContentCache _sharedContentCache;
    private PhysicalMemoryInfo _physicalMemory;
    private int _recommendedMemoryMb;
    private int _maximumSafeMemoryMb;
    private CancellationTokenSource? _launchCancellation;
    private string _javaExecutable = "";
    private readonly Dictionary<Guid, Process> _gameProcesses = [];

    private VersionEntry? _selectedVersion;
    private GameInstance? _selectedInstance;
    private OfflineAccount? _selectedAccount;
    private string _playerName = "";
    private string _instanceName = "";
    private MinecraftLoaderKind _selectedLoader = MinecraftLoaderKind.Vanilla;
    private string _status = "Подготовка каталога версий…";
    private bool _isRefreshing;
    private bool _isLaunching;
    private bool _lowResourceMode;
    private int _selectedMemoryMb;
    private int? _selectedMemoryPreset;
    private string _manualMemoryText = "1024";
    private string _cacheUsageText = "Shared cache usage has not been measured.";

    public ObservableCollection<VersionEntry> Versions { get; } = [];
    public ObservableCollection<OfflineAccount> Accounts { get; } = [];
    public ObservableCollection<GameInstance> Instances { get; } = [];
    public IReadOnlyList<MinecraftLoaderKind> LoaderOptions { get; } =
        Enum.GetValues<MinecraftLoaderKind>();

    public ICommand RefreshCommand { get; }
    public ICommand CreateAccountCommand { get; }
    public ICommand CreateInstanceCommand { get; }
    public ICommand LaunchCommand { get; }
    public ICommand BrowseJavaCommand { get; }
    public ICommand AutomaticJavaCommand { get; }
    public ICommand CancelOperationCommand { get; }
    public ICommand ApplyPerformanceSettingsCommand { get; }
    public ICommand SaveMemoryCommand { get; }
    public ICommand InspectCacheCommand { get; }
    public ICommand PruneCacheCommand { get; }
    public ICommand DeleteInstanceCommand { get; }
    public IReadOnlyList<int> MemoryOptions { get; private set; } = Array.Empty<int>();

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? CachedDataReady;

    public VersionEntry? SelectedVersion
    {
        get => _selectedVersion;
        set => SetField(ref _selectedVersion, value);
    }

    public GameInstance? SelectedInstance
    {
        get => _selectedInstance;
        set
        {
            if (!SetField(ref _selectedInstance, value))
                return;

            JavaExecutable = value?.JavaExecutable ?? "";
            SelectedMemoryMb = value?.MemoryMb ?? _recommendedMemoryMb;
            if (value is null)
                return;

            var matchingVersion = FindInstallableVersion(value.MinecraftVersionId);
            if (matchingVersion is not null)
                SelectedVersion = matchingVersion;
        }
    }

    public OfflineAccount? SelectedAccount
    {
        get => _selectedAccount;
        set => SetField(ref _selectedAccount, value);
    }

    public string PlayerName
    {
        get => _playerName;
        set => SetField(ref _playerName, value);
    }

    public string InstanceName
    {
        get => _instanceName;
        set => SetField(ref _instanceName, value);
    }

    public MinecraftLoaderKind SelectedLoader
    {
        get => _selectedLoader;
        set => SetField(ref _selectedLoader, value);
    }

    public string Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetField(ref _isRefreshing, value);
    }

    public bool IsLaunching
    {
        get => _isLaunching;
        private set
        {
            if (SetField(ref _isLaunching, value))
                OnPropertyChanged(nameof(IsNotLaunching));
        }
    }

    public bool IsNotLaunching => !IsLaunching;

    public string JavaExecutable
    {
        get => _javaExecutable;
        private set
        {
            if (SetField(ref _javaExecutable, value))
                OnPropertyChanged(nameof(JavaStatus));
        }
    }

    public string JavaStatus => string.IsNullOrWhiteSpace(JavaExecutable)
        ? "Java: automatic (selected from Minecraft metadata)"
        : "Java: " + JavaExecutable;

    public bool LowResourceMode
    {
        get => _lowResourceMode;
        set
        {
            if (!SetField(ref _lowResourceMode, value))
                return;
            RefreshMemoryBudget();
            SelectedMemoryMb = ClampSelectedMemory(SelectedMemoryMb);
        }
    }

    public int SelectedMemoryMb
    {
        get => _selectedMemoryMb;
        set
        {
            if (!SetField(ref _selectedMemoryMb, value))
                return;

            var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_manualMemoryText != text)
            {
                _manualMemoryText = text;
                OnPropertyChanged(nameof(ManualMemoryText));
            }

            int? preset = MemoryOptions.Contains(value) ? value : null;
            if (_selectedMemoryPreset != preset)
            {
                _selectedMemoryPreset = preset;
                OnPropertyChanged(nameof(SelectedMemoryPreset));
            }
        }
    }

    public int? SelectedMemoryPreset
    {
        get => _selectedMemoryPreset;
        set
        {
            if (!SetField(ref _selectedMemoryPreset, value))
                return;
            if (value.HasValue)
                SelectedMemoryMb = value.Value;
        }
    }

    public string ManualMemoryText
    {
        get => _manualMemoryText;
        set
        {
            if (!SetField(ref _manualMemoryText, value))
                return;
            if (int.TryParse(value, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var memoryMb))
                SelectedMemoryMb = memoryMb;
        }
    }

    public int RecommendedMemoryMb => _recommendedMemoryMb;
    public int MaximumSafeMemoryMb => _maximumSafeMemoryMb;
    public string MemoryRecommendationText =>
        $"Recommended {RecommendedMemoryMb} MiB · safe maximum {MaximumSafeMemoryMb} MiB";

    public string CacheUsageText
    {
        get => _cacheUsageText;
        private set => SetField(ref _cacheUsageText, value);
    }

    public MainViewModel(
        VersionCatalogService catalog,
        IAccountStore accountStore,
        OfflineAccountService accountService,
        MinecraftLaunchService minecraftLauncher,
        JavaRuntimeManager javaRuntimeManager,
        IInstanceStore instanceStore,
        string instancesRoot,
        MinecraftLoaderService loaderService,
        LauncherSettingsStore settingsStore,
        LauncherSettings settings,
        DownloadScheduler downloadScheduler,
        SharedContentCache sharedContentCache,
        PhysicalMemoryInfo physicalMemory)
    {
        _catalog = catalog;
        _accountStore = accountStore;
        _accountService = accountService;
        _minecraftLauncher = minecraftLauncher;
        _javaRuntimeManager = javaRuntimeManager ?? throw new ArgumentNullException(nameof(javaRuntimeManager));
        _instanceStore = instanceStore;
        _instancesRoot = Path.GetFullPath(instancesRoot);
        _loaderService = loaderService;
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _downloadScheduler = downloadScheduler ?? throw new ArgumentNullException(nameof(downloadScheduler));
        _sharedContentCache = sharedContentCache ?? throw new ArgumentNullException(nameof(sharedContentCache));
        _physicalMemory = physicalMemory;
        _lowResourceMode = settings.LowResourceMode;
        RefreshMemoryBudget();
        SelectedMemoryMb = _recommendedMemoryMb;

        RefreshCommand = new AsyncCommand(() => RefreshCatalogAsync(), () => !IsRefreshing && !IsLaunching);
        CreateAccountCommand = new RelayCommand(CreateAccount);
        CreateInstanceCommand = new AsyncCommand(CreateInstanceAsync, () => !IsLaunching && !IsRefreshing);
        // Cached installations remain launchable; catalog refresh is never a launch prerequisite.
        LaunchCommand = new AsyncCommand(LaunchSelectedAsync, () => !IsLaunching);
        BrowseJavaCommand = new RelayCommand(BrowseJava);
        AutomaticJavaCommand = new AsyncCommand(UseAutomaticJavaAsync, () => !IsLaunching);
        CancelOperationCommand = new RelayCommand(CancelLaunch);
        ApplyPerformanceSettingsCommand = new AsyncCommand(ApplyPerformanceSettingsAsync);
        SaveMemoryCommand = new AsyncCommand(SaveMemoryAsync);
        InspectCacheCommand = new AsyncCommand(InspectCacheAsync, () => !IsLaunching);
        PruneCacheCommand = new AsyncCommand(PruneCacheAsync, () => !IsLaunching);
        DeleteInstanceCommand = new AsyncCommand(DeleteSelectedInstanceAsync, () => !IsLaunching);
    }

    private static IReadOnlyList<int> BuildMemoryOptions(int maximum, int recommended)
    {
        int[] presets = [512, 768, 1024, 1280, 1536, 1792, 2048, 2560, 3072, 4096];
        var options = presets.Where(x => x <= maximum).ToList();
        if (!options.Contains(recommended))
            options.Add(recommended);
        options.Sort();
        return options;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        // Local profile discovery may walk several game roots. Keep directory and JSON
        // scanning off the WPF dispatcher so HDD latency cannot freeze the shell.
        var snapshot = await Task.Run(
            () => _catalog.LoadAsync(cancellationToken), cancellationToken);
        ApplySnapshot(snapshot);

        var accounts = await _accountStore.LoadAsync(cancellationToken);
        foreach (var account in accounts)
            Accounts.Add(account);
        SelectedAccount = Accounts.FirstOrDefault();

        var instances = await _instanceStore.LoadAsync(cancellationToken);
        foreach (var instance in instances)
            Instances.Add(instance);
        SelectedInstance = Instances.FirstOrDefault();

        Status = snapshot.Entries.Count == 0
            ? "Локальный каталог пока пуст. Выполняется запрос к Mojang…"
            : "Показан сохранённый каталог. Проверяем обновления Mojang…";

        // Materialize a default instance from the last-known-good local catalog before
        // making any network request, so an offline startup remains immediately usable.
        await EnsureDefaultInstanceAsync(cancellationToken);
        CachedDataReady?.Invoke(this, EventArgs.Empty);
        if (!LowResourceMode)
        {
            await RefreshCatalogAsync(cancellationToken);
            await EnsureDefaultInstanceAsync(cancellationToken);
        }
        else
        {
            Status = "Low Resource Mode is enabled. Cached content is ready; background catalog refresh is disabled.";
        }
    }

    private async Task RefreshCatalogAsync(CancellationToken cancellationToken = default)
    {
        IsRefreshing = true;
        try
        {
            var snapshot = await _catalog.RefreshMojangAsync(cancellationToken);
            ApplySnapshot(snapshot);
            Status = snapshot.StatusMessage ?? "Каталог обновлён.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Status = "Обновление каталога отменено. Сохранённые записи оставлены без изменений.";
        }
        catch (Exception ex)
        {
            Status = Versions.Count > 0
                ? "Не удалось обновить Mojang. Используется последний сохранённый каталог. " + ex.Message
                : "Не удалось загрузить каталог Mojang и локальный кэш отсутствует. " + ex.Message;
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private async Task EnsureDefaultInstanceAsync(CancellationToken cancellationToken)
    {
        if (Instances.Count > 0)
            return;

        var version = Versions.FirstOrDefault(x =>
            x.Source == VersionSource.Mojang && x.IsInstallable &&
            x.Kind == VersionKind.Release)
            ?? Versions.FirstOrDefault(x => x.Source == VersionSource.Mojang && x.IsInstallable)
            ?? Versions.FirstOrDefault(x => x.Source == VersionSource.LocalProfile && x.IsInstallable);

        if (version is null)
        {
            Status = "Каталог загружен. Выбери доступную версию и создай первый экземпляр.";
            return;
        }

        var instance = new GameInstance(
            Guid.NewGuid(),
            "Minecraft",
            version.Id,
            MinecraftLoaderKind.Vanilla,
            null,
            DateTimeOffset.UtcNow);

        await _instanceStore.SaveAsync(instance, cancellationToken);
        Instances.Add(instance);
        SelectedInstance = instance;
        Status = $"Создан отдельный экземпляр Minecraft для версии {version.Id}.";
    }

    private async Task CreateInstanceAsync()
    {
        if (SelectedVersion is null || !SelectedVersion.IsInstallable ||
            SelectedVersion.Source is not (VersionSource.Mojang or VersionSource.LocalProfile))
        {
            Status = "Для нового экземпляра выбери устанавливаемую версию из каталога Mojang.";
            return;
        }

        var name = InstanceName.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = $"Minecraft {SelectedVersion.Id}";
        if (name.Length > 48 || name.Any(char.IsControl))
        {
            Status = "Имя экземпляра должно содержать не более 48 символов.";
            return;
        }
        if (Instances.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            Status = "Экземпляр с таким именем уже существует.";
            return;
        }

        IsLaunching = true;
        try
        {
            string? loaderVersion = null;
            if (SelectedLoader != MinecraftLoaderKind.Vanilla)
            {
                Status = $"Поиск стабильной версии {SelectedLoader} для Minecraft {SelectedVersion.Id}…";
                loaderVersion = await _loaderService.GetLatestVersionAsync(
                    SelectedLoader, SelectedVersion.Id);
            }

            var instance = new GameInstance(
                Guid.NewGuid(),
                name,
                SelectedVersion.Id,
                SelectedLoader,
                loaderVersion,
                DateTimeOffset.UtcNow,
                MemoryMb: ClampSelectedMemory());

            await _instanceStore.SaveAsync(instance);
            Instances.Add(instance);
            SelectedInstance = instance;
            InstanceName = "";
            Status = SelectedLoader == MinecraftLoaderKind.Vanilla
                ? $"Создан изолированный Vanilla-экземпляр «{name}»."
                : $"Создан изолированный экземпляр «{name}» с {SelectedLoader} {loaderVersion}.";
        }
        catch (Exception ex)
        {
            Status = "Не удалось создать экземпляр: " + ex.Message;
        }
        finally
        {
            IsLaunching = false;
        }
    }

    private async Task LaunchSelectedAsync()
    {
        var instance = SelectedInstance;
        if (instance is null)
        {
            Status = "Сначала создай или выбери экземпляр.";
            return;
        }

        var baseVersion = SelectedVersion;
        if (baseVersion is null ||
            baseVersion.Source is not (VersionSource.Mojang or VersionSource.LocalProfile) ||
            !baseVersion.IsInstallable)
        {
            var reason = baseVersion?.AvailabilityMessage;
            Status = string.IsNullOrWhiteSpace(reason)
                ? $"Выбери устанавливаемую версию Minecraft из каталога или локального профиля. Сейчас выбрано: {baseVersion?.Id ?? "ничего"}."
                : $"Версия {baseVersion?.Id} недоступна для установки: {reason}";
            return;
        }

        if (SelectedAccount is null)
        {
            Status = "Создай или выбери офлайн-профиль игрока.";
            return;
        }

        try
        {
            if (_gameProcesses.TryGetValue(instance.Id, out var existing))
            {
                if (!existing.HasExited)
                {
                    Status = $"Экземпляр «{instance.Name}» уже запущен.";
                    return;
                }
                _gameProcesses.Remove(instance.Id);
                existing.Dispose();
            }
        }
        catch (InvalidOperationException)
        {
            _gameProcesses.Remove(instance.Id);
        }

        using var operation = new CancellationTokenSource();
        _launchCancellation = operation;
        IsLaunching = true;
        try
        {
            var cancellationToken = operation.Token;

            if (!string.Equals(instance.MinecraftVersionId, baseVersion.Id, StringComparison.OrdinalIgnoreCase))
            {
                string? loaderVersion = null;
                if (instance.Loader != MinecraftLoaderKind.Vanilla)
                {
                    Status = $"Подбор версии {instance.Loader} для Minecraft {baseVersion.Id}…";
                    loaderVersion = await _loaderService.GetLatestVersionAsync(instance.Loader, baseVersion.Id);
                }

                instance = instance with
                {
                    MinecraftVersionId = baseVersion.Id,
                    LoaderVersion = loaderVersion
                };
                await _instanceStore.SaveAsync(instance, cancellationToken);

                var index = FindInstanceIndex(instance.Id);
                if (index >= 0)
                    Instances[index] = instance;
                SelectedInstance = instance;
            }

            var gameDirectory = string.IsNullOrWhiteSpace(instance.GameDirectory)
                ? Path.Combine(_instancesRoot, instance.Id.ToString("N"), "game")
                : Path.GetFullPath(instance.GameDirectory);

            Status = "Чтение требования к Java из метаданных Minecraft…";
            var requiredJava = await _minecraftLauncher.GetRequiredJavaMajorAsync(
                baseVersion, instance, gameDirectory, cancellationToken);

            var javaProgress = new ThrottledProgress<JavaRuntimeProgress>(item =>
            {
                Status = item.TotalBytes is > 0
                    ? $"{item.Message} {item.BytesReceived / 1024 / 1024} / {item.TotalBytes.Value / 1024 / 1024} MiB"
                    : item.Message;
            }, TimeSpan.FromMilliseconds(LowResourceMode ? 400 : 175));

            var java = await _javaRuntimeManager.GetOrInstallAsync(
                requiredJava, instance.JavaExecutable, javaProgress, cancellationToken);

            if (!string.Equals(instance.JavaExecutable, java.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                instance = instance with { JavaExecutable = java.ExecutablePath };
                await _instanceStore.SaveAsync(instance, cancellationToken);
                var index = FindInstanceIndex(instance.Id);
                if (index >= 0)
                    Instances[index] = instance;
                SelectedInstance = instance;
            }

            var installProgress = new ThrottledProgress<InstallProgress>(item =>
            {
                var fileCount = item.TotalFiles > 0
                    ? $" ({item.CompletedFiles}/{item.TotalFiles} files)"
                    : "";
                Status = item.TotalBytes > 0
                    ? $"{item.Message}{fileCount} · {item.BytesReceived / 1024 / 1024} / {item.TotalBytes / 1024 / 1024} MiB"
                    : item.Message + fileCount;
            }, TimeSpan.FromMilliseconds(LowResourceMode ? 400 : 175));

            RefreshMemoryBudget();
            var launchMemoryMb = ClampSelectedMemory(instance.MemoryMb ?? _recommendedMemoryMb);
            if (instance.MemoryMb != launchMemoryMb)
            {
                instance = instance with { MemoryMb = launchMemoryMb };
                await _instanceStore.SaveAsync(instance, cancellationToken);
                var selectedIndex = FindInstanceIndex(instance.Id);
                if (selectedIndex >= 0)
                    Instances[selectedIndex] = instance;
                SelectedInstance = instance;
            }

            var process = await _minecraftLauncher.InstallAndLaunchAsync(
                baseVersion,
                instance,
                gameDirectory,
                SelectedAccount,
                java.ExecutablePath,
                launchMemoryMb,
                installProgress,
                cancellationToken);

            _gameProcesses[instance.Id] = process;
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) =>
            {
                Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    Status = $"Экземпляр «{instance.Name}» завершился (код {SafeExitCode(process)}).";
                    _gameProcesses.Remove(instance.Id);
                    process.Dispose();
                }));
            };

            var loaderLabel = instance.Loader == MinecraftLoaderKind.Vanilla
                ? "Vanilla"
                : $"{instance.Loader} {instance.LoaderVersion}";
            Status = $"Экземпляр «{instance.Name}» ({loaderLabel}) запущен от имени {SelectedAccount.Name} с Java {java.MajorVersion}.";
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            Status = "Установка или запуск отменены. Локальные данные сохранены.";
        }
        catch (Exception ex)
        {
            Status = "Не удалось установить или запустить Minecraft: " + ex.Message;
        }
        finally
        {
            _launchCancellation = null;
            IsLaunching = false;
        }
    }

    private async void BrowseJava()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select a 64-bit Java executable",
            Filter = "Java executable (java.exe, javaw.exe)|java.exe;javaw.exe|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(Application.Current.MainWindow) != true)
            return;

        try
        {
            var runtime = await _javaRuntimeManager.InspectAsync(dialog.FileName);
            if (!runtime.IsX64)
                throw new InvalidOperationException($"Java architecture {runtime.Architecture} is not compatible with this x64 launcher.");
            var instance = SelectedInstance;
            if (instance is null)
            {
                Status = "Select an instance before saving its Java runtime.";
                return;
            }

            var updated = instance with { JavaExecutable = runtime.ExecutablePath };
            await _instanceStore.SaveAsync(updated);
            var index = FindInstanceIndex(instance.Id);
            if (index >= 0)
                Instances[index] = updated;
            SelectedInstance = updated;
            Status = $"Java {runtime.MajorVersion} selected for instance «{updated.Name}». The required major version is checked again on launch.";
        }
        catch (Exception ex)
        {
            Status = "Could not select Java: " + ex.Message;
        }
    }

    private async Task UseAutomaticJavaAsync()
    {
        var instance = SelectedInstance;
        if (instance is null)
            return;

        try
        {
            var updated = instance with { JavaExecutable = null };
            await _instanceStore.SaveAsync(updated);
            var index = FindInstanceIndex(updated.Id);
            if (index >= 0)
                Instances[index] = updated;
            SelectedInstance = updated;
            Status = "Java will be detected or downloaded automatically using the Minecraft metadata.";
        }
        catch (Exception ex)
        {
            Status = "Could not reset the Java selection: " + ex.Message;
        }
    }

    private void CancelLaunch() => _launchCancellation?.Cancel();

    private void RefreshMemoryBudget()
    {
        _physicalMemory = MemoryRecommendationService.GetSystemMemory();
        _recommendedMemoryMb = MemoryRecommendationService.RecommendMinecraftHeapMb(
            _physicalMemory, LowResourceMode);
        var normalMaximum = MemoryRecommendationService.RecommendMinecraftHeapMb(
            _physicalMemory, lowResourceMode: false);
        _maximumSafeMemoryMb = LowResourceMode
            ? Math.Min(1536, normalMaximum)
            : normalMaximum;
        MemoryOptions = BuildMemoryOptions(_maximumSafeMemoryMb, _recommendedMemoryMb);
        OnPropertyChanged(nameof(RecommendedMemoryMb));
        OnPropertyChanged(nameof(MaximumSafeMemoryMb));
        OnPropertyChanged(nameof(MemoryRecommendationText));
        OnPropertyChanged(nameof(MemoryOptions));
    }

    private int ClampSelectedMemory(int? requested = null) =>
        MemoryRecommendationService.ClampMinecraftHeapMb(
            requested ?? SelectedMemoryMb, _maximumSafeMemoryMb);

    private async Task ApplyPerformanceSettingsAsync()
    {
        try
        {
            await _settingsStore.SaveAsync(new LauncherSettings(LowResourceMode));
            _downloadScheduler.MaximumConcurrency = LowResourceMode ? 1 : 3;
            Status = LowResourceMode
                ? "Low Resource Mode applied: one download at a time; automatic startup catalog refresh is disabled."
                : "Normal performance mode applied: up to three concurrent downloads. Startup refresh resumes on next restart.";
        }
        catch (Exception ex)
        {
            Status = "Could not save performance settings: " + ex.Message;
        }
    }

    private async Task SaveMemoryAsync()
    {
        var instance = SelectedInstance;
        if (instance is null)
        {
            Status = "Select an instance before saving its memory allocation.";
            return;
        }
        if (!int.TryParse(ManualMemoryText, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            Status = "Enter a whole number of MiB, or choose one of the memory presets.";
            return;
        }

        try
        {
            RefreshMemoryBudget();
            var memoryMb = ClampSelectedMemory();
            var updated = instance with { MemoryMb = memoryMb };
            await _instanceStore.SaveAsync(updated);
            var index = FindInstanceIndex(instance.Id);
            if (index >= 0)
                Instances[index] = updated;
            SelectedInstance = updated;
            SelectedMemoryMb = memoryMb;
            Status = $"Saved {memoryMb} MiB for instance '{updated.Name}'.";
        }
        catch (Exception ex)
        {
            Status = "Could not save the instance memory allocation: " + ex.Message;
        }
    }

    private async Task InspectCacheAsync()
    {
        try
        {
            var usage = await Task.Run(() => _sharedContentCache.InspectAsync());
            CacheUsageText = $"Shared cache: {usage.ObjectCount:N0} objects · {FormatBytes(usage.Bytes)}";
            Status = "Cache inspection completed.";
        }
        catch (Exception ex)
        {
            Status = "Could not inspect shared cache: " + ex.Message;
        }
    }

    private async Task PruneCacheAsync()
    {
        try
        {
            var freed = await Task.Run(() => _sharedContentCache.PruneUnusedAsync(TimeSpan.FromDays(7)));
            var usage = await Task.Run(() => _sharedContentCache.InspectAsync());
            CacheUsageText = $"Shared cache: {usage.ObjectCount:N0} objects · {FormatBytes(usage.Bytes)}";
            Status = $"Removed {FormatBytes(freed)} of unreferenced cache objects older than seven days.";
        }
        catch (Exception ex)
        {
            Status = "Could not prune shared cache: " + ex.Message;
        }
    }

    private async Task DeleteSelectedInstanceAsync()
    {
        var instance = SelectedInstance;
        if (instance is null)
        {
            Status = "Select an instance to remove.";
            return;
        }

        if (_gameProcesses.TryGetValue(instance.Id, out var runningProcess))
        {
            try
            {
                if (!runningProcess.HasExited)
                {
                    Status = "Close the Minecraft game before removing this instance. Its files are still in use.";
                    return;
                }
            }
            catch (InvalidOperationException)
            {
                // A process handle may already have been disposed by its Exited callback.
            }
            _gameProcesses.Remove(instance.Id);
            runningProcess.Dispose();
        }

        var gameDirectory = string.IsNullOrWhiteSpace(instance.GameDirectory)
            ? Path.Combine(_instancesRoot, instance.Id.ToString("N"), "game")
            : Path.GetFullPath(instance.GameDirectory);
        var instanceDirectory = Path.Combine(_instancesRoot, instance.Id.ToString("N"));
        var externalGameDirectory = !string.Equals(
            Path.GetFullPath(gameDirectory),
            Path.GetFullPath(Path.Combine(instanceDirectory, "game")),
            StringComparison.OrdinalIgnoreCase);

        var detail = externalGameDirectory
            ? "The imported game's original folder, saves and settings will be left untouched."
            : "This removes the instance's saves, mods, options and configuration.";
        var answer = MessageBox.Show(
            $"Remove instance '{instance.Name}'?\n\n{detail}\nVerified shared cache objects will be detached safely and retained for other instances.",
            "Remove Minecraft instance",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
            return;

        try
        {
            await Task.Run(() => _sharedContentCache.DeleteInstanceDirectoryAsync(instanceDirectory));
            await _instanceStore.DeleteAsync(instance.Id);
            Instances.Remove(instance);
            SelectedInstance = Instances.FirstOrDefault();
            Status = $"Removed instance '{instance.Name}'. The shared content cache remains available to other instances.";
        }
        catch (Exception ex)
        {
            Status = "Could not safely remove the instance: " + ex.Message;
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }

    private sealed class ThrottledProgress<T>(Action<T> callback, TimeSpan minimumInterval) : IProgress<T>
    {
        private readonly object _sync = new();
        private long _lastDispatch;
        public void Report(T value)
        {
            var now = Stopwatch.GetTimestamp();
            lock (_sync)
            {
                var minimumTicks = minimumInterval.TotalSeconds * Stopwatch.Frequency;
                if (_lastDispatch != 0 && now - _lastDispatch < minimumTicks)
                    return;
                _lastDispatch = now;
            }

            Application.Current.Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => callback(value)));
        }
    }

    public void Dispose()
    {
        _launchCancellation?.Cancel();
        foreach (var process in _gameProcesses.Values)
            process.Dispose();
        _gameProcesses.Clear();
    }

    private static int SafeExitCode(Process process)
    {
        try { return process.ExitCode; }
        catch { return -1; }
    }

    private void ApplySnapshot(VersionCatalogSnapshot snapshot)
    {
        (VersionSource Source, string Id)? selectedKey = SelectedVersion is null
            ? null
            : (SelectedVersion.Source, SelectedVersion.Id);

        // Update the observable catalog in place. A refresh no longer clears and
        // recreates every row, which avoids redundant WPF layout and binding churn.
        var desiredKeys = new HashSet<string>(
            snapshot.Entries.Select(x => CatalogKey(x.Source, x.Id)),
            StringComparer.OrdinalIgnoreCase);

        for (var index = Versions.Count - 1; index >= 0; index--)
        {
            if (!desiredKeys.Contains(CatalogKey(Versions[index].Source, Versions[index].Id)))
                Versions.RemoveAt(index);
        }

        for (var targetIndex = 0; targetIndex < snapshot.Entries.Count; targetIndex++)
        {
            var entry = snapshot.Entries[targetIndex];
            var currentIndex = FindVersionIndex(entry.Source, entry.Id);
            if (currentIndex < 0)
            {
                Versions.Insert(Math.Min(targetIndex, Versions.Count), entry);
                continue;
            }

            if (currentIndex != targetIndex)
                Versions.Move(currentIndex, targetIndex);
            if (!Equals(Versions[targetIndex], entry))
                Versions[targetIndex] = entry;
        }

        if (SelectedInstance is not null)
        {
            SelectedVersion = FindInstallableVersion(SelectedInstance.MinecraftVersionId);
        }
        else
        {
            SelectedVersion = selectedKey is null
                ? FindVersion(VersionSource.Mojang, snapshot.LatestReleaseId) ?? Versions.FirstOrDefault()
                : FindVersion(selectedKey.Value.Source, selectedKey.Value.Id) ?? Versions.FirstOrDefault();
        }
    }

    private static string CatalogKey(VersionSource source, string id) => $"{(int)source}:{id}";

    private int FindVersionIndex(VersionSource source, string id)
    {
        for (var index = 0; index < Versions.Count; index++)
        {
            var entry = Versions[index];
            if (entry.Source == source &&
                string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase))
                return index;
        }
        return -1;
    }

    private VersionEntry? FindVersion(VersionSource source, string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var index = FindVersionIndex(source, id);
        return index >= 0 ? Versions[index] : null;
    }

    private VersionEntry? FindInstallableVersion(string id)
    {
        var index = FindVersionIndex(VersionSource.Mojang, id);
        if (index >= 0 && Versions[index].IsInstallable)
            return Versions[index];

        index = FindVersionIndex(VersionSource.LocalProfile, id);
        return index >= 0 && Versions[index].IsInstallable ? Versions[index] : null;
    }

    private int FindInstanceIndex(Guid instanceId)
    {
        for (var index = 0; index < Instances.Count; index++)
            if (Instances[index].Id == instanceId)
                return index;
        return -1;
    }

    private async void CreateAccount()
    {
        try
        {
            var account = _accountService.Create(PlayerName.Trim());
            if (Accounts.Any(x => string.Equals(x.Name, account.Name, StringComparison.OrdinalIgnoreCase)))
            {
                Status = "Офлайн-профиль с таким именем уже существует.";
                return;
            }

            var updatedAccounts = Accounts.Append(account).ToArray();
            await _accountStore.SaveAsync(updatedAccounts);
            Accounts.Add(account);
            SelectedAccount = account;
            PlayerName = "";
            Status = $"Создан локальный офлайн-профиль {account.Name}. UUID: {account.Uuid}";
        }
        catch (Exception ex)
        {
            Status = "Не удалось создать офлайн-профиль: " + ex.Message;
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
