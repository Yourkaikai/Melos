using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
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

    private bool? _filterEnabled;

    public ExtraFeaturesViewModel ViewModel { get; }
    public IAsyncRelayCommand OpenQQMusicQrLoginCommand { get; }
    public IAsyncRelayCommand OpenQQMusicWeChatQrLoginCommand { get; }
    public IAsyncRelayCommand OpenNetEaseQrLoginCommand { get; }

    public ExtraFeaturesPage(
        ExtraFeaturesViewModel viewModel,
        QQMusicQrLoginService qqMusicQrLogin,
        NetEaseQrLoginService netEaseQrLogin)
        : this(viewModel, qqMusicQrLogin, netEaseQrLogin, initialResources: null)
    {
    }

    internal ExtraFeaturesPage(
        ExtraFeaturesViewModel viewModel,
        QQMusicQrLoginService qqMusicQrLogin,
        NetEaseQrLoginService netEaseQrLogin,
        ResourceDictionary? initialResources)
    {
        _qqMusicQrLogin = qqMusicQrLogin;
        _netEaseQrLogin = netEaseQrLogin;
        ViewModel = viewModel;
        OpenQQMusicQrLoginCommand = new AsyncRelayCommand(ct => OpenQQMusicQrLoginAsync(QQMusicQrLoginMethod.QQ, ct));
        OpenQQMusicWeChatQrLoginCommand = new AsyncRelayCommand(ct => OpenQQMusicQrLoginAsync(QQMusicQrLoginMethod.WeChat, ct));
        OpenNetEaseQrLoginCommand = new AsyncRelayCommand(OpenNetEaseQrLoginAsync);
        Loaded += (_, _) =>
        {
            ViewModel.WatchDiagnostics(true);
            ViewModel.PropertyChanged += OnSettingsChanged;
            ViewModel.SourceRemoving += OnSourceRemoving;
            if (_filterEnabled is null && ViewModel.QuickLaunchEntries.Count == 0)
                QuickLaunchGroup.Expand();
            UpdateSourceListExpansion();
            UpdateQQMusicForm();
        };
        Unloaded += (_, _) =>
        {
            ViewModel.WatchDiagnostics(false);
            ViewModel.PropertyChanged -= OnSettingsChanged;
            ViewModel.SourceRemoving -= OnSourceRemoving;
            QQMusicDraft.Clear();
            OpenQQMusicQrLoginCommand.Cancel();
            OpenQQMusicWeChatQrLoginCommand.Cancel();
            OpenNetEaseQrLoginCommand.Cancel();
            ViewModel.CancelQQMusicVerification();
        };
        if (initialResources is not null)
            Resources.MergedDictionaries.Add(initialResources);
        DataContext = this;
        InitializeComponent();
    }

    /// <summary>页面首次加载时执行入场揭示并刷新运行中播放器诊断。/ Reveals the page on load and refreshes running-player diagnostics.</summary>
    private void OnPageLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        ViewModel.RefreshDiagnostics();
        SettingsRevealAnimator.Play(sender as System.Windows.Controls.Panel);
    }

    // 仅在启用筛选或首次打开空白允许列表时展开，避免后台刷新打断手动展开、收起和选择。
    // Only expand on opt-in or the first visit to an empty allow-list, not on every discovery or selection.
    private void UpdateSourceListExpansion()
    {
        bool enabled = ViewModel.SmtcFilterEnabled;
        if (_filterEnabled == enabled) return;
        bool expand = _filterEnabled.HasValue ? enabled : ViewModel.IsAllowListEmptyWarningVisible;
        if (_filterEnabled.HasValue || expand)
            DetectedSources.SetCurrentValue(Expander.IsExpandedProperty, expand);
        _filterEnabled = enabled;
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(ExtraFeaturesViewModel.SmtcFilterEnabled))
            UpdateSourceListExpansion();
        if (e.PropertyName == nameof(ExtraFeaturesViewModel.HasQQMusicCredential) ||
            e.PropertyName == nameof(ExtraFeaturesViewModel.QQMusicFavoriteEnabled) && !ViewModel.QQMusicFavoriteEnabled)
        {
            QQMusicDraft.Clear();
            UpdateQQMusicForm();
        }
    }

    private void QQMusicDraft_Changed(object sender, RoutedEventArgs e) => UpdateQQMusicForm();

    private void UpdateQQMusicForm()
    {
        if (QQMusicDraftNotice is null) return;
        using var draft = QQMusicDraft.SecurePassword;
        bool hasDraft = draft.Length > 0;
        QQMusicVerificationStatus.Visibility = hasDraft ? Visibility.Collapsed : Visibility.Visible;
        QQMusicDraftNotice.Visibility = hasDraft && ViewModel.HasQQMusicCredential ? Visibility.Visible : Visibility.Collapsed;
        QQMusicVerifyButton.SetResourceReference(ContentControl.ContentProperty,
            ViewModel.HasQQMusicCredential && !hasDraft
                ? "Loc.Media.QQMusicFavorite.Reverify" : "Loc.Media.QQMusicFavorite.Save");
    }

    private void QQMusicDraft_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SubmitQQMusicDraft();
    }

    private void QQMusicVerifyButton_Click(object sender, RoutedEventArgs e) => SubmitQQMusicDraft();

    private string TakeQQMusicDraft()
    {
        // 仅提交时读取并立即清空，不将原文存入绑定或异步事件的状态。
        // Read and clear on submission without storing the draft in bindings or the async handler.
        var input = QQMusicDraft.Password;
        QQMusicDraft.Clear();
        return input;
    }

    private async void SubmitQQMusicDraft()
    {
        var command = ViewModel.SaveQQMusicFavoriteCommand;
        if (!command.CanExecute(null)) return;
        var origin = Keyboard.FocusedElement as Control;
        var verification = command.ExecuteAsync(TakeQQMusicDraft());
        await Dispatcher.InvokeAsync(() =>
        {
            if (QQMusicAdvanced.IsKeyboardFocusWithin && QQMusicVerificationStatus.IsVisible)
                QQMusicVerificationStatus.BringIntoView();
        }, DispatcherPriority.Loaded);
        double offset = PageScroll.VerticalOffset;
        await verification;
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        // 异步校验会暂时禁用表单，WPF 将焦点退回展开器。用户已离开或滚走时不要抢回。
        // Disabling the form moves focus to the expander. Don't pull it back if the user has moved on.
        if (!IsLoaded || command.ExecutionTask != verification || command.IsCancellationRequested || !QQMusicAdvanced.IsKeyboardFocused ||
            !QQMusicVerificationStatus.IsVisible || Math.Abs(PageScroll.VerticalOffset - offset) > 1)
            return;
        origin?.Focus();
        QQMusicVerificationStatus.BringIntoView();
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
            AppLogService.Current?.Info("QQMusicQr", $"扫码登录异常 / qr login error: {ex.GetType().Name}");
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
            AppLogService.Current?.Info("NetEaseQr", $"网易云扫码登录异常 / netease qr login error: {ex.GetType().Name}");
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
            DereferenceLinks = false,
            Multiselect = false,
            CheckFileExists = true
        };
        if (dialog.ShowDialog() == true)
        {
            ViewModel.AddQuickLaunchFile(dialog.FileName);
            QuickLaunchFeedback.BringIntoView();
        }
    }

    private void MediaFeedback_TargetUpdated(object sender, System.Windows.Data.DataTransferEventArgs e)
    {
        // 仅跟随正在操作的行。等待换行后的实际高度，避免切页、切换来源时抢回滚动位置。
        // Follow the active row after wrapping settles, without scrolling back to a previous source or page.
        if (sender is not TextBlock { Text.Length: > 0, Parent: StackPanel { IsKeyboardFocusWithin: true } row } feedback)
            return;
        Dispatcher.InvokeAsync(() =>
        {
            if (row.IsKeyboardFocusWithin && feedback.IsVisible)
                feedback.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void OnSourceRemoving(MediaSourceSettingItem item)
    {
        // Capture before WPF detaches the focused row, including a player that just disappeared.
        if (!SourceItems.IsKeyboardFocusWithin || Keyboard.FocusedElement is not FrameworkElement owner ||
            owner.DataContext != item) return;

        int index = SourceItems.Items.IndexOf(item);
        Dispatcher.InvokeAsync(() =>
        {
            if (index < 0 || !IsVisible || Window.GetWindow(this) is not { IsActive: true } host ||
                Keyboard.FocusedElement is { } focus && focus != host && focus != owner ||
                SourceItems.Items.Contains(item)) return;
            if (SourceItems.Items.Count == 0)
            {
                RefreshPlayers.Focus();
                RefreshPlayers.BringIntoView();
            }
            else if (SourceItems.ItemContainerGenerator.ContainerFromIndex(Math.Min(index, SourceItems.Items.Count - 1))
                     is ContentPresenter row)
            {
                row.BringIntoView();
                if (Components.SettingsSearchLocator.SourceSwitch(row)?.Focus() != true)
                    row.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
        }, DispatcherPriority.Loaded);
    }

    private void QuickLaunchEntry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ItemsControl list ||
            e.OriginalSource is not ButtonBase { CommandParameter: QuickLaunchEntry entry } button)
            return;

        // Click 先于命令触发。等模板和可用状态更新，再跟随原条目或删除后的相邻条目。
        // Click precedes the command. Wait for templates and enabled states before following the entry or its neighbour.
        int index = list.Items.IndexOf(entry);
        bool removing = button.Command == ViewModel.RemoveQuickLaunchCommand;
        string action = button.Name;
        Dispatcher.InvokeAsync(() =>
        {
            if (!list.IsVisible || index < 0) return;
            if (list.Items.Count == 0)
            {
                QuickLaunchBrowse.Focus();
                QuickLaunchBrowse.BringIntoView();
                return;
            }

            var target = removing ? list.Items[Math.Min(index, list.Items.Count - 1)] : entry;
            if (list.ItemContainerGenerator.ContainerFromItem(target) is not ContentPresenter row) return;
            row.BringIntoView();
            if (!removing && row.ContentTemplate?.FindName(action, row) is ButtonBase { IsEnabled: true } next)
                next.Focus();
            else
                row.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }, DispatcherPriority.Loaded);
    }

    private async void ResetButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (await SettingsResetDialog.ConfirmAsync(this, "Common.Page.MediaAndNotifications"))
            ViewModel.ResetExtraFeatures();
    }
}
