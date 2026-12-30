using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Reflection;
using AFMediaBar.Classes.Settings;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using WpfMenuItem = System.Windows.Controls.MenuItem;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 为普通 Fluent 窗口应用所选材质，并在 DWM 生命周期变化时恢复 WPF 分层菜单。
/// Applies the selected backdrop to Fluent windows and restores layered WPF menus
/// after DWM lifecycle changes.
/// </summary>
public sealed class WindowAppearanceService : IDisposable
{
    private const int WmSettingChange = 0x001A;
    private const int WmThemeChanged = 0x031A;
    private const int WmDwmCompositionChanged = 0x031E;
    private const int WmDwmColorizationColorChanged = 0x0320;
    private const int WmDpiChanged = 0x02E0;
    private const int WmDpiChangedAfterParent = 0x02E3;
    private readonly NativeWindowBackdropAdapter _nativeBackdropAdapter;
    private readonly AppIconService _appIconService;
    private readonly PowerStateMonitor? _power;
    private Windows.UI.ViewManagement.UISettings? _effects;
    private readonly HashSet<FluentWindow> _windows = [];
    private readonly HashSet<FluentWindow> _nonActivatingTransientWindows = [];
    private readonly HashSet<FluentWindow> _customRoundedWindows = [];
    private readonly Dictionary<FluentWindow, HwndSource> _windowSources = [];
    private readonly HashSet<ContextMenu> _menus = [];
    private readonly Dictionary<ContextMenu, Window> _menuOwners = [];
    private bool _applyQueued;
    private bool _disposed;

    /// <summary>
    /// 系统强调色变化时触发，由组合根转交主题协调器重新解析并发布强调色调色板。
    /// Raised when the system accent color changes; the composition root forwards it so the theme coordinator re-resolves and
    /// publishes the accent palette.
    /// </summary>
    public event Action? SystemColorizationChanged;

    /// <summary>
    /// 创建窗口外观协调服务并订阅外观与主题变化。
    /// Creates the window appearance coordinator and subscribes to appearance and theme changes.
    /// </summary>
    public WindowAppearanceService(NativeWindowBackdropAdapter nativeBackdropAdapter, AppIconService appIconService,
        PowerStateMonitor? power = null)
    {
        _nativeBackdropAdapter = nativeBackdropAdapter;
        _appIconService = appIconService;
        _power = power;
        // Battery Saver can toggle without changing the performance tier.
        if (_power != null) _power.PowerProfileChanged += OnPowerProfileChanged;
        SettingsManager.AppearanceSettingsChanged += OnAppearanceSettingsChanged;
        ApplicationThemeManager.Changed += OnApplicationThemeChanged;
        HardwarePerformanceTierPolicy.TierChanged += OnPerformanceTierChanged;

        // 图标也一样：主题变了就得换一套，否则深色主题上会留着深色图形。
        // The icon follows as well: a theme change has to swap the artwork, or the dark theme keeps dark artwork on a dark surface.
        _appIconService.IconChanged += OnApplicationIconChanged;
    }

    /// <summary>
    /// 注册一个需要统一应用材质和主题属性的 Fluent 窗口。
    /// Registers a Fluent window for unified backdrop and theme-attribute application.
    /// </summary>
    /// <param name="window">要注册的窗口。/ Window to register.</param>
    public void Attach(FluentWindow window)
    {
        if (_disposed || !_windows.Add(window))
        {
            return;
        }

        window.SourceInitialized += OnWindowSourceInitialized;
        window.Loaded += OnWindowLoaded;
        window.IsVisibleChanged += OnWindowIsVisibleChanged;
        window.Closed += OnWindowClosed;

        // 图标不需要窗口句柄，因此注册时就写上去：任务栏按钮与 Alt+Tab 在窗口第一次显示前就已经取过它。
        // The icon needs no window handle, so it is written at registration: the taskbar button and Alt+Tab have already read it
        // before the window is first shown.
        _appIconService.ApplyTo(window);

        if (new WindowInteropHelper(window).Handle != nint.Zero)
        {
            RegisterWindowSource(window);
        }
    }

