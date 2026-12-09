using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace AFMediaBar.Views.Windows;

/// <summary>
/// QQ 音乐风格的独立桌面悬浮音乐卡片窗口：竖版塑形通透玻璃机身、实时专辑色场（带蓝噪去色带）、
/// 大封面唱片展示、三行滚动歌词、可拖拽进度缝、真红心收藏、滚轮音量胶囊、置顶图钉、位置记忆与多屏专注飞卡入口。
/// Standalone QQ-Music-inspired floating desktop music card: portrait sculpted glass vessel, living album color field
/// with blue-noise anti-banding, large rounded cover art, 3-line rolling synced lyrics, seekable progress slit, real
/// favorite heart, wheel volume pill, topmost pinning, remembered screen placement, and multi-monitor Focus flight launch.
/// </summary>
public partial class DesktopMusicCardWindow : LayeredGlassWindow
{
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const int DwmNcRenderingPolicy = 2;
    private const int DwmNcRenderingDisabled = 1;
    private const uint SwpFrameChanged = 0x0020;

    private static readonly double[] OrbStopWeights = [1.0, 0.78, 0.44, 0.14, 0.0];
    private static readonly CubicEase EaseOutCubic = CreateFrozenCubicEase();
    private static readonly PowerEase EaseOutLyricRoll = CreateFrozenLyricRollEase();

    private readonly MediaSessionService _mediaSessionService;
    private readonly AudioInteractionService _audioInteractionService;
    private readonly QQMusicFavoriteService _qqMusicFavorite;
    private readonly LyricLinePresenter _lyricPresenter = new();
    private readonly DispatcherTimer _tickTimer;
    private readonly DispatcherTimer _volumePillHideTimer;
    private readonly DispatcherTimer _resizeBadgeHideTimer;

    private MediaSnapshot _snapshot = MediaSnapshot.Disconnected;
    private QQMusicFavoriteState? _lastFavoriteState;
    private (QQMusicFavoriteState State, bool IsConnected, string? SourceId, Color HeartActive, Color DockInk)? _appliedFavoriteVisual;
    private ImageSource? _paletteArtwork;
    private bool _hasPalette;
    private PanelColorFieldPolicy.ColorFieldPalette _activeColorField =
        PanelColorFieldPolicy.BuildFromColor(Color.FromRgb(0x28, 0x36, 0x52), null, isLightCover: false, isChromatic: true);

    private LyricLine? _activeLyricLine;
    private double? _prevLyricSeekSeconds;
    private double? _nextLyricSeekSeconds;
    private readonly PanelSeekConfirmation _seekConfirmation = new();
    private readonly PanelAudioCommandQueue _seekCommandQueue = new();
    private readonly CancellationTokenSource _interactionLifetime = new();
    private int _seekDispatchVersion;
    private long _lastScrubLyricPreviewTicks;
    private MouseButtonEventHandler? _desktopProgressDownHandler;
    private Brush? _wideLyricsCylinderFadeMask;
    private Brush? _portraitLyricsCylinderFadeMask;
    private bool _isSeeking;
    private bool _updatingSlider;
    private bool _updatingLyricsToggle;
    private bool _isClosing;
    private bool _settingsUpdateInFlight;
    private int _volumePillVersion;
    private double _ambientPhase;
    private long _lastAmbientFrameTicks;
    private long _nextAmbientFrameTicks;
    private bool _ambientSubscribed;
    private MemoryPruneLevel _pruneLevel = MemoryPruneLevel.None;
    private bool _hasSavedPosition;
    private PlayerVisualTheme _appliedVisualTheme = PlayerVisualTheme.Default;
    private Color _appliedSolidSurfaceColor = SolidCardThemePalette.ParseSolidColor(FullPanelPresentationSettings.DefaultSolidBackgroundColorHex);
    private bool _appliedSolidFollowArtwork = true;
    private bool _appliedFocusPalette;
    private bool _isAutoSecondarySession;
    private bool _isAutoHideInFlight;
    private DisplayMonitorInfo? _autoSecondaryMonitor;
    private Rect? _autoSecondaryWorkAreaDip;
    private int _autoHideVersion;
    private HwndSource? _hwndSource;
    private bool _wndProcHooked;
    private int _lastFormattedPositionSeconds = -1;
    private string _cachedPositionClock = "00:00";
    private int _lastFormattedDurationSeconds = -1;
    private string _cachedDurationClock = "00:00";
    private int _lastHoverClockSeconds = -1;
    private int _squareHoverVersion;

