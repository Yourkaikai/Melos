using System.Windows;
using System.Windows.Controls;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Views.Windows;
using Wpf.Ui.Abstractions.Controls;

namespace AFMediaBar.Views.Pages
{
    /// <summary>显示应用版本及开源致谢的关于页。 / About page showing the application version and open-source credits.</summary>
    public partial class AboutPage : INavigableView<AboutViewModel>
    {
        internal const string OpenLogFolderActionKey = "About.Action.OpenLogFolder";
        internal const string OpenLogFolderFallbackText = "打开诊断日志文件夹";

        private bool _languageListenerAttached;

        /// <summary>关于页视图模型。 / ViewModel for the about page.</summary>
        public AboutViewModel ViewModel { get; }

        /// <summary>初始化关于页。 / Initializes the about page.</summary>
        public AboutPage(AboutViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = this;

            InitializeComponent();
            UpdateLocalizedFallbackText();
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            ViewModel.Activate();
            if (!_languageListenerAttached)
            {
                _languageListenerAttached = true;
                Translations.LanguageChanged += OnLanguageChanged;
            }

            UpdateLocalizedFallbackText();
            SettingsRevealAnimator.Play(sender as Panel);
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            if (_languageListenerAttached)
            {
                _languageListenerAttached = false;
                Translations.LanguageChanged -= OnLanguageChanged;
            }

            ViewModel.Deactivate();
        }

        private void OnLanguageChanged(object? sender, EventArgs e) =>
            Dispatcher.BeginInvoke(UpdateLocalizedFallbackText);

        private void UpdateLocalizedFallbackText()
        {
            var localized = Translations.Get(OpenLogFolderActionKey);
            OpenLogFolderButton.Content =
                string.IsNullOrWhiteSpace(localized) || string.Equals(localized, OpenLogFolderActionKey, StringComparison.Ordinal)
                    ? OpenLogFolderFallbackText
                    : localized;
        }

        private void OnOpenLogFolderClick(object sender, RoutedEventArgs e) =>
            AppLogService.Current?.OpenFolder();

        private void OnPreviewUpdateCardClick(object sender, RoutedEventArgs e) =>
            UpdateCeremonyCardWindow.ShowPreviewDemo(ViewModel.VersionText);
    }
}
