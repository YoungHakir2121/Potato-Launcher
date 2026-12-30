using System;
using System.Windows;
using System.Windows.Controls;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using PotatoLauncher.Models;
using PotatoLauncher.Services;

namespace PotatoLauncher
{
    public partial class MainWindow : Window
    {
        private LauncherSettings _settings;
        private string _javaPath = "";
        private CancellationTokenSource _installCancellation;
        private Process _lastGameProcess;
        private string _lastGameRoot = "";

        public MainWindow()
        {
            InitializeComponent();
            _settings = SettingsService.Load();
            LauncherLogService.Info("Potato Launcher 0.61.0 started.");
            PlayerNameBox.Text = _settings.PlayerName;
            _javaPath = GetSavedJavaPath(_settings.PreferredJavaMajor);
            if (string.IsNullOrWhiteSpace(_javaPath) || !File.Exists(_javaPath))
                _javaPath = string.IsNullOrWhiteSpace(_settings.JavaPath) ? JavaService.FindJava() : _settings.JavaPath;
            GameDirectoryBox.Text = string.IsNullOrWhiteSpace(_settings.GameDirectory)
                ? AppPaths.GameDirectory
                : _settings.GameDirectory;
            SelectComboByTag(VersionBox, string.IsNullOrWhiteSpace(_settings.SelectedVersion) ? "b1.7.3" : _settings.SelectedVersion);
            SelectComboByTag(GraphicsProfileBox, string.IsNullOrWhiteSpace(_settings.GraphicsProfile) ? "max" : _settings.GraphicsProfile);
            SelectComboByTag(JavaMajorBox, (_settings.PreferredJavaMajor == 17 || _settings.PreferredJavaMajor == 21 || _settings.PreferredJavaMajor == 25 ? _settings.PreferredJavaMajor : 8).ToString());
            foreach (ComboBoxItem item in MemoryBox.Items)
                if (Convert.ToInt32(item.Tag) == _settings.MemoryMb) MemoryBox.SelectedItem = item;
            if (MemoryBox.SelectedItem == null) SelectComboByTag(MemoryBox, "768");
            HardwareStatus.Text = "Определение оборудования…";
            LoadHardwareSummary();
            StatusText.Text = AppPaths.IsPortable ? "Портативный режим: данные хранятся рядом с лаунчером." : "Обычный режим: данные хранятся в профиле Windows (портативная папка недоступна).";
            JavaHint.Text = JavaService.GetArchitectureHint() + " Для Beta 1.7.3 начни с Java 8.";

            if (!string.IsNullOrWhiteSpace(_settings.OfflineUuid))
                OfflineUuidText.Text = "UUID: " + _settings.OfflineUuid;
            RefreshInstances();
            UpdateJavaStatus();
            LoadMojangCatalogAsync();
        }