    internal void AttachNonActivatingTransient(FluentWindow window)
    {
        if (_disposed)
            return;

        _nonActivatingTransientWindows.Add(window);
        Attach(window);
    }

    /// <summary>Custom card outlines must clip the backdrop as well as WPF content.</summary>
    internal void AttachCustomRoundedSurface(FluentWindow window)
    {
        if (_disposed) return;
        _customRoundedWindows.Add(window);
        Attach(window);
    }

    /// <summary>
    /// 注册一个由指定宿主窗口拥有的 ContextMenu，并管理其 Popup 外观。
    /// Registers a ContextMenu owned by the specified window and manages its Popup appearance.
    /// </summary>
    /// <param name="menu">要注册的菜单。/ Menu to register.</param>
    /// <param name="owner">菜单宿主窗口。/ Menu owner window.</param>
    public void Attach(ContextMenu menu, Window owner)
    {
        if (_disposed || !_menus.Add(menu))
        {
            return;
        }

        _menuOwners[menu] = owner;
        menu.Opened += OnMenuOpened;
        owner.Closed += OnMenuOwnerClosed;
    }

    private void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is FluentWindow window)
        {
            RegisterWindowSource(window);
            ApplyWindow(window);
        }
    }

    private void RegisterWindowSource(FluentWindow window)
    {
        if (_windowSources.ContainsKey(window) || PresentationSource.FromVisual(window) is not HwndSource source)
        {
            return;
        }

        source.AddHook(WindowProc);
        _windowSources.Add(window, source);
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FluentWindow window)
        {
            ApplyWindow(window);
        }
    }

    private void OnWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FluentWindow window && e.NewValue is true)
        {
            window.Dispatcher.BeginInvoke(() =>
            {
                if (!_disposed && _windows.Contains(window) && window.IsVisible) ApplyWindow(window);
            }, DispatcherPriority.Loaded);
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not FluentWindow window)
        {
            return;
        }

        window.SourceInitialized -= OnWindowSourceInitialized;
        window.Loaded -= OnWindowLoaded;
        window.IsVisibleChanged -= OnWindowIsVisibleChanged;
        window.Closed -= OnWindowClosed;
        _windows.Remove(window);
        _nonActivatingTransientWindows.Remove(window);
        _customRoundedWindows.Remove(window);
        if (_windowSources.Remove(window, out var source))
        {
            source.RemoveHook(WindowProc);
        }
        ReleaseClosedWindowThemeSubscription(window);
    }

    // WPF-UI 4.2.0 subscribes an anonymous instance delegate from FluentWindow's constructor
    // to ApplicationThemeManager.Changed without a matching Closed unsubscription. A heap
    // gcroot confirmed that this retained every closed player. Keep this compatibility fix
    // narrow: release only that base class's delegate for this already-closed window.
    // https://github.com/lepoco/wpfui/blob/4.2.0/src/Wpf.Ui/Controls/FluentWindow/FluentWindow.cs#L81
    private static void ReleaseClosedWindowThemeSubscription(FluentWindow window)
    {
        var field = typeof(ApplicationThemeManager).GetField(nameof(ApplicationThemeManager.Changed),
            BindingFlags.Static | BindingFlags.NonPublic);
        if (field?.GetValue(null) is not MulticastDelegate subscriptions) return;
        foreach (var subscription in subscriptions.GetInvocationList())
            if (ReferenceEquals(subscription.Target, window) && subscription.Method.DeclaringType == typeof(FluentWindow)
                && subscription is ThemeChangedEvent themeHandler)
                ApplicationThemeManager.Changed -= themeHandler;
    }

    private void OnMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu)
        {
            WireSubmenuHandlers(menu);
            menu.Dispatcher.BeginInvoke(() =>
            {
                ApplyOpenMenuTree(menu);
                ScheduleMenuZOrderReassert(menu);
            }, DispatcherPriority.Loaded);
        }
    }

    private void OnSubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfMenuItem item)
        {
            return;
        }

        PrepareSubmenuVisual(item);
        item.Dispatcher.BeginInvoke(() =>
        {
            ApplyOpenMenuTree(item);
            ScheduleMenuZOrderReassert(item);
        }, DispatcherPriority.Loaded);
    }

    private void OnMenuOwnerClosed(object? sender, EventArgs e)
    {
        if (sender is not Window owner)
        {
            return;
        }

        foreach (var menu in _menuOwners.Where(pair => ReferenceEquals(pair.Value, owner)).Select(pair => pair.Key).ToArray())
        {
            UnwireSubmenuHandlers(menu);
            menu.Opened -= OnMenuOpened;
            _menuOwners.Remove(menu);
            _menus.Remove(menu);
        }

        owner.Closed -= OnMenuOwnerClosed;
    }

    private nint WindowProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message is WmSettingChange or WmThemeChanged or WmDwmCompositionChanged or
            WmDwmColorizationColorChanged or WmDpiChanged or WmDpiChangedAfterParent)
        {
            if (message == WmDwmColorizationColorChanged)
                SystemColorizationChanged?.Invoke();

            QueueApplyAll();
        }

        return nint.Zero;
    }

    private void OnAppearanceSettingsChanged(object? sender, AppearanceSettingsChangedEventArgs e) => QueueApplyAll();

    private void OnApplicationThemeChanged(ApplicationTheme theme, System.Windows.Media.Color accent) => QueueApplyAll();

    private void OnPerformanceTierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e) => QueueApplyAll();

    private void OnPowerProfileChanged(object? sender, EventArgs e) => QueueApplyAll();

    private void OnApplicationIconChanged() => QueueApplyAll();

    private void QueueApplyAll()
    {
        if (_disposed || _applyQueued || Application.Current?.Dispatcher is not { } dispatcher)
        {
            return;
        }

        _applyQueued = true;
        dispatcher.BeginInvoke(() =>
        {
            _applyQueued = false;
            ApplyAll();
        }, DispatcherPriority.ContextIdle);
    }

    private void ApplyAll()
    {
        foreach (var window in _windows.ToArray())
        {
            ApplyWindow(window);
        }

        foreach (var menu in _menus.Where(menu => menu.IsOpen).ToArray())
        {
            ApplyOpenMenuTree(menu);
        }
    }

    /// <summary>Keep a custom alpha window free of native rectangular material and frame.</summary>
    public void ApplyPerPixelSurface(Window window)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource { CompositionTarget: { } target } source ||
            source.Handle == nint.Zero) return;
        _nativeBackdropAdapter.ApplyPerPixelSurface(source.Handle,
            ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark);
        target.BackgroundColor = Colors.Transparent;
        window.Background = Brushes.Transparent;
        ClearPerPixelWindowBorder(window);
    }

    /// <summary>
    /// Clears any Win10 default window border that WPF-UI's ClientAreaBorder may inject onto layered transparent windows.
    /// </summary>
    internal static void ClearPerPixelWindowBorder(Window window)
    {
        window.SetCurrentValue(Control.BorderThicknessProperty, new Thickness(0));
        window.SetCurrentValue(Control.BorderBrushProperty, Brushes.Transparent);
    }

    private bool TransparencyEnabled()
    {
        try
        {
            return (_effects ??= new Windows.UI.ViewManagement.UISettings()).AdvancedEffectsEnabled;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or
            UnauthorizedAccessException or TypeLoadException or PlatformNotSupportedException)
        {
            // The native call below still decides whether the material is available.
            return true;
        }
    }

    private void ApplyWindow(FluentWindow window)
    {
        // 图标先于句柄判断：没有句柄的窗口也可能已经显示过（任务栏按钮已存在），主题变化时它同样要换图。
        // The icon comes before the handle check: a window without a handle may already have been shown (its taskbar button exists)
        // and still has to swap artwork on a theme change.
        _appIconService.ApplyTo(window);

        if (PresentationSource.FromVisual(window) is not HwndSource { IsDisposed: false, CompositionTarget: not null } source || source.Handle == nint.Zero)
        {
            return;
        }

        var dark = ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark;
        if (_customRoundedWindows.Contains(window) && window.AllowsTransparency)
        {
            // Accent/DWM material can paint a rectangular backing even outside
            // an explicitly excluded HWND region. The capsule-style card owns
            // its alpha surface instead, so its corners are truly transparent.
            ApplyPerPixelSurface(window);
            return;
        }
        var appearance = SettingsManager.Current.Appearance.Normalize();
        var host = window as ISettingsBackdropHost;
        // Keep the configured player backdrop intact when settings opt out.
        var requested = host != null && !appearance.SettingsGlassEnabled
            ? ApplicationBackdropMode.FluentSolid : appearance.BackdropMode;
        bool allowEffects = MotionPolicy.ResolveCurrent().UseDecorativeEffects &&
            HardwarePerformanceTierPolicy.CurrentBudget.AllowTranslucentBackdrop;
        var backdrop = WindowBackdropPolicy.ResolveSettings(
            requested, Environment.OSVersion.Version.Build, SystemParameters.HighContrast,
            host != null && (_power?.IsBatterySaverActive ?? HardwarePerformanceTierPolicy.CurrentPowerProfile.IsBatterySaverActive),
            SystemParameters.ClientAreaAnimation, allowEffects,
            host == null || !allowEffects || requested == ApplicationBackdropMode.FluentSolid || TransparencyEnabled());
        var mode = backdrop.Mode;
        if (mode != ApplicationBackdropMode.FluentSolid)
        {
            window.Background = Brushes.Transparent;
            if (source is { IsDisposed: false, CompositionTarget: { } liveTarget }) liveTarget.BackgroundColor = Colors.Transparent;
            var tint = WindowBackdropPolicy.ResolveLegacyTint(dark, appearance.ResolveBackdropTintOpacityPercent());
            var applied = _nonActivatingTransientWindows.Contains(window) || _customRoundedWindows.Contains(window)
                ? _nativeBackdropAdapter.ApplyClippedBackdrop(source.Handle, mode, tint)
                : _nativeBackdropAdapter.ApplyBackdrop(source.Handle, mode, tint);

            // Acrylic 走的是未公开的 Accent 路径（Windows 10 上唯一的半透明途径），调用可能在个别系统上失败；
            // 那种情况下绝不能把窗口留在透明状态——退回纯色表面，用户看到的是纯色而不是"窗口不见了"。
            // Acrylic goes through the undocumented Accent path, the only translucent route on Windows 10, and that call can fail on
            // some systems. A window must never be left transparent then: fall back to the solid surface, so the user sees a solid
            // window instead of a window that is not there.
            if (applied)
            {
                host?.SetBackdrop(backdrop);
                _nativeBackdropAdapter.SetNonClientColors(source.Handle, transparent: true);
                _nativeBackdropAdapter.SetThemeAttributes(source.Handle, dark);
                if (_customRoundedWindows.Contains(window))
                    _nativeBackdropAdapter.SetCornerPreference(source.Handle, round: false);
                return;
            }

            backdrop = SettingsBackdrop.Solid("Appearance.Backdrop.Unavailable");
        }

        host?.SetBackdrop(backdrop);
        _nativeBackdropAdapter.ResetBackdrop(source.Handle);
        _nativeBackdropAdapter.SetFrame(source.Handle, extended: false);
        _nativeBackdropAdapter.SetNonClientColors(source.Handle, transparent: false);
        if (source is { IsDisposed: false, CompositionTarget: { } target }) target.BackgroundColor = Colors.Transparent;
        window.SetResourceReference(Control.BackgroundProperty, "ApplicationBackgroundBrush");
        _nativeBackdropAdapter.SetThemeAttributes(source.Handle, dark);
        if (_customRoundedWindows.Contains(window))
            _nativeBackdropAdapter.SetCornerPreference(source.Handle, round: false);
    }

    private void ScheduleMenuZOrderReassert(ItemsControl root)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Input, root.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        EventHandler? tick = null;
        tick = (_, _) =>
        {
            timer.Stop();
            timer.Tick -= tick;
            ApplyOpenMenuTree(root, promoteOnly: true);
        };
        timer.Tick += tick;
        timer.Start();
    }

    private void ApplyOpenMenuTree(ItemsControl root, bool promoteOnly = false)
    {
        Visual? surface = root switch
        {
            ContextMenu { IsOpen: true } menu => menu,
            WpfMenuItem { IsSubmenuOpen: true } item => item.Template?.FindName("SubmenuBorder", item) as Visual,
            _ => null
        };
        if (surface is null || PresentationSource.FromVisual(surface) is not HwndSource source || source.Handle == nint.Zero)
            return;

        if (promoteOnly)
            _nativeBackdropAdapter.PromotePopup(source.Handle);
        else
            ApplyPopup(source);

        // Separate topmost HWNDs overlap at the submenu seam. Raise children last.
        foreach (var child in root.Items.OfType<WpfMenuItem>().Where(item => item.IsSubmenuOpen))
            ApplyOpenMenuTree(child, promoteOnly);
    }

    private void ApplyPopup(HwndSource source)
    {
        var dark = ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark;
        // The WPF glass brush paints the full menu surface so blank rows can
        // still receive clicks on the layered popup HWND.
        if (source is not { IsDisposed: false, CompositionTarget: { } target }) return;
        target.BackgroundColor = Colors.Transparent;
        _nativeBackdropAdapter.ApplyPerPixelSurface(source.Handle, dark);
        _nativeBackdropAdapter.PromotePopup(source.Handle);
    }

    private static void PrepareSubmenuVisual(WpfMenuItem item)
    {
        if (item.Template.FindName("SubmenuBorder", item) is Border border)
        {
            border.Margin = new Thickness(0);
            border.Effect = null;
            border.CornerRadius = new CornerRadius(12);
            border.SetResourceReference(Border.BackgroundProperty, PopupAppearancePolicy.BackgroundResourceKey);
            border.SetResourceReference(Border.BorderBrushProperty, "AfSettingsPopupRimBrush");
        }

        if (item.Template.FindName("Popup", item) is Popup popup)
        {
            popup.VerticalOffset = -4;
        }
    }

    private void WireSubmenuHandlers(ItemsControl parent)
    {
        foreach (var item in parent.Items.OfType<WpfMenuItem>())
        {
            item.SubmenuOpened -= OnSubmenuOpened;
            item.SubmenuOpened += OnSubmenuOpened;
            WireSubmenuHandlers(item);
        }
    }

    private void UnwireSubmenuHandlers(ItemsControl parent)
    {
        foreach (var item in parent.Items.OfType<WpfMenuItem>())
        {
            item.SubmenuOpened -= OnSubmenuOpened;
            UnwireSubmenuHandlers(item);
        }
    }

    /// <summary>
    /// 取消事件订阅并释放已注册窗口和菜单的外观钩子。
    /// Unsubscribes events and releases appearance hooks for registered windows and menus.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_power != null) _power.PowerProfileChanged -= OnPowerProfileChanged;
        SettingsManager.AppearanceSettingsChanged -= OnAppearanceSettingsChanged;
        ApplicationThemeManager.Changed -= OnApplicationThemeChanged;
        HardwarePerformanceTierPolicy.TierChanged -= OnPerformanceTierChanged;
        _appIconService.IconChanged -= OnApplicationIconChanged;

        foreach (var window in _windows.ToArray())
        {
            OnWindowClosed(window, EventArgs.Empty);
        }

        foreach (var pair in _menuOwners.ToArray())
        {
            UnwireSubmenuHandlers(pair.Key);
            pair.Key.Opened -= OnMenuOpened;
            pair.Value.Closed -= OnMenuOwnerClosed;
        }

        _menus.Clear();
        _menuOwners.Clear();
        _nonActivatingTransientWindows.Clear();
        _customRoundedWindows.Clear();
    }

}
