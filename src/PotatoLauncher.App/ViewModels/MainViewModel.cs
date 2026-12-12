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

namespace PotatoLauncher.App.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly VersionCatalogService _catalog;
    private readonly IAccountStore _accountStore;
    private readonly OfflineAccountService _accountService;
    private readonly MinecraftLaunchService _minecraftLauncher;
    private readonly string? _javaExecutable;
    private Process? _gameProcess;

    private VersionEntry? _selectedVersion;
    private OfflineAccount? _selectedAccount;
    private string _playerName = "";
    private string _status = "Подготовка каталога версий…";
    private bool _isRefreshing;
    private bool _isLaunching;

    public ObservableCollection<VersionEntry> Versions { get; } = [];
    public ObservableCollection<OfflineAccount> Accounts { get; } = [];

    public ICommand RefreshCommand { get; }
    public ICommand CreateAccountCommand { get; }
    public ICommand LaunchCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public VersionEntry? SelectedVersion
    {
        get => _selectedVersion;
        set => SetField(ref _selectedVersion, value);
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
        string? javaExecutable)
    {
        _catalog = catalog;
        _accountStore = accountStore;
        _accountService = accountService;
        _minecraftLauncher = minecraftLauncher;
        _javaExecutable = javaExecutable;
        RefreshCommand = new AsyncCommand(() => RefreshCatalogAsync(), () => !IsRefreshing && !IsLaunching);
        CreateAccountCommand = new RelayCommand(CreateAccount);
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
        Status = snapshot.Entries.Count == 0
            ? "Локальный каталог пока пуст. Выполняется запрос к Mojang…"
            : "Показан сохранённый каталог. Проверяем обновления Mojang…";

        await RefreshCatalogAsync(cancellationToken);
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

    private async Task LaunchSelectedAsync()
    {
        if (SelectedVersion is null)
        {
            Status = "Сначала выбери версию Minecraft.";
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
            if (_gameProcess is { HasExited: false })
            {
                Status = "Minecraft уже запущен. Закрой игру перед повторным запуском.";
                return;
            }
        }
        catch (InvalidOperationException)
        {
            _gameProcess = null;
        }

        IsLaunching = true;
        try
        {
            var progress = new Progress<InstallProgress>(item =>
            {
                Status = item.TotalBytes > 0
                    ? $"{item.Message} {item.BytesReceived / 1024 / 1024} / {item.TotalBytes / 1024 / 1024} MiB"
                    : item.Message;
            });

            var process = await _minecraftLauncher.InstallAndLaunchAsync(
                SelectedVersion,
                SelectedAccount,
                _javaExecutable,
                2048,
                progress);

            _gameProcess = process;
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) =>
            {
                Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    Status = $"Minecraft {SelectedVersion?.Id ?? ""} завершился (код {SafeExitCode(process)}).";
                    _gameProcess = null;
                }));
            };

            Status = $"Minecraft {SelectedVersion.Id} запущен от имени {SelectedAccount.Name}.";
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

        SelectedVersion = selectedKey is null
            ? Versions.FirstOrDefault(x => x.Id == snapshot.LatestReleaseId && x.Source == VersionSource.Mojang)
              ?? Versions.FirstOrDefault()
            : Versions.FirstOrDefault(x => x.Source == selectedKey.Value.Source && x.Id == selectedKey.Value.Id)
              ?? Versions.FirstOrDefault();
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
