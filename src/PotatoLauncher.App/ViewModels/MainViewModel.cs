using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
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
    private readonly string? _javaExecutable;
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
            if (!SetField(ref _selectedInstance, value) || value is null)
                return;

            var matchingVersion = Versions.FirstOrDefault(x =>
                x.Source == VersionSource.Mojang &&
                string.Equals(x.Id, value.MinecraftVersionId, StringComparison.OrdinalIgnoreCase));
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
        private set => SetField(ref _isLaunching, value);
    }

    public string JavaStatus => string.IsNullOrWhiteSpace(_javaExecutable)
        ? "Java не найдена"
        : "Java: " + _javaExecutable;

    public MainViewModel(
        VersionCatalogService catalog,
        IAccountStore accountStore,
        OfflineAccountService accountService,
        MinecraftLaunchService minecraftLauncher,
        string? javaExecutable,
        IInstanceStore instanceStore,
        string instancesRoot,
        MinecraftLoaderService loaderService)
    {
        _catalog = catalog;
        _accountStore = accountStore;
        _accountService = accountService;
        _minecraftLauncher = minecraftLauncher;
        _javaExecutable = javaExecutable;
        _instanceStore = instanceStore;
        _instancesRoot = Path.GetFullPath(instancesRoot);
        _loaderService = loaderService;

        RefreshCommand = new AsyncCommand(() => RefreshCatalogAsync(), () => !IsRefreshing && !IsLaunching);
        CreateAccountCommand = new RelayCommand(CreateAccount);
        CreateInstanceCommand = new AsyncCommand(CreateInstanceAsync, () => !IsLaunching && !IsRefreshing);
        LaunchCommand = new AsyncCommand(LaunchSelectedAsync, () => !IsLaunching && !IsRefreshing);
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
            ?? Versions.FirstOrDefault(x => x.Source == VersionSource.Mojang && x.IsInstallable);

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
        if (SelectedVersion is null ||
            SelectedVersion.Source != VersionSource.Mojang ||
            !SelectedVersion.IsInstallable)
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

        // The catalog selection is the version the user asked to launch. The instance is
        // a profile/container; its previously saved version must not silently override the UI.
        var baseVersion = SelectedVersion;
        if (baseVersion is null || baseVersion.Source != VersionSource.Mojang || !baseVersion.IsInstallable)
        {
            var reason = baseVersion?.AvailabilityMessage;
            Status = string.IsNullOrWhiteSpace(reason)
                ? $"Выбери устанавливаемую версию Minecraft из каталога Mojang. Сейчас выбрано: {baseVersion?.Id ?? "ничего"}. "
                : $"Версия {baseVersion.Id} пока недоступна для установки: {reason}";
            return;
        }

        if (SelectedAccount is null)
        {
            Status = "Создай или выбери офлайн-профиль игрока.";
            return;
        }
        if (string.IsNullOrWhiteSpace(_javaExecutable))
        {
            Status = "Java не найдена. Установи Java 8, 17 или 21 и добавь её в PATH либо JAVA_HOME.";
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

        IsLaunching = true;
        try
        {
            // Persist the selected catalog version into this isolated instance before installing.
            // Keep the profile ID/root so saves, libraries and assets remain scoped to this instance.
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
                await _instanceStore.SaveAsync(instance);

                var instanceIndex = Instances.IndexOf(SelectedInstance!);
                if (instanceIndex >= 0)
                    Instances[instanceIndex] = instance;
                SelectedInstance = instance;
            }

            var progress = new Progress<InstallProgress>(item =>
            {
                Status = item.TotalBytes > 0
                    ? $"{item.Message} {item.BytesReceived / 1024 / 1024} / {item.TotalBytes / 1024 / 1024} MiB"
                    : item.Message;
            });

            var gameDirectory = Path.Combine(_instancesRoot, instance.Id.ToString("N"), "game");
            var process = await _minecraftLauncher.InstallAndLaunchAsync(
                baseVersion,
                instance,
                gameDirectory,
                SelectedAccount,
                _javaExecutable,
                2048,
                progress);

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
            Status = $"Экземпляр «{instance.Name}» ({loaderLabel}) запущен от имени {SelectedAccount.Name}.";
        }
        catch (Exception ex)
        {
            Status = "Не удалось установить или запустить Minecraft: " + ex.Message;
        }
        finally
        {
            IsLaunching = false;
        }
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

        Versions.Clear();
        foreach (var version in snapshot.Entries)
            Versions.Add(version);

        var previouslySelected = selectedKey is null
            ? null
            : Versions.FirstOrDefault(x =>
                x.Source == selectedKey.Value.Source && x.Id == selectedKey.Value.Id);

        if (previouslySelected is not null)
        {
            // Refreshing metadata must not replace a user's Alpha/Snapshot selection with
            // the active instance's older saved version.
            SelectedVersion = previouslySelected;
        }
        else if (SelectedInstance is not null)
        {
            SelectedVersion = Versions.FirstOrDefault(x =>
                x.Source == VersionSource.Mojang &&
                string.Equals(x.Id, SelectedInstance.MinecraftVersionId, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            SelectedVersion = Versions.FirstOrDefault(x =>
                x.Id == snapshot.LatestReleaseId && x.Source == VersionSource.Mojang)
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

            Accounts.Add(account);
            SelectedAccount = account;
            PlayerName = "";
            await _accountStore.SaveAsync(Accounts.ToArray());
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
