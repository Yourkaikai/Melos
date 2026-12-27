using System.Globalization;
using System.Reflection;
using AFMediaBar.Classes.Models.Credits;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services.Credits;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;

namespace AFMediaBar.ViewModels.Pages
{
    /// <summary>关于页的产品信息、更新操作与开源许可证。 / Product information, updates and licenses for the About page.</summary>
    public partial class AboutViewModel : ObservableObject
    {
        private readonly UpdateService _updates;
        private readonly LocalizationService _localization;
        private bool _active;
        private IReadOnlyDictionary<string, IReadOnlyList<string>>? _history;
        private LocalizationLanguage _historyLanguage;
        private string? _selectedVersion;

        /// <summary>创建关于页视图模型。 / Creates the About page view model.</summary>
        /// <param name="updates">软件更新协调服务。 / Software update coordination service.</param>
        /// <param name="localization">界面语言服务。 / Interface localization service.</param>
        public AboutViewModel(UpdateService updates, LocalizationService localization)
        {
            _updates = updates;
            _localization = localization;
            _historyLanguage = localization.CurrentLanguage;
        }

        /// <summary>产品显示名称。 / Product display name.</summary>
        public string ProductName { get; } =
            typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "Melos";

        /// <summary>当前运行的版本显示文案。 / Display text for the running version.</summary>
        public string CurrentVersion { get; } =
            typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? UpdateVersionPolicy.FormatDisplay(UpdateVersionPolicy.Format(typeof(AboutViewModel).Assembly.GetName().Version));

        /// <summary>当前运行版本的显示文本别名，供更新卡片预览等界面使用。 / Display-text alias of the running version for update-card previews and UI surfaces.</summary>
        public string VersionText => CurrentVersion;

        private IReadOnlyDictionary<string, IReadOnlyList<string>> History =>
            _history ??= UpdateHistory.Load(_historyLanguage);

        /// <summary>随包提供的正式版本，按发行顺序倒排。 / Bundled releases, newest first.</summary>
        public IEnumerable<string> HistoryVersions => History.Keys;

        /// <summary>当前回看的版本。 / The release selected for reading.</summary>
        public string? SelectedVersion
        {
            get => _selectedVersion ?? HistoryVersions.FirstOrDefault();
            set
            {
                if (value is not null && History.ContainsKey(value) && SetProperty(ref _selectedVersion, value))
                    OnPropertyChanged(nameof(SelectedVersionChanges));
            }
        }

        /// <summary>离线更新日志，不受检查或下载状态影响。 / Offline notes independent of update status.</summary>
        public IReadOnlyList<string> SelectedVersionChanges =>
            SelectedVersion is { } key && History.TryGetValue(key, out var changes) ? changes : [];

        /// <summary>内置开源许可证目录。 / Catalog of bundled open-source licenses.</summary>
        public IReadOnlyList<LicenseEntry> Licenses => OpenSourceLicenseCatalog.All;

        /// <summary>是否启用每天自动检查更新。 / Whether daily automatic update checks are enabled.</summary>
        public bool AutoCheckEnabled
        {
            get => CanAutoCheck && SettingsManager.Current.Update.AutoCheckEnabled;
            set
            {
                if (!CanAutoCheck) return;
                var settings = SettingsManager.Current.Update;
                if (settings.AutoCheckEnabled != value)
                    SettingsManager.SetUpdateSettings(settings with { AutoCheckEnabled = value });
            }
        }

        /// <summary>当前运行实例是否为便携版。 / Whether the running copy is a portable build.</summary>
        public bool IsPortable => _updates.IsPortable;

        public bool CanAutoCheck => !_updates.IsIsolated;
        public bool ShowPortableGuide => CanAutoCheck && IsPortable;
        public string AutoCheckDescription => Translations.Get(CanAutoCheck
            ? "Update.AutoCheck.Description" : "Update.AutoCheck.Isolated");

