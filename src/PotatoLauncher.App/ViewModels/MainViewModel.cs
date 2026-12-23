using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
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
    private readonly VersionCatalogService _catalog;
    private readonly IAccountStore _accountStore;
    private readonly OfflineAccountService _accountService;
    private readonly MinecraftLaunchService _minecraftLauncher;
    private readonly IInstanceStore _instanceStore;
    private readonly string _instancesRoot;
    private readonly MinecraftLoaderService _loaderService;
    private readonly JavaRuntimeManager _javaRuntimeManager;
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

    public event PropertyChangedEventHandler? PropertyChanged;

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
            if (value is null)
                return;

            var matchingVersion = Versions
                .Where(x => x.IsInstallable &&
                    string.Equals(x.Id, value.MinecraftVersionId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Source == VersionSource.Mojang)
                .FirstOrDefault();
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

    public MainViewModel(
        VersionCatalogService catalog,
        IAccountStore accountStore,
        OfflineAccountService accountService,
        MinecraftLaunchService minecraftLauncher,
        JavaRuntimeManager javaRuntimeManager,
        IInstanceStore instanceStore,
        string instancesRoot,
        MinecraftLoaderService loaderService)
    {
        _catalog = catalog;
        _accountStore = accountStore;
        _accountService = accountService;
        _minecraftLauncher = minecraftLauncher;
        _javaRuntimeManager = javaRuntimeManager ?? throw new ArgumentNullException(nameof(javaRuntimeManager));
        _instanceStore = instanceStore;
        _instancesRoot = Path.GetFullPath(instancesRoot);
        _loaderService = loaderService;

        RefreshCommand = new AsyncCommand(() => RefreshCatalogAsync(), () => !IsRefreshing && !IsLaunching);
        CreateAccountCommand = new RelayCommand(CreateAccount);
        CreateInstanceCommand = new AsyncCommand(CreateInstanceAsync, () => !IsLaunching && !IsRefreshing);
        // Cached installations must remain launchable while the asynchronous catalog refresh is in flight.
        LaunchCommand = new AsyncCommand(LaunchSelectedAsync, () => !IsLaunching);
        BrowseJavaCommand = new RelayCommand(BrowseJava);
        AutomaticJavaCommand = new AsyncCommand(UseAutomaticJavaAsync, () => !IsLaunching);
        CancelOperationCommand = new RelayCommand(CancelLaunch);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await _catalog.LoadAsync(cancellationToken);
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
        await RefreshCatalogAsync(cancellationToken);
        await EnsureDefaultInstanceAsync(cancellationToken);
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
                DateTimeOffset.UtcNow);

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

        var baseVersion = Versions
            .Where(x => x.IsInstallable &&
                string.Equals(x.Id, instance.MinecraftVersionId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Source == VersionSource.Mojang)
            .FirstOrDefault();
        if (baseVersion is null)
        {
            Status = $"Версия Minecraft {instance.MinecraftVersionId} экземпляра отсутствует в каталоге или недоступна для установки.";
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
            var gameDirectory = string.IsNullOrWhiteSpace(instance.GameDirectory)
                ? Path.Combine(_instancesRoot, instance.Id.ToString("N"), "game")
                : Path.GetFullPath(instance.GameDirectory);

            Status = "Чтение требования к Java из метаданных Minecraft…";
            var requiredJava = await _minecraftLauncher.GetRequiredJavaMajorAsync(
                baseVersion, instance, gameDirectory, cancellationToken);

            var javaProgress = new Progress<JavaRuntimeProgress>(item =>
            {
                Status = item.TotalBytes is > 0
                    ? $"{item.Message} {item.BytesReceived / 1024 / 1024} / {item.TotalBytes.Value / 1024 / 1024} MiB"
                    : item.Message;
            });

            var java = await _javaRuntimeManager.GetOrInstallAsync(
                requiredJava, instance.JavaExecutable, javaProgress, cancellationToken);

            if (!string.Equals(instance.JavaExecutable, java.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                instance = instance with { JavaExecutable = java.ExecutablePath };
                await _instanceStore.SaveAsync(instance, cancellationToken);
                var index = Instances.ToList().FindIndex(x => x.Id == instance.Id);
                if (index >= 0)
                    Instances[index] = instance;
                SelectedInstance = instance;
            }

            var installProgress = new Progress<InstallProgress>(item =>
            {
                Status = item.TotalBytes > 0
                    ? $"{item.Message} {item.BytesReceived / 1024 / 1024} / {item.TotalBytes / 1024 / 1024} MiB"
                    : item.Message;
            });

            var process = await _minecraftLauncher.InstallAndLaunchAsync(
                baseVersion,
                instance,
                gameDirectory,
                SelectedAccount,
                java.ExecutablePath,
                instance.MemoryMb ?? 2048,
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
            var index = Instances.ToList().FindIndex(x => x.Id == updated.Id);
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
            var index = Instances.ToList().FindIndex(x => x.Id == updated.Id);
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

        Versions.Clear();
        foreach (var version in snapshot.Entries)
            Versions.Add(version);

        if (SelectedInstance is not null)
        {
            SelectedVersion = Versions
                .Where(x => x.IsInstallable &&
                    string.Equals(x.Id, SelectedInstance.MinecraftVersionId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Source == VersionSource.Mojang)
                .FirstOrDefault();
        }
        else
        {
            SelectedVersion = selectedKey is null
                ? Versions.FirstOrDefault(x => x.Id == snapshot.LatestReleaseId && x.Source == VersionSource.Mojang)
                  ?? Versions.FirstOrDefault()
                : Versions.FirstOrDefault(x => x.Source == selectedKey.Value.Source && x.Id == selectedKey.Value.Id)
                  ?? Versions.FirstOrDefault();
        }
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
