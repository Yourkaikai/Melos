using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace AFMediaBar.Views.Windows;

/// <summary>
/// 承载本地专注歌词舞台窗口，跟随活动媒体会话并支持无白边全屏/窗口化无缝切换与多屏迁移。
/// Hosts the local focus lyrics stage window, follows the active media session, and supports seamless chromeless fullscreen/windowed transitions and multi-monitor switching.
/// </summary>
public sealed class FocusLyricsWindow : Window
{
    private const string HostName = "focus.melos.example";
    private const string PageUrl = "https://" + HostName + "/focus.html";
    private const string WebView2DownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/#download-section";
    // Focus mode only serves local virtual-host assets and cancels all external navigations,
    // so disable Chromium component downloads and background network traffic.
    private const string BrowserArguments = "--disable-component-update --disable-background-networking";
    private const uint SwpFrameChanged = 0x0020;
    private const int WmSettingChange = 0x001A;
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmThemeChanged = 0x031A;
    private const int WmDwmCompositionChanged = 0x031E;
    private const int HtCaption = 2;
    private const int SmSwapButton = 23;
    private const int SmCxSizeFrame = 32;
    private const int SmCySizeFrame = 33;
    private const int SmCxPaddedBorder = 92;
    private const int VkLButton = 0x01;
    private const int VkRButton = 0x02;
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmUseImmersiveDarkModeLegacy = 19;
    private const int DwmCloaked = 14;
    private const int DwmWindowCornerPreference = 33;
    private const int DwmBorderColor = 34;
    private const int DwmCaptionColor = 35;
    private const int DwmCornerDoNotRound = 1;
    private const int DwmCornerRound = 2;
    private const int DwmColorNone = unchecked((int)0xFFFFFFFE);
    // Subtle dark charcoal hairline (#1E2024 in BGR) for windowed mode so Windows never paints a bright edge.
    private const int WindowedBorderColorBgr = 0x0024201E;
    private const uint GwHwndPrev = 3;
    private const int MaxZOrderWalkSteps = 1024;
    internal const double PlayingPositionSyncThresholdSeconds = 0.10;
    internal static readonly TimeSpan StateAckRetryInterval = TimeSpan.FromMilliseconds(350);
    internal const int MaxStateAckRetries = 5;
    private static readonly TimeSpan OcclusionPollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly SolidColorBrush StageBackdropBrush = CreateStageBackdropBrush();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static FocusLyricsWindow? _current;

    /// <summary>当前是否已有专注歌词窗口打开。/ Whether a Focus lyrics window is currently open.</summary>
    public static bool IsOpen => _current is { _closed: false };

    /// <summary>当前专注歌词页是否已完成前端首帧就绪。/ Whether the active Focus lyrics page has reported ready.</summary>
    internal static bool IsReadyForReveal => _current is { _closed: false, IsPageReady: true };

    /// <summary>专注页完成初始化并就绪时触发，供跨屏过渡幕布精确衔接淡出。/ Raised when the Focus page reports ready so the flight curtain can cross-fade cleanly.</summary>
    internal static event Action? StageReady;
    internal static event Action? PresentationChanged;

    // Yield only while a visible fullscreen stage occupies the same monitor.
    internal static void FollowPresentation(Window window)
    {
        bool lowered = false;
        void Sync()
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (!window.IsVisible || hwnd == IntPtr.Zero) return;
            var focus = FullscreenOn(MonitorUtil.GetMonitor(hwnd));
            if (focus == IntPtr.Zero)
            {
                if (lowered) window.Topmost = true;
                lowered = false;
                return;
            }
            if (window.Topmost)
            {
                lowered = true;
                window.Topmost = false;
            }
            NativeMethods.SetWindowPosAfter(hwnd, focus, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
        void Moved(object? sender, EventArgs args) => Sync();
        void Visible(object sender, DependencyPropertyChangedEventArgs args)
        {
            PresentationChanged -= Sync;
            if (window.IsVisible)
            {
                PresentationChanged += Sync;
                Sync();
            }
        }
        window.IsVisibleChanged += Visible;
        window.LocationChanged += Moved;
        window.Closed += (_, _) =>
        {
            PresentationChanged -= Sync;
            window.IsVisibleChanged -= Visible;
            window.LocationChanged -= Moved;
        };
    }

    internal static bool Covers(Rect area) =>
        _current is { IsVisible: true } current && new WindowInteropHelper(current).Handle is var hwnd &&
        hwnd != IntPtr.Zero && MonitorUtil.GetMonitor(hwnd) is var monitor &&
        monitor.monitorArea == area && FullscreenOn(monitor) != IntPtr.Zero;

    internal static IntPtr FullscreenOn(MonitorUtil.MonitorInfo screen) =>
        _current is { _closed: false, _fullScreen: true, IsVisible: true, WindowState: not WindowState.Minimized } current &&
        !current.ShouldSuspendBrowser && current.IsOnSameMonitor(screen) ? new WindowInteropHelper(current).Handle : IntPtr.Zero;

    /// <summary>
    /// 若专注歌词窗口已打开，直接激活（并在指定了不同目标屏时平滑切换显示器）而不再重复触发飞屏。
    /// If Focus lyrics is already open, activates it (and moves it if an explicit different monitor was requested) without re-running a flight animation.
    /// </summary>
    public static bool TryActivateExisting(MonitorUtil.MonitorInfo? targetMonitor = null, bool enterFullscreen = false)
    {
        if (_current is not { _closed: false } existing)
            return false;

        existing._pruneCoordinator?.RecoverMissedDisplayOn();
        existing.RefreshMonitorCount();
        if (targetMonitor is { monitorArea: { Width: > 0, Height: > 0 } } explicitTarget &&
            !existing.IsOnSameMonitor(explicitTarget))
        {
            existing.MoveToMonitor(explicitTarget);
        }
        else if (existing.WindowState == WindowState.Minimized)
        {
            existing.WindowState = WindowState.Normal;
        }

        if (enterFullscreen && !existing._fullScreen) existing.ToggleFullScreen();
        existing.Activate();
        if (existing._occluded || existing._core is { IsSuspended: true } ||
            (existing.IsPageReady && !existing._browserDisposed && existing._browser.Visibility != Visibility.Visible))
        {
            existing._occluded = false;
            existing.SyncBrowserSuspension();
        }
        else
        {
            existing.PublishState(forceFullState: existing._delivery.ShouldForceFullState);
        }
        if (existing.IsPageReady && !existing._browserDisposed) existing._browser.Focus();
        return true;
    }

    private bool IsOnSameMonitor(MonitorUtil.MonitorInfo target)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return false;
        var current = MonitorUtil.GetMonitor(hwnd).monitorArea;
        return Math.Abs(current.Left - target.monitorArea.Left) < 4 &&
               Math.Abs(current.Top - target.monitorArea.Top) < 4 &&
               Math.Abs(current.Width - target.monitorArea.Width) < 4 &&
               Math.Abs(current.Height - target.monitorArea.Height) < 4;
    }

