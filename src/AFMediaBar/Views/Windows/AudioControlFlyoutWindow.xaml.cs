using System.Windows.Controls;
using System.Windows.Input;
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
    private bool _allowClose;
    private TrayIconBounds? _anchor;
    private readonly NativeMouseInputMonitor _mouseInput;
    private long _dismissalPress;

    public AudioControlViewModel ViewModel { get; }

    /// <summary>
    /// 创建由注入 ViewModel 驱动的短生命周期音频浮窗，并注册统一窗口外观管理。
    /// Creates the transient audio flyout backed by the injected ViewModel and registers it with shared appearance management.
    /// </summary>
    public AudioControlFlyoutWindow(AudioControlViewModel viewModel, WindowAppearanceService appearanceService, NativeMouseInputMonitor mouseInput)
    {
        _mouseInput = mouseInput;
        ViewModel = viewModel;
        IsVisibleChanged += (_, _) => ViewModel.FlyoutVisible = IsVisible;
        DataContext = viewModel;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Wpf.Ui.Appearance.ApplicationThemeManager.Changed += OnFlyoutThemeChanged;
            SystemParameters.StaticPropertyChanged += OnFlyoutSystemChanged;
        };
        Unloaded += (_, _) =>
        {
            Wpf.Ui.Appearance.ApplicationThemeManager.Changed -= OnFlyoutThemeChanged;
            SystemParameters.StaticPropertyChanged -= OnFlyoutSystemChanged;
        };
        _preferredMaxHeight = MaxHeight;
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() =>
            {
                if (IsVisible && !_isHiding && !_allowClose)
                    PositionAtAnchor();
            }));
        ApplyMotionEffects();
        appearanceService.AttachCustomRoundedSurface(this);
        SizeChanged += (_, _) =>
        {
            if (IsVisible && !_isHiding)
                PositionAtAnchor();
        };
    }

    /// <summary>
    /// 在托盘锚点附近切换浮窗，并异步读取音频状态。
    /// Toggles the flyout at the tray anchor while reading audio state asynchronously.
    /// </summary>
    public async Task ToggleAsync(TrayIconBounds? bounds, long press)
    {
        if (press != 0 && _dismissalPress == press)
        {
            _dismissalPress = 0;
            return;
        }
        if (IsVisible && !_isHiding)
        {
            BeginHideAnimation();
            return;
        }

        _isHiding = false;
        _anchor = bounds;
        ApplyMotionEffects();
        var motion = MotionPolicy.ResolveCurrent();
        if (!IsVisible)
        {
            FlyoutMotion.PrepareEntrance(FlyoutContainer, FlyoutScale, motion);
            Show();
        }
        FlyoutContainer.IsHitTestVisible = true;
        Activate();
        PositionAtAnchor();
        FlyoutMotion.SetOpen(FlyoutContainer, FlyoutScale, motion, true);
        await ViewModel.RefreshAsync();
    }

    private void PositionAtAnchor() =>
        TaskbarPopupPlacement.PositionFlyout(this, FlyoutContainer, _anchor, Width, _preferredMaxHeight, alignRight: true);

    private void OutputDevice_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is System.Windows.Controls.ComboBox { IsDropDownOpen: true } || e.Delta == 0) return;
        ViewModel.PreviewOutputDeviceWheel(e.Delta);
        e.Handled = true;
    }

    private void ApplicationVolumeSlider_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta != 0 && sender is Slider { IsKeyboardFocusWithin: true, DataContext: ApplicationVolumeItemViewModel application })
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
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.PageDown or Key.PageUp or Key.Home or Key.End)) return;
        if (sender is Slider { DataContext: ApplicationVolumeItemViewModel application })
        {
            application.SetApplyImmediately(true);
        }
    }

    private void ApplicationVolumeSlider_OnKeyAdjustmentEnded(object sender, RoutedEventArgs e)
    {
        if (sender is Slider { DataContext: ApplicationVolumeItemViewModel application, IsMouseCaptureWithin: false })
            application.SetApplyImmediately(false);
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
        long press = _mouseInput.ActiveLeftButtonPressId;
        Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible && !_isHiding && !_isOutputDeviceDropDownOpen && !OutputDeviceComboBox.IsDropDownOpen && !IsActive)
            {
                _dismissalPress = press;
                BeginHideAnimation();
            }
        }, DispatcherPriority.ContextIdle);
    }

    /// <summary>处理面板关闭请求并保留托盘复用实例；空闲深度回收时允许彻底销毁句柄。/ Handles closing while retaining the tray flyout instance unless idle reclamation allows teardown.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose && Application.Current?.Dispatcher.HasShutdownStarted != true)
        {
            e.Cancel = true;
            BeginHideAnimation();
        }
        base.OnClosing(e);
    }

    /// <summary>
    /// 在浮窗隐藏且空闲超期后彻底关闭分层 HWND 并解绑数据上下文，供下次托盘点击时按需重建。
    /// Permanently closes the hidden layered flyout HWND and detaches its DataContext during idle memory reclamation.
    /// </summary>
    public void CloseForIdleReclaim()
    {
        if (_allowClose)
            return;
        _allowClose = true;
        _isHiding = false;
        _isOutputDeviceDropDownOpen = false;
        OutputDeviceComboBox.IsDropDownOpen = false;
        FlyoutShadow.Effect = null;
        DataContext = null;
        Resources.Clear();
        Content = null;
        Close();
    }

    private void BeginHideAnimation()
    {
        if (_isHiding || !IsVisible)
            return;

        _isHiding = true;
        FlyoutContainer.IsHitTestVisible = false;
        FlyoutMotion.SetOpen(FlyoutContainer, FlyoutScale, MotionPolicy.ResolveCurrent(), false, () =>
        {
            if (_isHiding && IsVisible)
            {
                FlyoutShadow.Effect = null;
                Hide();
            }
            _isHiding = false;
        });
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

    private void OnFlyoutThemeChanged(Wpf.Ui.Appearance.ApplicationTheme theme, System.Windows.Media.Color accent) =>
        Dispatcher.InvokeAsync(RefreshFlyoutEffects);

    private void OnFlyoutSystemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation))
            Dispatcher.InvokeAsync(RefreshFlyoutEffects);
    }

    private void RefreshFlyoutEffects()
    {
        if (!IsLoaded) return;
        ApplyMotionEffects();
    }
}