        [ObservableProperty] private string _updateStatus = string.Empty;
        [ObservableProperty] private string _updateActionText = string.Empty;
        [ObservableProperty] private bool _showUpdateProgress;
        [ObservableProperty] private bool _isUpdateProgressIndeterminate;
        [ObservableProperty] private double _progressPercent;
        [ObservableProperty] private bool _downloadPageOpenFailed;
        [ObservableProperty] private UpdatePhase _updatePhase;
        [ObservableProperty] private UpdatePrimaryAction _primaryAction;
        [ObservableProperty] private string _updateBadgeText = string.Empty;
        [ObservableProperty] private bool _isUpdateAttention;
        [ObservableProperty] private bool _canSkipVersion;
        [ObservableProperty] private bool _showInstallFolder;
        [ObservableProperty] private string _installFolderHint = string.Empty;

        [RelayCommand]
        private void ChooseInstallFolder()
        {
            if (ShowInstallFolder)
                _updates.TryRequestInstallAndExit(chooseDirectory: true);
        }
        [ObservableProperty] private bool _showUpdateHighlights;
        [ObservableProperty] private string _updateHighlightsHeader = string.Empty;
        [ObservableProperty] private IReadOnlyList<string> _updateHighlights = Array.Empty<string>();

        /// <summary>激活页面订阅并同步最新更新状态。 / Activates subscriptions and synchronizes the latest update state.</summary>
        public void Activate()
        {
            if (_active) return;
            _active = true;
            _updates.UpdateStateChanged += RefreshUpdateState;
            SettingsManager.SettingsChanged += OnSettingsChanged;
            _localization.LanguageChanged += OnLanguageChanged;
            RefreshHistoryLanguage();
            OnPropertyChanged(nameof(AutoCheckEnabled));
            OnPropertyChanged(nameof(IsPortable));
            OnPropertyChanged(nameof(ShowPortableGuide));
            OnPropertyChanged(nameof(AutoCheckDescription));
            RefreshUpdateState(_updates.CurrentState);
        }

        /// <summary>注销页面事件订阅。 / Unsubscribes page event listeners.</summary>
        public void Deactivate()
        {
            if (!_active) return;
            _active = false;
            _updates.UpdateStateChanged -= RefreshUpdateState;
            SettingsManager.SettingsChanged -= OnSettingsChanged;
            _localization.LanguageChanged -= OnLanguageChanged;
        }

        private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
        {
            if (e.PropertyName is null or nameof(AppSettings.Update))
            {
                OnPropertyChanged(nameof(AutoCheckEnabled));
                RefreshUpdateState(_updates.CurrentState);
            }
        }

        private void RefreshHistoryLanguage()
        {
            if (_historyLanguage == _localization.CurrentLanguage)
                return;
            _historyLanguage = _localization.CurrentLanguage;
            _history = null;
            OnPropertyChanged(nameof(HistoryVersions));
            OnPropertyChanged(nameof(SelectedVersion));
            OnPropertyChanged(nameof(SelectedVersionChanges));
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            RefreshHistoryLanguage();
            OnPropertyChanged(nameof(AutoCheckDescription));
            RefreshUpdateState(_updates.CurrentState);
        }

        private void RefreshUpdateState(UpdateState state)
        {
            UpdatePhase = state.Phase;
            PrimaryAction = UpdatePresentationPolicy.ResolvePrimaryAction(state);
            UpdateStatus = UpdatePresentationPolicy.ResolveStatusText(state, SettingsManager.Current.Update.LastCheckUtc, DateTimeOffset.UtcNow);
            UpdateActionText = UpdatePresentationPolicy.ResolvePrimaryActionText(state);
            IsUpdateProgressIndeterminate =
                state.Phase == UpdatePhase.Checking ||
                (state.Phase == UpdatePhase.Verifying && state.ProgressPercent <= 0d);
            ShowUpdateProgress = UpdatePresentationPolicy.IsProgressVisible(state) || IsUpdateProgressIndeterminate;
            ProgressPercent = state.ProgressPercent;
            UpdateBadgeText = ResolveBadgeText(state);
            IsUpdateAttention =
                state.Phase == UpdatePhase.Failed ||
                state.IsMandatory ||
                (state.Phase == UpdatePhase.Ready && (state.IsInstallBlocked || state.FailureReason is not null));
            CanSkipVersion = UpdatePresentationPolicy.CanSkipVersion(state);
            ShowInstallFolder = CanAutoCheck && UpdatePresentationPolicy.CanInstallNow(state) && !IsPortable;
            InstallFolderHint = ShowInstallFolder
                ? Translations.Format("Update.Install.FolderHint", AppContext.BaseDirectory) : string.Empty;
            RefreshHighlights(state);
            RunUpdateActionCommand.NotifyCanExecuteChanged();
            SkipVersionCommand.NotifyCanExecuteChanged();
        }

