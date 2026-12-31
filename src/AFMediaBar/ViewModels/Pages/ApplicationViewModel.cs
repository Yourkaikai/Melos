using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.ViewModels.Pages
{
    /// <summary>管理应用设置与开机启动登记。 / Manages application settings and startup registration.</summary>
    public partial class ApplicationViewModel : ObservableObject
    {
        private readonly SettingsPersistenceService _settingsPersistence;
        private readonly StartupRegistrationService _startupRegistration;

        private StartupRegistrationState _startupState;
        private bool? Registered => StartupRegistrationPolicy.RecoveredPreference(_startupState);

        private string? _defaultsFeedbackKey;
        public string DefaultsStatusText => _defaultsFeedbackKey is null ? string.Empty : Translations.Get(_defaultsFeedbackKey);

        public ApplicationViewModel(
            SettingsPersistenceService settingsPersistence,
            StartupRegistrationService startupRegistration,
            LocalizationService localization)
        {
            _settingsPersistence = settingsPersistence;
            _startupRegistration = startupRegistration;
            localization.LanguageChanged += (_, _) =>
            {
                RefreshDefaults();
                OnPropertyChanged(nameof(LaunchPlayerChoices));
                OnPropertyChanged(nameof(LaunchPlayer));
                OnPropertyChanged(nameof(LaunchPlayerDescription));
                OnPropertyChanged(nameof(LaunchPlayerError));
                OnPropertyChanged(nameof(StartupDescription));
                OnPropertyChanged(nameof(StartupRetryLabel));
                OnPropertyChanged(nameof(StartupStatusText));
                OnPropertyChanged(nameof(SoftwareRenderingDescription));
            };
        }

        /// <summary>
        /// 随 Windows 登录自动启动。设置是意图、注册表 Run 项是它的执行结果：写入注册表成功之后才更新设置，
        /// 失败时保留原值并给出原因，避免"开关看着打开了、实际没登记"。
        /// Whether the application starts with the Windows session. The setting is the intent and the registry Run entry is its
        /// effect, so the setting is only updated after the registry write succeeds; a failure keeps the previous value and states
        /// the reason instead of leaving a switch that looks on while nothing is registered.
        /// </summary>
        public bool LaunchAtStartup
        {
            get => ShowsStartupControls && _startupState is not (StartupRegistrationState.OtherCopy or StartupRegistrationState.Portable
                or StartupRegistrationState.LinkedPlayer) &&
                SettingsManager.Current.LaunchAtStartup;
            set
            {
                if (!CanChangeStartup || LaunchAtStartup == value)
                {
                    OnPropertyChanged();
                    return;
                }
                ApplyStartup(value);
            }
        }

        // An unregistered copy must opt in before using the saved preference.
        // Windows startup approval is separate and stays under the user's control.
        public bool SettingsReady => !_settingsPersistence.IsStartupReadPending;

        public bool UseSoftwareRendering
        {
            get => SettingsManager.Current.UseSoftwareRendering;
            set
            {
                if (SettingsReady && value != UseSoftwareRendering)
                    SettingsManager.Current.UseSoftwareRendering = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SoftwareRenderingDescription));
            }
        }

        public string SoftwareRenderingDescription => Translations.Get(
            (HardwarePerformanceTierPolicy.CurrentCapabilities.IsSoftwareRendering, UseSoftwareRendering) switch
            {
                (false, true) => "About.SoftwareRendering.EnablePending",
                (true, false) => "About.SoftwareRendering.DisablePending",
                (true, true) => "About.SoftwareRendering.Active",
                _ => "About.SoftwareRendering.Description"
            });
        private bool _playerChangeFailed;
        public IReadOnlyList<KeyValuePair<string, string>> LaunchPlayerChoices =>
        [
            new(string.Empty, Translations.Get("About.PlayerLink.Off")),
            .. PlayerLink.Players.Keys.Select(id => new KeyValuePair<string, string>(id, RunningPlayerDiagnosticPolicy.PlayerLinkLabel(id)))
        ];

        public string LaunchPlayer
        {
            get => _startupRegistration.LinkedPlayer;
            set
            {
                // ComboBox clears its selection while rebinding on language changes.
                if (value is null || !CanChangeLaunchPlayer || value == LaunchPlayer) return;
                _playerChangeFailed = !_startupRegistration.SelectPlayer(value);
                if (!_playerChangeFailed) SettingsManager.Current.LaunchAtStartup = false;
                RefreshStartup();
            }
        }

        public bool CanChangeLaunchPlayer => CanChangeStartup && _startupState != StartupRegistrationState.OtherCopy;
        public string LaunchPlayerDescription => Translations.Get(
            _startupState == StartupRegistrationState.OtherCopy ? "About.Startup.OtherCopy" :
            LaunchPlayer.Length > 0 ? "About.PlayerLink.Linked" :
            LaunchAtStartup ? "About.PlayerLink.ReplaceStartup" : "About.PlayerLink.Description");
        public string LaunchPlayerError => _playerChangeFailed ? _startupRegistration.LastFailure ?? string.Empty : string.Empty;

        public bool ShowsStartupControls => _startupRegistration is { IsIsolated: false };
        private bool CanReadStartup => SettingsReady && ShowsStartupControls;
        public bool CanChangeStartup => CanReadStartup && _startupState != StartupRegistrationState.Unknown;
        public string StartupRetryLabel => Translations.Get(_startupState == StartupRegistrationState.Unknown
            ? "About.Startup.CheckAgain" : "About.Startup.Retry");
        public bool CanRetryStartup => CanReadStartup &&
            (_startupRegistration.FailedRequest is not null ||
                (_startupState != StartupRegistrationState.OtherCopy && Registered != LaunchAtStartup));

        public string StartupDescription => Translations.Get(
            _settingsPersistence.IsStartupReadPending ? "About.Startup.Waiting" :
            !CanReadStartup ? "About.Startup.Isolated" :
            _startupState == StartupRegistrationState.OtherCopy ? "About.Startup.OtherCopy" :
            _startupState == StartupRegistrationState.LinkedPlayer ? "About.PlayerLink.ReplacePlayer" :
            _startupState == StartupRegistrationState.Portable ? "About.Startup.Portable" :
            Registered is null ? "About.Startup.Unknown" :
            Registered != LaunchAtStartup ? (LaunchAtStartup ? "About.Startup.Missing" : "About.Startup.StillRegistered") :
            Registered.Value ? "About.Startup.Registered" : "About.Startup.Off");

        public string StartupStatusText => CanReadStartup && _startupRegistration.LastFailure is { } failure
            ? Translations.Format("About.Status.StartupFailed", failure) : string.Empty;

        public void RetryStartup()
        {
            if (!CanRetryStartup) return;
            // An unreadable entry needs another read, not permission to move or delete it.
            if (_startupState == StartupRegistrationState.Unknown)
            {
                RefreshStartup();
                return;
            }
            if (_startupRegistration.FailedRequest is { Automatic: false } choice)
            {
                ApplyStartup(choice.Enabled);
                return;
            }

            // A retry of automatic restoration must respect any new owner.
            _startupRegistration.Restore(LaunchAtStartup);
            RefreshStartup();
        }

        private void ApplyStartup(bool enabled)
        {
            _playerChangeFailed = false;
            if (_startupRegistration.Apply(enabled) is null)
                SettingsManager.Current.LaunchAtStartup = enabled;
            RefreshStartup();
        }

        internal void RefreshStartup()
        {
            _startupState = CanReadStartup ? _startupRegistration.ReadState() : StartupRegistrationState.Unknown;
            if (Registered is { } confirmed) _settingsPersistence.ConfirmRecoveredStartup(confirmed);
            OnPropertyChanged(nameof(SettingsReady));
            OnPropertyChanged(nameof(UseSoftwareRendering));
            OnPropertyChanged(nameof(SoftwareRenderingDescription));
            OnPropertyChanged(nameof(LaunchAtStartup));
            OnPropertyChanged(nameof(LaunchPlayer));
            OnPropertyChanged(nameof(LaunchPlayerDescription));
            OnPropertyChanged(nameof(CanChangeLaunchPlayer));
            OnPropertyChanged(nameof(LaunchPlayerError));
            OnPropertyChanged(nameof(CanChangeStartup));
            OnPropertyChanged(nameof(CanRetryStartup));
            OnPropertyChanged(nameof(StartupRetryLabel));
            OnPropertyChanged(nameof(StartupDescription));
            OnPropertyChanged(nameof(StartupStatusText));
        }

        /// <summary>当前是否已保存「我的默认设置」快照。/ Whether a user-defaults snapshot is currently saved.</summary>
        public bool HasUserDefaults => SettingsManager.UserDefaults is not null;
        public bool WillReplaceDefaults => HasUserDefaults || _settingsPersistence.IsUserDefaultsReadPending;
        internal bool HasDamagedDefaults => _settingsPersistence.IsUserDefaultsDamaged;
        public bool CanSaveUserDefaults => SettingsReady && !HasDamagedDefaults;
        public bool CanClearUserDefaults => SettingsReady &&
            (HasDamagedDefaults || HasUserDefaults && !_settingsPersistence.IsUserDefaultsReadPending);
        public string ClearDefaultsLabel => Translations.Get(HasDamagedDefaults ? "About.Defaults.Archive" : "Common.Clear");
        public string ClearDefaultsDescription => Translations.Get(HasDamagedDefaults
            ? "About.Defaults.ArchiveHint" : "About.Row.ClearDefaults.Description");
        public string SettingsFolderDescription => Translations.Get(
            _settingsPersistence.SaveFailed || _settingsPersistence.IsStartupReadPending ? "About.Row.OpenFolder.Pending" :
            _settingsPersistence.IsUserDefaultsReadPending ? "About.Row.OpenFolder.DefaultsUnavailable" : "About.Row.OpenFolder.Description");

        public string UserDefaultsSourceText => Translations.Get(HasDamagedDefaults ? "About.Defaults.Damaged" :
            _settingsPersistence.IsUserDefaultsReadPending ? "About.Defaults.Unavailable" :
            HasUserDefaults ? "About.Defaults.Personal" : "About.Defaults.Factory");

        /// <summary>「我的默认设置」的状态说明。/ Status text for the user-defaults snapshot.</summary>
        public string UserDefaultsStatusText
        {
            get
            {
                if (HasDamagedDefaults) return Translations.Get("About.Defaults.DamagedHint");
                if (_settingsPersistence.IsUserDefaultsReadPending) return Translations.Get("About.Defaults.ReadPending");
                if (!HasUserDefaults) return Translations.Get("About.Row.SaveDefaults.NotSaved");
                return _settingsPersistence.UserDefaultsWrittenUtc is { } saved
                    ? Translations.Format("About.Row.SaveDefaults.SavedAt", saved.ToLocalTime())
                    : Translations.Get("About.Row.SaveDefaults.Saved");
            }
        }

        /// <summary>
        /// 界面语言选项。写入设置后由 <see cref="LocalizationService"/> 解析并生效：本页只负责保存选项，
        /// 不直接修改任何界面文案，因此"选择语言"和"界面换语言"永远只有一条路径。
        /// The interface-language option. Writing the setting is all this page does; <see cref="LocalizationService"/>
        /// resolves and applies it, so "choosing a language" and "the interface changing language" always follow one path.
        /// </summary>
        public InterfaceLanguage InterfaceLanguage
        {
            get => SettingsManager.Current.InterfaceLanguage;
            set
            {
                if (SettingsManager.Current.InterfaceLanguage == value)
                {
                    return;
                }

                SettingsManager.Current.InterfaceLanguage = value;
                OnPropertyChanged();
            }
        }

        /// <summary>保存偏好，不复制账号和校准。/ Saves preferences without copying accounts or calibrations.</summary>
        public void SaveUserDefaults()
        {
            var failure = _settingsPersistence.SaveCurrentAsUserDefaults();
            _defaultsFeedbackKey = failure is null ? null : "About.Status.SaveDefaultsFailed";
            RefreshDefaults();
        }

        /// <summary>清除个人默认值，当前设置保持不变。/ Clears saved defaults without changing live preferences.</summary>
        public void ClearUserDefaults()
        {
            var failure = _settingsPersistence.ClearUserDefaults();
            _defaultsFeedbackKey = failure is null ? null : "About.Status.ClearDefaultsFailed";
            RefreshDefaults();
        }

        internal void ArchiveDamagedDefaults()
        {
            _defaultsFeedbackKey = _settingsPersistence.TryArchiveDamagedDefaults()
                ? "About.Status.DefaultsArchived" : HasDamagedDefaults ? "About.Status.ArchiveFailed" : null;
            RefreshDefaults();
        }

        internal void OnApplicationPageLoaded()
        {
            _defaultsFeedbackKey = null;
            _settingsPersistence.RetryUserDefaultsRead();
            RefreshSettings();
        }

        internal void RefreshDefaults()
        {
            if (_defaultsFeedbackKey == "About.Status.ArchiveFailed" && !HasDamagedDefaults)
                _defaultsFeedbackKey = null;
            OnPropertyChanged(nameof(DefaultsStatusText));
            OnPropertyChanged(nameof(HasUserDefaults));
            OnPropertyChanged(nameof(WillReplaceDefaults));
            OnPropertyChanged(nameof(CanSaveUserDefaults));
            OnPropertyChanged(nameof(CanClearUserDefaults));
            OnPropertyChanged(nameof(ClearDefaultsLabel));
            OnPropertyChanged(nameof(ClearDefaultsDescription));
            OnPropertyChanged(nameof(SettingsFolderDescription));
            OnPropertyChanged(nameof(UserDefaultsStatusText));
            OnPropertyChanged(nameof(UserDefaultsSourceText));
        }

        public void ResetAll()
        {
            if (!_settingsPersistence.CanRestoreDefaults) return;
            SettingsManager.ResetAll();
            _defaultsFeedbackKey = null;
            RefreshSettings();
        }

        /// <summary>设置被重置后刷新本页开关的显示值。/ Refreshes the toggle shown on this page after the settings were reset.</summary>
        public void RefreshSettings()
        {
            RefreshStartup();
            OnPropertyChanged(nameof(InterfaceLanguage));
            RefreshDefaults();
        }
    }
}