    private static CubicEase CreateFrozenCubicEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private static PowerEase CreateFrozenLyricRollEase()
    {
        var ease = new PowerEase { Power = 3.2, EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    /// <summary>当前窗口是否由“主屏全屏时副屏自动弹出”会话临时展示（不拥有用户持久化开关与坐标）。 / Whether this window is temporarily shown by the primary-fullscreen secondary auto-pop session.</summary>
    internal bool IsAutoSecondarySession => _isAutoSecondarySession;

    /// <summary>当前窗口是否正处于自动副屏弹卡的淡出收起动画途中。 / Whether the window is currently mid-fade during an auto-secondary retract.</summary>
    internal bool IsAutoHideInFlight => _isAutoHideInFlight;

    /// <summary>用户在主屏全屏自动弹出期间手动关闭卡片时触发，用于在本轮全屏结束前抑制重复弹出。 / Raised when the user manually closes an auto-shown fullscreen card.</summary>
    internal event EventHandler? AutoSecondaryDismissedByUser;

    /// <summary>
    /// 创建独立桌面悬浮音乐卡片并订阅当前媒体会话、收藏服务与设置变化。
    /// Creates the standalone desktop music card window and binds live media, favorite, and settings feeds.
    /// </summary>
    /// <param name="mediaSessionService">全局媒体会话服务。 / Global media session service.</param>
    /// <param name="audioInteractionService">当前播放源音量控制服务。 / Active media volume interaction service.</param>
    /// <param name="appearanceService">窗口外观管理服务。 / Window appearance service.</param>
    /// <param name="qqMusicFavorite">跨播放器红心收藏服务。 / Cross-player favorite service.</param>
    public DesktopMusicCardWindow(
        MediaSessionService mediaSessionService,
        AudioInteractionService audioInteractionService,
        WindowAppearanceService appearanceService,
        QQMusicFavoriteService qqMusicFavorite)
    {
        InitializeComponent();
        FreezeStaticVisualBrushes();

        _mediaSessionService = mediaSessionService;
        _audioInteractionService = audioInteractionService;
        _qqMusicFavorite = qqMusicFavorite;

        appearanceService.AttachCustomRoundedSurface(this);
        ApplyBorderlessPerPixelFrame(handle: IntPtr.Zero);

        _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _tickTimer.Tick += TickTimer_Tick;

        _volumePillHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1250) };
        _volumePillHideTimer.Tick += (_, _) =>
        {
            _volumePillHideTimer.Stop();
            HideVolumeFeedbackPill();
        };

        _resizeBadgeHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DesktopCardResizePolicy.BadgeLingerMs) };
        _resizeBadgeHideTimer.Tick += OnResizeBadgeHideTimerTick;

        ProgressSlider.MouseEnter += ProgressSlider_MouseEnter;
        WideProgressSlider.MouseEnter += ProgressSlider_MouseEnter;
        _desktopProgressDownHandler = ProgressSlider_MouseLeftButtonDown;
        ProgressSlider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
            _desktopProgressDownHandler, handledEventsToo: true);
        WideProgressSlider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
            _desktopProgressDownHandler, handledEventsToo: true);

        _mediaSessionService.SnapshotChanged += OnSnapshotChanged;
        _qqMusicFavorite.StateChanged += OnFavoriteStateChanged;
        SettingsManager.DesktopCardSettingsChanged += OnDesktopCardSettingsChanged;
        SettingsManager.SettingsChanged += OnPresentationSettingsChanged;
        SettingsManager.LyricsSettingsChanged += OnGlobalLyricsOrExperienceChanged;
        SettingsManager.TaskbarExperienceSettingsChanged += OnGlobalLyricsOrExperienceChanged;
        HardwarePerformanceTierPolicy.TierChanged += OnPerformanceTierChanged;
        if (MemoryPruneCoordinator.Current is { } pruneCoordinator)
        {
            _pruneLevel = pruneCoordinator.CurrentLevel;
            pruneCoordinator.LevelChanged += OnPruneLevelChanged;
        }
        Translations.LanguageChanged += OnLanguageChanged;
        Loaded += OnLoaded;
        IsVisibleChanged += OnWindowVisibilityOrStateChanged;
        StateChanged += OnWindowVisibilityOrStateChanged;
        Closed += OnClosed;

        ApplyDesktopCardSettings(SettingsManager.Current.DesktopCard, reposition: true);
        ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected);
        ApplyFavoriteState(_qqMusicFavorite.CurrentState);
        ApplyColorFieldAppearance(animate: false);
    }

    /// <summary>挂接窗口消息钩子并同步自动副屏非激活扩展样式。 / Attaches the window message hook and synchronizes the auto-secondary no-activate extended style.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyBorderlessPerPixelFrame(new WindowInteropHelper(this).Handle);
        EnsureWndProcHooked();
        ApplyAutoSecondaryNoActivateStyle(_isAutoSecondarySession);
    }

    private void ApplyBorderlessPerPixelFrame(IntPtr handle)
    {
        bool isWin11OrNewer = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        var policy = DesktopCardWindowFramePolicy.Resolve(isWin11OrNewer);
        if (policy.ClearWindowBorderBrushAndThickness)
        {
            SetCurrentValue(BorderThicknessProperty, new Thickness(0));
            SetCurrentValue(BorderBrushProperty, Brushes.Transparent);
        }
        if (policy.ClearWindowChrome)
            ClearValue(WindowChrome.WindowChromeProperty);
        if (policy.PreservePerPixelTransparency)
            SetCurrentValue(BackgroundProperty, Brushes.Transparent);

        if (handle == IntPtr.Zero)
            return;

        if (policy.StripNativeBorderStyles)
        {
            int style = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_STYLE);
            int sanitized = DesktopCardWindowFramePolicy.SanitizeWindowStyle(style, isWin11OrNewer);
            if (sanitized != style)
            {
                NativeMethods.SetWindowLong(handle, NativeMethods.GWL_STYLE, sanitized);
                NativeMethods.SetWindowPos(
                    handle,
                    0,
                    0,
                    0,
                    0,
                    0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
                    NativeMethods.SWP_NOACTIVATE | SwpFrameChanged);
            }
        }

        if (policy.DisableDwmNonClientRendering)
        {
            int ncPolicy = DwmNcRenderingDisabled;
            _ = DwmSetWindowAttribute(handle, DwmNcRenderingPolicy, ref ncPolicy, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    private void EnsureWndProcHooked()
    {
        if (_wndProcHooked)
            return;

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;

        var source = HwndSource.FromHwnd(handle);
        if (source is null)
            return;

        source.AddHook(WndProc);
        _hwndSource = source;
        _wndProcHooked = true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmMouseActivate && _isAutoSecondarySession)
        {
            handled = true;
            return new IntPtr(MaNoActivate);
        }

        if (msg == NativeMethods.WM_DISPLAYCHANGE && !_isClosing && !_isAutoSecondarySession)
            Dispatcher.InvokeAsync(() =>
            {
                if (IsVisible && !_isAutoHideInFlight)
                    EnsurePlacementOnVisibleWorkArea();
            }, DispatcherPriority.Background);

        return IntPtr.Zero;
    }

    private void ApplyAutoSecondaryNoActivateStyle(bool noActivate)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;

        int exStyle = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
        int nextStyle = noActivate
            ? (exStyle | NativeMethods.WS_EX_NOACTIVATE)
            : (exStyle & ~NativeMethods.WS_EX_NOACTIVATE);
        if (nextStyle != exStyle)
            NativeMethods.SetWindowLong(handle, NativeMethods.GWL_EXSTYLE, nextStyle);
    }

    private void OnGlobalLyricsOrExperienceChanged(object? sender, EventArgs e)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            ApplyWidescreenDrumRestPose();
            UpdateTimingAndLyrics(forceLyricUpdate: true);
        });
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isClosing) return;
        UpdateCardClip();
        if (_isAutoSecondarySession)
            PlaceForAutoSecondarySession();
        else
            EnsurePlacementOnVisibleWorkArea();
        SyncTickTimerState();
        SyncAmbientMotionSubscription();
        PlayEntranceMotion();
    }

    private void OnPresentationSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (_isClosing || e.PropertyName is not null and not nameof(AppSettings.FullPanelPresentation))
            return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            ApplyColorFieldAppearance(animate: IsVisible);
            ApplyWidescreenDrumRestPose();
            SyncDitherGrain();
            SyncAmbientMotionSubscription();
        });
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _isAutoHideInFlight = false;
        _autoHideVersion++;
        _seekDispatchVersion++;
        _seekConfirmation.Cancel();
        if (!_interactionLifetime.IsCancellationRequested)
            _interactionLifetime.Cancel();
        StyleSwitcherPopup.IsOpen = false;
        CancelScaleResetAnimation();
        CancelActiveResize();
        DisposeDesktopResizeResources();
        CancelActiveHairlineSeek();
        if (ProgressSlider is not null)
        {
            if (ProgressSlider.IsMouseCaptured)
                ProgressSlider.ReleaseMouseCapture();
            ProgressSlider.MouseEnter -= ProgressSlider_MouseEnter;
            if (_desktopProgressDownHandler is not null)
                ProgressSlider.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, _desktopProgressDownHandler);
        }
        if (WideProgressSlider is not null)
        {
            if (WideProgressSlider.IsMouseCaptured)
                WideProgressSlider.ReleaseMouseCapture();
            WideProgressSlider.MouseEnter -= ProgressSlider_MouseEnter;
            if (_desktopProgressDownHandler is not null)
                WideProgressSlider.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, _desktopProgressDownHandler);
        }
        _desktopProgressDownHandler = null;
        _interactionLifetime.Dispose();
        if (_wndProcHooked && _hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _wndProcHooked = false;
            _hwndSource = null;
        }
        _tickTimer.Stop();
        _tickTimer.Tick -= TickTimer_Tick;
        _volumePillHideTimer.Stop();
        _resizeBadgeHideTimer.Stop();
        _resizeBadgeHideTimer.Tick -= OnResizeBadgeHideTimerTick;
        StopAmbientMotion();

        _paletteArtwork = null;
        _wideLyricsCylinderFadeMask = null;
        _portraitLyricsCylinderFadeMask = null;
        if (WideLyricsStageHost is not null) WideLyricsStageHost.OpacityMask = null;
        if (LyricsFadeHost is not null) LyricsFadeHost.OpacityMask = null;
        _snapshot = MediaSnapshot.Disconnected;
        ArtworkImage.Source = null;
        WideArtworkImage.Source = null;
        BarArtworkImage.Source = null;
        SquareArtworkImage.Source = null;
        ColorFieldDitherGrain.Fill = null;

        _mediaSessionService.SnapshotChanged -= OnSnapshotChanged;
        _qqMusicFavorite.StateChanged -= OnFavoriteStateChanged;
        SettingsManager.DesktopCardSettingsChanged -= OnDesktopCardSettingsChanged;
        SettingsManager.SettingsChanged -= OnPresentationSettingsChanged;
        SettingsManager.LyricsSettingsChanged -= OnGlobalLyricsOrExperienceChanged;
        SettingsManager.TaskbarExperienceSettingsChanged -= OnGlobalLyricsOrExperienceChanged;
        HardwarePerformanceTierPolicy.TierChanged -= OnPerformanceTierChanged;
        if (MemoryPruneCoordinator.Current is { } pruneCoordinator)
            pruneCoordinator.LevelChanged -= OnPruneLevelChanged;
        Translations.LanguageChanged -= OnLanguageChanged;
        IsVisibleChanged -= OnWindowVisibilityOrStateChanged;
        StateChanged -= OnWindowVisibilityOrStateChanged;
        Resources.Clear();
        Content = null;
    }

    private void FreezeStaticVisualBrushes()
    {
        if (WideLyricsStageHost?.OpacityMask is Brush wideMask)
        {
            if (wideMask is Freezable { CanFreeze: true, IsFrozen: false } freezableWide)
                freezableWide.Freeze();
            _wideLyricsCylinderFadeMask = wideMask;
        }
        if (LyricsFadeHost?.OpacityMask is Brush portraitMask)
        {
            if (portraitMask is Freezable { CanFreeze: true, IsFrozen: false } freezablePortrait)
                freezablePortrait.Freeze();
            _portraitLyricsCylinderFadeMask = portraitMask;
        }
        if (SquareProgressFill?.Background is Freezable { CanFreeze: true, IsFrozen: false } squareFill)
            squareFill.Freeze();
    }

    private void OnWindowVisibilityOrStateChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (_isClosing) return;
        if (!IsVisible || WindowState == WindowState.Minimized)
            CancelScaleResetAnimation();
        SyncTickTimerState();
        SyncAmbientMotionSubscription();
    }

    private void OnWindowVisibilityOrStateChanged(object? sender, EventArgs e)
    {
        if (_isClosing) return;
        if (!IsVisible || WindowState == WindowState.Minimized)
            CancelScaleResetAnimation();
        SyncTickTimerState();
        SyncAmbientMotionSubscription();
    }

    private void OnPerformanceTierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            SyncDitherGrain();
            SyncAmbientMotionSubscription();
        });
    }

    private void OnPruneLevelChanged(object? sender, MemoryPruneLevelChangedEventArgs e)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            _pruneLevel = e.Level;
            SyncTickTimerState();
            SyncAmbientMotionSubscription();
        });
    }

    private void SyncTickTimerState()
    {
        bool shouldTick = !_isClosing && IsLoaded && IsVisible && WindowState != WindowState.Minimized &&
            _snapshot.IsConnected && (_snapshot.IsPlaying || _seekConfirmation.IsPending) &&
            _pruneLevel < MemoryPruneLevel.DisplayOff;
        if (shouldTick && !_tickTimer.IsEnabled)
            _tickTimer.Start();
        else if (!shouldTick && _tickTimer.IsEnabled)
            _tickTimer.Stop();
    }

    private void PlayEntranceMotion()
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            return;

        CardRoot.Opacity = 0;
        CardScale.ScaleX = 0.94;
        CardScale.ScaleY = 0.94;
        CardTranslate.Y = 12;

        var duration = TimeSpan.FromMilliseconds(260);
        CardRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = EaseOutCubic });
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, duration) { EasingFunction = EaseOutCubic });
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, duration) { EasingFunction = EaseOutCubic });
        CardTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, duration) { EasingFunction = EaseOutCubic });
    }

    private void SyncAmbientMotionSubscription()
    {
        var budget = HardwarePerformanceTierPolicy.CurrentBudget;
        bool isSolidTheme = SettingsManager.Current.FullPanelPresentation.VisualTheme == PlayerVisualTheme.SolidColor;
        bool orbsVisible = !isSolidTheme && !(_activeStyle == DesktopCardStyle.SquareSleeve && _snapshot.Artwork is not null);
        bool standbySpinning = _snapshot.Artwork is null && !(_hideArtwork && _activeStyle != DesktopCardStyle.SquareSleeve);
        bool shouldRun = !_isClosing && IsVisible && WindowState != WindowState.Minimized &&
            (orbsVisible || standbySpinning) &&
            _snapshot.IsConnected && _snapshot.IsPlaying &&
            _pruneLevel < MemoryPruneLevel.DisplayOff &&
            budget.AllowAmbientOrbDrift && budget.AmbientOrbTargetFps > 0 &&
            SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        if (shouldRun == _ambientSubscribed)
            return;

        if (shouldRun)
        {
            _lastAmbientFrameTicks = _nextAmbientFrameTicks = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnAmbientRendering;
            _ambientSubscribed = true;
        }
        else
        {
            StopAmbientMotion();
        }
    }

    private void StopAmbientMotion()
    {
        if (!_ambientSubscribed) return;
        CompositionTarget.Rendering -= OnAmbientRendering;
        _ambientSubscribed = false;
    }

    private void OnAmbientRendering(object? sender, EventArgs e)
    {
        var budget = HardwarePerformanceTierPolicy.CurrentBudget;
        bool isSolidTheme = SettingsManager.Current.FullPanelPresentation.VisualTheme == PlayerVisualTheme.SolidColor;
        bool orbsVisible = !isSolidTheme && !(_activeStyle == DesktopCardStyle.SquareSleeve && _snapshot.Artwork is not null);
        bool standbySpinning = _snapshot.Artwork is null && !(_hideArtwork && _activeStyle != DesktopCardStyle.SquareSleeve);
        if (_isClosing || !IsVisible || WindowState == WindowState.Minimized ||
            (!orbsVisible && !standbySpinning) ||
            _pruneLevel >= MemoryPruneLevel.DisplayOff ||
            !budget.AllowAmbientOrbDrift || budget.AmbientOrbTargetFps <= 0)
        {
            StopAmbientMotion();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (now < _nextAmbientFrameTicks)
            return;

        long frameInterval = Stopwatch.Frequency / Math.Max(1, budget.AmbientOrbTargetFps);
        _nextAmbientFrameTicks = Math.Max(_nextAmbientFrameTicks + frameInterval, now + frameInterval / 4);
        double dt = Math.Clamp(Stopwatch.GetElapsedTime(_lastAmbientFrameTicks, now).TotalSeconds, 0.0, 0.1);
        _lastAmbientFrameTicks = now;
        _ambientPhase += dt;

        // Gentle Rothko aurora breathing across the 3 light orbs (skipped when full-bleed SquareSleeve cover occludes them).
        if (orbsVisible)
        {
            ColorOrb1Shift.X = Math.Sin(_ambientPhase * 0.27) * 18.0;
            ColorOrb1Shift.Y = Math.Cos(_ambientPhase * 0.21) * 14.0;
            ColorOrb2Shift.X = Math.Cos(_ambientPhase * 0.23 + 1.1) * 20.0;
            ColorOrb2Shift.Y = Math.Sin(_ambientPhase * 0.19 + 0.6) * 16.0;
            ColorOrb3Shift.X = Math.Sin(_ambientPhase * 0.18 + 2.3) * 14.0;
            ColorOrb3Shift.Y = Math.Cos(_ambientPhase * 0.25 + 1.7) * 14.0;
        }

        if (standbySpinning)
        {
            double angle = (_ambientPhase * 18.0) % 360.0;
            StandbySleeveArt? activeStandby = _activeStyle switch
            {
                DesktopCardStyle.FlagshipWidescreen => WideStandbySleeve,
                DesktopCardStyle.MinimalLyricBar => BarStandbySleeve,
                DesktopCardStyle.SquareSleeve => SquareStandbySleeve,
                _ => StandbySleeveVisual
            };
            if (activeStandby is not null)
                activeStandby.SheenAngle = angle;
        }
    }

    private void OnDesktopCardSettingsChanged(object? sender, EventArgs e)
    {
        if (_isClosing || _settingsUpdateInFlight) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing || _settingsUpdateInFlight) return;
            ApplyDesktopCardSettings(SettingsManager.Current.DesktopCard, reposition: false);
        });
    }

    /// <summary>
    /// 同步桌面卡片配置（置顶状态、同步歌词显隐与停放坐标）。
    /// Synchronizes desktop card settings (topmost pin, lyrics visibility, and screen placement).
    /// </summary>
    /// <param name="settings">目标卡片设置。 / Target desktop card settings.</param>
    /// <param name="reposition">是否根据配置重新定位窗口。 / Whether to reposition the window from settings.</param>
    public void ApplyDesktopCardSettings(DesktopCardSettings settings, bool reposition = false)
    {
        if (_isClosing) return;
        settings = settings.Normalize();

        if (settings.IsOpen && !_isAutoSecondarySession)
        {
            CancelPendingAutoHide();
            ShowActivated = true;
            ApplyAutoSecondaryNoActivateStyle(noActivate: false);
        }

        Topmost = _isAutoSecondarySession || settings.Topmost;
        UpdatePinVisual(Topmost);

        _updatingLyricsToggle = true;
        try
        {
            LyricsToggleButton.IsChecked = settings.LyricsVisible;
            WideLyricsToggleButton.IsChecked = settings.LyricsVisible;
            UpdateLyricsToggleTooltip(settings.LyricsVisible);
        }
        finally
        {
            _updatingLyricsToggle = false;
        }

        bool shouldReposition = !_isAutoSecondarySession && (reposition || (settings.Left is null && settings.Top is null && _hasSavedPosition));
        _hasSavedPosition = settings.Left.HasValue && settings.Top.HasValue;

        CancelScaleResetAnimation();
        ApplyStyleAndScaleGeometry(settings.Style, settings.Scale, settings.LyricsVisible, settings.HideArtwork, shouldReposition);

        if (_isAutoSecondarySession)
        {
            PlaceForAutoSecondarySession(showWindow: false);
        }
        else if (shouldReposition)
        {
            if (settings.Left is { } savedLeft && settings.Top is { } savedTop)
            {
                Left = savedLeft;
                Top = savedTop;
            }
            else
            {
                var work = SystemParameters.WorkArea;
                Left = work.Right - _activeSpec.WindowWidth - 26;
                Top = Math.Max(work.Top + 24, work.Bottom - _activeSpec.WindowHeight - 20);
            }
            EnsurePlacementOnVisibleWorkArea();
        }
        UpdateTimingAndLyrics(forceLyricUpdate: true);
    }

    /// <summary>
    /// 取消任何进行中的自动副屏弹卡收起淡出，防止过期回调误关已被重新展示或提升为用户卡片的窗口。
    /// Cancels any in-flight auto-secondary retract fade so a stale completion callback can never close a reused or promoted card.
    /// </summary>
    internal void CancelPendingAutoHide(bool forceClearOpacityAnimation = false)
    {
        _autoHideVersion++;
        if (_isAutoHideInFlight || forceClearOpacityAnimation)
        {
            _isAutoHideInFlight = false;
            CardRoot.BeginAnimation(OpacityProperty, null);
            CardRoot.Opacity = 1.0;
        }
    }

    /// <summary>
    /// 主屏进入全屏且正在播放时，在目标副屏工作区右下角以不抢焦点方式临时展示桌面卡片，不修改用户开关与停放坐标。
    /// Temporarily shows the desktop card in a secondary monitor corner without stealing focus or mutating user settings.
    /// </summary>
    internal void ShowAutoSecondaryForFullscreen(DisplayMonitorInfo secondaryMonitor)
    {
        if (_isClosing) return;
        CancelPendingAutoHide(forceClearOpacityAnimation: true);
        _isAutoSecondarySession = true;
        _autoSecondaryMonitor = secondaryMonitor;
        _autoSecondaryWorkAreaDip = null;

        ShowActivated = false;
        ApplyDesktopCardSettings(SettingsManager.Current.DesktopCard, reposition: false);

        // 先行创建句柄并落位到目标副屏，再开启非激活样式后显示，避免主屏游戏画面闪现或失焦。
        // Create the HWND, pre-position onto the secondary monitor, and apply WS_EX_NOACTIVATE before Show() to avoid primary-monitor flashes or focus steal.
        var interop = new WindowInteropHelper(this);
        if (interop.Handle == IntPtr.Zero)
        {
            PlaceForAutoSecondarySession(showWindow: false);
            interop.EnsureHandle();
        }
        EnsureWndProcHooked();
        ApplyAutoSecondaryNoActivateStyle(noActivate: true);
        PlaceForAutoSecondarySession(showWindow: false);

        if (!IsVisible)
            Show();

        PlaceForAutoSecondarySession(showWindow: true);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!_isClosing && _isAutoSecondarySession && IsVisible)
                PlaceForAutoSecondarySession(showWindow: true);
        }));
    }

    /// <summary>
    /// 使用 DIP 工作区矩形在副屏右下角临时展示桌面卡片（不修改用户开关与停放坐标）。
    /// Temporarily shows the desktop card inside a DIP secondary work-area rectangle without mutating user settings.
    /// </summary>
    internal void ShowAutoSecondaryForFullscreen(Rect secondaryWorkAreaDip)
    {
        if (_isClosing) return;
        CancelPendingAutoHide(forceClearOpacityAnimation: true);
        _isAutoSecondarySession = true;
        _autoSecondaryMonitor = null;
        _autoSecondaryWorkAreaDip = secondaryWorkAreaDip;

        ShowActivated = false;
        ApplyDesktopCardSettings(SettingsManager.Current.DesktopCard, reposition: false);

        var interop = new WindowInteropHelper(this);
        if (interop.Handle == IntPtr.Zero)
        {
            PlaceForAutoSecondarySession(showWindow: false);
            interop.EnsureHandle();
        }
        EnsureWndProcHooked();
        ApplyAutoSecondaryNoActivateStyle(noActivate: true);
        PlaceForAutoSecondarySession(showWindow: false);

        if (!IsVisible)
            Show();

        PlaceForAutoSecondarySession(showWindow: true);
    }

    /// <summary>
    /// 平滑收起并关闭由全屏自动弹卡策略展示的桌面卡片（绝不影响用户手动打开的卡片）。
    /// Smoothly retracts and closes an auto-shown fullscreen desktop card without touching user-owned cards or settings.
    /// </summary>
    internal void HideAutoSecondaryForFullscreen()
    {
        if (_isClosing || !_isAutoSecondarySession)
            return;

        _isAutoSecondarySession = false;
        _autoSecondaryMonitor = null;
        _autoSecondaryWorkAreaDip = null;
        int hideVersion = ++_autoHideVersion;

        if (!IsVisible || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            _isAutoHideInFlight = false;
            Close();
            return;
        }

        _isAutoHideInFlight = true;
        var fade = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = EaseOutCubic
        };
        fade.Completed += (_, _) =>
        {
            if (hideVersion != _autoHideVersion)
                return;
            _isAutoHideInFlight = false;
            if (!_isClosing && !_isAutoSecondarySession)
                Close();
        };
        CardRoot.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>
    /// 当用户在自动弹出期间手动开启桌面卡片时，将所有权平稳移交给用户而不闪烁或关闭窗口。
    /// Transfers ownership of an auto-shown card to user-managed mode cleanly without closing or flickering.
    /// </summary>
    internal void PromoteAutoSecondaryToUserOwned(DesktopCardSettings settings)
    {
        if (_isClosing) return;
        CancelPendingAutoHide(forceClearOpacityAnimation: true);
        _isAutoSecondarySession = false;
        _autoSecondaryMonitor = null;
        _autoSecondaryWorkAreaDip = null;
        ShowActivated = true;
        ApplyAutoSecondaryNoActivateStyle(noActivate: false);
        ApplyDesktopCardSettings(settings, reposition: settings.Left.HasValue && settings.Top.HasValue);
    }

    private void PlaceForAutoSecondarySession(bool showWindow = true)
    {
        if (!_isAutoSecondarySession || _isClosing)
            return;

        double cardW = _activeSpec.WindowWidth;
        double cardH = _activeSpec.WindowHeight;
        var corner = SettingsManager.Current.DesktopCard.Normalize().AutoShowSecondaryCorner;

        if (_autoSecondaryMonitor is { } monitor)
        {
            var physical = FullscreenSecondaryCardPolicy.ComputePhysicalSecondaryCornerRect(monitor, cardW, cardH, corner: corner);
            var handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
            {
                uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE;
                if (showWindow && IsVisible)
                    flags |= NativeMethods.SWP_SHOWWINDOW;
                NativeMethods.SetWindowPos(
                    handle,
                    -1,
                    (int)Math.Round(physical.Left),
                    (int)Math.Round(physical.Top),
                    0,
                    0,
                    flags);
                return;
            }

            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : (monitor.DpiX == 0 ? 96u : monitor.DpiX) / 96.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : (monitor.DpiY == 0 ? 96u : monitor.DpiY) / 96.0;
            Left = physical.Left / scaleX;
            Top = physical.Top / scaleY;
            return;
        }

        if (_autoSecondaryWorkAreaDip is { } workArea)
        {
            var point = FullscreenSecondaryCardPolicy.ComputeSecondaryCornerPosition(workArea, cardW, cardH, corner: corner);
            Left = point.X;
            Top = point.Y;
        }
    }

    private void EnsurePlacementOnVisibleWorkArea()
    {
        if (_isClosing || _isAutoSecondarySession || WindowState != WindowState.Normal)
            return;

        // 等 HWND 创建后，再比较同一坐标系的 Win32 窗口和屏幕；不要混用 WPF DIP。
        // Wait for the HWND, then compare native window/monitor pixels rather than mixed-DPI WPF coordinates.
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !NativeMethods.GetWindowRect(handle, out var rect))
            return;

        var window = System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        var monitors = MonitorUtil.GetMonitors().Select(m => new DesktopCardWorkArea(
            new System.Drawing.Rectangle((int)m.workArea.X, (int)m.workArea.Y,
                (int)m.workArea.Width, (int)m.workArea.Height), m.dpiX, m.dpiY)).ToArray();
        if (DesktopCardPlacementPolicy.FindRecoveryPosition(
            window, _activeSpec.WindowWidth, _activeSpec.WindowHeight, monitors) is { } position)
        {
            NativeMethods.SetWindowPos(handle, 0, position.X, position.Y, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }
    }

    private void OnSnapshotChanged(object? sender, MediaSnapshot snapshot)
    {
        if (_isClosing) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplySnapshot(snapshot));
            return;
        }
        ApplySnapshot(snapshot);
    }

    private void ApplySnapshot(MediaSnapshot snapshot)
    {
        if (_isClosing) return;
        if (!PanelSeekConfirmation.SameTrack(_snapshot, snapshot))
        {
            _seekDispatchVersion++;
            _seekConfirmation.Cancel();
            CancelActiveHairlineSeek();
            _isSeeking = false;
            _lastScrubLyricPreviewTicks = 0;
            if (ProgressSlider.IsMouseCaptured)
                ProgressSlider.ReleaseMouseCapture();
            if (WideProgressSlider.IsMouseCaptured)
                WideProgressSlider.ReleaseMouseCapture();
        }
        _snapshot = snapshot;

        bool connected = snapshot.IsConnected;
        bool playing = connected && snapshot.IsPlaying;

        string sourceName = connected && !string.IsNullOrWhiteSpace(snapshot.SourceName)
            ? snapshot.SourceName
            : "Melos";
        string title = connected && !string.IsNullOrWhiteSpace(snapshot.Title)
            ? snapshot.Title
            : Translations.Get("Panel.FullPanel.NoMedia");
        string artist = connected && !string.IsNullOrWhiteSpace(snapshot.Artist)
            ? snapshot.Artist
            : (connected ? string.Empty : Translations.Get("Panel.FullPanel.StandbyHint"));

        SourceNameText.Text = sourceName;
        SourceNameText.Opacity = playing ? 0.78 : (connected ? 0.64 : 0.48);
        TitleText.Text = title;
        ArtistText.Text = artist;

        bool hasCover = connected && snapshot.Artwork is not null;
        ArtworkImage.Source = hasCover ? snapshot.Artwork : null;
        ArtworkImage.Visibility = hasCover ? Visibility.Visible : Visibility.Collapsed;
        ArtworkPlaceholder.Visibility = hasCover ? Visibility.Collapsed : Visibility.Visible;
        if (StandbySleeveVisual is not null)
        {
            StandbySleeveVisual.IsConnected = connected;
            StandbySleeveVisual.IsPlaying = playing;
            StandbySleeveVisual.HighContrastMode = SystemParameters.HighContrast;
            StandbySleeveVisual.TonearmEngagement = playing ? 1.0 : (connected ? 0.35 : 0.0);
        }

        PlayPauseIcon.IsPlaying = playing;
        ArtworkHoverPlayIcon.IsPlaying = playing;
        PlayButton.IsEnabled = connected && snapshot.CanPlayPause;
        PreviousButton.IsEnabled = connected && snapshot.CanSkipPrevious;
        NextButton.IsEnabled = connected && snapshot.CanSkipNext;
        RepeatButton.IsEnabled = connected && snapshot.CanChangeRepeat;
        UpdateRepeatVisual(snapshot.RepeatMode);

        ProgressSlider.IsEnabled = connected && snapshot.CanSeek && snapshot.Duration > 0.5;
        SyncMultiStyleSnapshot(snapshot, connected, playing, hasCover, sourceName, title, artist);
        UpdateTimingAndLyrics(forceLyricUpdate: true);
        ApplyFavoriteState(_qqMusicFavorite.CurrentState);
        ApplyColorFieldAppearance(animate: _hasPalette && IsVisible);
        SyncTickTimerState();
        SyncAmbientMotionSubscription();
    }

    private void TickTimer_Tick(object? sender, EventArgs e)
    {
        if (_isClosing || !IsVisible) return;
        UpdateTimingAndLyrics(forceLyricUpdate: false);
        SyncTickTimerState();
    }

    private double ResolveLivePositionSeconds()
    {
        if (!_snapshot.IsConnected) return 0;
        var presentation = _seekConfirmation.Read(_snapshot, DateTimeOffset.UtcNow);
        return _snapshot.Duration > 0
            ? Math.Clamp(presentation.Position, 0, _snapshot.Duration)
            : Math.Max(0, presentation.Position);
    }

    private void UpdateTimingAndLyrics(bool forceLyricUpdate)
    {
        double duration = Math.Max(0, _snapshot.Duration);
        var activeSlider = _activeStyle == DesktopCardStyle.FlagshipWidescreen ? WideProgressSlider : ProgressSlider;
        double position = _isSeeking
            ? activeSlider.Value * duration
            : ResolveLivePositionSeconds();

        int posSeconds = double.IsFinite(position) && position > 0 ? (int)Math.Floor(position) : 0;
        if (posSeconds != _lastFormattedPositionSeconds)
        {
            _lastFormattedPositionSeconds = posSeconds;
            _cachedPositionClock = FormatClockSeconds(posSeconds);
        }

        int durSeconds = double.IsFinite(duration) && duration > 0 ? (int)Math.Floor(duration) : 0;
        if (durSeconds != _lastFormattedDurationSeconds)
        {
            _lastFormattedDurationSeconds = durSeconds;
            _cachedDurationClock = FormatClockSeconds(durSeconds);
        }

        double ratio = duration > 0.1 ? Math.Clamp(position / duration, 0, 1) : 0;
        SyncMultiStyleProgress(_cachedPositionClock, _cachedDurationClock, ratio, syncAllStyles: forceLyricUpdate);

        var document = _snapshot.Lyrics?.Document;
        var update = _lyricPresenter.Update(_snapshot.Lyrics, position);
        var currentLine = string.IsNullOrWhiteSpace(update.Text) ? null : update.CurrentLine;

        if (!forceLyricUpdate && !update.Changed && ReferenceEquals(currentLine, _activeLyricLine))
            return;

        bool animateRoll = !forceLyricUpdate && currentLine is not null && !ReferenceEquals(currentLine, _activeLyricLine) &&
            SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

        _activeLyricLine = currentLine;

        if (!_snapshot.IsConnected)
        {
            _prevLyricSeekSeconds = null;
            _nextLyricSeekSeconds = null;
            SyncMultiStyleLyrics(null, null, null, animateRoll: false, Translations.Get("DesktopCard.LyricsStandby"));
            return;
        }

        if (document is not { Lines.Count: > 0 })
        {
            _prevLyricSeekSeconds = null;
            _nextLyricSeekSeconds = null;
            SyncMultiStyleLyrics(null, null, null, animateRoll: false, Translations.Get("Panel.FullPanel.LyricsEmpty"));
            return;
        }

        var (prev, next) = ResolveNeighborLines(document, currentLine, position);
        _prevLyricSeekSeconds = _snapshot.CanSeek ? prev?.Start : null;
        _nextLyricSeekSeconds = _snapshot.CanSeek ? next?.Start : null;
        SyncMultiStyleLyrics(prev, currentLine, next, animateRoll, Translations.Get("Panel.FullPanel.LyricsEmpty"));
    }

    private static (LyricLine? Prev, LyricLine? Next) ResolveNeighborLines(LyricDocument document, LyricLine? current, double position)
    {
        var lines = document.Lines;
        int lineCount = lines.Count;
        if (lineCount == 0) return (null, null);

        int currentIndex = -1;
        if (current is not null)
        {
            int hint = LyricLineIndexPolicy.FindIndex(lines, current.Start);
            for (int i = hint; i >= 0 && lines[i].Start == current.Start; i--)
            {
                if (ReferenceEquals(lines[i], current))
                {
                    currentIndex = i;
                    break;
                }
            }

            if (currentIndex < 0)
            {
                for (int i = 0; i < lineCount; i++)
                {
                    if (ReferenceEquals(lines[i], current))
                    {
                        currentIndex = i;
                        break;
                    }
                }
            }
        }

        LyricLine? prev = null;
        LyricLine? next = null;
        if (currentIndex >= 0)
        {
            for (int i = currentIndex - 1; i >= 0; i--)
            {
                if (!string.IsNullOrWhiteSpace(lines[i].Text)) { prev = lines[i]; break; }
            }
            for (int i = currentIndex + 1; i < lineCount; i++)
            {
                if (!string.IsNullOrWhiteSpace(lines[i].Text)) { next = lines[i]; break; }
            }
        }
        else
        {
            int lo = 0, hi = lineCount;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (lines[mid].Start < position)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            for (int i = lo; i < lineCount; i++)
            {
                if (!string.IsNullOrWhiteSpace(lines[i].Text))
                {
                    next = lines[i];
                    break;
                }
            }
        }
        return (prev, next);
    }

    private void ApplyColorFieldAppearance(bool animate)
    {
        var presentation = SettingsManager.Current.FullPanelPresentation;
        bool isSolidTheme = presentation.VisualTheme == PlayerVisualTheme.SolidColor;
        bool focusPalette = presentation.UseFocusPalette && !SystemParameters.HighContrast;
        var resolvedSolidColor = isSolidTheme
            ? SolidCardThemePalette.ResolveEffectiveSolidColor(_snapshot.Artwork, presentation, focusPalette)
            : _appliedSolidSurfaceColor;

        bool appearanceChanged = !_hasPalette ||
            !ReferenceEquals(_paletteArtwork, _snapshot.Artwork) ||
            _appliedVisualTheme != presentation.VisualTheme ||
            _appliedFocusPalette != focusPalette ||
            (isSolidTheme && (_appliedSolidFollowArtwork != presentation.SolidFollowArtwork || _appliedSolidSurfaceColor != resolvedSolidColor));
        if (!appearanceChanged)
            return;

        _paletteArtwork = _snapshot.Artwork;
        _hasPalette = true;
        _appliedVisualTheme = presentation.VisualTheme;
        _appliedFocusPalette = focusPalette;
        _appliedSolidFollowArtwork = presentation.SolidFollowArtwork;
        _appliedSolidSurfaceColor = resolvedSolidColor;

        TimeSpan duration = animate && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast
            ? TimeSpan.FromMilliseconds(isSolidTheme ? 240 : 520)
            : TimeSpan.Zero;

        PanelColorFieldPolicy.ColorFieldPalette field;
        Color railPrimary;
        Color railSecondary;
        bool railChromatic;
        Color thumbAccent;
        Color thumbHighlight;

        if (isSolidTheme)
        {
            var solidColor = resolvedSolidColor;
            field = SolidCardThemePalette.BuildColorFieldPalette(solidColor);
            _activeColorField = field;

            if (ColorFieldOrbCanvas is not null)
                ColorFieldOrbCanvas.Visibility = Visibility.Collapsed;
            if (CardTopSheenHost is not null)
                CardTopSheenHost.Visibility = Visibility.Collapsed;

            AnimateColor(ColorFieldGradStart, GradientStop.ColorProperty, solidColor, duration);
            AnimateColor(ColorFieldGradMid, GradientStop.ColorProperty, solidColor, duration);
            AnimateColor(ColorFieldGradEnd, GradientStop.ColorProperty, solidColor, duration);

            railPrimary = field.ProgressTip;
            railSecondary = field.ProgressTail;
            railChromatic = false;
            thumbAccent = field.ProgressTip;
            thumbHighlight = field.LyricPeak;
        }
        else
        {
            var palette = PanelArtworkPalettePolicy.Resolve(_snapshot.Artwork);
            var extracted = _snapshot.Artwork is not null
                ? CapsuleGlowPolicy.ExtractArtworkProgressColors(_snapshot.Artwork)
                : null;
            Color primary = extracted?.Primary ?? palette.Accent;
            Color secondary = extracted?.Secondary ?? Mix(palette.Accent, palette.Highlight, 0.45);
            field = PanelColorFieldPolicy.Resolve(_snapshot.Artwork, primary, secondary, followArtwork: true, useAlbumLights: true);
            _activeColorField = field;

            if (ColorFieldOrbCanvas is not null)
                ColorFieldOrbCanvas.Visibility = Visibility.Visible;
            if (CardTopSheenHost is not null)
                CardTopSheenHost.Visibility = Visibility.Visible;

            AnimateColor(ColorFieldGradStart, GradientStop.ColorProperty, field.FieldStart, duration);
            AnimateColor(ColorFieldGradMid, GradientStop.ColorProperty, field.FieldMid, duration);
            AnimateColor(ColorFieldGradEnd, GradientStop.ColorProperty, field.FieldEnd, duration);

            ApplyOrbStops(ColorOrb1Brush, field.AccentHighlight ?? field.Orb1Core, field.IsLightSurface ? (byte)0xB0 : (byte)0xA2, duration);
            ApplyOrbStops(ColorOrb2Brush, field.Orb2Core, field.IsLightSurface ? (byte)0x84 : (byte)0xAE, duration);
            ApplyOrbStops(ColorOrb3Brush, field.ShadowUndertone ?? field.Orb3Core, field.IsLightSurface ? (byte)0x7A : (byte)0x98, duration);

            var sheenColor = Mix(field.Orb1Core, field.CardTopSheen, 0.45);
            AnimateColor(CardTopSheenStop0, GradientStop.ColorProperty, Alpha(sheenColor, field.IsLightSurface ? (byte)0x5A : (byte)0x38), duration);
            AnimateColor(CardTopSheenStop1, GradientStop.ColorProperty, Alpha(sheenColor, field.IsLightSurface ? (byte)0x20 : (byte)0x14), duration);

            railPrimary = primary;
            railSecondary = secondary;
            railChromatic = extracted?.IsChromatic ?? true;
            thumbAccent = palette.Accent;
            thumbHighlight = palette.Highlight;
        }

        SyncDitherGrain();

        AnimateColor(CardContourBrush, SolidColorBrush.ColorProperty, isSolidTheme ? field.OuterAura : Alpha(field.OuterAura, 0x6E), duration);

        var rail = CapsuleGlowPolicy.ResolveProgressRailPalette(railPrimary, railSecondary, isDarkTheme: !field.IsLightSurface, isChromatic: railChromatic);
        TintResourceSolid("HiFiDockInkBrush", field.DockInk);
        TintResourceSolid("HiFiDockInkStrongBrush", field.DockInkStrong);
        TintResourceSolid("HiFiDockHoverBrush", field.DockHover);
        TintResourceSolid("HiFiDockDividerBrush", field.DockBorder);
        TintResourceSolid("HiFiContextLyricBrush", field.LyricContext);
        TintResourceSolid("HiFiWhisperPillBgBrush", field.IsLightSurface ? Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0xF0, 0xF5, 0xFF));
        TintResourceSolid("HiFiWhisperPillBorderBrush", field.IsLightSurface ? Color.FromArgb(0x22, 0x18, 0x16, 0x14) : Color.FromArgb(0x1F, 0xE6, 0xEE, 0xFA));
        TintResourceSolid("CardVolumePillBgBrush", field.IsLightSurface ? Color.FromArgb(0xDC, 0xFA, 0xFA, 0xFC) : Color.FromArgb(0xD8, 0x14, 0x18, 0x22));
        TintResourceSolid("CardVolumePillBorderBrush", field.IsLightSurface ? Color.FromArgb(0x26, 0x18, 0x16, 0x14) : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
        TintResourceSolid("CardResizeRimBrush", field.IsLightSurface
            ? Alpha(Mix(field.DockInkStrong, railPrimary, 0.36), 0xCC)
            : Alpha(Mix(field.LyricPeak, railPrimary, 0.28), 0xDC));
        TintResourceSolid("CardResizeGaugeTrackBrush", field.IsLightSurface
            ? Color.FromArgb(0x28, 0x18, 0x16, 0x14)
            : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        TintResourceSolid("CardResizeDetentAccentBrush", field.IsLightSurface
            ? Mix(field.DockInkStrong, railPrimary, 0.52)
            : Mix(railPrimary, Colors.White, 0.45));
        TintResourceSolid("CardCoverRimBrush", field.IsLightSurface ? Color.FromArgb(0x36, 0x18, 0x16, 0x14) : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));

        TintResourceGradient("HiFiPlayOrbFillBrush", [field.OrbButtonStart, field.OrbButtonEnd]);
        TintResourceGradient("HiFiPlayOrbBorderBrush", field.IsLightSurface
            ? [Color.FromArgb(0x72, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x1A, 0x18, 0x16, 0x14), Color.FromArgb(0x14, 0x18, 0x16, 0x14)]
            : [field.OrbButtonBorder, Alpha(field.OrbButtonBorder, (byte)(field.OrbButtonBorder.A / 3)), Alpha(field.OrbButtonBorder, 0x06)]);
        TintResourceSolid("HiFiPlayOrbInkBrush", field.OrbButtonInk);

        if (isSolidTheme)
        {
            TintResourceGradient("HiFiProgressTrackBrush", [field.ProgressTrack, field.ProgressTrack, field.ProgressTrack]);
            TintResourceGradient("HiFiProgressFill", [field.ProgressTail, field.ProgressTip, field.ProgressTip]);
            TintResourceGradient("HiFiProgressRimBrush", [Alpha(field.ProgressTail, 0x80), Alpha(field.ProgressTip, 0xB8)]);
            TintResourceGradient("HiFiProgressGlowBrush",
                [Alpha(field.ProgressGlow, 0x00), Alpha(field.ProgressGlow, 0x22), field.ProgressGlow, Alpha(field.ProgressGlow, 0x22), Alpha(field.ProgressGlow, 0x00)],
                vertical: true);
            TintResourceGradient("HiFiProgressWideGlowBrush",
                [Alpha(field.ProgressGlow, 0x00), Alpha(field.ProgressGlow, 0x10), Alpha(field.ProgressGlow, 0x24), Alpha(field.ProgressGlow, 0x10), Alpha(field.ProgressGlow, 0x00)],
                vertical: true);
            TintResourceGradient("HiFiProgressTrackLightBrush",
                [Alpha(field.ProgressTip, 0x00), Alpha(field.ProgressTip, field.IsLightSurface ? (byte)0x34 : (byte)0x5C), Alpha(field.ProgressTip, 0x00)],
                vertical: true);
            TintResourceGradient("HiFiProgressTipSheenBrush", [Alpha(field.ProgressTip, 0), Alpha(field.ProgressTip, 0x42)]);
            TintResourceSolid("HiFiProgressGlow", field.ProgressTip);
            TintResourceGradient("HiFiThumbFill", field.IsLightSurface
                ? [field.DockInkStrong, field.DockInkStrong]
                : [Mix(thumbHighlight, Colors.White, 0.45), Colors.White]);
            TintResourceSolid("HiFiThumbGlow", thumbAccent);
        }
        else
        {
            TintResourceGradient("HiFiProgressTrackBrush", [rail.TrackStart, rail.TrackStart, rail.TrackEnd]);
            TintResourceGradient("HiFiProgressFill", [Alpha(rail.Tail, 0xEE), Alpha(rail.Body, 0xF8), Alpha(rail.Tip, 0xFF)]);
            TintResourceGradient("HiFiProgressRimBrush", [rail.RimStart, rail.RimEnd]);
            var glowOuter = Mix(rail.Tail, Colors.White, 0.24);
            var glowPeak = Alpha(Mix(rail.Tip, Colors.White, 0.52), field.IsLightSurface ? (byte)0x58 : (byte)0xA4);
            TintResourceGradient("HiFiProgressGlowBrush",
                [Alpha(glowOuter, 0x00), Alpha(glowOuter, field.IsLightSurface ? (byte)0x20 : (byte)0x48), glowPeak, Alpha(glowOuter, field.IsLightSurface ? (byte)0x20 : (byte)0x48), Alpha(glowOuter, 0x00)],
                vertical: true);
            var wideOuter = Mix(rail.Tail, Colors.White, 0.14);
            var widePeak = Alpha(Mix(rail.Tip, Colors.White, 0.36), field.IsLightSurface ? (byte)0x28 : (byte)0x52);
            TintResourceGradient("HiFiProgressWideGlowBrush",
                [Alpha(wideOuter, 0x00), Alpha(wideOuter, field.IsLightSurface ? (byte)0x0E : (byte)0x1E), widePeak, Alpha(wideOuter, field.IsLightSurface ? (byte)0x0E : (byte)0x1E), Alpha(wideOuter, 0x00)],
                vertical: true);
            TintResourceGradient("HiFiProgressTrackLightBrush",
                [Alpha(rail.Tip, 0x00), Alpha(rail.Tip, field.IsLightSurface ? (byte)0x3E : (byte)0x84), Alpha(rail.Tip, 0x00)],
                vertical: true);
            TintResourceGradient("HiFiProgressTipSheenBrush", [Alpha(rail.TipSheen, 0), rail.TipSheen]);
            TintResourceSolid("HiFiProgressGlow", rail.Tip);
            TintResourceGradient("HiFiThumbFill", [Mix(thumbHighlight, Colors.White, 0.45), Colors.White]);
            TintResourceSolid("HiFiThumbGlow", thumbAccent);
        }

        var bevelPearl = Mix(field.LyricPeak, Colors.White, 0.52);
        AnimateColor(CardInnerRimTop, GradientStop.ColorProperty,
            isSolidTheme
                ? (field.IsLightSurface ? Color.FromArgb(0x28, 0x18, 0x1C, 0x24) : Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF))
                : (field.IsLightSurface ? Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF) : Alpha(bevelPearl, 0x34)), duration);
        AnimateColor(CardInnerRimMid, GradientStop.ColorProperty,
            isSolidTheme
                ? (field.IsLightSurface ? Color.FromArgb(0x1C, 0x18, 0x1C, 0x24) : Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF))
                : (field.IsLightSurface ? Color.FromArgb(0x1E, 0x18, 0x16, 0x14) : Alpha(bevelPearl, 0x14)), duration);
        AnimateColor(CardInnerRimBottom, GradientStop.ColorProperty,
            isSolidTheme
                ? (field.IsLightSurface ? Color.FromArgb(0x14, 0x18, 0x1C, 0x24) : Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF))
                : (field.IsLightSurface ? Color.FromArgb(0x14, 0x18, 0x16, 0x14) : Alpha(bevelPearl, 0x0A)), duration);

        SyncStyleSwitcherPopoverPalette(field);

        if (_lastFavoriteState is { } fav)
            ApplyFavoriteState(fav);
    }

    private void ApplyOrbStops(RadialGradientBrush brush, Color core, byte peakAlpha, TimeSpan duration)
    {
        for (int i = 0; i < Math.Min(brush.GradientStops.Count, OrbStopWeights.Length); i++)
        {
            byte a = (byte)Math.Clamp(Math.Round(peakAlpha * OrbStopWeights[i]), 0, 255);
            AnimateColor(brush.GradientStops[i], GradientStop.ColorProperty, Alpha(core, a), duration);
        }
    }

    private void TintResourceSolid(string key, Color color)
    {
        if (Resources[key] is SolidColorBrush brush && !brush.IsFrozen)
            brush.Color = color;
        else
            Resources[key] = new SolidColorBrush(color);
    }

    private void TintResourceGradient(string key, Color[] colors, bool vertical = false)
    {
        if (Resources[key] is LinearGradientBrush lg && !lg.IsFrozen && lg.GradientStops.Count == colors.Length)
        {
            for (int i = 0; i < colors.Length; i++)
                lg.GradientStops[i].Color = colors[i];
            return;
        }

        var stops = new GradientStopCollection(colors.Length);
        for (int i = 0; i < colors.Length; i++)
        {
            double offset = colors.Length == 1 ? 0 : i / (double)(colors.Length - 1);
            stops.Add(new GradientStop(colors[i], offset));
        }
        var brush = vertical
            ? new LinearGradientBrush(stops, new Point(0, 0), new Point(0, 1)) { ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation }
            : new LinearGradientBrush(stops, new Point(0, 0.5), new Point(1, 0.5));
        Resources[key] = brush;
    }

    private static void AnimateColor(Animatable target, DependencyProperty property, Color to, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            target.BeginAnimation(property, null);
            target.SetValue(property, to);
            return;
        }
        target.BeginAnimation(property, new ColorAnimation(to, duration)
        {
            EasingFunction = EaseOutCubic
        });
    }

    private static Color Alpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * t), 0, 255));

    private void SyncDitherGrain()
    {
        if (ColorFieldDitherGrain is null) return;
        if (SystemParameters.HighContrast ||
            SettingsManager.Current.FullPanelPresentation.VisualTheme == PlayerVisualTheme.SolidColor ||
            !HardwarePerformanceTierPolicy.CurrentBudget.AllowBlueNoiseDither)
        {
            ColorFieldDitherGrain.Opacity = 0;
            ColorFieldDitherGrain.Fill = null;
            return;
        }
        ColorFieldDitherGrain.Fill = _activeColorField.IsLightSurface ? BlueNoiseDitherBrush.LightSurface : BlueNoiseDitherBrush.DarkSurface;
        ColorFieldDitherGrain.Opacity = _activeColorField.IsLightSurface ? 0.018 : 0.032;
    }

    private void UpdatePinVisual(bool topmost)
    {
        PinIcon.Symbol = topmost ? SymbolRegular.Pin20 : SymbolRegular.PinOff20;
        PinIcon.Filled = topmost;
        PinIcon.SetResourceReference(ForegroundProperty, topmost ? "HiFiDockInkStrongBrush" : "HiFiDockInkBrush");
        PinIcon.Opacity = topmost ? 1.0 : 0.62;
        PinActiveBg.Opacity = topmost ? 0.48 : 0.0;
        PinButton.SetResourceReference(ToolTipProperty, topmost ? "Loc.DesktopCard.Unpin" : "Loc.DesktopCard.Pin");
        SyncMultiStylePin(topmost);
    }

    private void UpdateLyricsToggleTooltip(bool visible)
    {
        string key = visible ? "Loc.DesktopCard.LyricsHide" : "Loc.DesktopCard.LyricsShow";
        LyricsToggleButton.SetResourceReference(ToolTipProperty, key);
        WideLyricsToggleButton.SetResourceReference(ToolTipProperty, key);
    }

    private void UpdateRepeatVisual(MediaRepeatMode mode)
    {
        RepeatIcon.IsRepeatOne = mode == MediaRepeatMode.One;
        bool active = mode is not (MediaRepeatMode.Off or MediaRepeatMode.Unavailable);
        RepeatIcon.SetResourceReference(ForegroundProperty, active ? "HiFiDockInkStrongBrush" : "HiFiDockInkBrush");
        RepeatIcon.Opacity = active ? 1.0 : 0.56;
        RepeatActiveBg.Opacity = active ? 0.46 : 0.0;
        SyncMultiStyleRepeat(mode);
    }

    private void OnFavoriteStateChanged(object? sender, QQMusicFavoriteState state)
    {
        if (_isClosing) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplyFavoriteState(state));
            return;
        }
        ApplyFavoriteState(state);
    }

    private void ApplyFavoriteState(QQMusicFavoriteState state)
    {
        _lastFavoriteState = state;
        var visualKey = (state, _snapshot.IsConnected, _snapshot.SourceId, _activeColorField.HeartActive, _activeColorField.DockInk);
        if (_appliedFavoriteVisual == visualKey)
            return;
        _appliedFavoriteVisual = visualKey;

        FavoriteButton.Visibility = state.IsVisible && _snapshot.IsConnected ? Visibility.Visible : Visibility.Collapsed;
        FavoriteButton.IsEnabled = state.CanToggle || OpensFavoriteSetup(state.Phase, _snapshot.SourceId);
        FavoriteButton.Opacity = state.IsBusy && !state.PendingLiked.HasValue ? 0.7 : 1.0;

        bool liked = (state.PendingLiked ?? state.Liked) == true;
        SolidColorBrush activeBrush;
        if (liked)
        {
            activeBrush = CreateFrozenBrush(_activeColorField.HeartActive);
            FavoriteIcon.Foreground = activeBrush;
            FavoriteIcon.Fill = activeBrush;
            FavoriteIcon.Opacity = 1.0;
        }
        else
        {
            activeBrush = CreateFrozenBrush(_activeColorField.DockInk);
            FavoriteIcon.Foreground = activeBrush;
            FavoriteIcon.Fill = Brushes.Transparent;
            FavoriteIcon.Opacity = 0.84;
        }

        string tooltip = state.Phase == QQMusicFavoritePhase.Ready
            ? Translations.Get(state.Liked == true ? "Panel.FullPanel.Favorite.Unlike" : "Panel.FullPanel.Favorite.Like")
            : Translations.Get("Panel.FullPanel.Favorite.Unconfigured");
        FavoriteButton.ToolTip = tooltip;
        SyncMultiStyleFavorites(state, liked, activeBrush, tooltip);
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static bool OpensFavoriteSetup(QQMusicFavoritePhase phase, string? sourceId) =>
        phase is QQMusicFavoritePhase.Unconfigured or QQMusicFavoritePhase.LoginExpired or QQMusicFavoritePhase.SpotifySetup
        || (phase == QQMusicFavoritePhase.ClientUnavailable && NetEaseTransport.IsSource(sourceId));

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            _appliedFavoriteVisual = null;
            ApplySnapshot(_snapshot);
            if (_lastFavoriteState is { } fav)
                ApplyFavoriteState(fav);
        });
    }

    private void UpdateCardClip()
    {
        if (CardSurface.ActualWidth > 0 && CardSurface.ActualHeight > 0)
            CardClipGeometry.Rect = new Rect(0, 0, CardSurface.ActualWidth, CardSurface.ActualHeight);
    }

    private void CardSurface_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateCardClip();

    private void CardSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
            return;

        try
        {
            DragMove();
            PersistCurrentPosition();
        }
        catch (InvalidOperationException)
        {
            // Ignore transient mouse release during drag start.
        }
    }

    private void PersistCurrentPosition()
    {
        if (_isClosing || _isAutoSecondarySession || !double.IsFinite(Left) || !double.IsFinite(Top))
            return;

        _settingsUpdateInFlight = true;
        try
        {
            var current = SettingsManager.Current.DesktopCard;
            SettingsManager.SetDesktopCardSettings(current with { Left = Math.Round(Left, 1), Top = Math.Round(Top, 1) });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
    }

    private bool IsInsideInteractiveControl(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is ButtonBase or Slider or Thumb ||
                ReferenceEquals(current, BarProgressHitHost) ||
                ReferenceEquals(current, SquareProgressHitHost))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        bool anim = SystemParameters.ClientAreaAnimation;
        var dur = TimeSpan.FromMilliseconds(160);
        switch (_activeStyle)
        {
            case DesktopCardStyle.FlagshipWidescreen:
                GlassControlMotion.Animate(WideTopActionsHost, OpacityProperty, 0.98, dur, anim);
                break;
            case DesktopCardStyle.MinimalLyricBar:
                GlassControlMotion.Animate(BarUtilityActionsHost, OpacityProperty, 0.96, dur, anim);
                break;
            case DesktopCardStyle.SquareSleeve:
                GlassControlMotion.Animate(SquareTopActionsHost, OpacityProperty, 0.98, dur, anim);
                _squareHoverVersion++;
                SquareHoverOverlay.Visibility = Visibility.Visible;
                SquareHoverTransportHost.IsHitTestVisible = true;
                GlassControlMotion.Animate(SquareHoverOverlay, OpacityProperty, 1.0, dur, anim);
                break;
            default:
                GlassControlMotion.Animate(TopActionsHost, OpacityProperty, 0.96, dur, anim);
                break;
        }
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        bool anim = SystemParameters.ClientAreaAnimation;
        var dur = TimeSpan.FromMilliseconds(220);
        switch (_activeStyle)
        {
            case DesktopCardStyle.FlagshipWidescreen:
                GlassControlMotion.Animate(WideTopActionsHost, OpacityProperty, 0.58, dur, anim);
                break;
            case DesktopCardStyle.MinimalLyricBar:
                GlassControlMotion.Animate(BarUtilityActionsHost, OpacityProperty, 0.48, dur, anim);
                break;
            case DesktopCardStyle.SquareSleeve:
                GlassControlMotion.Animate(SquareTopActionsHost, OpacityProperty, 0.56, dur, anim);
                break;
            default:
                GlassControlMotion.Animate(TopActionsHost, OpacityProperty, 0.56, dur, anim);
                break;
        }
        if (!_isResizing)
            ClearHoveredResizeIndicators();

        SquareHoverTransportHost.IsHitTestVisible = false;
        if (SquareHoverOverlay.Visibility == Visibility.Visible)
        {
            int hoverVersion = ++_squareHoverVersion;
            if (!anim)
            {
                SquareHoverOverlay.BeginAnimation(OpacityProperty, null);
                SquareHoverOverlay.Opacity = 0.0;
                SquareHoverOverlay.Visibility = Visibility.Collapsed;
            }
            else
            {
                GlassControlMotion.Animate(SquareHoverOverlay, OpacityProperty, 0.0, dur, true, completed: () =>
                {
                    if (!_isClosing && hoverVersion == _squareHoverVersion && !SquareHoverTransportHost.IsHitTestVisible)
                        SquareHoverOverlay.Visibility = Visibility.Collapsed;
                });
            }
        }
    }

    private async void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_snapshot.IsConnected || e.Delta == 0)
            return;

        e.Handled = true;
        int steps = e.Delta > 0 ? 1 : -1;
        try
        {
            var result = await _audioInteractionService.AdjustCurrentMediaVolumeDetailedAsync(steps);
            if (result.VolumePercent is { } percent)
                ShowVolumeFeedbackPill(percent);
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("DesktopCard", $"音量调节失败 / volume adjust failed: {ex.Message}");
        }
    }

    private void ShowVolumeFeedbackPill(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        VolumeFeedbackText.Text = $"{clamped}%";
        VolumeFeedbackFill.Width = 54.0 * (clamped / 100.0);
        VolumeFeedbackIcon.Symbol = clamped == 0
            ? SymbolRegular.SpeakerMute20
            : clamped < 45
                ? SymbolRegular.Speaker120
                : SymbolRegular.Speaker220;

        _volumePillVersion++;
        _volumePillHideTimer.Stop();
        _volumePillHideTimer.Start();
        VolumeFeedbackPill.Visibility = Visibility.Visible;
        GlassControlMotion.Animate(VolumeFeedbackPill, OpacityProperty, 1.0, TimeSpan.FromMilliseconds(140), SystemParameters.ClientAreaAnimation);
    }

    private void HideVolumeFeedbackPill()
    {
        int hideVersion = _volumePillVersion;
        if (!SystemParameters.ClientAreaAnimation)
        {
            VolumeFeedbackPill.BeginAnimation(OpacityProperty, null);
            VolumeFeedbackPill.Opacity = 0;
            VolumeFeedbackPill.Visibility = Visibility.Collapsed;
            return;
        }
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        anim.Completed += (_, _) =>
        {
            if (hideVersion == _volumePillVersion && !_volumePillHideTimer.IsEnabled)
                VolumeFeedbackPill.Visibility = Visibility.Collapsed;
        };
        VolumeFeedbackPill.BeginAnimation(OpacityProperty, anim);
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _snapshot.IsConnected && _snapshot.CanPlayPause)
        {
            e.Handled = true;
            await _mediaSessionService.TogglePlayPauseAsync();
        }
        else if (e.Key == Key.Left && _snapshot.IsConnected && _snapshot.CanSkipPrevious)
        {
            e.Handled = true;
            await _mediaSessionService.SkipPreviousAsync();
        }
        else if (e.Key == Key.Right && _snapshot.IsConnected && _snapshot.CanSkipNext)
        {
            e.Handled = true;
            await _mediaSessionService.SkipNextAsync();
        }
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        bool next = !Topmost;
        Topmost = next;
        UpdatePinVisual(next);
        if (_isAutoSecondarySession)
            return;

        _settingsUpdateInFlight = true;
        try
        {
            SettingsManager.SetDesktopCardSettings(SettingsManager.Current.DesktopCard with { Topmost = next });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
    }

    private void FocusModeButton_Click(object sender, RoutedEventArgs e)
    {
        StyleSwitcherPopup.IsOpen = false;
        var anchor = sender as FrameworkElement ?? FocusModeButton;
        FocusFlightTransitionWindow.ShowTargetPickerNear(
            this,
            anchor,
            _activeColorField,
            target => FocusFlightTransitionWindow.FlyFromElement(
                this,
                CardDeck,
                _mediaSessionService,
                _activeColorField,
                startCornerRadius: _activeSpec.CornerRadius,
                dismissSourceWindow: false,
                target: target));
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isAutoSecondarySession)
        {
            _autoHideVersion++;
            _isAutoHideInFlight = false;
            _isAutoSecondarySession = false;
            _autoSecondaryMonitor = null;
            _autoSecondaryWorkAreaDip = null;
            AutoSecondaryDismissedByUser?.Invoke(this, EventArgs.Empty);
            Close();
            return;
        }

        PersistCurrentPosition();
        _settingsUpdateInFlight = true;
        try
        {
            SettingsManager.SetDesktopCardSettings(SettingsManager.Current.DesktopCard with { IsOpen = false });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
        Close();
    }

    private async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot.IsConnected && _snapshot.CanPlayPause)
            await _mediaSessionService.TogglePlayPauseAsync();
    }

    private async void PreviousButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot.IsConnected && _snapshot.CanSkipPrevious)
            await _mediaSessionService.SkipPreviousAsync();
    }

    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot.IsConnected && _snapshot.CanSkipNext)
            await _mediaSessionService.SkipNextAsync();
    }

    private async void RepeatButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot.IsConnected)
            await _mediaSessionService.CycleRepeatModeAsync(_snapshot.SourceId);
    }

    private async void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_lastFavoriteState is not { } state)
                return;
            if (OpensFavoriteSetup(state.Phase, _snapshot.SourceId))
            {
                Application.Current.Windows.OfType<MainWindow>().FirstOrDefault()?.OpenFavoriteSetupSettings();
                return;
            }
            await _qqMusicFavorite.ToggleLikeAsync(state);
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("DesktopCard", $"红心点击异常 / heart click error: {ex.Message}");
        }
    }

    private void LyricsToggleButton_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingLyricsToggle || _isClosing) return;
        bool visible = sender is ToggleButton tb && tb.IsChecked == true;
        _updatingLyricsToggle = true;
        try
        {
            LyricsToggleButton.IsChecked = visible;
            WideLyricsToggleButton.IsChecked = visible;
        }
        finally
        {
            _updatingLyricsToggle = false;
        }

        ApplyStyleAndScaleGeometry(_activeStyle, _activeScale, visible, _hideArtwork, reposition: false);
        if (_isAutoSecondarySession)
            PlaceForAutoSecondarySession(showWindow: false);
        UpdateLyricsToggleTooltip(visible);
        UpdateTimingAndLyrics(forceLyricUpdate: true);

        _settingsUpdateInFlight = true;
        try
        {
            SettingsManager.SetDesktopCardSettings(SettingsManager.Current.DesktopCard with { LyricsVisible = visible });
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
    }

    private async void PrevLyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_prevLyricSeekSeconds is { } target)
            await CommitDesktopSeekAsync(target);
    }

    private async void NextLyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_nextLyricSeekSeconds is { } target)
            await CommitDesktopSeekAsync(target);
    }

    private void ArtworkPlaybackButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!ArtworkPlaybackButton.IsEnabled || !SystemParameters.ClientAreaAnimation) return;
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleXProperty, 0.975, TimeSpan.FromMilliseconds(90), true);
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleYProperty, 0.975, TimeSpan.FromMilliseconds(90), true);
    }

    private void ArtworkPlaybackButton_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleXProperty, 1.0, TimeSpan.FromMilliseconds(160), SystemParameters.ClientAreaAnimation);
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleYProperty, 1.0, TimeSpan.FromMilliseconds(160), SystemParameters.ClientAreaAnimation);
    }

    private void ArtworkActionInputChanged(object sender, RoutedEventArgs e)
    {
        bool show = ArtworkPlaybackButton.IsEnabled && (ArtworkPlaybackButton.IsMouseOver || ArtworkPlaybackButton.IsKeyboardFocused);
        GlassControlMotion.Animate(ArtworkHoverOverlay, OpacityProperty, show ? 1.0 : 0.0, TimeSpan.FromMilliseconds(160), SystemParameters.ClientAreaAnimation);
    }

    private void ArtworkPlaybackButton_MouseLeave(object sender, MouseEventArgs e)
    {
        ArtworkPlaybackButton_PreviewMouseLeftButtonUp(sender, null!);
        ArtworkActionInputChanged(sender, e);
    }

    private void ArtworkActionStateChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        ArtworkActionInputChanged(sender, new RoutedEventArgs());

    private void ProgressSlider_MouseEnter(object sender, MouseEventArgs e) =>
        _mediaSessionService.PrewarmSeekTarget();

    private void ProgressSlider_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsEnabled || _snapshot.Duration <= 0.1 || slider.ActualWidth <= 1)
            return;

        if (!slider.CaptureMouse())
            return;
        slider.Focus();
        e.Handled = true;
        _seekDispatchVersion++;
        _seekConfirmation.Cancel();
        _isSeeking = true;
        _lastScrubLyricPreviewTicks = 0;
        _mediaSessionService.PrewarmSeekTarget();
        UpdateDesktopSliderFromPointer(slider, e.GetPosition(slider).X, updateLyrics: true);
    }

    private void UpdateDesktopSliderFromPointer(Slider slider, double pointerX, bool updateLyrics)
    {
        if (slider.ActualWidth <= 1 || _snapshot.Duration <= 0.1)
            return;
        double ratio = Math.Clamp(pointerX / slider.ActualWidth, 0, 1);
        _updatingSlider = true;
        try
        {
            ProgressSlider.Value = ratio;
            WideProgressSlider.Value = ratio;
        }
        finally { _updatingSlider = false; }

        double seconds = ratio * _snapshot.Duration;
        string pos = FormatClock(seconds);
        PositionText.Text = pos;
        WidePositionText.Text = pos;

        if (updateLyrics)
        {
            long nowTicks = Stopwatch.GetTimestamp();
            if (_lastScrubLyricPreviewTicks == 0 ||
                Stopwatch.GetElapsedTime(_lastScrubLyricPreviewTicks, nowTicks).TotalMilliseconds >= 55.0)
            {
                _lastScrubLyricPreviewTicks = nowTicks;
                UpdateTimingAndLyrics(forceLyricUpdate: false);
            }
        }
    }

    private void ProgressSlider_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Slider slider || slider.ActualWidth <= 1 || _snapshot.Duration <= 0.1)
            return;
        double pointerX = e.GetPosition(slider).X;
        double ratio = Math.Clamp(pointerX / slider.ActualWidth, 0, 1);
        if (ReferenceEquals(slider, ProgressSlider))
        {
            double hoverTarget = ratio * _snapshot.Duration;
            int hoverSec = double.IsFinite(hoverTarget) && hoverTarget > 0 ? (int)Math.Floor(hoverTarget) : 0;
            if (hoverSec != _lastHoverClockSeconds)
            {
                _lastHoverClockSeconds = hoverSec;
                ProgressHoverTime.Text = FormatClockSeconds(hoverSec);
            }
        }

        if (_isSeeking && e.LeftButton == MouseButtonState.Pressed && slider.IsEnabled)
        {
            UpdateDesktopSliderFromPointer(slider, pointerX, updateLyrics: true);
        }
    }

    private async void ProgressSlider_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || !_isSeeking || !slider.IsEnabled || _snapshot.Duration <= 0.1)
            return;

        double ratio = slider.ActualWidth > 1
            ? Math.Clamp(e.GetPosition(slider).X / slider.ActualWidth, 0, 1)
            : slider.Value;
        e.Handled = true;
        _isSeeking = false;
        _lastScrubLyricPreviewTicks = 0;
        if (slider.IsMouseCaptured)
            slider.ReleaseMouseCapture();
        await CommitDesktopSeekAsync(ratio * _snapshot.Duration);
    }

    private void ProgressSlider_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isSeeking) return;
        _isSeeking = false;
        _lastScrubLyricPreviewTicks = 0;
        UpdateTimingAndLyrics(forceLyricUpdate: false);
    }

    private async void ProgressSlider_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsEnabled || _snapshot.Duration <= 0.1)
            return;

        double delta = e.Key switch
        {
            Key.Left => -5.0,
            Key.Right => 5.0,
            _ => 0
        };
        if (delta == 0) return;
        e.Handled = true;
        double next = Math.Clamp(ResolveLivePositionSeconds() + delta, 0, _snapshot.Duration);
        await CommitDesktopSeekAsync(next);
    }

    private async Task CommitDesktopSeekAsync(double targetSeconds)
    {
        if (_isClosing || !_snapshot.CanSeek || _snapshot.Duration <= 0.1)
            return;

        var dispatch = ++_seekDispatchVersion;
        var track = _snapshot;
        if (_mediaSessionService.CurrentSnapshot is not { } current || !PanelSeekConfirmation.SameTrack(track, current))
        {
            _seekConfirmation.Cancel();
            SyncTickTimerState();
            UpdateTimingAndLyrics(forceLyricUpdate: false);
            return;
        }

        double clamped = Math.Clamp(targetSeconds, 0, track.Duration);
        var request = _seekConfirmation.Begin(track, clamped, DateTimeOffset.UtcNow);
        if (request == 0)
            return;
        SyncTickTimerState();
        UpdateTimingAndLyrics(forceLyricUpdate: false);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_interactionLifetime.Token);
            timeout.CancelAfter(PanelSeekConfirmation.ConfirmationTimeout);
            var token = timeout.Token;
            bool CurrentRequest() => !token.IsCancellationRequested && !_isClosing && dispatch == _seekDispatchVersion;
            var result = SeekDispatchResult.PendingAsync;
            var executed = await _seekCommandQueue.RunAsync(
                async () =>
                {
                    result = await _mediaSessionService.SeekWithReadbackAsync(clamped, CurrentRequest);
                    return true;
                },
                () => CurrentRequest() &&
                _mediaSessionService.CurrentSnapshot is { } selected && PanelSeekConfirmation.SameTrack(track, selected),
                token).WaitAsync(token);

            if (!executed || _isClosing || dispatch != _seekDispatchVersion)
                return;

            if (result == SeekDispatchResult.Verified &&
                _mediaSessionService.CurrentSnapshot is { } confirmed &&
                PanelSeekConfirmation.SameTrack(track, confirmed))
            {
                _seekConfirmation.Cancel();
                if (ReferenceEquals(_snapshot, confirmed) || Equals(_snapshot, confirmed))
                {
                    UpdateTimingAndLyrics(forceLyricUpdate: false);
                    SyncTickTimerState();
                }
                else
                {
                    SyncTickTimerState();
                    ApplySnapshot(confirmed);
                }
            }
            else if (result == SeekDispatchResult.Failed && _seekConfirmation.Fail(request))
            {
                SyncTickTimerState();
                UpdateTimingAndLyrics(forceLyricUpdate: false);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_isClosing && dispatch == _seekDispatchVersion && _seekConfirmation.Fail(request))
            {
                SyncTickTimerState();
                UpdateTimingAndLyrics(forceLyricUpdate: false);
            }
        }
        catch (Exception ex)
        {
            if (!_isClosing && dispatch == _seekDispatchVersion && _seekConfirmation.Fail(request))
            {
                SyncTickTimerState();
                UpdateTimingAndLyrics(forceLyricUpdate: false);
            }
            Debug.WriteLine($"[DesktopMusicCardWindow] Seek failed: {ex.Message}");
        }
    }

    private void ProgressSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSlider || sender is not Slider slider || !slider.IsMouseCaptureWithin)
            return;
        _isSeeking = true;
        string pos = FormatClock(e.NewValue * _snapshot.Duration);
        PositionText.Text = pos;
        WidePositionText.Text = pos;
    }

    private static string FormatClock(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            seconds = 0;
        return FormatClockSeconds((int)Math.Floor(seconds));
    }

    private static string FormatClockSeconds(int totalSeconds)
    {
        if (totalSeconds < 0) totalSeconds = 0;
        int mins = totalSeconds / 60;
        int secs = totalSeconds % 60;
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", mins, secs);
    }
}

internal readonly record struct DesktopCardWindowFrameSpec(
    bool UseClientAreaBorderTemplate,
    bool ClearWindowBorderBrushAndThickness,
    bool ClearWindowChrome,
    bool DisableDwmNonClientRendering,
    bool StripNativeBorderStyles,
    bool PreservePerPixelTransparency);

internal static class DesktopCardWindowFramePolicy
{
    // WS_CAPTION (0x00C00000 = WS_BORDER | WS_DLGFRAME) | WS_THICKFRAME (0x00040000)
    internal const int NativeFrameStyleMask = 0x00C4_0000;

    internal static DesktopCardWindowFrameSpec Resolve(bool isWindows11OrNewer) =>
        new(
            UseClientAreaBorderTemplate: false,
            ClearWindowBorderBrushAndThickness: true,
            ClearWindowChrome: true,
            DisableDwmNonClientRendering: !isWindows11OrNewer,
            StripNativeBorderStyles: !isWindows11OrNewer,
            PreservePerPixelTransparency: true);

    internal static int SanitizeWindowStyle(int currentStyle, bool isWindows11OrNewer) =>
        isWindows11OrNewer ? currentStyle : (currentStyle & ~NativeFrameStyleMask);
}