        private async void LoadMojangCatalogAsync()
        {
            string selectedId = SelectedVersionId();
            VersionBox.IsEnabled = false;
            StatusText.Text = "Загрузка официального каталога Mojang…";
            try
            {
                string json = await Task.Run(() =>
                    NetworkDownloadService.DownloadText("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json"));

                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var manifest = serializer.Deserialize<Dictionary<string, object>>(json);
                object rawVersions;
                var versions = manifest != null && manifest.TryGetValue("versions", out rawVersions)
                    ? rawVersions as System.Collections.IList : null;
                if (versions == null || versions.Count == 0)
                    throw new InvalidDataException("Mojang вернул пустой или некорректный список версий.");

                VersionBox.Items.Clear();
                foreach (object raw in versions)
                {
                    var item = raw as Dictionary<string, object>;
                    if (item == null) continue;
                    object rawId, rawType;
                    if (!item.TryGetValue("id", out rawId) || !item.TryGetValue("type", out rawType)) continue;
                    string id = Convert.ToString(rawId);
                    string type = Convert.ToString(rawType);
                    if (string.IsNullOrWhiteSpace(id) || id.Length > 64 ||
                        id.Any(ch => !(char.IsLetterOrDigit(ch) || ch == '.' || ch == '_' || ch == '-'))) continue;

                    string typeLabel = type == "release" ? "Release" :
                        type == "snapshot" ? "Snapshot" :
                        type == "old_beta" ? "Beta" :
                        type == "old_alpha" ? "Alpha" : type;
                    VersionBox.Items.Add(new ComboBoxItem { Content = typeLabel + " · " + id, Tag = id });
                }

                SelectComboByTag(VersionBox, selectedId);
                if (VersionBox.SelectedItem == null && VersionBox.Items.Count > 0) VersionBox.SelectedIndex = 0;
                StatusText.Text = "Каталог Mojang загружен: " + VersionBox.Items.Count + " версий.";
                LauncherLogService.Info("Mojang version catalog loaded: " + VersionBox.Items.Count + " entries.");
            }
            catch (Exception ex)
            {
                StatusText.Text = "Не удалось загрузить каталог Mojang: " + ex.Message;
                LauncherLogService.Error("Failed to load Mojang version catalog.", ex);
                MessageBox.Show("Не удалось получить официальный каталог версий Mojang.\n\n" + ex.Message +
                    "\n\nПроверь интернет-соединение.", "Каталог Minecraft",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                VersionBox.IsEnabled = true;
            }
        }

        private async void LoadHardwareSummary()
        {
            try
            {
                HardwareStatus.Text = await Task.Run(() => HardwareDiagnosticsService.GetSummary());
            }
            catch
            {
                HardwareStatus.Text = "Характеристики оборудования недоступны";
            }
        }

        private string GetSavedJavaPath(int major)
        {
            if (major == 8) return _settings.Java8Path ?? "";
            if (major == 17) return _settings.Java17Path ?? "";
            if (major == 21) return _settings.Java21Path ?? "";
            if (major == 25) return _settings.Java25Path ?? "";
            return "";
        }

        private string InstancesRoot { get { return Path.Combine(AppPaths.Root, "instances"); } }

        private void RefreshInstances()
        {
            if (InstanceBox == null) return;
            string selected = _settings.SelectedInstance ?? "";
            InstanceBox.Items.Clear();
            InstanceBox.Items.Add(new ComboBoxItem { Content = "Обычная игра (без сборки)", Tag = "" });
            if (Directory.Exists(InstancesRoot))
            {
                foreach (string dir in Directory.GetDirectories(InstancesRoot))
                {
                    string info = Path.Combine(dir, "potato-instance.json");
                    if (!File.Exists(info)) continue;
                    try
                    {
                        var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(info));
                        object n; object v;
                        string name = data.TryGetValue("name", out n) ? Convert.ToString(n) : Path.GetFileName(dir);
                        string version = data.TryGetValue("minecraftVersion", out v) ? Convert.ToString(v) : "?";
                        InstanceBox.Items.Add(new ComboBoxItem { Content = name + " • MC " + version, Tag = Path.GetFileName(dir) });
                    }
                    catch { }
                }
            }
            foreach (ComboBoxItem item in InstanceBox.Items)
                if (string.Equals(Convert.ToString(item.Tag), selected, StringComparison.OrdinalIgnoreCase)) { InstanceBox.SelectedItem = item; break; }
            if (InstanceBox.SelectedItem == null) InstanceBox.SelectedIndex = 0;
            UpdateInstanceActions();
        }

        private string SelectedGameRoot()
        {
            var item = InstanceBox.SelectedItem as ComboBoxItem;
            string instance = item == null ? "" : Convert.ToString(item.Tag);
            if (!string.IsNullOrWhiteSpace(instance)) return GetSelectedInstanceDirectory();
            return GameDirectoryBox.Text;
        }

        private string SelectedInstanceVersion()
        {
            var item = InstanceBox.SelectedItem as ComboBoxItem;
            string instance = item == null ? "" : Convert.ToString(item.Tag);
            if (string.IsNullOrWhiteSpace(instance)) return SelectedVersionId();

            string directory = GetSelectedInstanceDirectory();
            string info = Path.Combine(directory, "potato-instance.json");
            if (!File.Exists(info)) throw new FileNotFoundException("Не найден манифест выбранного экземпляра.", info);
            var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(info));
            object version;
            if (data == null || !data.TryGetValue("minecraftVersion", out version))
                throw new InvalidDataException("Манифест экземпляра не содержит версию Minecraft.");
            string id = Convert.ToString(version);
            EnsureSafeVersionId(id);
            return id;
        }

        private static void EnsureSafeVersionId(string versionId)
        {
            if (string.IsNullOrWhiteSpace(versionId) || versionId.Length > 64 ||
                versionId.Any(ch => !(char.IsLetterOrDigit(ch) || ch == '.' || ch == '_' || ch == '-')))
                throw new InvalidDataException("Профиль содержит некорректный ID версии Minecraft.");
        }

