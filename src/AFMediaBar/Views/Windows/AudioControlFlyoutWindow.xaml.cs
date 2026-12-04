using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.ViewModels.Windows;
using Wpf.Ui.Controls;

namespace AFMediaBar.Views.Windows;

/// <summary>锚定自有托盘图标的紧凑音频面板。 / Compact audio flyout anchored to the app's own tray icon.</summary>
public partial class AudioControlFlyoutWindow : LayeredGlassWindow
{
    private readonly double _preferredMaxHeight;
    private bool _isOutputDeviceDropDownOpen;
    private bool _isHiding;

    public AudioControlViewModel ViewModel { get; }

    /// <summary>
    /// 创建由注入 ViewModel 驱动的短生命周期音频浮窗，并注册统一窗口外观管理。
    /// Creates the transient audio flyout backed by the injected ViewModel and registers it with shared appearance management.
    /// </summary>
    public AudioControlFlyoutWindow(AudioControlViewModel viewModel, WindowAppearanceService appearanceService)
    {
        ViewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        _preferredMaxHeight = MaxHeight;
        ApplyMotionEffects();
        appearanceService.AttachCustomRoundedSurface(this);
    }

    /// <summary>
    /// 在托盘锚点附近切换浮窗；显示前完成一次异步音频状态刷新。
    /// Toggles the flyout near the tray anchor and refreshes audio state asynchronously before showing it.
    /// </summary>
    public async Task ToggleAsync(TrayIconBounds? bounds)
    {
        if (IsVisible)
        {
            BeginHideAnimation();
            return;
        }

        _isHiding = false;
        await ViewModel.RefreshAsync();
        ApplyMotionEffects();
        FlyoutContainer.BeginAnimation(OpacityProperty, null);
        FlyoutScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        FlyoutScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        var motion = MotionPolicy.ResolveCurrent();
        FlyoutContainer.Opacity = motion.UseTransitions ? 0 : 1;
        FlyoutScale.ScaleX = motion.UseTransitions ? 0.98 : 1;
        FlyoutScale.ScaleY = motion.UseTransitions ? 0.98 : 1;
        Show();
        Activate();
        TaskbarPopupPlacement.PositionFlyout(this, FlyoutContainer, bounds, Width, _preferredMaxHeight, alignRight: true);
        if (motion.UseTransitions)
        {
            var ease = new PowerEase { Power = 3, EasingMode = EasingMode.EaseOut };
            FlyoutContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(1, motion.PanelDuration) { EasingFunction = ease });
            FlyoutScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, motion.PanelDuration) { EasingFunction = ease });
            FlyoutScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, motion.PanelDuration) { EasingFunction = ease });
        }
    }

    private void OutputDevice_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        ViewModel.PreviewOutputDeviceWheel(e.Delta);
        e.Handled = true;
    }

    private void ApplicationVolumeSlider_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is Slider { DataContext: ApplicationVolumeItemViewModel application })
        {
            application.SetApplyImmediately(false);
            var notches = Math.Max(1, Math.Abs(e.Delta) / Mouse.MouseWheelDeltaForOneLine);
            application.AdjustVolume((e.Delta > 0 ? 1 : -1) * notches * 2);
            e.Handled = true;
        }
    }

    private void ApplicationVolumeSlider_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider { DataContext: ApplicationVolumeItemViewModel application })
        {
            application.SetApplyImmediately(true);
        }
    }

    private void ApplicationVolumeSlider_OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider { DataContext: ApplicationVolumeItemViewModel application })
        {
            application.SetApplyImmediately(false);
        }
    }

    private void ApplicationVolumeSlider_OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is Slider { DataContext: ApplicationVolumeItemViewModel application })
        {
            application.SetApplyImmediately(false);
        }
    }

    private void ApplicationVolumeSlider_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is Slider { DataContext: ApplicationVolumeItemViewModel application })
        {
            application.SetApplyImmediately(true);
        }
    }

    private void Window_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        if (OutputDeviceComboBox.IsDropDownOpen)
            OutputDeviceComboBox.IsDropDownOpen = false;
        else
            BeginHideAnimation();
        e.Handled = true;
    }

    private void OutputDevice_OnDropDownOpened(object sender, EventArgs e) =>
        _isOutputDeviceDropDownOpen = true;

    private void OutputDevice_OnDropDownClosed(object sender, EventArgs e) =>
        _isOutputDeviceDropDownOpen = false;

    private void Window_OnDeactivated(object? sender, EventArgs e)
    {
        // ComboBox 的下拉列表使用独立 Popup；等 Popup 状态稳定后再判断是否真的点击到了窗口外。
        // The ComboBox list uses a separate Popup; wait for its state to settle before treating deactivation as an outside click.
        Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible && !_isOutputDeviceDropDownOpen && !OutputDeviceComboBox.IsDropDownOpen && !IsActive)
            {
                BeginHideAnimation();
            }
        }, DispatcherPriority.ContextIdle);
    }

    /// <summary>处理面板关闭请求并保留托盘复用实例。/ Handles closing while retaining the tray flyout instance.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (Application.Current?.Dispatcher.HasShutdownStarted != true)
        {
            e.Cancel = true;
            BeginHideAnimation();
        }
        base.OnClosing(e);
    }

    private void BeginHideAnimation()
    {
        if (_isHiding || !IsVisible)
            return;

        _isHiding = true;
        var motion = MotionPolicy.ResolveCurrent();
        if (!motion.UseTransitions)
        {
            Hide();
            _isHiding = false;
            return;
        }

        var ease = new PowerEase { Power = 3, EasingMode = EasingMode.EaseInOut };
        FlyoutContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, motion.ExitDuration) { EasingFunction = ease });
        FlyoutScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.985, motion.ExitDuration) { EasingFunction = ease });
        var closeAnimation = new DoubleAnimation(0.985, motion.ExitDuration)
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop
        };
        closeAnimation.Completed += (_, _) =>
        {
            if (!IsVisible)
                return;
            Hide();
            _isHiding = false;
            FlyoutContainer.Opacity = 1;
            FlyoutScale.ScaleX = 1;
            FlyoutScale.ScaleY = 1;
        };
        FlyoutScale.BeginAnimation(ScaleTransform.ScaleYProperty, closeAnimation, HandoffBehavior.SnapshotAndReplace);
    }

    private void ApplyMotionEffects()
    {
        var useDecorative = MotionPolicy.ResolveCurrent().UseDecorativeEffects && !SystemParameters.HighContrast;
        FlyoutAmbientGlow.Visibility = useDecorative ? Visibility.Visible : Visibility.Collapsed;
        FlyoutShadow.Visibility = useDecorative ? Visibility.Visible : Visibility.Collapsed;
        if (useDecorative)
            FlyoutShadow.SetResourceReference(Border.EffectProperty, "AfFlyoutShadowEffect");
        else
            FlyoutShadow.Effect = null;
    }
}
