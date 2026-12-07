using System.Windows;
using System.Windows.Controls;
using AFMediaBar.Classes.Utils;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Views.Windows;
using Wpf.Ui.Abstractions.Controls;

namespace AFMediaBar.Views.Pages
{
    /// <summary>显示应用版本及开源致谢的关于页。 / About page showing the application version and open-source credits.</summary>
    public partial class AboutPage : INavigableView<AboutViewModel>
    {
        public AboutViewModel ViewModel { get; }

        public AboutPage(AboutViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = this;

            InitializeComponent();
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            ViewModel.Activate();
            SettingsRevealAnimator.Play(sender as Panel);
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e) => ViewModel.Deactivate();

        private void OnPreviewUpdateCardClick(object sender, RoutedEventArgs e) =>
            UpdateCeremonyCardWindow.ShowPreviewDemo(ViewModel.VersionText);
    }
}
