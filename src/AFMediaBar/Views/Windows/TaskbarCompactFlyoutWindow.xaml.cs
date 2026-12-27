using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Resources;
using Button = System.Windows.Controls.Button;

namespace AFMediaBar.Views.Windows;

// A hidden flyout may be reclaimed and recreated with the same local counter.
internal readonly record struct FlyoutPresentation(TaskbarCompactFlyoutWindow Owner, int Version);

/// <summary>复用托盘音频面板外观和生命周期的任务栏紧凑菜单。 / Taskbar compact menu sharing the tray audio flyout appearance and lifecycle.</summary>
public partial class TaskbarCompactFlyoutWindow : LayeredGlassWindow, IDisposable
{
    private readonly double _preferredMaxHeight;
    private TaskbarCompactFlyoutMode _mode;
    private bool _isUpdating;
    private bool _isOutputDropDownOpen;
    private bool _isHiding;
    private bool _allowClose;
    private readonly NativeMouseInputMonitor? _mouseInput;
    private long _dismissalPress;
    private TrayIconBounds _anchor;
    private TaskbarEdge? _taskbarEdge;
    private int _presentationVersion;
    internal FlyoutPresentation PresentationVersion => new(this, _presentationVersion);

    /// <summary>设置宿主任务栏当前停靠边缘，使紧凑弹窗在自动隐藏侧边任务栏上也始终向桌面内侧展开。/ Sets the host taskbar edge so compact flyouts open inward even on auto-hide vertical sidebars.</summary>
    internal void SetTaskbarEdge(TaskbarEdge? edge) => _taskbarEdge = edge;

    public event Action<QuickLaunchEntry>? QuickLaunchSelected;
    public event Action<AudioDeviceOption>? OutputDeviceSelected;
    public event Action<int>? OutputDeviceWheelRequested;
    public event Action<int>? VolumeWheelRequested;
    public event Action<int>? VolumeValueRequested;