    private readonly MediaSessionService _media;
    private readonly AudioMonitorService _audio = AudioMonitorService.CreatePlayerOnly(
        App.Services.GetRequiredService<ApplicationVolumeService>());
    private readonly FocusMusicMeter _focusMeter = new();
    private readonly MemoryPruneCoordinator? _pruneCoordinator;
    private WebView2 _browser;
    private DirectoryInfo? _temporaryProfile;
    private bool _gpuReloaded;
    private bool _gpuReloadPending;
    private readonly DispatcherTimer _occlusionTimer;
    private readonly DispatcherTimer _stateAckRetryTimer;
    private readonly FocusStateDeliveryCoordinator _delivery = new(MaxStateAckRetries);
    private HwndSource? _hwndSource;
    private CoreWebView2? _core;
    private FocusState? _lastState;
    private FocusPresentationPayload? _cachedPresentation;
    private LyricDocument? _lastDocument;
    private AlbumSleeve? _sleeve;
    private bool _sleeveChanged;
    private Color? _sentSleeveTint;
    private PlaybackIdentity _displayedTrack;
    private double _displayedDuration;
    private long _trackId;
    private long _lastSentAt;
    private long _lastFullSentAt;
    private int _immersiveDarkModeAttribute = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18985)
        ? DwmUseImmersiveDarkMode
        : DwmUseImmersiveDarkModeLegacy;
    private bool _fullScreen = true;
    private bool _hasMultipleMonitors;
    private bool _placementQueued;
    private bool _backgroundPruned;
    private bool _occluded;
    private bool _suspendInFlight;
    private bool _browserDisposed;
    private int _suspendVersion;
    private int _seekVersion;
    private volatile bool _closed;
    private uint _previousExecutionState;
    private bool _wakeRequestFailed;
    private bool _wakeReleaseFailureLogged;
    private const uint ExecutionContinuous = 0x80000000;
    private const uint ExecutionSystemRequired = 0x1;
    private const uint ExecutionDisplayRequired = 0x2;


    private bool IsPageReady => _delivery.IsPageReady;
    private bool ShouldSuspendBrowser => WindowState == WindowState.Minimized || _backgroundPruned || _occluded;

    private static SolidColorBrush CreateStageBackdropBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0x0B, 0x0C, 0x10));
        brush.Freeze();
        return brush;
    }

    internal static string BrowserDataFolder => Path.Combine(
        SettingsPersistenceService.ResolveDefaultDataDirectory(), "FocusWebView2");

    private FocusLyricsWindow(MediaSessionService media)
    {
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(this, TextHintingMode.Animated);
        _media = media;
        _pruneCoordinator = MemoryPruneCoordinator.Current;
        _pruneCoordinator?.RecoverMissedDisplayOn();
        RefreshMonitorCount();
        SetResourceReference(TitleProperty, "Loc.Panel.Utility.FocusLyrics");
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = StageBackdropBrush;
        Width = 960;
        Height = 600;
        MinWidth = 420;
        MinHeight = 280;
        _browser = CreateBrowser(BrowserDataFolder);
        Content = _browser;
        _occlusionTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = OcclusionPollInterval
        };
        _occlusionTimer.Tick += OnOcclusionPollTick;
        _stateAckRetryTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = StateAckRetryInterval
        };
        _stateAckRetryTimer.Tick += OnStateAckRetryTick;
        _media.SnapshotChanged += OnSnapshotChanged;
        if (_pruneCoordinator is not null)
        {
            _backgroundPruned = _pruneCoordinator.CurrentLevel >= MemoryPruneLevel.DisplayOff;
            _pruneCoordinator.LevelChanged += OnPruneLevelChanged;
        }
        Loaded += InitializePage;
        IsVisibleChanged += (_, _) => SyncScreenWake();
        Activated += OnWindowActivated;
        Deactivated += OnWindowDeactivated;
        DpiChanged += (_, _) =>
        {
            QueueFullScreenPlacement();
            UpdateMaximizedContentInset();
        };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        Wpf.Ui.Appearance.ApplicationThemeManager.Changed += OnThemeChanged;
        HardwarePerformanceTierPolicy.TierChanged += OnPerformanceTierChanged;
        SettingsManager.SettingsChanged += OnSettingsChanged;
        SettingsManager.AppearanceSettingsChanged += OnAppearanceSettingsChanged;
        Translations.LanguageChanged += OnLanguageChanged;
    }

    private void OnPerformanceTierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e)
    {
        if (_closed) return;
        if (Dispatcher.CheckAccess()) PublishState();
        else Dispatcher.InvokeAsync(PublishState, DispatcherPriority.Background);
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (_closed) return;
        if (e.PropertyName is not null and not nameof(AppSettings.FullPanelPresentation) and
            not nameof(AppSettings.Appearance) and not nameof(AppSettings.Interaction))
            return;
        if (Dispatcher.CheckAccess())
        {
            _cachedPresentation = null;
            PublishState();
        }
        else
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (_closed) return;
                _cachedPresentation = null;
                PublishState();
            }, DispatcherPriority.Background);
        }
    }

    private void OnAppearanceSettingsChanged(object? sender, AppearanceSettingsChangedEventArgs e)
    {
        if (_closed) return;
        if (Dispatcher.CheckAccess())
        {
            _cachedPresentation = null;
            PublishState();
        }
        else
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (_closed) return;
                _cachedPresentation = null;
                PublishState();
            }, DispatcherPriority.Background);
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_closed) return;
        if (Dispatcher.CheckAccess())
        {
            _cachedPresentation = null;
            _sleeveChanged = true;
            PublishState();
        }
        else
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (_closed) return;
                _cachedPresentation = null;
                _sleeveChanged = true;
                PublishState();
            }, DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// 打开或激活专注歌词窗口，可选指定目标显示器；未指定时按默认规则选择副屏或当前活动显示器。
    /// Opens or activates the focus lyrics window, optionally targeting a specific display; falls back to the startup monitor policy when omitted.
    /// </summary>
    /// <param name="media">当前媒体会话服务。/ Active media session service.</param>
    /// <param name="targetMonitor">可选目标显示器信息。/ Optional destination monitor.</param>
    public static void Open(MediaSessionService media, MonitorUtil.MonitorInfo? targetMonitor = null)
    {
        if (targetMonitor is { } target) targetMonitor = ResolveLiveTarget(target, MonitorUtil.GetMonitors());
        if (_current is { } existing)
        {
            existing._pruneCoordinator?.RecoverMissedDisplayOn();
            existing.RefreshMonitorCount();
            if (targetMonitor is { monitorArea: { Width: > 0, Height: > 0 } } explicitTarget)
            {
                existing.MoveToMonitor(explicitTarget);
            }
            else if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }
            existing.Activate();
            if (existing._occluded || existing._core is { IsSuspended: true } ||
                (existing.IsPageReady && !existing._browserDisposed && existing._browser.Visibility != Visibility.Visible))
            {
                existing._occluded = false;
                existing.SyncBrowserSuspension();
            }
            else
            {
                existing.PublishState(forceFullState: existing._delivery.ShouldForceFullState);
            }
            if (existing.IsPageReady && !existing._browserDisposed) existing._browser.Focus();
            return;
        }

        var monitor = targetMonitor is { monitorArea: { Width: > 0, Height: > 0 } } requested
            ? requested
            : SelectStartupMonitor();
        var window = new FocusLyricsWindow(media);
        _current = window;
        try
        {
            new WindowInteropHelper(window).EnsureHandle();
            window.PlaceOnMonitor(monitor);
            window.Show();
            window.PlaceOnMonitor(monitor);
            window.Activate();
        }
        catch
        {
            try { window.Close(); }
            finally { window.ReleaseWindow(); }
            throw;
        }
    }

    internal static MonitorUtil.MonitorInfo? ResolveLiveTarget(MonitorUtil.MonitorInfo requested,
        IReadOnlyList<MonitorUtil.MonitorInfo> displays)
    {
        foreach (var display in displays)
        {
            if (display.monitorArea.Width <= 0 || display.monitorArea.Height <= 0) continue;
            if (!string.IsNullOrEmpty(requested.deviceId)
                ? string.Equals(requested.deviceId, display.deviceId, StringComparison.OrdinalIgnoreCase)
                : requested.monitorArea == display.monitorArea) return display;
        }
        return null;
    }

    /// <summary>
    /// 关闭当前已打开的专注歌词窗口（若存在）。
    /// Closes the currently open focus lyrics window if one exists.
    /// </summary>
    public static void CloseCurrent() => _current?.Close();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (_closed) return;
        if (_hwndSource is null && PresentationSource.FromVisual(this) is HwndSource source)
        {
            _hwndSource = source;
            _hwndSource.AddHook(WndProc);
        }
        ApplyWindowChromeForMode();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!_closed && msg is WmDwmCompositionChanged or WmThemeChanged or WmSettingChange)
            ApplyDwmAttributes();
        return IntPtr.Zero;
    }

    private void RefreshMonitorCount() =>
        _hasMultipleMonitors = MonitorUtil.GetMonitors().Count > 1;

    private void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) RefreshAppearance();
    }

    private void OnThemeChanged(Wpf.Ui.Appearance.ApplicationTheme theme, Color accent) => RefreshAppearance();

    private void RefreshAppearance() => Dispatcher.BeginInvoke(new Action(() =>
    {
        if (_closed) return;
        _sleeve = null;
        _sleeveChanged = true;
        PublishState(forceFullState: true);
    }));

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (_closed) return;
            RefreshMonitorCount();
            QueueFullScreenPlacement();
            UpdateMaximizedContentInset();
            PublishState();
        });

    private void QueueFullScreenPlacement()
    {
        if (_closed || !_fullScreen || _placementQueued) return;
        _placementQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _placementQueued = false;
            if (_closed || !_fullScreen || WindowState == WindowState.Minimized) return;
            PlaceOnMonitor(MonitorUtil.GetMonitor(new WindowInteropHelper(this).Handle));
        }, DispatcherPriority.ContextIdle);
    }

    private static MonitorUtil.MonitorInfo SelectStartupMonitor()
    {
        var foreground = MonitorUtil.GetMonitor(NativeMethods.GetForegroundWindow());
        if (!foreground.isPrimary && foreground.monitorArea.Width > 0)
            return foreground;
        var secondary = MonitorUtil.GetMonitors().FirstOrDefault(m => !m.isPrimary && m.monitorArea.Width > 0);
        return secondary.monitorArea.Width > 0 ? secondary : foreground;
    }

    private void PlaceOnMonitor(MonitorUtil.MonitorInfo monitor, bool frameChanged = false)
    {
        var area = _fullScreen ? monitor.monitorArea : monitor.workArea;
        if (area.Width <= 0 || area.Height <= 0)
        {
            WindowState = _fullScreen ? WindowState.Maximized : WindowState.Normal;
            return;
        }

        int width = (int)(_fullScreen ? area.Width : area.Width * 0.82);
        int height = (int)(_fullScreen ? area.Height : area.Height * 0.82);
        uint flags = NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | (frameChanged ? SwpFrameChanged : 0);
        NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, 0,
            (int)(area.Left + (area.Width - width) / 2), (int)(area.Top + (area.Height - height) / 2),
            width, height, flags);
        PresentationChanged?.Invoke();
    }

    private void MoveToMonitor(MonitorUtil.MonitorInfo monitor)
    {
        if (_closed || monitor.monitorArea.Width <= 0 || monitor.monitorArea.Height <= 0)
            return;

        bool restoreMaximized = !_fullScreen && WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Minimized || restoreMaximized)
            WindowState = WindowState.Normal;

        // Place twice when crossing mixed-DPI displays so any synchronous WM_DPICHANGED
        // resize is immediately aligned to the destination monitor's exact bounds.
        PlaceOnMonitor(monitor);
        PlaceOnMonitor(monitor);

        if (restoreMaximized)
            WindowState = WindowState.Maximized;

        ApplyDwmAttributes();
        UpdateMaximizedContentInset();
    }

    private void SwitchToNextMonitor()
    {
        if (_closed) return;
        var monitors = MonitorUtil.GetMonitors()
            .Where(m => m.monitorArea.Width > 0 && m.monitorArea.Height > 0)
            .ToList();
        _hasMultipleMonitors = monitors.Count > 1;
        if (monitors.Count <= 1)
        {
            PublishState();
            return;
        }

        var current = MonitorUtil.GetMonitor(new WindowInteropHelper(this).Handle);
        int currentIndex = monitors.FindIndex(m => IsSameMonitor(m, current));
        var next = monitors[(currentIndex + 1) % monitors.Count];
        MoveToMonitor(next);
        PublishState();
    }

    private static bool IsSameMonitor(MonitorUtil.MonitorInfo a, MonitorUtil.MonitorInfo b) =>
        (!string.IsNullOrEmpty(a.deviceId) && string.Equals(a.deviceId, b.deviceId, StringComparison.OrdinalIgnoreCase)) ||
        a.monitorArea == b.monitorArea;

    private static WindowChrome CreateWindowedChrome() => new()
    {
        CaptionHeight = 0,
        CornerRadius = new CornerRadius(0),
        // Bottom 1px glass extension avoids WPF's SetWindowRgn fallback (preserving Win11 DWM rounded corners & shadow)
        // while keeping top=0 so Windows 10 never draws a 1px bright top caption border.
        GlassFrameThickness = new Thickness(0, 0, 0, 1),
        ResizeBorderThickness = new Thickness(6),
        UseAeroCaptionButtons = false,
        NonClientFrameEdges = NonClientFrameEdges.None
    };

    private void ApplyWindowChromeForMode()
    {
        if (_closed) return;

        if (_fullScreen)
        {
            ClearValue(WindowChrome.WindowChromeProperty);
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
        }
        else
        {
            // Apply dark DWM attributes and chromeless WindowChrome before switching WindowStyle so
            // Windows never flashes a white standard title bar during the frame transition.
            ApplyDwmAttributes();
            WindowChrome.SetWindowChrome(this, CreateWindowedChrome());
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
        }

        ApplyDwmAttributes();
        UpdateMaximizedContentInset();
    }

    private void ApplyDwmAttributes()
    {
        if (_closed) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        SetImmersiveDarkMode(hwnd, dark: true);

        bool edgeToEdge = _fullScreen || WindowState == WindowState.Maximized;
        _ = SetDwmAttribute(hwnd, DwmWindowCornerPreference, edgeToEdge ? DwmCornerDoNotRound : DwmCornerRound);
        _ = SetDwmAttribute(hwnd, DwmCaptionColor, DwmColorNone);
        _ = SetDwmAttribute(hwnd, DwmBorderColor, edgeToEdge ? DwmColorNone : WindowedBorderColorBgr);

        if (_fullScreen)
        {
            var zeroMargins = default(DwmMargins);
            _ = DwmExtendFrameIntoClientArea(hwnd, ref zeroMargins);
            _ = NativeMethods.SetWindowRgn(hwnd, IntPtr.Zero, true);
        }
    }

    private void SetImmersiveDarkMode(IntPtr hwnd, bool dark)
    {
        int value = dark ? 1 : 0;
        if (SetDwmAttribute(hwnd, _immersiveDarkModeAttribute, value))
            return;

        int fallback = _immersiveDarkModeAttribute == DwmUseImmersiveDarkModeLegacy
            ? DwmUseImmersiveDarkMode
            : DwmUseImmersiveDarkModeLegacy;
        if (SetDwmAttribute(hwnd, fallback, value))
            _immersiveDarkModeAttribute = fallback;
    }

    private void UpdateMaximizedContentInset()
    {
        if (_closed || _browserDisposed || _browser is null) return;
        if (_fullScreen || WindowState != WindowState.Maximized)
        {
            if (_browser.Margin != default)
                _browser.Margin = new Thickness(0);
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        uint dpi = NativeMethods.GetDpiForWindow(hwnd);
        if (dpi == 0) dpi = 96;
        double scale = dpi / 96.0;
        int paddedBorder = NativeMethods.GetSystemMetricsForDpi(SmCxPaddedBorder, dpi);
        int frameX = NativeMethods.GetSystemMetricsForDpi(SmCxSizeFrame, dpi) + paddedBorder;
        int frameY = NativeMethods.GetSystemMetricsForDpi(SmCySizeFrame, dpi) + paddedBorder;
        var inset = new Thickness(frameX / scale, frameY / scale, frameX / scale, frameY / scale);
        if (_browser.Margin != inset)
            _browser.Margin = inset;
    }

    private void BeginNativeWindowDrag()
    {
        if (_closed || _fullScreen) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int primaryButton = NativeMethods.GetSystemMetrics(SmSwapButton) != 0 ? VkRButton : VkLButton;
        if ((NativeMethods.GetAsyncKeyState(primaryButton) & 0x8000) == 0) return;

        _ = ReleaseCapture();
        IntPtr lParam = NativeMethods.GetCursorPos(out var pt)
            ? new IntPtr(((pt.Y & 0xFFFF) << 16) | (pt.X & 0xFFFF))
            : IntPtr.Zero;
        _ = SendMessage(hwnd, WmNcLButtonDown, (IntPtr)HtCaption, lParam);
    }

    private void ToggleFullScreen()
    {
        var monitor = MonitorUtil.GetMonitor(new WindowInteropHelper(this).Handle);
        _fullScreen = !_fullScreen;
        WindowState = WindowState.Normal;
        ApplyWindowChromeForMode();
        PlaceOnMonitor(monitor, frameChanged: true);
        PublishState();
    }

    private static WebView2 CreateBrowser(string folder) => new WebView2
        {
            AllowExternalDrop = false,
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(0xFF, 0x0B, 0x0C, 0x10),
            CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = folder,
                AdditionalBrowserArguments = BrowserArguments
            }
        };

    private static async Task RemoveTemporaryProfileAsync(DirectoryInfo directory)
    {
        // The WebView2 browser child can hold its profile lock after Dispose.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(500 * (attempt + 1)).ConfigureAwait(false);
            try { directory.Delete(recursive: true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private async void InitializePage(object sender, RoutedEventArgs e)
    {
        Loaded -= InitializePage;
        try
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "Assets", "Focus");
            if (!File.Exists(Path.Combine(folder, "focus.html")))
                throw new FileNotFoundException("Missing focus.html", folder);

            try { await _browser.EnsureCoreWebView2Async(); }
            catch (Exception ex) when (!_closed && !_browserDisposed &&
                ex is COMException or UnauthorizedAccessException or IOException or ArgumentException)
            {
                AppLogService.Current?.Warn("FocusLyrics", $"Browser profile unavailable: {ex.HResult:X8}");
                ReleaseBrowserResource(_browser.Dispose);
                _temporaryProfile = Directory.CreateTempSubdirectory("MelosFocus-");
                _browser = CreateBrowser(_temporaryProfile.FullName);
                Content = _browser;
                await _browser.EnsureCoreWebView2Async();
            }
            if (_closed || _browserDisposed) return;
            _core = _browser.CoreWebView2;
            _core.Settings.AreDefaultContextMenusEnabled = false;
            _core.Settings.AreDevToolsEnabled = false;
            _core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            _core.Settings.IsZoomControlEnabled = false;
            _core.Settings.IsStatusBarEnabled = false;
            _core.Settings.IsPinchZoomEnabled = false;
            _core.Settings.IsSwipeNavigationEnabled = false;
            _browser.ZoomFactor = 1;
            _core.Settings.IsGeneralAutofillEnabled = false;
            _core.Settings.IsPasswordAutosaveEnabled = false;
            _core.Settings.AreDefaultScriptDialogsEnabled = false;
            _core.Settings.AreHostObjectsAllowed = false;
            _core.Settings.IsBuiltInErrorPageEnabled = false;
            _core.NewWindowRequested += RejectNewWindow;
            _core.FrameNavigationStarting += RejectFrame;
            _core.DownloadStarting += RejectDownload;
            _core.PermissionRequested += RejectPermission;
            // Older runtimes still have the page's navigation allowlist.
            try { _core.LaunchingExternalUriScheme += RejectExternal; }
            catch (NotImplementedException) { }
            _core.SetVirtualHostNameToFolderMapping(HostName, folder, CoreWebView2HostResourceAccessKind.Deny);
            _core.NavigationStarting += OnNavigationStarting;
            _core.NavigationCompleted += OnNavigationCompleted;
            _core.WebMessageReceived += OnWebMessage;
            _core.ProcessFailed += OnProcessFailed;
            string initialTier = Uri.EscapeDataString(HardwarePerformanceTierPolicy.CurrentBudget.FocusTierName ?? "high");
            _core.Navigate($"{PageUrl}?v=20261228-mode&tier={initialTier}&lang={FocusLocale}");
            if (ShouldSuspendBrowser)
                SyncBrowserSuspension();
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            ShowError(ex.Message, "Focus.WebView2Missing", offerRuntimeDownload: true);
        }
        catch (NotImplementedException ex)
        {
            ShowError(ex.Message, "Focus.WebView2TooOld", offerRuntimeDownload: true);
        }
        catch (Exception ex)
        {
            if (!_closed) ShowError(ex.Message, offerRuntimeDownload: ex is COMException or System.IO.FileNotFoundException or DllNotFoundException);
        }
    }

    private static void RejectNewWindow(object? sender, CoreWebView2NewWindowRequestedEventArgs e) => e.Handled = true;
    private static void RejectFrame(object? sender, CoreWebView2NavigationStartingEventArgs e) => e.Cancel = true;
    private static void RejectDownload(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        e.Cancel = true;
        e.Handled = true;
    }
    private static void RejectPermission(object? sender, CoreWebView2PermissionRequestedEventArgs e) =>
        e.State = CoreWebView2PermissionState.Deny;
    private static void RejectExternal(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs e) => e.Cancel = true;

    private static bool IsFocusPage(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        string.Equals(uri.GetLeftPart(UriPartial.Path), PageUrl, StringComparison.OrdinalIgnoreCase);

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!IsFocusPage(e.Uri))
        {
            e.Cancel = true;
            return;
        }

        // A reload replaces the JS listener even when its URL has not changed.
        _stateAckRetryTimer.Stop();
        _delivery.BeginNavigation(e.NavigationId);
        SyncScreenWake();
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!_delivery.CompleteNavigation(e.NavigationId)) return;
        if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
        {
            ShowError(e.WebErrorStatus.ToString());
            return;
        }
        if (ShouldSuspendBrowser)
            SyncBrowserSuspension();
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (_closed || _browserDisposed) return;
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.GpuProcessExited && !_gpuReloaded)
        {
            if (ShouldSuspendBrowser || _suspendInFlight || _core is { IsSuspended: true })
            {
                _gpuReloadPending = true;
                return;
            }
            _gpuReloaded = true;
            try { _core?.Reload(); return; }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            { AppLogService.Current?.Warn("FocusLyrics", ex.Message); }
        }
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
            CoreWebView2ProcessFailedKind.GpuProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive or
            CoreWebView2ProcessFailedKind.RenderProcessExited)
            ShowError(e.ProcessFailedKind.ToString());
    }

    private void ShowError(string reason, string messageKey = "Focus.Unavailable", bool offerRuntimeDownload = false)
    {
        if (_closed || Content != _browser) return;
        AppLogService.Current?.Warn("FocusLyrics", reason);
        Content = BuildErrorPanel(messageKey, offerRuntimeDownload, out var close);
        close.Click += (_, _) => Close();
        DisposeBrowserHost();
        close.Focus();
    }

    internal static StackPanel BuildErrorPanel(string messageKey, bool offerRuntimeDownload, out Button close)
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
        var message = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 18,
            MaxWidth = 560,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        message.SetResourceReference(TextBlock.TextProperty, LocalizationService.ResourceKeyPrefix + messageKey);
        panel.Children.Add(message);
        if (offerRuntimeDownload)
        {
            var download = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 20, 0, 0)
            };
            download.SetResourceReference(ContentControl.ContentProperty, "Loc.Focus.WebView2Download");
            download.Click += (_, _) => ExternalLinkLauncher.TryOpen(WebView2DownloadUrl);
            panel.Children.Add(download);
        }
        close = new Button { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 20, 0, 0), MinWidth = 88 };
        close.SetResourceReference(ContentControl.ContentProperty, "Loc.Settings.Window.Close");
        panel.Children.Add(close);
        return panel;
    }

    private static void ReleaseBrowserResource(Action release)
    {
        try { release(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or InvalidComObjectException)
        { AppLogService.Current?.Warn("FocusLyrics", ex.Message); }
    }

    private void DisposeBrowserHost()
    {
        _audio.Dispose();
        _suspendVersion++;
        _suspendInFlight = false;
        _occlusionTimer.Stop();
        _stateAckRetryTimer.Stop();
        _delivery.Reset();
        SyncScreenWake();
        if (_core is not null)
        {
            ReleaseBrowserResource(() => _core.NewWindowRequested -= RejectNewWindow);
            ReleaseBrowserResource(() => _core.FrameNavigationStarting -= RejectFrame);
            ReleaseBrowserResource(() => _core.DownloadStarting -= RejectDownload);
            ReleaseBrowserResource(() => _core.PermissionRequested -= RejectPermission);
            try { ReleaseBrowserResource(() => _core.LaunchingExternalUriScheme -= RejectExternal); }
            catch (NotImplementedException) { }
            ReleaseBrowserResource(() => _core.NavigationStarting -= OnNavigationStarting);
            ReleaseBrowserResource(() => _core.NavigationCompleted -= OnNavigationCompleted);
            ReleaseBrowserResource(() => _core.WebMessageReceived -= OnWebMessage);
            ReleaseBrowserResource(() => _core.ProcessFailed -= OnProcessFailed);
            _core = null;
        }
        if (!_browserDisposed)
        {
            _browserDisposed = true;
            ReleaseBrowserResource(_browser.Dispose);
            if (_temporaryProfile is { } temporary) _ = RemoveTemporaryProfileAsync(temporary);
        }
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_closed || Content != _browser || !IsFocusPage(e.Source)) return;
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            var message = document.RootElement;
            if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String)
                return;

            var snapshot = _media.CurrentSnapshot;
            switch (type.GetString())
            {
                case "focusPulseStop":
                    // Focus owns this capture pump. Never stop the taskbar's visualizer.
                    _audio.StopPlayer();
                    break;
                // A visible frame pulls the selected player's latest measurement.
                // Keep these replies out of the lyrics/clock acknowledgement path.
                case "focusPulse":
                    if (snapshot is { IsConnected: true, IsPlaying: true } && !ShouldSuspendBrowser &&
                        !_suspendInFlight && _core is { IsSuspended: false } && MatchesDisplayedTrack(message, snapshot))
                    {
                        if (!AudioMonitorService.CanFollowPlayer(snapshot.SourceId)) break;
                        var pulse = _focusMeter.Read(_audio, _trackId, snapshot.SourceId);
                        _core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "focusPulse", trackId = _trackId, pulse }, JsonOptions));
                    }
                    break;
                case "initializationFailed" when !IsPageReady:
                    var reason = message.TryGetProperty("reason", out var detail) && detail.ValueKind == JsonValueKind.String
                        ? detail.GetString() : null;
                    ShowError(reason ?? "Focus stage initialization failed.", "Focus.StageInitializationFailed");
                    break;
                case "ready":
                    _lastState = null;
                    bool shouldPublishOnReady = _delivery.MarkPageReady();
                    if (ShouldSuspendBrowser || !shouldPublishOnReady)
                    {
                        SyncBrowserSuspension();
                    }
                    else if (!_suspendInFlight)
                    {
                        PublishState(forceFullState: true);
                        TransferKeyboardFocusToPage();
                    }
                    StageReady?.Invoke();
                    break;
                case "requestState" when IsPageReady:
                    if (!_delivery.NeedsFullStateReplay && _lastFullSentAt != 0 &&
                        Stopwatch.GetElapsedTime(_lastFullSentAt) < TimeSpan.FromMilliseconds(350)) break;
                    _lastState = null;
                    bool shouldPublishOnRequest = _delivery.MarkStateRequested();
                    if (ShouldSuspendBrowser || !shouldPublishOnRequest)
                    {
                        SyncBrowserSuspension();
                    }
                    else if (!_suspendInFlight)
                    {
                        PublishState(forceFullState: true);
                    }
                    break;
                case "stateAck":
                    if (message.TryGetProperty("stateSeq", out var ackSeqProp) &&
                        ackSeqProp.ValueKind == JsonValueKind.Number &&
                        ackSeqProp.TryGetInt64(out var ackSeq) &&
                        _delivery.RecordStateAck(ackSeq))
                    {
                        _gpuReloaded = false;
                        _stateAckRetryTimer.Stop();
                    }
                    break;
                case "close":
                case "window-close":
                    _ = Dispatcher.BeginInvoke(new Action(() => { if (!_closed) Close(); }));
                    break;
                case "toggleFullscreen":
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (!_closed) ToggleFullScreen(); }));
                    break;
                case "toggleBilingual":
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                    {
                        if (_closed) return;
                        _cachedPresentation = null;
                        bool next = ToggleBilingualSetting();
                        if (_lastState?.BilingualEnabled != next)
                            PublishState();
                    }));
                    break;
                case "window-drag":
                    if (!_fullScreen)
                        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(BeginNativeWindowDrag));
                    break;
                case "window-minimize":
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_closed) WindowState = WindowState.Minimized;
                    }));
                    break;
                case "window-toggle-maximize":
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_closed || _fullScreen) return;
                        WindowState = WindowState == WindowState.Maximized
                            ? WindowState.Normal
                            : WindowState.Maximized;
                    }));
                    break;
                case "window-switch-monitor":
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(SwitchToNextMonitor));
                    break;
                case "skipPrevious" when snapshot is { IsConnected: true, CanSkipPrevious: true } &&
                    MatchesDisplayedTrack(message, snapshot):
                    await _media.SkipPreviousAsync();
                    break;
                case "skipNext" when snapshot is { IsConnected: true, CanSkipNext: true } &&
                    MatchesDisplayedTrack(message, snapshot):
                    await _media.SkipNextAsync();
                    break;
                case "togglePlayback" when snapshot is { IsConnected: true, CanPlayPause: true } &&
                    MatchesDisplayedTrack(message, snapshot):
                    if (message.TryGetProperty("play", out var play) &&
                        play.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        await _media.ToggleDisplayedPlaybackAsync(!play.GetBoolean());
                    break;
                case "seek":
                    if (!IsPageReady || ShouldSuspendBrowser || _suspendInFlight || _core is not { IsSuspended: false }) break;
                    if (message.TryGetProperty("position", out var position) && position.ValueKind == JsonValueKind.Number &&
                        position.TryGetDouble(out var target) && double.IsFinite(target))
                    {
                        var track = _trackId;
                        var sequence = message.TryGetProperty("sequence", out var seq) && seq.TryGetInt64(out var value) ? value : 0;
                        if (snapshot is not { IsConnected: true, CanSeek: true } || !MatchesDisplayedTrack(message, snapshot))
                        {
                            if (message.TryGetProperty("trackId", out var requestedId) &&
                                requestedId.ValueKind == JsonValueKind.Number && requestedId.TryGetInt64(out var requestedTrack))
                                _core.PostWebMessageAsJson(JsonSerializer.Serialize(new
                                    { type = "seekResult", trackId = requestedTrack, sequence, error = "seekUnavailable" }, JsonOptions));
                            PublishState(forceFullState: false, syncClock: true);
                            break;
                        }
                        var version = Interlocked.Increment(ref _seekVersion);
                        bool Current() => !_closed && version == Volatile.Read(ref _seekVersion) && track == _trackId;
                        var result = await _media.SeekWithReadbackAsync(target, Current);
                        if (!Current() || !IsPageReady || ShouldSuspendBrowser || _suspendInFlight ||
                            _core is not { IsSuspended: false }) break;

                        // Even a successful seek may leave the timeline unchanged (e.g. clicking the current time).
                        if (result is SeekDispatchResult.Verified or SeekDispatchResult.PendingAsync)
                        {
                            PublishState(forceFullState: false, syncClock: true);
                            if (result == SeekDispatchResult.Verified)
                                _core?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "seekResult", trackId = track, sequence, verified = true }, JsonOptions));
                            break;
                        }
                        var error = result is SeekDispatchResult.NetEaseWindowRequired or SeekDispatchResult.NetEasePromotionBlocked
                            ? "seekBackground" : "seekFailed";
                        _core?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "seekResult", trackId = track, sequence, error }, JsonOptions));
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            if (!_closed) AppLogService.Current?.Warn("FocusLyrics", ex.Message);
        }
    }

    private bool MatchesDisplayedTrack(JsonElement message, MediaSnapshot snapshot) =>
        IsPageReady && IsSameRecording(snapshot) &&
        message.TryGetProperty("trackId", out var id) && id.ValueKind == JsonValueKind.Number &&
        id.TryGetInt64(out var value) && value == _trackId;

    private bool IsSameRecording(MediaSnapshot snapshot) =>
        MatchesRecording(_displayedTrack, _displayedDuration, snapshot);

    internal static bool MatchesRecording(PlaybackIdentity displayed, double duration, MediaSnapshot snapshot) =>
        displayed == PlaybackIdentity.From(snapshot) &&
        (duration is not > 0 || snapshot.Duration <= 0 || Math.Abs(duration - snapshot.Duration) < 2);

    private void OnSnapshotChanged(object? sender, MediaSnapshot e)
    {
        if (Dispatcher.CheckAccess()) PublishState();
        else Dispatcher.InvokeAsync(PublishState, DispatcherPriority.Background);
    }

    private void OnPruneLevelChanged(object? sender, MemoryPruneLevelChangedEventArgs e)
    {
        if (_closed) return;
        var pruned = e.Level >= MemoryPruneLevel.DisplayOff;
        if (_backgroundPruned == pruned) return;
        _backgroundPruned = pruned;
        if (pruned)
        {
            _sleeve = null;
            _sleeveChanged = true;
            _lastDocument = null;
        }
        UpdateOcclusionMonitoring();
        SyncBrowserSuspension();
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        // Win+Shift+Arrow also crosses monitors whose DPI is identical.
        if (IsLoaded && _fullScreen && WindowState != WindowState.Minimized)
            QueueFullScreenPlacement();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (_closed) return;
        if (_fullScreen && WindowState != WindowState.Minimized) QueueFullScreenPlacement();
        PresentationChanged?.Invoke();
        ApplyDwmAttributes();
        UpdateMaximizedContentInset();
        UpdateOcclusionMonitoring();
        SyncBrowserSuspension();
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        // The page can become ready in the background. Activated fires before WPF
        // restores keyboard focus, so wait for the window itself to own it.
        TransferKeyboardFocusToPage();
    }

    private void TransferKeyboardFocusToPage()
    {
        if (!_closed && !_browserDisposed && !_suspendInFlight && !ShouldSuspendBrowser &&
            _delivery.CanTransferKeyboardFocus(IsActive, IsKeyboardFocused) &&
            _browser.IsVisible && _core is { IsSuspended: false })
            _browser.Focus();
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (_closed) return;
        _pruneCoordinator?.RecoverMissedDisplayOn();
        _occlusionTimer.Stop();
        bool needsResume = _occluded ||
                           _core is { IsSuspended: true } ||
                           (IsPageReady && !_browserDisposed && _browser.Visibility != Visibility.Visible);
        if (needsResume)
        {
            _occluded = false;
            if (_fullScreen) PresentationChanged?.Invoke();
            SyncBrowserSuspension();
            return;
        }
        if (IsPageReady && !ShouldSuspendBrowser && !_suspendInFlight)
            PublishState(forceFullState: _delivery.ShouldForceFullState);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_closed) return;
        UpdateOcclusionMonitoring();
        if (IsPageReady && !ShouldSuspendBrowser && !_suspendInFlight)
            PublishState();
    }

    private void OnStateAckRetryTick(object? sender, EventArgs e)
    {
        if (_closed || _browserDisposed || _core is null || ShouldSuspendBrowser || _core.IsSuspended || _suspendInFlight)
        {
            _stateAckRetryTimer.Stop();
            return;
        }

        if (_delivery.OnRetryTimerTick() == FocusRetryDecision.StopTimer)
        {
            _stateAckRetryTimer.Stop();
            return;
        }

        PublishState(forceFullState: true);
    }

    private void OnOcclusionPollTick(object? sender, EventArgs e)
    {
        if (_closed || _browserDisposed || _backgroundPruned)
        {
            _occlusionTimer.Stop();
            return;
        }
        if (IsActive || WindowState == WindowState.Minimized)
        {
            _occlusionTimer.Stop();
            if (_occluded)
            {
                _occluded = false;
                if (_fullScreen) PresentationChanged?.Invoke();
                SyncBrowserSuspension();
            }
            return;
        }

        bool occluded = IsCoveredByForegroundWindow();
        if (_occluded == occluded) return;
        _occluded = occluded;
        if (_fullScreen) PresentationChanged?.Invoke();
        SyncBrowserSuspension();
    }

    private void UpdateOcclusionMonitoring()
    {
        if (_closed || _browserDisposed || _backgroundPruned || IsActive || WindowState == WindowState.Minimized)
        {
            _occlusionTimer.Stop();
            if (_occluded && (IsActive || WindowState == WindowState.Minimized))
            {
                _occluded = false;
                if (_fullScreen) PresentationChanged?.Invoke();
                if (IsActive && WindowState != WindowState.Minimized)
                    SyncBrowserSuspension();
            }
            return;
        }

        bool occluded = IsCoveredByForegroundWindow();
        if (_occluded != occluded)
        {
            _occluded = occluded;
            if (_fullScreen) PresentationChanged?.Invoke();
            SyncBrowserSuspension();
        }
        if (!_occlusionTimer.IsEnabled)
            _occlusionTimer.Start();
    }

    internal static bool IsRectOccludingTarget(
        NativeMethods.RECT foregroundRect,
        NativeMethods.RECT targetRect,
        NativeMethods.RECT workAreaRect,
        bool isTargetFullScreen,
        bool isForegroundMaximized)
    {
        const int tolerance = 2;
        if (foregroundRect.Right <= foregroundRect.Left || foregroundRect.Bottom <= foregroundRect.Top ||
            targetRect.Right <= targetRect.Left || targetRect.Bottom <= targetRect.Top)
            return false;

        bool coversTarget =
            foregroundRect.Left <= targetRect.Left + tolerance &&
            foregroundRect.Top <= targetRect.Top + tolerance &&
            foregroundRect.Right >= targetRect.Right - tolerance &&
            foregroundRect.Bottom >= targetRect.Bottom - tolerance;
        if (coversTarget)
            return true;

        // When Focus runs in borderless monitor-area fullscreen and the user switches to a maximized app
        // on the same monitor, the maximized app covers the entire work area while the Windows taskbar covers the remainder.
        if (isTargetFullScreen && isForegroundMaximized &&
            workAreaRect.Right > workAreaRect.Left && workAreaRect.Bottom > workAreaRect.Top)
        {
            return foregroundRect.Left <= workAreaRect.Left + tolerance &&
                   foregroundRect.Top <= workAreaRect.Top + tolerance &&
                   foregroundRect.Right >= workAreaRect.Right - tolerance &&
                   foregroundRect.Bottom >= workAreaRect.Bottom - tolerance;
        }

        return false;
    }

    internal static bool IsOccludedByForeground(
        bool isForegroundAboveTarget,
        NativeMethods.RECT foregroundRect,
        NativeMethods.RECT targetRect,
        NativeMethods.RECT workAreaRect,
        bool isTargetFullScreen,
        bool isForegroundMaximized) =>
        isForegroundAboveTarget &&
        IsRectOccludingTarget(foregroundRect, targetRect, workAreaRect, isTargetFullScreen, isForegroundMaximized);

    private bool IsCoveredByForegroundWindow()
    {
        if (_closed || IsActive || WindowState == WindowState.Minimized || FocusFlightTransitionWindow.IsFlightActive)
            return false;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindowVisible(hwnd))
            return false;

        if (DwmGetWindowAttributeInt(hwnd, DwmCloaked, out int hidden, sizeof(int)) == 0 && hidden != 0)
            return true;
        if (!TryGetEffectiveWindowBounds(hwnd, out var focusRect)) return false;
        var monitor = MonitorUtil.GetMonitor(hwnd);
        var workRect = new NativeMethods.RECT
        {
            Left = (int)Math.Round(monitor.workArea.Left),
            Top = (int)Math.Round(monitor.workArea.Top),
            Right = (int)Math.Round(monitor.workArea.Right),
            Bottom = (int)Math.Round(monitor.workArea.Bottom)
        };
        // A window on another monitor can stay above Focus after the
        // foreground moves away. Walk the target's actual z-order once.
        var candidate = GetWindow(hwnd, GwHwndPrev);
        for (int step = 0; step < MaxZOrderWalkSteps && candidate != IntPtr.Zero; step++)
        {
            if (candidate == hwnd) break;
            if (CoversStage(candidate, focusRect, workRect)) return true;
            candidate = GetWindow(candidate, GwHwndPrev);
        }
        return false;
    }

    private bool CoversStage(IntPtr fgRoot, NativeMethods.RECT focusRect, NativeMethods.RECT workRect)
    {
        if (!NativeMethods.IsWindowVisible(fgRoot) || NativeMethods.IsIconic(fgRoot) ||
            !NativeMethods.GetWindowRect(fgRoot, out var rect) ||
            !IsRectOccludingTarget(rect, focusRect, workRect, _fullScreen, true))
            return false;

        NativeMethods.GetWindowThreadProcessId(fgRoot, out int fgPid);
        if (fgPid == Environment.ProcessId)
            return false;

        if (DwmGetWindowAttributeInt(fgRoot, DwmCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        int exStyle = NativeMethods.GetWindowLong(fgRoot, NativeMethods.GWL_EXSTYLE);
        if ((exStyle & NativeMethods.WS_EX_TRANSPARENT) != 0)
            return false;

        var classBuf = new StringBuilder(64);
        int classLen = NativeMethods.GetClassName(fgRoot, classBuf, classBuf.Capacity);
        if (classLen > 0)
        {
            string cls = classBuf.ToString(0, classLen);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                return false;
        }

        return TryGetEffectiveWindowBounds(fgRoot, out var fgRect) &&
            IsRectOccludingTarget(fgRect, focusRect, workRect, _fullScreen, IsZoomed(fgRoot));
    }

    private static bool TryGetEffectiveWindowBounds(IntPtr hwnd, out NativeMethods.RECT rect)
    {
        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<NativeMethods.RECT>()) == 0 &&
            rect.Right > rect.Left && rect.Bottom > rect.Top)
            return true;

        return NativeMethods.GetWindowRect(hwnd, out rect) && rect.Right > rect.Left && rect.Bottom > rect.Top;
    }

    internal static bool ShouldKeepScreenOn(bool enabled, bool fullScreen, bool visible, bool pageActive,
        MediaSnapshot? snapshot) =>
        enabled && fullScreen && visible && pageActive && snapshot is { IsConnected: true, IsPlaying: true };

    // The request belongs to the calling thread. Acquire and restore on the window dispatcher only.
    private void SyncScreenWake()
    {
        bool enabled = SettingsManager.Current.Interaction.FocusKeepScreenOn;
        if (!enabled && _previousExecutionState == 0 && !_wakeRequestFailed) return;
        bool requested = ShouldKeepScreenOn(enabled, _fullScreen, IsVisible,
            !_closed && !_browserDisposed && IsPageReady && !ShouldSuspendBrowser &&
            !_suspendInFlight && _core is { IsSuspended: false }, _media.CurrentSnapshot);
        if (!requested) _wakeRequestFailed = false;
        if (requested == (_previousExecutionState != 0) || _wakeRequestFailed) return;
        uint previous = NativeMethods.SetThreadExecutionState(requested
            ? ExecutionContinuous | ExecutionDisplayRequired | ExecutionSystemRequired
            : ExecutionContinuous | _previousExecutionState);
        if (previous == 0)
        {
            _wakeRequestFailed = requested;
            if (_wakeReleaseFailureLogged) return;
            _wakeReleaseFailureLogged = !requested;
            AppLogService.Current?.Warn("FocusLyrics", $"SetThreadExecutionState failed (keep awake: {requested})");
            return;
        }
        _wakeReleaseFailureLogged = false;
        _previousExecutionState = requested ? previous : 0;
    }

    private void SyncBrowserSuspension()
    {
        SyncScreenWake();
        if (_browser is null || _browserDisposed || _closed) return;
        var version = ++_suspendVersion;
        if (ShouldSuspendBrowser)
        {
            _delivery.OnSuspensionChanged(shouldSuspend: true);
            _audio.StopPlayer();
            _stateAckRetryTimer.Stop();
            _browser.Visibility = Visibility.Hidden;
            if (_core is { IsSuspended: false } core && !_suspendInFlight)
                _ = SuspendBrowserAsync(core, version);
            return;
        }

        _browser.Visibility = Visibility.Visible;
        if (_core is { IsSuspended: true } suspendedCore)
        {
            try
            {
                suspendedCore.Resume();
            }
            catch (Exception ex)
            {
                if (!_closed) AppLogService.Current?.Warn("FocusLyrics", $"恢复 WebView2 失败 / WebView2 resume failed: {ex.Message}");
            }
        }

        if (_suspendInFlight) return;
        if (_gpuReloadPending && _core is { IsSuspended: false } resumed)
        {
            _gpuReloadPending = false;
            _gpuReloaded = true;
            _delivery.OnSuspensionChanged(shouldSuspend: false);
            try { resumed.Reload(); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { ShowError(ex.Message); }
            return;
        }
        var transition = _delivery.OnSuspensionChanged(shouldSuspend: false);
        if (transition.PublishFullStateNow) _lastState = null;
        else if (IsPageReady) PublishState();
        if (transition.PublishFullStateNow && !_suspendInFlight)
            PublishState(forceFullState: true);
        TransferKeyboardFocusToPage();
    }

    private async Task SuspendBrowserAsync(CoreWebView2 core, int version)
    {
        try
        {
            // Let WPF propagate Visibility.Hidden to CoreWebView2Controller.IsVisible before TrySuspendAsync,
            // and retry briefly if navigation or media pipeline teardown is still settling.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt == 0)
                    await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                else
                    await Task.Delay(350);

                if (_closed || _browserDisposed || version != _suspendVersion || !ShouldSuspendBrowser ||
                    !ReferenceEquals(_core, core) || _browser.Visibility == Visibility.Visible || core.IsSuspended)
                    return;

                if (_delivery.IsNavigating || !IsPageReady)
                    continue;

                bool suspended;
                _suspendInFlight = true;
                try
                {
                    suspended = await core.TrySuspendAsync();
                }
                catch (Exception ex) when (attempt < 3 && ex is COMException or InvalidOperationException)
                {
                    // Controller visibility propagates asynchronously. The same version
                    // and disposal checks run before every bounded retry.
                    continue;
                }
                finally
                {
                    _suspendInFlight = false;
                    if (!_closed && !_browserDisposed && ReferenceEquals(_core, core) &&
                        (!ShouldSuspendBrowser || version != _suspendVersion))
                        SyncBrowserSuspension();
                }
                if (_closed || _browserDisposed || !ReferenceEquals(_core, core))
                    return;

                if (!ShouldSuspendBrowser || version != _suspendVersion) return;
                if (suspended || core.IsSuspended)
                    return;
            }
        }
        catch (Exception ex)
        {
            if (!_closed) AppLogService.Current?.Warn("FocusLyrics", $"挂起 WebView2 失败 / WebView2 suspend failed: {ex.Message}");
        }
    }

    internal sealed record AlbumPalette(string Start, string Mid, string End, string Accent, string Ink, bool Light);

    // Each request owns its result. An earlier decode cannot repaint a newer
    // song, even if the source image is reused with corrected album metadata.
    internal sealed class AlbumSleeve
    {
        private readonly BitmapSource _source;
        private readonly PanelColorFieldPolicy.CardAlbum _album;
        private readonly (bool UseInk, bool Soften, bool HighContrast) _style;
        internal string Data { get; private set; }
        internal string? Accent { get; private set; }
        internal AlbumPalette? Palette { get; private set; }

        private AlbumSleeve(BitmapSource source, PanelColorFieldPolicy.CardAlbum album,
            (bool, bool, bool) style, string data) => (_source, _album, _style, Data) = (source, album, style, data);

        internal static AlbumSleeve? Select(MediaSnapshot snapshot, AlbumSleeve? previous,
            bool useInk, bool soften, bool highContrast)
        {
            if (snapshot is not { IsConnected: true, Artwork: BitmapSource source }) return null;
            var album = PanelColorFieldPolicy.CardAlbum.From(snapshot);
            var style = (useInk, soften, highContrast);
            if (previous is null || !ReferenceEquals(source, previous._source))
                return new AlbumSleeve(source, album, style, "");
            if (style == previous._style && !previous._album.ChangesPalette(album)) return previous;
            return new AlbumSleeve(source, album, style, previous.Data);
        }

        internal async Task PrepareAsync()
        {
            var safe = _source.IsFrozen ? _source : (BitmapSource)_source.GetAsFrozen();
            (Data, Accent, Palette) = await Task.Run(() =>
            {
                static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
                var data = Data.Length > 0 ? Data : EncodeSleeve(ArtworkLoader.ForFocus(safe));
                var rail = CapsuleGlowPolicy.ExtractArtworkProgressColors(safe);
                var accent = _style.UseInk && rail is { IsChromatic: true } colors ? Hex(colors.Primary) : null;
                var field = PanelColorFieldPolicy.ResolveFocusAlbum(safe, _album,
                    _style.UseInk ? rail : null, _style.Soften, _style.HighContrast);
                // Pale-pink lyrics rely on a native contour. On the page use its ink directly.
                var ink = field.UsesCloudPink ? field.DockInkStrong : field.LyricSung;
                return (data, accent, new AlbumPalette(Hex(field.FieldStart), Hex(field.FieldMid),
                    Hex(field.FieldEnd), Hex(field.OuterAura), Hex(ink), field.IsLightSurface));
            });
        }
    }

    // A cover can arrive after lyrics. Never make the initial state/ack wait for a JPEG.
    private void RefreshSleeve(MediaSnapshot snapshot)
    {
        var next = AlbumSleeve.Select(snapshot, _sleeve, BitmapHelper.UseAlbumArtAsAccentColor,
            SettingsManager.Current.FullPanelPresentation.UseFocusPalette, SystemParameters.HighContrast);
        if (ReferenceEquals(next, _sleeve)) return;
        _sleeve = next;
        // Clear a departed image immediately, but don't blank the same sleeve for a palette correction.
        if (next is null || next.Data.Length == 0) _sleeveChanged = true;
        if (next is not null) PrepareSleeveAsync(next);
    }

    private async void PrepareSleeveAsync(AlbumSleeve sleeve)
    {
        try
        {
            await sleeve.PrepareAsync();
            if (_closed || !ReferenceEquals(sleeve, _sleeve)) return;
            _sleeveChanged = true;
            PublishState();
        }
        catch (Exception ex)
        {
            // An unreadable album image must never interrupt lyrics.
            if (!_closed) AppLogService.Current?.Warn("FocusLyrics", ex.Message);
        }
    }

    internal static string EncodeSleeve(BitmapSource source)
    {
        int edge = Math.Max(source.PixelWidth, source.PixelHeight);
        if (edge <= 0) return "";
        // During a track change the art occupies the full height of the screen.
        // Preserve available detail without upscaling small provider thumbnails.
        double scale = Math.Min(1, 1024.0 / edge);
        var image = scale < 1 ? new TransformedBitmap(source, new ScaleTransform(scale, scale)) : source;
        var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
        // Only copy pixels. An unscaled frozen frame can still have metadata
        // owned by the thread that decoded it.
        encoder.Frames.Add(BitmapFrame.Create(image, null, null, null));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return "data:image/jpeg;base64," + Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private static string FocusLocale => InterfaceLanguagePolicy.ToCultureName(Translations.ActiveLanguage);

    private void PublishState() => PublishState(forceFullState: false);

    private void PublishState(bool forceFullState, bool syncClock = false)
    {
        SyncScreenWake();
        if (!IsPageReady || _core is null || _closed || _browserDisposed || ShouldSuspendBrowser || _core.IsSuspended || _suspendInFlight) return;
        var snapshot = _media.CurrentSnapshot ?? MediaSnapshot.Disconnected;
        bool canFollowAudio = snapshot.IsConnected && AudioMonitorService.CanFollowPlayer(snapshot.SourceId);
        if (!snapshot.IsPlaying || !canFollowAudio) _audio.StopPlayer();
        var now = Stopwatch.GetTimestamp();
        var rate = snapshot.SpwClock?.Rate ?? (!TaskbarExperiencePolicy.HasLyricClock(snapshot) || snapshot.TimelineUpdatedAt == DateTimeOffset.MinValue
            ? 0 : snapshot.PlaybackRate > 0 ? snapshot.PlaybackRate : 1);
        if (!IsSameRecording(snapshot))
        {
            _displayedTrack = PlaybackIdentity.From(snapshot);
            _displayedDuration = 0;
            _trackId++;
        }
        // Full replays clear the last payload but must retain recording identity.
        if (snapshot.Duration > 0) _displayedDuration = snapshot.Duration;
        RefreshSleeve(snapshot);
        var presentation = _cachedPresentation ??= BuildPresentationPayload(SettingsManager.Current);
        var state = new FocusState(_trackId, snapshot.Title, snapshot.Artist, snapshot.IsConnected, snapshot.IsPlaying,
            snapshot.CanPlayPause, snapshot.CanSeek, TaskbarExperiencePolicy.GetLyricPosition(snapshot, DateTimeOffset.UtcNow),
            snapshot.Duration, rate, _fullScreen, !_fullScreen && WindowState == WindowState.Maximized, _hasMultipleMonitors)
        {
            IsWindowActive = IsActive,
            CanFollowAudio = canFollowAudio,
            CanSkipPrevious = snapshot.CanSkipPrevious,
            CanSkipNext = snapshot.CanSkipNext,
            Locale = FocusLocale,
            PositionLimit = snapshot.AppleMusicClock?.Limit,
            PerformanceTier = HardwarePerformanceTierPolicy.CurrentBudget.FocusTierName,
            BilingualEnabled = presentation.BilingualEnabled,
            FontFamilyCss = presentation.FontFamilyCss,
            LatinFont = presentation.LatinFontCss,
            CjkFont = presentation.CjkFontCss,
            BilingualGlyph = presentation.BilingualGlyph,
            BilingualLabel = presentation.BilingualLabel,
            BilingualTooltip = presentation.BilingualTooltip
        };
        var lyrics = snapshot.Lyrics?.Document;
        bool mustForceFull = forceFullState || _delivery.ShouldForceFullState;
        // The web view clears its lyrics on a title or artist correction as well as a new track.
        bool changedSong = _lastState is null || _lastState.TrackId != state.TrackId ||
            _lastState.Title != state.Title || _lastState.Artist != state.Artist || _lastState.IsConnected != state.IsConnected;
        bool newDocument = changedSong || !ReferenceEquals(_lastDocument, lyrics);
        bool sendLyrics = mustForceFull || newDocument;
        Color? sleeveTint = _sleeve is not null && !BitmapHelper.UseAlbumArtAsAccentColor
            ? (TryFindResource("AfAccentBrush") as SolidColorBrush)?.Color : null;
        if (sleeveTint != _sentSleeveTint) _sleeveChanged = true;
        if (!syncClock && !_sleeveChanged && !mustForceFull && !sendLyrics && _lastState is { } last &&
            (state with { Position = last.Position, StateSeq = last.StateSeq }) == last)
        {
            // The page extrapolates its own clock smoothly; only resync on real seeks, rate jumps,
            // or drift > 100 ms so 350 ms provider polling jitter does not flood IPC or snap animations.
            var projected = last.IsPlaying
                ? Math.Min(last.PositionLimit ?? (last.Duration > 0 ? last.Duration : double.PositiveInfinity), last.Position + Stopwatch.GetElapsedTime(_lastSentAt, now).TotalSeconds * last.PlaybackRate)
                : last.Position;
            if (Math.Abs(state.Position - projected) <= (last.IsPlaying ? PlayingPositionSyncThresholdSeconds : 0)) return;
        }

        long stateSeq = _delivery.NextStateSeq;
        var sequencedState = state with { StateSeq = stateSeq };
        var message = sendLyrics ? sequencedState with
        {
            Unsynced = lyrics?.SyncType == LyricsSyncType.Unsynced,
            Lyrics = (lyrics?.Lines ?? []).Where(line => !line.IsBackground).Select(line => new
            {
                line.Text,
                line.Start,
                line.End,
                Words = line.Words.Count > 0 ? line.Words : null,
                Translation = ResolveFocusLineTranslation(line)
            })
        } : sequencedState;
        try
        {
            if (_sleeveChanged || mustForceFull || changedSong)
                message = message with
                {
                    Sleeve = _sleeve?.Data ?? "",
                    SleeveAccent = sleeveTint is { } tint ? $"#{tint.R:X2}{tint.G:X2}{tint.B:X2}" : _sleeve?.Accent,
                    AlbumPalette = _sleeve?.Palette
                };
            _core.PostWebMessageAsJson(JsonSerializer.Serialize(message, JsonOptions));
            _sleeveChanged = false;
            _sentSleeveTint = sleeveTint;
            var sendDecision = _delivery.RecordStateSent(requiresAck: sendLyrics, newDocument: newDocument);
            if (sendDecision.ArmRetryTimer && !_stateAckRetryTimer.IsEnabled)
                _stateAckRetryTimer.Start();
            _lastState = sequencedState;
            _lastSentAt = now;
            if (sendLyrics) _lastFullSentAt = now;
            _lastDocument = lyrics;
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // The page handles Escape while focused so its open popovers can dismiss first.
        if (e.Key == Key.Escape && !IsPageReady)
        {
            e.Handled = true;
            Close();
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        ReleaseWindow();
        base.OnClosed(e);
    }

    private void ReleaseWindow()
    {
        if (_closed) return;
        _closed = true;
        SyncScreenWake();
        _suspendVersion++;
        if (ReferenceEquals(_current, this)) _current = null;
        _media.SnapshotChanged -= OnSnapshotChanged;
        if (_pruneCoordinator is not null)
            _pruneCoordinator.LevelChanged -= OnPruneLevelChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        Wpf.Ui.Appearance.ApplicationThemeManager.Changed -= OnThemeChanged;
        HardwarePerformanceTierPolicy.TierChanged -= OnPerformanceTierChanged;
        SettingsManager.SettingsChanged -= OnSettingsChanged;
        SettingsManager.AppearanceSettingsChanged -= OnAppearanceSettingsChanged;
        Translations.LanguageChanged -= OnLanguageChanged;
        Loaded -= InitializePage;
        Activated -= OnWindowActivated;
        Deactivated -= OnWindowDeactivated;
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        _occlusionTimer.Stop();
        _occlusionTimer.Tick -= OnOcclusionPollTick;
        _stateAckRetryTimer.Stop();
        _stateAckRetryTimer.Tick -= OnStateAckRetryTick;
        DisposeBrowserHost();
        (_pruneCoordinator ?? MemoryPruneCoordinator.Current)?.RequestTrim(MemoryTrimTrigger.FocusWindowClosed);
        PresentationChanged?.Invoke();
    }

    private static bool SetDwmAttribute(IntPtr hwnd, int attribute, int value) =>
        DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int)) == 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct DwmMargins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref DwmMargins margins);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttributeInt(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    internal static bool ToggleBilingualSetting()
    {
        var current = SettingsManager.Current.FullPanelPresentation;
        bool next = !current.FocusBilingualEnabled;
        SettingsManager.SetFullPanelPresentationSettings(current with { FocusBilingualEnabled = next });
        return next;
    }

    internal static string? ResolveFocusLineTranslation(LyricLine? line)
    {
        if (line is null) return null;
        var secondary = LyricLanguagePresentationPolicy.ResolveLine(line, LyricsLanguageMode.Bilingual).SecondaryText;
        var cleaned = LyricsTextParser.CleanSecondaryLyricText(secondary);
        if (string.IsNullOrWhiteSpace(cleaned) || string.Equals(cleaned, line.Text?.Trim(), StringComparison.Ordinal))
            return null;
        return cleaned;
    }

    internal static FocusPresentationPayload BuildPresentationPayload(AppSettings settings)
    {
        var presentation = settings.FullPanelPresentation.Normalize();
        var appearance = settings.Appearance.Normalize();
        return new FocusPresentationPayload(
            presentation.FocusBilingualEnabled,
            appearance.ResolveFocusFontFamilyCss(),
            TranslateOrFallback("Focus.Bilingual.Glyph", "译"),
            TranslateOrFallback("Focus.Bilingual.Label", "双语歌词"),
            TranslateOrFallback("Focus.Bilingual.Tooltip", "切换双语译文显示 (T)"),
            appearance.ResolveFocusLatinFontCss(),
            appearance.ResolveFocusCjkFontCss());
    }

    private static string TranslateOrFallback(string key, string fallback)
    {
        var value = Translations.Get(key);
        return string.Equals(value, key, StringComparison.Ordinal) ? fallback : value;
    }

    internal readonly record struct FocusPresentationPayload(
        bool BilingualEnabled,
        string FontFamilyCss,
        string BilingualGlyph,
        string BilingualLabel,
        string BilingualTooltip,
        string LatinFontCss = "",
        string CjkFontCss = "");

    internal enum FocusRetryDecision
    {
        StopTimer,
        RepublishFullState
    }

    internal readonly record struct FocusSuspensionTransition(bool StopRetryTimer, bool PublishFullStateNow);

    internal readonly record struct FocusSendDecision(long StateSeq, bool ArmRetryTimer);

    /// <summary>
    /// 专注模式前后端首帧与恢复态同步状态机：追踪 JS ready/requestState 握手、stateSeq 确认与有界重试，
    /// 确保首开或挂起恢复后丢失的歌词状态必定补发，并在确认或挂起后立即停止定时器保持零后台开销。
    /// Deterministic Focus JS-to-host state delivery state machine: tracks ready/requestState handshakes,
    /// stateSeq ACKs, and bounded retries so dropped initial or post-resume lyrics are always replayed while
    /// halting timers immediately upon ACK or suspension to preserve zero-CPU idle guarantees.
    /// </summary>
    internal sealed class FocusStateDeliveryCoordinator
    {
        private readonly int _maxRetries;
        private ulong? _navigationId;

        public FocusStateDeliveryCoordinator(int maxRetries = MaxStateAckRetries) =>
            _maxRetries = Math.Max(0, maxRetries);

        public bool IsPageReady { get; private set; }
        public bool IsNavigating => _navigationId.HasValue;
        public bool IsSuspended { get; private set; }
        public long LastSentStateSeq { get; private set; }
        public long PendingAckStateSeq { get; private set; }
        public long AckedStateSeq { get; private set; }
        public int RetryCount { get; private set; }
        public bool NeedsFullStateReplay { get; private set; } = true;

        public long NextStateSeq => LastSentStateSeq + 1;
        public bool HasPendingAck => PendingAckStateSeq > 0 && AckedStateSeq < PendingAckStateSeq;
        // Only an explicit replay or the bounded retry timer can resend a pending document.
        public bool ShouldForceFullState => NeedsFullStateReplay;

        public bool CanTransferKeyboardFocus(bool windowActive, bool windowFocused) =>
            IsPageReady && !IsSuspended && windowActive && windowFocused;

        public void BeginNavigation(ulong navigationId) => ResetPage(navigationId);

        private void ResetPage(ulong? navigationId)
        {
            // Keep the sequence monotonic so late ACKs from the old page cannot match the replacement.
            _navigationId = navigationId;
            IsPageReady = false;
            PendingAckStateSeq = 0;
            RetryCount = 0;
            NeedsFullStateReplay = true;
        }

        public bool CompleteNavigation(ulong navigationId)
        {
            if (_navigationId != navigationId) return false;
            _navigationId = null;
            return true;
        }

        public bool MarkPageReady()
        {
            IsPageReady = true;
            return MarkStateRequested();
        }

        public bool MarkStateRequested()
        {
            if (!IsPageReady) return false;
            NeedsFullStateReplay = true;
            RetryCount = 0;
            return !IsSuspended;
        }

        public FocusSuspensionTransition OnSuspensionChanged(bool shouldSuspend)
        {
            if (IsSuspended == shouldSuspend)
                return new FocusSuspensionTransition(StopRetryTimer: shouldSuspend, PublishFullStateNow: false);
            IsSuspended = shouldSuspend;
            RetryCount = 0;
            NeedsFullStateReplay = true;
            if (shouldSuspend)
                return new FocusSuspensionTransition(StopRetryTimer: true, PublishFullStateNow: false);

            return new FocusSuspensionTransition(StopRetryTimer: false, PublishFullStateNow: IsPageReady);
        }

        public FocusSendDecision RecordStateSent(bool requiresAck, bool newDocument = false)
        {
            if (newDocument) RetryCount = 0;
            bool needsAck = requiresAck || newDocument || ShouldForceFullState;
            LastSentStateSeq++;
            if (needsAck)
            {
                PendingAckStateSeq = LastSentStateSeq;
                NeedsFullStateReplay = false;
                return new FocusSendDecision(LastSentStateSeq, ArmRetryTimer: true);
            }

            return new FocusSendDecision(LastSentStateSeq, ArmRetryTimer: false);
        }

        public bool RecordStateAck(long stateSeq)
        {
            // The viewer acknowledges clock-only messages too. Their arrival is not proof
            // that it received the document, and a suspended page must still replay on resume.
            if (!IsPageReady || IsSuspended || stateSeq <= 0 || stateSeq != PendingAckStateSeq)
                return false;
            AckedStateSeq = stateSeq;
            PendingAckStateSeq = 0;
            RetryCount = 0;
            NeedsFullStateReplay = false;
            return true;
        }

        public FocusRetryDecision OnRetryTimerTick()
        {
            if (!IsPageReady || IsSuspended || !HasPendingAck || RetryCount >= _maxRetries)
                return FocusRetryDecision.StopTimer;

            RetryCount++;
            NeedsFullStateReplay = true;
            return FocusRetryDecision.RepublishFullState;
        }

        public void Reset()
        {
            ResetPage(null);
            IsSuspended = false;
        }
    }

    private sealed record FocusState(long TrackId, string Title, string Artist, bool IsConnected, bool IsPlaying,
        bool CanPlayPause, bool CanSeek, double Position, double Duration, double PlaybackRate,
        bool IsFullScreen, bool IsMaximized, bool HasMultipleMonitors)
    {
        public string Type => "state";
        public required string Locale { get; init; }
        public long StateSeq { get; init; }
        public double? PositionLimit { get; init; }
        public string PerformanceTier { get; init; } = "high";
        public bool IsWindowActive { get; init; }
        public bool CanFollowAudio { get; init; }
        public bool CanSkipPrevious { get; init; }
        public bool CanSkipNext { get; init; }
        public bool BilingualEnabled { get; init; }
        public string FontFamilyCss { get; init; } = string.Empty;
        public string LatinFont { get; init; } = string.Empty;
        public string CjkFont { get; init; } = string.Empty;
        public string BilingualGlyph { get; init; } = "译";
        public string BilingualLabel { get; init; } = "双语歌词";
        public string BilingualTooltip { get; init; } = "切换双语译文显示 (T)";
        public bool Unsynced { get; init; }
        public IEnumerable<object>? Lyrics { get; init; }
        public string? Sleeve { get; init; }
        public string? SleeveAccent { get; init; }
        public AlbumPalette? AlbumPalette { get; init; }
    }
}
