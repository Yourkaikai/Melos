using System.Reflection;
using AFMediaBar.Classes.Models.Credits;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services.Credits;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.ViewModels.Pages
{
    /// <summary>关于页的产品信息、更新操作与开源许可证。 / Product information, updates and licenses for the About page.</summary>
    public partial class AboutViewModel : ObservableObject
    {
        private readonly UpdateService _updates;
        private readonly LocalizationService _localization;
        private bool _active;

        public AboutViewModel(UpdateService updates, LocalizationService localization)
        {
            _updates = updates;
            _localization = localization;
        }

        public string ProductName { get; } =
            typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "Melos";

        public string CurrentVersion { get; } =
            typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? UpdateVersionPolicy.FormatDisplay(UpdateVersionPolicy.Format(typeof(AboutViewModel).Assembly.GetName().Version));

        public IReadOnlyList<LicenseEntry> Licenses => OpenSourceLicenseCatalog.All;

        public bool AutoCheckEnabled
        {
            get => SettingsManager.Current.Update.AutoCheckEnabled;
            set
            {
                var settings = SettingsManager.Current.Update;
                if (settings.AutoCheckEnabled != value)
                    SettingsManager.SetUpdateSettings(settings with { AutoCheckEnabled = value });
            }
        }

        public bool IsPortable => _updates.IsPortable;

        [ObservableProperty] private string _updateStatus = string.Empty;
        [ObservableProperty] private string _updateActionText = string.Empty;
        [ObservableProperty] private bool _showUpdateProgress;
        [ObservableProperty] private double _progressPercent;
        [ObservableProperty] private bool _downloadPageOpenFailed;

        public void Activate()
        {
            if (_active) return;
            _active = true;
            _updates.UpdateStateChanged += RefreshUpdateState;
            SettingsManager.SettingsChanged += OnSettingsChanged;
            _localization.LanguageChanged += OnLanguageChanged;
            OnPropertyChanged(nameof(AutoCheckEnabled));
            OnPropertyChanged(nameof(IsPortable));
            RefreshUpdateState(_updates.CurrentState);
        }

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

        private void OnLanguageChanged(object? sender, EventArgs e) => RefreshUpdateState(_updates.CurrentState);

        private void RefreshUpdateState(UpdateState state)
        {
            UpdateStatus = UpdatePresentationPolicy.ResolveStatusText(state, SettingsManager.Current.Update.LastCheckUtc, DateTimeOffset.UtcNow);
            UpdateActionText = UpdatePresentationPolicy.ResolvePrimaryActionText(state);
            ShowUpdateProgress = UpdatePresentationPolicy.IsProgressVisible(state);
            ProgressPercent = state.ProgressPercent;
            RunUpdateActionCommand.NotifyCanExecuteChanged();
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

        [RelayCommand]
        private void OpenDownloadPage() => DownloadPageOpenFailed = !_updates.OpenManualDownloadPage(useAccelerator: false);

        [RelayCommand]
        private static void OpenUrl(string? url) => ExternalLinkLauncher.TryOpen(url);
    }
}