        private static string ResolveBadgeText(UpdateState state) => state.Phase switch
        {
            UpdatePhase.Available or UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.Ready or UpdatePhase.ManualOnly =>
                UpdateVersionPolicy.FormatDisplay(state.AvailableVersion),
            _ => string.Empty
        };

        private void RefreshHighlights(UpdateState state)
        {
            bool eligible = state.Phase is UpdatePhase.Available or UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.Ready or UpdatePhase.ManualOnly;
            if (eligible && state.Manifest is { } manifest && (!string.IsNullOrWhiteSpace(manifest.Title) || manifest.Changelog.Count > 0))
            {
                var lines = manifest.Changelog
                    .Where(line => !string.IsNullOrWhiteSpace(line))
                    .Select(line => line.Trim())
                    .ToArray();
                var header = BuildHighlightsHeader(manifest);
                UpdateHighlightsHeader = header;
                UpdateHighlights = lines;
                ShowUpdateHighlights = !string.IsNullOrWhiteSpace(header) || lines.Length > 0;
                return;
            }

            UpdateHighlightsHeader = string.Empty;
            UpdateHighlights = Array.Empty<string>();
            ShowUpdateHighlights = false;
        }

        private static string BuildHighlightsHeader(UpdateManifest manifest)
        {
            var parts = new List<string>(3);
            var version = UpdateVersionPolicy.FormatDisplay(manifest.Version);
            if (!string.IsNullOrWhiteSpace(version))
                parts.Add(version);
            if (!string.IsNullOrWhiteSpace(manifest.Title))
                parts.Add(manifest.Title.Trim());
            if (manifest.ReleaseDate is { } date)
                parts.Add(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            return string.Join(" · ", parts);
        }

        private bool CanRunUpdateAction() =>
            UpdatePresentationPolicy.ResolvePrimaryAction(_updates.CurrentState) != UpdatePrimaryAction.None;

        [RelayCommand(CanExecute = nameof(CanRunUpdateAction))]
        private async Task RunUpdateActionAsync()
        {
            DownloadPageOpenFailed = false;
            switch (UpdatePresentationPolicy.ResolvePrimaryAction(_updates.CurrentState))
            {
                case UpdatePrimaryAction.Check:
                    await _updates.CheckAsync(manual: true);
                    break;
                case UpdatePrimaryAction.Download:
                    _updates.StartDownload();
                    break;
                case UpdatePrimaryAction.Cancel:
                    _updates.CancelDownload();
                    break;
                case UpdatePrimaryAction.InstallAndRestart:
                case UpdatePrimaryAction.OpenInstallWizard:
                    _updates.RequestInstallAndExit();
                    break;
                case UpdatePrimaryAction.OpenDownloadPage:
                    OpenDownloadPage();
                    break;
            }
        }

        private bool CanExecuteSkipVersion() =>
            UpdatePresentationPolicy.CanSkipVersion(_updates.CurrentState);

        [RelayCommand(CanExecute = nameof(CanExecuteSkipVersion))]
        private void SkipVersion() => _updates.SkipCurrentVersion();

        [RelayCommand]
        private void OpenDownloadPage() => DownloadPageOpenFailed = !_updates.OpenManualDownloadPage(useAccelerator: false);

        [RelayCommand]
        private static void OpenUrl(string? url) => ExternalLinkLauncher.TryOpen(url);
    }
}