    /// <summary>创建使用统一窗口材质的紧凑菜单。 / Creates a compact menu using the shared window material.</summary>
    public TaskbarCompactFlyoutWindow(WindowAppearanceService appearanceService, NativeMouseInputMonitor? mouseInput = null)
    {
        _mouseInput = mouseInput;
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
                    TaskbarPopupPlacement.PositionFlyout(this, FlyoutContainer, _anchor, MaxWidth, _preferredMaxHeight, alignRight: false, _taskbarEdge);
            }));
        appearanceService.AttachCustomRoundedSurface(this);
    }

    /// <summary>判断指定内容当前是否可见。 / Determines whether the requested content is currently visible.</summary>
    public bool IsShowing(TaskbarCompactFlyoutMode mode) => IsVisible && !_isHiding && _mode == mode;

    internal bool ConsumeDismissalPress(TaskbarCompactFlyoutMode mode, long press)
    {
        if (press == 0 || _mode != mode || press != _dismissalPress) return false;
        _dismissalPress = 0;
        return true;
    }

    /// <summary>按内容宽度显示快速启动列表。 / Shows the quick-launch list sized to its content.</summary>
    public void ShowQuickLaunch(IReadOnlyList<QuickLaunchEntry> entries, TrayIconBounds anchor)
    {
        _isUpdating = true;
        QuickLaunchList.ItemsSource = entries;
        QuickLaunchEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QuickLaunchStatusText.Visibility = Visibility.Collapsed;
        _isUpdating = false;
        ShowMode(TaskbarCompactFlyoutMode.QuickLaunch, anchor, double.NaN);
    }

    /// <summary>显示与托盘面板同宽的输出设备选择器。 / Shows the output-device selector at the tray-panel width.</summary>
    public void ShowOutputDevices(IReadOnlyList<AudioDeviceOption> devices, AudioDeviceOption? selected, TrayIconBounds anchor, bool loading = false)
    {
        _isUpdating = true;
        OutputDeviceComboBox.ItemsSource = devices;
        OutputDeviceComboBox.SelectedItem = selected ?? devices.FirstOrDefault();
        OutputDeviceComboBox.Visibility = devices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        OutputDeviceEmptyText.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        OutputDeviceEmptyText.SetResourceReference(TextBlock.TextProperty,
            loading ? "Loc.Panel.Feedback.AudioUpdating" : "Loc.Audio.Device.NoneAvailable");
        _isUpdating = false;
        ShowMode(TaskbarCompactFlyoutMode.OutputDevice, anchor, 320);
    }

    /// <summary>
    /// 显示竖向媒体音量面板：来源名称、百分比与竖向滑块自上而下排列。
    /// Shows the vertical media-volume panel: source name, percentage, and vertical slider from top to bottom.
    /// </summary>
    public void ShowVolume(string sourceName, int? volume, TrayIconBounds anchor, bool loading = false)
    {
        _isUpdating = true;
        // 文案在每次显示时按当前语言取：窗口长期存在，但可见内容每次都重新填，因此不需要订阅语言变化。
        // The text is read in the active language every time the menu is shown: the window lives on, but its visible content is
        // filled again on each presentation, so no language subscription is needed.
        VolumeSourceText.Text = string.IsNullOrWhiteSpace(sourceName) ? Translations.Get("Panel.Volume.CurrentMedia") : sourceName;
        ApplyVolume(volume);
        VolumeStatusText.Visibility = Visibility.Collapsed;
        if (loading)
        {
            VolumePercentText.Text = "…";
            VolumeSlider.Visibility = Visibility.Visible;
        }
        _isUpdating = false;
        ShowMode(TaskbarCompactFlyoutMode.Volume, anchor, loading || volume.HasValue ? 132 : 200);
    }

    /// <summary>更新滚轮预览的输出设备。 / Updates the wheel-previewed output device.</summary>
    public void SetOutputDevicePreview(AudioDeviceOption device)
    {
        _isUpdating = true;
        OutputDeviceComboBox.SelectedItem = device;
        _isUpdating = false;
    }

    /// <summary>更新滚轮预览的媒体音量。 / Updates the wheel-previewed media volume.</summary>
    public void SetVolumePreview(int volume)
    {
        bool resize = VolumeSlider.Visibility != Visibility.Visible || Width != 132 || VolumeStatusText.IsVisible;
        _isUpdating = true;
        ApplyVolume(volume);
        VolumeStatusText.Visibility = Visibility.Collapsed;
        Width = 132;
        _isUpdating = false;
        if (resize && IsVisible)
            TaskbarPopupPlacement.PositionFlyout(this, FlyoutContainer, _anchor, MaxWidth, _preferredMaxHeight, alignRight: false, _taskbarEdge);
    }

    internal void ShowDeviceReadFailure() =>
        OutputDeviceEmptyText.SetResourceReference(TextBlock.TextProperty, "Loc.Panel.Feedback.ReadFailed");

    internal void ShowVolumeWriteFailure(int? actual)
    {
        _isUpdating = true;
        ApplyVolume(actual);
        _isUpdating = false;
        if (actual.HasValue) VolumeStatusText.Visibility = Visibility.Visible;
        else VolumePercentText.SetCurrentValue(TextBlock.TextProperty, Translations.Get("Panel.Feedback.VolumeFailed"));
        Width = 200;
        TaskbarPopupPlacement.PositionFlyout(this, FlyoutContainer, _anchor, MaxWidth, _preferredMaxHeight, alignRight: false, _taskbarEdge);
    }

    private void ApplyVolume(int? volume)
    {
        VolumeSlider.IsEnabled = volume.HasValue;
        VolumeSlider.Visibility = volume.HasValue ? Visibility.Visible : Visibility.Collapsed;
        VolumeSlider.Value = volume ?? 0;
        VolumePercentText.Text = volume is int value ? $"{value}%" : Translations.Get("Audio.Volume.Unavailable");
    }

    /// <summary>在快速启动菜单内显示失败状态。 / Shows a failure status in the quick-launch menu.</summary>
    public void ShowQuickLaunchStatus(string message)
    {
        QuickLaunchStatusText.Text = message;
        QuickLaunchStatusText.Visibility = Visibility.Visible;
        if (IsVisible)
            TaskbarPopupPlacement.PositionFlyout(this, FlyoutContainer, _anchor, MaxWidth, _preferredMaxHeight, false, _taskbarEdge);
    }

    /// <summary>使用统一退出动效隐藏菜单。 / Hides the menu with the shared exit motion.</summary>
    public void Dismiss()
    {
        if (IsVisible) BeginHideAnimation();
    }

    private void ShowMode(TaskbarCompactFlyoutMode mode, TrayIconBounds anchor, double width)
    {
        _presentationVersion++;
        bool entering = !IsVisible || _isHiding;
        _anchor = anchor;
        _mode = mode;
        QuickLaunchPanel.Visibility = mode == TaskbarCompactFlyoutMode.QuickLaunch ? Visibility.Visible : Visibility.Collapsed;
        OutputDevicePanel.Visibility = mode == TaskbarCompactFlyoutMode.OutputDevice ? Visibility.Visible : Visibility.Collapsed;
        VolumePanel.Visibility = mode == TaskbarCompactFlyoutMode.Volume ? Visibility.Visible : Visibility.Collapsed;
        // Let WPF measure the actual item template, including font fallback, chrome and scrollbar.
        bool fitEntries = mode == TaskbarCompactFlyoutMode.QuickLaunch;
        MinWidth = fitEntries ? 180 : 0;
        MaxWidth = fitEntries ? 320 : double.PositiveInfinity;
        SizeToContent = fitEntries ? SizeToContent.WidthAndHeight : SizeToContent.Height;
        Width = width;
        _isHiding = false;
        ApplyMotionEffects();
        var motion = MotionPolicy.ResolveCurrent();
        if (!IsVisible)
        {
            FlyoutMotion.PrepareEntrance(FlyoutContainer, FlyoutScale, motion);
            Show();
        }
        FlyoutContainer.IsHitTestVisible = true;
        if (entering) Activate();
        TaskbarPopupPlacement.PositionFlyout(this, FlyoutContainer, anchor, MaxWidth, _preferredMaxHeight, alignRight: false, _taskbarEdge);
        if (entering) FlyoutMotion.SetOpen(FlyoutContainer, FlyoutScale, motion, true);
    }

    private void QuickLaunchItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: QuickLaunchEntry entry })
        {
            Dismiss();
            QuickLaunchSelected?.Invoke(entry);
        }
    }

    private void OutputDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUpdating && OutputDeviceComboBox.SelectedItem is AudioDeviceOption device)
        {
            Dismiss();
            OutputDeviceSelected?.Invoke(device);
        }
    }

    private void OutputDeviceComboBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (OutputDeviceComboBox.IsDropDownOpen || e.Delta == 0) return;
        OutputDeviceWheelRequested?.Invoke(e.Delta);
        e.Handled = true;
    }

    /// <summary>
    /// 菜单任意位置的滚轮都按设备候选推进；菜单内滚轮因此不会冒泡为播放器手势。
    /// Wheel anywhere in the menu advances the device candidate, so an in-menu wheel never bubbles up to a player gesture.
    /// </summary>
    private void OutputDevicePanel_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || OutputDeviceComboBox.IsDropDownOpen || e.Delta == 0)
            return;

        e.Handled = true;
        if (OutputDeviceComboBox.HasItems)
            OutputDeviceWheelRequested?.Invoke(e.Delta);
    }

    /// <summary>菜单任意位置的滚轮都按 2% 调节当前媒体音量。/ Wheel anywhere in the menu adjusts the current media volume by 2%.</summary>
    private void VolumePanel_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled)
            return;

        e.Handled = true;
        if (VolumeSlider.IsEnabled)
            VolumeWheelRequested?.Invoke(e.Delta);
    }

    private void VolumeSlider_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        VolumeWheelRequested?.Invoke(e.Delta);
        e.Handled = true;
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdating || !IsShowing(TaskbarCompactFlyoutMode.Volume) || !VolumeSlider.IsEnabled) return;
        var value = Math.Clamp((int)Math.Round(e.NewValue), 0, 100);
        SetVolumePreview(value);
        VolumeValueRequested?.Invoke(value);
    }

    private void OutputDeviceComboBox_DropDownOpened(object? sender, EventArgs e) => _isOutputDropDownOpen = true;
    private void OutputDeviceComboBox_DropDownClosed(object? sender, EventArgs e) => _isOutputDropDownOpen = false;

    private void Window_OnDeactivated(object? sender, EventArgs e)
    {
        long press = _mouseInput?.ActiveLeftButtonPressId ?? 0;
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible || _isHiding || _isOutputDropDownOpen || OutputDeviceComboBox.IsDropDownOpen || IsActive) return;
            _dismissalPress = press;
            BeginHideAnimation();
        }, DispatcherPriority.ContextIdle);
    }

    private void Window_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        if (OutputDeviceComboBox.IsDropDownOpen)
            OutputDeviceComboBox.IsDropDownOpen = false;
        else
            Dismiss();
        e.Handled = true;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose && Application.Current?.Dispatcher.HasShutdownStarted != true)
        {
            e.Cancel = true;
            Dismiss();
        }
        base.OnClosing(e);
    }

    private void BeginHideAnimation()
    {
        if (_isHiding || !IsVisible) return;
        _isHiding = true;
        _presentationVersion++;
        if (VolumeSlider.IsMouseCaptureWithin) Mouse.Capture(null);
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
        FlyoutShadow.Visibility = useDecorative ? Visibility.Visible : Visibility.Collapsed;
        if (useDecorative)
            FlyoutShadow.SetResourceReference(Border.EffectProperty, "AfFlyoutShadowEffect");
        else
            FlyoutShadow.Effect = null;
    }

    /// <summary>永久关闭窗口并解除回调。 / Permanently closes the window and releases callbacks.</summary>
    public void Dispose()
    {
        if (_allowClose) return;
        _allowClose = true;
        _isHiding = false;
        _isOutputDropDownOpen = false;
        QuickLaunchSelected = null;
        OutputDeviceSelected = null;
        OutputDeviceWheelRequested = null;
        VolumeWheelRequested = null;
        VolumeValueRequested = null;
        OutputDeviceComboBox.IsDropDownOpen = false;
        QuickLaunchList.ItemsSource = null;
        OutputDeviceComboBox.ItemsSource = null;
        FlyoutShadow.Effect = null;
        Resources.Clear();
        Content = null;
        Close();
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

/// <summary>任务栏紧凑菜单当前内容。 / Current content shown by the taskbar compact menu.</summary>
public enum TaskbarCompactFlyoutMode
{
    QuickLaunch,
    OutputDevice,
    Volume
}
