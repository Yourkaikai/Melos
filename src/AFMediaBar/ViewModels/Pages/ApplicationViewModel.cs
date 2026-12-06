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

        /// <summary>设置启动自动启动之后的状态说明；失败原因必须可见，而不是让开关静默弹回。/ Status text after applying run-at-startup; a failure reason has to be visible instead of the switch silently bouncing back.</summary>
        [ObservableProperty]
        private string _startupStatusText = string.Empty;

        public ApplicationViewModel(
            SettingsPersistenceService settingsPersistence,
            StartupRegistrationService startupRegistration,
            LocalizationService localization)
        {
            _settingsPersistence = settingsPersistence;
            _startupRegistration = startupRegistration;
            localization.LanguageChanged += (_, _) => OnPropertyChanged(nameof(UserDefaultsStatusText));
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
            get => SettingsManager.Current.LaunchAtStartup;
            set
            {
                if (SettingsManager.Current.LaunchAtStartup == value)
                    return;

                var failure = _startupRegistration.Apply(value);
                if (failure is not null)
                {
                    StartupStatusText = Translations.Format("About.Status.StartupFailed", failure);
                    OnPropertyChanged();
                    return;
                }

                SettingsManager.Current.LaunchAtStartup = value;
                StartupStatusText = string.Empty;
                OnPropertyChanged();
            }
        }

        /// <summary>当前是否已保存「我的默认设置」快照。/ Whether a user-defaults snapshot is currently saved.</summary>
        public bool HasUserDefaults => SettingsManager.UserDefaults is not null;

        /// <summary>「我的默认设置」的状态说明。/ Status text for the user-defaults snapshot.</summary>
        public string UserDefaultsStatusText => HasUserDefaults
            ? Translations.Get("About.Row.SaveDefaults.Saved")
            : Translations.Get("About.Row.SaveDefaults.NotSaved");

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

        /// <summary>把当前设置保存为「我的默认设置」，此后所有重置入口都以它为准。/ Saves the current settings as the user's defaults; every reset entry then uses them.</summary>
        [RelayCommand]
        private void SaveUserDefaults()
        {
            var failure = _settingsPersistence.SaveCurrentAsUserDefaults();
            StartupStatusText = failure is null ? string.Empty : Translations.Format("About.Status.SaveDefaultsFailed", failure);
            OnPropertyChanged(nameof(HasUserDefaults));
            OnPropertyChanged(nameof(UserDefaultsStatusText));
        }

        /// <summary>删除「我的默认设置」快照，让重置入口回到程序内置默认值。/ Deletes the snapshot so resets fall back to the built-in defaults.</summary>
        [RelayCommand]
        private void ClearUserDefaults()
        {
            var failure = _settingsPersistence.ClearUserDefaults();
            StartupStatusText = failure is null ? string.Empty : Translations.Format("About.Status.ClearDefaultsFailed", failure);
            OnPropertyChanged(nameof(HasUserDefaults));
            OnPropertyChanged(nameof(UserDefaultsStatusText));
        }

        public void ResetAll()
        {
            var defaults = SettingsManager.CreateDefaultSnapshot();
            var failure = _startupRegistration.Apply(defaults.LaunchAtStartup);
            if (failure is not null)
                defaults.LaunchAtStartup = LaunchAtStartup;
            SettingsManager.Replace(defaults, SettingsResetScope.All);
            StartupStatusText = failure is null ? string.Empty : Translations.Format("About.Status.StartupFailed", failure);
            RefreshSettings();
        }

        /// <summary>设置被重置后刷新本页开关的显示值。/ Refreshes the toggle shown on this page after the settings were reset.</summary>
        public void RefreshSettings()
        {
            OnPropertyChanged(nameof(LaunchAtStartup));
            OnPropertyChanged(nameof(InterfaceLanguage));
            OnPropertyChanged(nameof(HasUserDefaults));
            OnPropertyChanged(nameof(UserDefaultsStatusText));
        }
    }
}