        private string GetSelectedInstanceDirectory()
        {
            var item = InstanceBox.SelectedItem as ComboBoxItem;
            string instance = item == null ? "" : Convert.ToString(item.Tag);
            if (string.IsNullOrWhiteSpace(instance))
                throw new InvalidOperationException("Сначала выбери экземпляр сборки.");

            string root = Path.GetFullPath(InstancesRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string directory = Path.GetFullPath(Path.Combine(root, instance));
            if (!directory.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(directory.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Путь экземпляра выходит за пределы каталога сборок.");
            return directory;
        }

        private void UpdateInstanceActions()
        {
            var item = InstanceBox == null ? null : InstanceBox.SelectedItem as ComboBoxItem;
            bool selectedInstance = item != null && !string.IsNullOrWhiteSpace(Convert.ToString(item.Tag));
            if (OpenInstanceFolderButton != null) OpenInstanceFolderButton.IsEnabled = selectedInstance;
            if (DeleteInstanceButton != null) DeleteInstanceButton.IsEnabled = selectedInstance;
        }

        private void OpenInstanceFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string directory = GetSelectedInstanceDirectory();
                if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
                Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                LauncherLogService.Error("Could not open the selected instance folder.", ex);
                MessageBox.Show(ex.Message, "Папка сборки", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool IsGameRunningFrom(string directory)
        {
            if (_lastGameProcess == null || string.IsNullOrWhiteSpace(_lastGameRoot)) return false;
            try
            {
                if (_lastGameProcess.HasExited) return false;
                string current = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
                string running = Path.GetFullPath(_lastGameRoot).TrimEnd(Path.DirectorySeparatorChar);
                return string.Equals(current, running, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private void DeleteInstance_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string directory = GetSelectedInstanceDirectory();
                if (IsGameRunningFrom(directory))
                {
                    MessageBox.Show("Сначала закрой Minecraft, запущенный из этого экземпляра.",
                        "Экземпляр используется", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
                string displayName = Path.GetFileName(directory);
                if (MessageBox.Show("Удалить сборку \"" + displayName + "\" вместе со всеми её файлами?\n\nЭто действие нельзя отменить.",
                    "Удаление сборки", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;

                Directory.Delete(directory, true);
                _settings.SelectedInstance = "";
                SettingsService.Save(_settings);
                RefreshInstances();
                StatusText.Text = "Экземпляр \"" + displayName + "\" удалён.";
                LauncherLogService.Info("Deleted game instance: " + displayName);
            }
            catch (Exception ex)
            {
                LauncherLogService.Error("Could not delete the selected instance.", ex);
                MessageBox.Show(ex.Message, "Удаление сборки", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void InstanceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_settings == null || InstanceBox == null) return;
            var item = InstanceBox.SelectedItem as ComboBoxItem;
            _settings.SelectedInstance = item == null ? "" : Convert.ToString(item.Tag);
            SettingsService.Save(_settings);
            UpdateInstanceActions();
        }

        private void OpenLogsFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.LogsDirectory);
                Process.Start(new ProcessStartInfo { FileName = AppPaths.LogsDirectory, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                LauncherLogService.Error("Could not open launcher logs folder.", ex);
                MessageBox.Show(ex.Message, "Папка журналов", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void TrackGameProcess(Process process, string gameRoot, string versionId)
        {
            if (process == null) throw new InvalidOperationException("Не удалось запустить процесс Minecraft.");
            _lastGameProcess = process;
            _lastGameRoot = Path.GetFullPath(gameRoot);
            LauncherLogService.Info("Minecraft process started. Version=" + versionId +
                "; PID=" + process.Id + "; GameDirectory=" + _lastGameRoot);
            try
            {
                process.EnableRaisingEvents = true;
                process.Exited += (s, args) =>
                {
                    try { LauncherLogService.Info("Minecraft process exited. PID=" + process.Id + "; ExitCode=" + process.ExitCode); }
                    catch (Exception ex) { LauncherLogService.Warn("Minecraft process exit status could not be read: " + ex.Message); }
                };
            }
            catch (Exception ex) { LauncherLogService.Warn("Could not subscribe to Minecraft process exit: " + ex.Message); }
        }

        private async void ImportModpack_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = "Выбери архив сборки Minecraft", Filter = "Сборки Minecraft (*.mrpack;*.zip)|*.mrpack;*.zip|Все файлы (*.*)|*.*", CheckFileExists = true };
            if (dialog.ShowDialog() != true) return;
            string name = Path.GetFileNameWithoutExtension(dialog.FileName);
            ImportModpackButtonBusy(true);
            try
            {
                Directory.CreateDirectory(InstancesRoot);
                ModpackImportResult result = await Task.Run(() => ModpackImportService.Import(dialog.FileName, InstancesRoot, name,
                    message => Dispatcher.Invoke(() => StatusText.Text = message)));
                _settings.SelectedInstance = Path.GetFileName(result.InstanceDirectory);
                _settings.SelectedVersion = result.MinecraftVersion;
                LauncherLogService.Info("Imported modpack instance: " + _settings.SelectedInstance + "; Minecraft=" + result.MinecraftVersion + "; Loader=" + result.Loader);
                SettingsService.Save(_settings);
                RefreshInstances();
                StatusText.Text = result.Message;
                MessageBox.Show(result.Message + "\n\nMinecraft: " + result.MinecraftVersion + "\nЗагрузчик: " + result.Loader +
                    "\n\nТеперь нажми «Скачать / установить версию», чтобы установить базовый клиент в эту сборку.",
                    "Сборка импортирована", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                StatusText.Text = "Ошибка импорта сборки: " + ex.Message;
                LauncherLogService.Error("Modpack import failed.", ex);
                MessageBox.Show(ex.Message, "Импорт сборки", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { ImportModpackButtonBusy(false); }
        }

        private async void InstallLoader_Click(object sender, RoutedEventArgs e)
        {
            var item = InstanceBox.SelectedItem as ComboBoxItem;
            string instance = item == null ? "" : Convert.ToString(item.Tag);
            if (string.IsNullOrWhiteSpace(instance))
            {
                MessageBox.Show("Сначала импортируй и выбери сборку.", "Установка загрузчика", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (string.IsNullOrWhiteSpace(_javaPath) || !File.Exists(_javaPath))
            {
                MessageBox.Show("Сначала установи или выбери Java.", "Установка загрузчика", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string instanceDir = Path.Combine(InstancesRoot, instance);
            string infoPath = Path.Combine(instanceDir, "potato-instance.json");
            SetGameActionsBusy(true);
            try
            {
                var info = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(infoPath));
                string mc = Convert.ToString(info["minecraftVersion"]);
                string loader = info.ContainsKey("loader") ? Convert.ToString(info["loader"]) : "vanilla";
                string loaderVersion = info.ContainsKey("loaderVersion") ? Convert.ToString(info["loaderVersion"]) : "";
                string profileId;
                if (string.Equals(loader, "fabric", StringComparison.OrdinalIgnoreCase))
                {
                    var result = await Task.Run(() => FabricInstallerService.InstallClient(_javaPath, instanceDir, mc, loaderVersion,
                        message => Dispatcher.Invoke(() => StatusText.Text = message)));
                    loaderVersion = result.LoaderVersion;
                    profileId = result.VersionId;
                }
                else if (string.Equals(loader, "forge", StringComparison.OrdinalIgnoreCase) || loader.StartsWith("forge-", StringComparison.OrdinalIgnoreCase))
                {
                    if (loader.StartsWith("forge-", StringComparison.OrdinalIgnoreCase)) loaderVersion = loader.Substring("forge-".Length);
                    if (string.IsNullOrWhiteSpace(loaderVersion)) throw new InvalidOperationException("В манифесте сборки не указана версия Forge.");
                    profileId = await Task.Run(() => ForgeInstallerService.InstallClient(_javaPath, instanceDir, mc, loaderVersion,
                        message => Dispatcher.Invoke(() => StatusText.Text = message)));
                }
                else
                {
                    throw new NotSupportedException("Автоматическая установка загрузчика " + loader + " пока не реализована. Поддерживаются Fabric и Forge.");
                }
                info["installedLoader"] = loader;
                info["installedLoaderVersion"] = loaderVersion;
                info["loaderVersionId"] = profileId;
                File.WriteAllText(infoPath, new JavaScriptSerializer().Serialize(info));
                StatusText.Text = loader + " " + loaderVersion + " установлен.";
                LauncherLogService.Info("Installed " + loader + " " + loaderVersion + " in " + instance + ".");
                MessageBox.Show(loader + " " + loaderVersion + " установлен в выбранный экземпляр.\nПрофиль: " + profileId +
                    "\n\nЕсли запуск завершится ошибкой, открой журнал Potato Launcher для подробностей.",
                    "Загрузчик установлен", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                StatusText.Text = "Ошибка установки загрузчика: " + ex.Message;
                LauncherLogService.Error("Mod loader installation failed.", ex);
                MessageBox.Show(ex.Message, "Установка загрузчика", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { SetGameActionsBusy(false); }
        }

        private void SetGameActionsBusy(bool busy)
        {
            bool enabled = !busy;
            if (InstallButton != null) InstallButton.IsEnabled = enabled;
            if (LaunchButton != null) LaunchButton.IsEnabled = enabled;
            if (ImportModpackButton != null) ImportModpackButton.IsEnabled = enabled;
            if (InstallLoaderButton != null) InstallLoaderButton.IsEnabled = enabled;
            if (InstanceBox != null) InstanceBox.IsEnabled = enabled;
            if (MemoryBox != null) MemoryBox.IsEnabled = enabled;
            if (GameDirectoryBox != null) GameDirectoryBox.IsEnabled = enabled;
            if (GraphicsProfileBox != null) GraphicsProfileBox.IsEnabled = enabled;
            if (OpenInstanceFolderButton != null) OpenInstanceFolderButton.IsEnabled = enabled && HasSelectedInstance();
            if (DeleteInstanceButton != null) DeleteInstanceButton.IsEnabled = enabled && HasSelectedInstance();
        }

        private bool HasSelectedInstance()
        {
            var item = InstanceBox == null ? null : InstanceBox.SelectedItem as ComboBoxItem;
            return item != null && !string.IsNullOrWhiteSpace(Convert.ToString(item.Tag));
        }

        private void ImportModpackButtonBusy(bool busy)
        {
            SetGameActionsBusy(busy);
        }

        private void DetectJava_Click(object sender, RoutedEventArgs e)
        {
            _javaPath = JavaService.FindJavaForMajor(_settings.PreferredJavaMajor);
            if (string.IsNullOrWhiteSpace(_javaPath)) _javaPath = JavaService.FindJava();
            UpdateJavaStatus();
            StatusText.Text = string.IsNullOrEmpty(_javaPath)
                ? "Java не найдена. Установите Java и добавьте её в PATH."
                : "Java найдена. Для запуска также потребуется установленная версия Minecraft.";
        }

        private async void InstallJava_Click(object sender, RoutedEventArgs e)
        {
            InstallJavaButton.IsEnabled = false;
            DetectJavaButton.IsEnabled = false;
            int major = 8;
            try
            {
                var selectedJava = JavaMajorBox.SelectedItem as ComboBoxItem;
                major = selectedJava == null ? 8 : Convert.ToInt32(selectedJava.Tag);
                string installed = await Task.Run(() => JavaInstallerService.InstallJava(major, message =>
                    Dispatcher.Invoke(() => StatusText.Text = message)));
                _javaPath = installed;
                _settings.JavaPath = installed;
                _settings.PreferredJavaMajor = major;
                if (major == 8) _settings.Java8Path = installed;
                if (major == 17) _settings.Java17Path = installed;
                if (major == 21) _settings.Java21Path = installed;
                if (major == 25) _settings.Java25Path = installed;
                SettingsService.Save(_settings);
                UpdateJavaStatus();
                StatusText.Text = "Java " + major + " установлена и выбрана для запуска.";
                LauncherLogService.Info("Installed Java " + major + " at " + installed + ".");
                MessageBox.Show("Java " + major + " успешно установлена локально:\n" + installed +
                    "\n\nЛаунчер будет использовать эту Java, системная установка не изменяется.",
                    "Установка Java завершена", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                StatusText.Text = "Ошибка установки Java: " + ex.Message;
                LauncherLogService.Error("Java installation failed for major " + major + ".", ex);
                MessageBox.Show("Не удалось установить Java " + major + ".\n\n" + ex.Message +
                    "\n\nПроверь подключение к интернету и доступность api.adoptium.net.",
                    "Установка Java", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                InstallJavaButton.IsEnabled = true;
                DetectJavaButton.IsEnabled = true;
            }
        }

        private void HardwareDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            string report = HardwareDiagnosticsService.GetReport();
            MessageBox.Show(report, "Диагностика оборудования", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void UpdateJavaStatus()
        {
            if (string.IsNullOrEmpty(_javaPath))
            {
                JavaStatus.Text = "Java не найдена";
                return;
            }
            string details = JavaService.GetVersion(_javaPath);
            JavaStatus.Text = _javaPath + Environment.NewLine + details;
        }

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(Convert.ToString(item.Tag), tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private void ApplyGraphicsPatch_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var profileItem = GraphicsProfileBox.SelectedItem as ComboBoxItem;
                string version = SelectedInstanceVersion();
                string gameRoot = SelectedGameRoot();
                string profile = profileItem == null ? "max" : Convert.ToString(profileItem.Tag);
                GraphicsPatchResult result = LegacyGraphicsPatchService.Apply(gameRoot, version, profile);

                _settings.SelectedVersion = version;
                _settings.GraphicsProfile = profile;
                _settings.GameDirectory = GameDirectoryBox.Text;
                var selectedInstanceItem = InstanceBox.SelectedItem as ComboBoxItem;
                _settings.SelectedInstance = selectedInstanceItem == null ? "" : Convert.ToString(selectedInstanceItem.Tag);
                SettingsService.Save(_settings);

                StatusText.Text = profile == "default"
                    ? "Патч не применён. Существующий options.txt не изменён."
                    : "Intel HD профиль применён. Резервная копия: " + (result.BackupPath ?? "не требовалась");
                MessageBox.Show(
                    profile == "default"
                        ? "Выбран режим без изменений."
                        : "Профиль записан в:\n" + result.OptionsPath +
                          "\n\nРезервная копия:\n" + (result.BackupPath ?? "Исходного options.txt не было") +
                          "\n\nИзменено параметров: " + result.ChangedSettings + "\n" + result.Notes +
                          "\n\nЭто настройка клиента, а не модификация драйвера Intel или игровых JAR-файлов.",
                    "Intel HD compatibility profile", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось применить профиль: " + ex.Message,
                    "Ошибка патча", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Launch_Click(object sender, RoutedEventArgs e)
        {
            string name = (PlayerNameBox.Text ?? "").Trim();
            if (!OfflineAccountService.IsValidUsername(name))
            {
                MessageBox.Show("Ник должен содержать 3–16 символов: латинские буквы, цифры или _.",
                    "Профиль", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                OfflineSession session = OfflineAccountService.Create(name);
                var selected = MemoryBox.SelectedItem as ComboBoxItem;
                int memory = selected == null ? 1024 : Convert.ToInt32(selected.Tag);

                _settings.PlayerName = session.Username;
                _settings.OfflineUuid = session.Uuid;
                _settings.AccountType = "Offline";
                _settings.JavaPath = _javaPath ?? "";
                _settings.MemoryMb = memory;
                var versionItem = VersionBox.SelectedItem as ComboBoxItem;
                var profileItem = GraphicsProfileBox.SelectedItem as ComboBoxItem;
                _settings.SelectedVersion = versionItem == null ? "b1.7.3" : Convert.ToString(versionItem.Tag);
                _settings.GraphicsProfile = profileItem == null ? "max" : Convert.ToString(profileItem.Tag);
                _settings.GameDirectory = GameDirectoryBox.Text;
                var selectedInstanceItem = InstanceBox.SelectedItem as ComboBoxItem;
                _settings.SelectedInstance = selectedInstanceItem == null ? "" : Convert.ToString(selectedInstanceItem.Tag);
                SettingsService.Save(_settings);

                OfflineUuidText.Text = "UUID: " + session.Uuid;
                StatusText.Text = "Offline-профиль сохранён: " + session.Username;
                MessageBox.Show(
                    "Локальный Offline-профиль и настройки сохранены.\n\nИгрок: " + session.Username +
                    "\nUUID: " + session.Uuid +
                    "\nТип: Offline (без Microsoft)\nПамять: " + memory + " МБ\nВерсия: " + _settings.SelectedVersion +
                    "\n\nДля установки нажми «Скачать / установить версию».",
                    "Offline-профиль готов", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось сохранить профиль: " + ex.Message,
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private string SelectedVersionId()
        {
            var item = VersionBox.SelectedItem as ComboBoxItem;
            string id = item == null ? "b1.7.3" : Convert.ToString(item.Tag);
            EnsureSafeVersionId(id);
            return id;
        }

        private async void Install_Click(object sender, RoutedEventArgs e)
        {
            string root;
            string version;
            try { root = SelectedGameRoot(); version = SelectedInstanceVersion(); }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось прочитать выбранный экземпляр: " + ex.Message,
                    "Ошибка экземпляра", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (string.IsNullOrWhiteSpace(root))
            {
                MessageBox.Show("Укажи папку игры.", "Установка", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SetGameActionsBusy(true);
            CancelInstallButton.IsEnabled = true;
            InstallProgressBar.Value = 0;
            InstallProgressBar.IsIndeterminate = true;
            _installCancellation = new CancellationTokenSource();
            StatusText.Text = "Подготовка загрузки…";
            try
            {
                CancellationToken token = _installCancellation.Token;
                InstallResult result = await Task.Run(() => LegacyInstallerService.Install(root, version,
                    message => Dispatcher.BeginInvoke(new Action(() => StatusText.Text = message)),
                    token,
                    progress => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (progress.TotalBytes > 0)
                        {
                            InstallProgressBar.IsIndeterminate = false;
                            InstallProgressBar.Value = Math.Min(100.0, progress.BytesReceived * 100.0 / progress.TotalBytes);
                            double speed = progress.BytesPerSecond;
                            string speedText = speed > 0 ? (speed / 1048576.0).ToString("0.0") + " МБ/с" : "— МБ/с";
                            string etaText = speed > 0
                                ? " · осталось " + TimeSpan.FromSeconds(Math.Max(0, (progress.TotalBytes - progress.BytesReceived) / speed)).ToString(@"m\:ss")
                                : "";
                            StatusText.Text = progress.Message + "  " +
                                (progress.BytesReceived / 1048576.0).ToString("0.0") + " / " +
                                (progress.TotalBytes / 1048576.0).ToString("0.0") + " МБ · " + speedText + etaText;
                        }
                        else InstallProgressBar.IsIndeterminate = true;
                    }))));
                InstallProgressBar.IsIndeterminate = false;
                InstallProgressBar.Value = 100;
                StatusText.Text = "Minecraft " + version + " установлен.";
                LauncherLogService.Info("Minecraft installation/repair completed. Version=" + version + "; Directory=" + root);
                MessageBox.Show("Версия " + version + " установлена.\n\n" + result.Message +
                    "\n\nСледующий шаг — нажать «Запустить Minecraft».", "Установка завершена",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (OperationCanceledException)
            {
                InstallProgressBar.IsIndeterminate = false;
                InstallProgressBar.Value = 0;
                StatusText.Text = "Установка отменена. Уже проверенные файлы сохранены.";
                LauncherLogService.Warn("Minecraft installation cancelled for version " + version + ".");
            }
            catch (Exception ex)
            {
                InstallProgressBar.IsIndeterminate = false;
                StatusText.Text = "Ошибка установки: " + ex.Message;
                LauncherLogService.Error("Minecraft installation/repair failed for version " + version + ".", ex);
                MessageBox.Show("Не удалось установить Minecraft.\n\n" + ex.Message +
                    "\n\nПроверь подключение к интернету и доступность официальных серверов.",
                    "Ошибка загрузки", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (_installCancellation != null) { _installCancellation.Dispose(); _installCancellation = null; }
                CancelInstallButton.IsEnabled = false;
                SetGameActionsBusy(false);
            }
        }

        private void CancelInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_installCancellation != null && !_installCancellation.IsCancellationRequested)
            {
                CancelInstallButton.IsEnabled = false;
                StatusText.Text = "Отмена установки…";
                _installCancellation.Cancel();
            }
        }

        private async void LaunchGame_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_lastGameProcess != null && !_lastGameProcess.HasExited)
                {
                    MessageBox.Show("Minecraft уже запущен. Закрой игру перед повторным запуском из лаунчера.",
                        "Игра уже запущена", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
            }
            catch (Exception ex)
            {
                LauncherLogService.Error("Could not verify whether a previous Minecraft process is still running.", ex);
                MessageBox.Show("Не удалось проверить состояние предыдущего процесса Minecraft. Закрой игру или перезапусти лаунчер перед новым запуском.",
                    "Проверка процесса", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string name = (PlayerNameBox.Text ?? "").Trim();
            if (!OfflineAccountService.IsValidUsername(name))
            {
                MessageBox.Show("Ник должен содержать 3–16 символов: латинские буквы, цифры или _.",
                    "Профиль", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                if (string.IsNullOrWhiteSpace(_javaPath) || !System.IO.File.Exists(_javaPath))
                    throw new InvalidOperationException("Java не найдена. Нажми «Установить Java 8 автоматически» или укажи установленную Java.");
                OfflineSession session = OfflineAccountService.Create(name);
                string version = SelectedInstanceVersion();
                string gameRoot = SelectedGameRoot();
                string launchVersionId = version;
                bool hasImportedInstance = !string.IsNullOrWhiteSpace(_settings.SelectedInstance);
                if (hasImportedInstance)
                {
                    string instanceDirectory = GetSelectedInstanceDirectory();
                    string instanceInfoPath = Path.Combine(instanceDirectory, "potato-instance.json");
                    if (File.Exists(instanceInfoPath))
                    {
                        var instanceInfo = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(instanceInfoPath));
                        object installedProfile;
                        if (instanceInfo != null && instanceInfo.TryGetValue("loaderVersionId", out installedProfile) &&
                            installedProfile != null && !string.IsNullOrWhiteSpace(Convert.ToString(installedProfile)))
                            launchVersionId = Convert.ToString(installedProfile);
                    }
                }
                var memoryItem = MemoryBox.SelectedItem as ComboBoxItem;
                int memory = memoryItem == null ? 768 : Convert.ToInt32(memoryItem.Tag);
                _settings.PlayerName = session.Username;
                _settings.OfflineUuid = session.Uuid;
                _settings.AccountType = "Offline";
                _settings.JavaPath = _javaPath ?? "";
                _settings.MemoryMb = memory;
                _settings.SelectedVersion = version;
                _settings.GameDirectory = GameDirectoryBox.Text;
                var profileItem = GraphicsProfileBox.SelectedItem as ComboBoxItem;
                _settings.GraphicsProfile = profileItem == null ? "max" : Convert.ToString(profileItem.Tag);
                SettingsService.Save(_settings);

                EnsureSafeVersionId(launchVersionId);
                string profileJson = Path.Combine(gameRoot, "versions", launchVersionId, launchVersionId + ".json");
                if (!File.Exists(profileJson)) throw new FileNotFoundException("Профиль версии не найден. Сначала установи Minecraft и загрузчик.", profileJson);
                var profile = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(profileJson));
                if (profile == null) throw new InvalidDataException("JSON профиля Minecraft повреждён или пуст.");
                bool modern = profile.ContainsKey("arguments") || profile.ContainsKey("inheritsFrom");
                if (modern)
                {
                    int requiredJava = ModernLaunchService.GetRequiredJavaMajor(gameRoot, launchVersionId);
                    int selectedJavaMajor = JavaService.GetMajorVersion(_javaPath);
                    if (selectedJavaMajor < requiredJava)
                    {
                        if (requiredJava > 25)
                            throw new NotSupportedException("Minecraft требует Java " + requiredJava + ", но встроенный установщик лаунчера пока поддерживает Java максимум 25. Установи более новую Java вручную.");
                        int suitableMajor = requiredJava <= 8 ? 8 : (requiredJava <= 17 ? 17 : (requiredJava <= 21 ? 21 : 25));
                        string suitable = suitableMajor == 8 ? _settings.Java8Path :
                            (suitableMajor == 17 ? _settings.Java17Path : (suitableMajor == 21 ? _settings.Java21Path : _settings.Java25Path));
                        if (string.IsNullOrWhiteSpace(suitable) || !File.Exists(suitable))
                            suitable = JavaService.FindJavaForMajor(suitableMajor);
                        if (string.IsNullOrWhiteSpace(suitable) || !File.Exists(suitable))
                            throw new InvalidOperationException("Для этой версии Minecraft требуется Java " + requiredJava + ". Выбери её в списке Java и нажми «Установить выбранную Java».");
                        _javaPath = suitable;
                        _settings.JavaPath = suitable;
                        _settings.PreferredJavaMajor = suitableMajor;
                        SelectComboByTag(JavaMajorBox, suitableMajor.ToString());
                        SettingsService.Save(_settings);
                        UpdateJavaStatus();
                    }
                    string javaForLaunch = _javaPath;
                    SetGameActionsBusy(true);
                    try
                    {
                        Process gameProcess = await Task.Run(() => ModernLaunchService.Launch(gameRoot, launchVersionId, javaForLaunch,
                            session.Username, session.Uuid, memory,
                            message => Dispatcher.Invoke(() => StatusText.Text = message)));
                        TrackGameProcess(gameProcess, gameRoot, launchVersionId);
                    }
                    finally
                    {
                        SetGameActionsBusy(false);
                    }
                }
                else
                {
                    Process gameProcess = LegacyInstallerService.Launch(gameRoot, launchVersionId, _javaPath, session.Username, session.Uuid, memory);
                    TrackGameProcess(gameProcess, gameRoot, launchVersionId);
                }
                OfflineUuidText.Text = "UUID: " + session.Uuid;
                StatusText.Text = "Minecraft " + launchVersionId + " запущен с Offline-профилем.";
                LauncherLogService.Info("Minecraft launch requested. Version=" + launchVersionId + "; Java=" + _javaPath + "; Offline profile.");
            }
            catch (Exception ex)
            {
                StatusText.Text = "Не удалось запустить Minecraft: " + ex.Message;
                LauncherLogService.Error("Minecraft launch failed.", ex);
                MessageBox.Show(ex.Message + "\n\nПодробности находятся в папке журналов лаунчера.", "Запуск Minecraft", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
