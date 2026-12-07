using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.NetEaseMusic;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Wpf.Ui.Abstractions.Controls;
using Microsoft.Win32;

namespace AFMediaBar.Views.Pages;

/// <summary>额外功能设置页。/ Settings page for auxiliary features.</summary>
public partial class ExtraFeaturesPage : INavigableView<ExtraFeaturesViewModel>
{
    private readonly QQMusicQrLoginService _qqMusicQrLogin;
    private readonly NetEaseQrLoginService _netEaseQrLogin;

    public ExtraFeaturesViewModel ViewModel { get; }
    public IAsyncRelayCommand OpenQQMusicQrLoginCommand { get; }
    public IAsyncRelayCommand OpenQQMusicWeChatQrLoginCommand { get; }
    public IAsyncRelayCommand OpenNetEaseQrLoginCommand { get; }

    public ExtraFeaturesPage(
        ExtraFeaturesViewModel viewModel,
        QQMusicQrLoginService qqMusicQrLogin,
        NetEaseQrLoginService netEaseQrLogin)
    {
        _qqMusicQrLogin = qqMusicQrLogin;
        _netEaseQrLogin = netEaseQrLogin;
        ViewModel = viewModel;
        OpenQQMusicQrLoginCommand = new AsyncRelayCommand(ct => OpenQQMusicQrLoginAsync(QQMusicQrLoginMethod.QQ, ct));
        OpenQQMusicWeChatQrLoginCommand = new AsyncRelayCommand(ct => OpenQQMusicQrLoginAsync(QQMusicQrLoginMethod.WeChat, ct));
        OpenNetEaseQrLoginCommand = new AsyncRelayCommand(OpenNetEaseQrLoginAsync);
        Unloaded += (_, _) =>
        {
            OpenQQMusicQrLoginCommand.Cancel();
            OpenQQMusicWeChatQrLoginCommand.Cancel();
            OpenNetEaseQrLoginCommand.Cancel();
            ViewModel.CancelQQMusicVerification();
        };
        DataContext = this;
        InitializeComponent();
    }

    /// <summary>页面首次加载时执行入场揭示并刷新运行中播放器诊断。/ Reveals the page on load and refreshes running-player diagnostics.</summary>
    private void OnPageLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        ViewModel.RefreshDiagnostics();
        SettingsRevealAnimator.Play(sender as System.Windows.Controls.Panel);
    }

    private async Task OpenQQMusicQrLoginAsync(QQMusicQrLoginMethod method, CancellationToken cancellationToken)
    {
        try
        {
            var result = await QQMusicQrLoginDialog.ShowAsync(this, _qqMusicQrLogin, method, cancellationToken);
            if (result is not null && !cancellationToken.IsCancellationRequested)
                ViewModel.SaveQQMusicQrLogin(result);
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("QQMusicQr", $"扫码登录异常 / qr login error: {ex.Message}");
        }
    }

    private async Task OpenNetEaseQrLoginAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await NetEaseQrLoginDialog.ShowAsync(this, _netEaseQrLogin, cancellationToken);
            if (result is not null && !cancellationToken.IsCancellationRequested)
                ViewModel.SaveNetEaseQrLogin(result);
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("NetEaseQr", $"网易云扫码登录异常 / netease qr login error: {ex.Message}");
        }
    }

    private void OpenConnectionGuide_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var playerId = (sender as FrameworkElement)?.Tag as string;
        Application.Current.Windows
            .OfType<Windows.MainWindow>()
            .FirstOrDefault()
            ?.OpenConnectionGuideFromSettings(Window.GetWindow(this), playerId);
    }

    private void BrowseQuickLaunch_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        // 对话框在打开的这一刻取文案：它是系统窗口，不会跟随 XAML 的动态资源刷新，因此每次点击都重新取一次。
        // The dialog reads its text at the moment it opens: it is a system window that does not follow the XAML dynamic
        // resources, so the text is fetched again on every click.
        var dialog = new OpenFileDialog
        {
            Title = Translations.Get("Media.Dialog.Browse.Title"),
            Filter = Translations.Get("Media.Dialog.Browse.Filter"),
            Multiselect = false,
            CheckFileExists = true
        };
        if (dialog.ShowDialog() == true)
            ViewModel.AddQuickLaunchFile(dialog.FileName);
    }

    private async void ResetButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (await SettingsResetDialog.ConfirmAsync(this, "Common.Page.MediaAndNotifications"))
            ViewModel.ResetExtraFeatures();
    }
}
