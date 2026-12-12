using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using PotatoLauncher.App.Commands;
using PotatoLauncher.Core.Abstractions;
using PotatoLauncher.Core.Models;
using PotatoLauncher.Core.Services;

namespace PotatoLauncher.App.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly VersionCatalogService _catalog;
    private readonly IAccountStore _accountStore;
    private readonly OfflineAccountService _accountService;

    private VersionEntry? _selectedVersion;
    private OfflineAccount? _selectedAccount;
    private string _playerName = "";
    private string _status = "Подготовка каталога версий…";
    private bool _isRefreshing;

    public ObservableCollection<VersionEntry> Versions { get; } = [];
    public ObservableCollection<OfflineAccount> Accounts { get; } = [];

    public ICommand RefreshCommand { get; }
    public ICommand CreateAccountCommand { get; }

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

    public MainViewModel(
        VersionCatalogService catalog,
        IAccountStore accountStore,
        OfflineAccountService accountService)
    {
        _catalog = catalog;
        _accountStore = accountStore;
        _accountService = accountService;
        RefreshCommand = new AsyncCommand(() => RefreshCatalogAsync(), () => !IsRefreshing);
        CreateAccountCommand = new RelayCommand(CreateAccount);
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
            if (Accounts.Any(x => string.Equals(x.Name, account.Name, StringComparison.Ordinal)))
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
