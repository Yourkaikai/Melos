using System.ComponentModel;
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
    private readonly PlaybackButtonPress _buttonPress;
    private readonly AudioInteractionService _audioInteractionService;
    private readonly QQMusicFavoriteService _qqMusicFavorite;
    private readonly LyricLinePresenter _lyricPresenter = new();
    private readonly DispatcherTimer _tickTimer;
    private readonly DispatcherTimer _volumePillHideTimer;
    private readonly DispatcherTimer _resizeBadgeHideTimer;

    private MediaSnapshot _snapshot = MediaSnapshot.Disconnected;
    private QQMusicFavoriteState? _lastFavoriteState;
    private (QQMusicFavoriteState State, bool IsConnected, string? SourceId, Color HeartActive, Color DockInk, bool NeutralInk)? _appliedFavoriteVisual;
    private ImageSource? _paletteArtwork;
    private PanelColorFieldPolicy.CardAlbum _paletteAlbum;
    private bool _hasPalette;
    private bool _hasCurrentLyric;
    private string? _appliedLyricColor;
    private PanelColorFieldPolicy.ColorFieldPalette _activeColorField =
        PanelColorFieldPolicy.BuildFromColor(Color.FromRgb(0x28, 0x36, 0x52), null, isLightCover: false, isChromatic: true);

    private LyricLine? _activeLyricLine;
    private double? _prevLyricSeekSeconds;
    private double? _nextLyricSeekSeconds;
    private readonly PanelSeekConfirmation _seekConfirmation = new();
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
    private GradFlowMaterialSettings? _desktopFlowMaterial;
    private DesktopCardSettings _desktopAppearance = DesktopCardSettings.Default;
    private Color _appliedSolidSurfaceColor = SolidCardThemePalette.ParseSolidColor(FullPanelPresentationSettings.DefaultSolidBackgroundColorHex);
    private bool _appliedSolidFollowArtwork = true;
    private bool _appliedFocusPalette;
    private bool _isAutoSecondarySession;
    private bool _isAutoHideInFlight;
    private DisplayMonitorInfo? _autoSecondaryMonitor;
    private Rect? _autoSecondaryWorkAreaDip;
    private Rect? _initialDesktopBounds;
    private bool _secondaryDpiRefreshPending;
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
        ShowActivated = !SettingsManager.Current.Interaction.DesktopCardClickThrough;
        FreezeStaticVisualBrushes();

        _mediaSessionService = mediaSessionService;
        _buttonPress = new PlaybackButtonPress(this, mediaSessionService, lyrics: selected =>
            selected.CanSeek && PanelSeekConfirmation.SameTrack(_snapshot, selected)
                ? new(_prevLyricSeekSeconds, _nextLyricSeekSeconds)
                : default, favorite: () => _lastFavoriteState);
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
        SystemParameters.StaticPropertyChanged += DesktopSystemParameters_Changed;
        SettingsManager.LyricsSettingsChanged += OnGlobalLyricsOrExperienceChanged;
        SettingsManager.TaskbarExperienceSettingsChanged += OnGlobalLyricsOrExperienceChanged;
        _pointerAvoidance.HiddenChanged += _ =>
        {
            if (_isClosing) return;
            SyncTickTimerState();
            SyncAmbientMotionSubscription();
        };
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
        FocusLyricsWindow.PresentationChanged += SyncFocusLayer;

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
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(RefitUserCard, DispatcherPriority.Loaded);
        ApplyDesktopInteraction();
        if (!_isAutoSecondarySession && _initialDesktopBounds is { } initial)
            DesktopCardNativePlacement.Apply(new WindowInteropHelper(this).Handle, initial);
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

        WindowHelper.MarkCardAsToolWindow(handle);
        source.AddHook(WndProc);
        source.DpiChanged += WindowHelper.OnPassiveWindowDpiChanged;
        _hwndSource = source;
        _wndProcHooked = true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmMouseActivate && (_isAutoSecondarySession || !IsHitTestVisible))
        {
            handled = true;
            return new IntPtr(MaNoActivate);
        }

        if (msg == NativeMethods.WM_DISPLAYCHANGE && !_isClosing)
            Dispatcher.InvokeAsync(() =>
            {
                if (_isClosing) return;
                CloseTurntableZoom();
                if (_isResizing) FinishActiveResize(persist: false);
                CancelScaleResetAnimation();
                CloseAllDesktopResizeStagesImmediate();
                if (!IsVisible || _isAutoHideInFlight || _isAutoSecondarySession ||
                    IsCardPullActive || WindowState != WindowState.Normal) return;
                var saved = SettingsManager.Current.DesktopCard;
                RefitUserCard();
                if (saved.Left.HasValue && saved.Top.HasValue &&
                    !SavedDisplayMissing(saved))
                    RestorePosition(saved);
                else
                    EnsurePlacementOnVisibleWorkArea();
            }, DispatcherPriority.Background);

        return IntPtr.Zero;
    }

    private bool IsDesktopPositionLocked => SettingsManager.Current.Interaction.DesktopCardPositionLocked;

    internal static int ResolveDesktopInputStyle(int current, bool clickThrough, bool noActivate)
    {
        int style = current & ~(NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE);
        if (clickThrough) style |= NativeMethods.WS_EX_TRANSPARENT;
        if (clickThrough || noActivate) style |= NativeMethods.WS_EX_NOACTIVATE;
        return style;
    }

    private bool _restoringOnStartup;

    // A restored card may be clickable without taking focus from a game or editor on sign-in.
    internal void ShowCard(bool onStartup)
    {
        if (!onStartup)
        {
            Show();
            return;
        }

        // SourceInitialized applies the input policy again inside Show().
        bool activate = ShowActivated;
        _restoringOnStartup = true;
        try
        {
            ShowActivated = false;
            Show();
        }
        finally
        {
            _restoringOnStartup = false;
            ShowActivated = activate;
        }
    }

    private void ApplyDesktopInteraction()
    {
        if (_isClosing || IsCardPullActive) return;
        var settings = SettingsManager.Current.Interaction;
        bool pass = settings.DesktopCardClickThrough;
        if (pass || !settings.AvoidPointerOnDesktop)
            _pointerAvoidance.Restore();
        if (pass || settings.DesktopCardPositionLocked)
        {
            if (_isResizing) CancelActiveResize();
            _deck?.CancelMove();
        }
        if (pass && IsHitTestVisible)
        {
            _deck?.Cancel();
            CloseTurntableZoom();
            StyleSwitcherPopup.IsOpen = false;
            if (_isSeeking) CancelDesktopSeek();
            if (Mouse.Captured is DependencyObject captured && Window.GetWindow(captured) == this)
                Mouse.Capture(null);
        }
        ResizeHandlesOverlay.IsHitTestVisible = !pass && !settings.DesktopCardPositionLocked;
        IsHitTestVisible = !pass;
        ShowActivated = !pass && !_isAutoSecondarySession && !_restoringOnStartup;

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        int current = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
        int style = ResolveDesktopInputStyle(current, pass, _isAutoSecondarySession);
        if (_pointerAvoidance.IsHidden) style |= NativeMethods.WS_EX_TRANSPARENT;
        if (style != current)
            NativeMethods.SetWindowLong(handle, NativeMethods.GWL_EXSTYLE, style);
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

    private void RefitUserCard()
    {
        if (_isClosing || _isAutoSecondarySession || IsCardPullActive || _isResizing || !IsLoaded) return;
        if (ResolveEffectiveGeometrySpec(_activeStyle, _activeScale, _lyricsVisible, _hideArtwork) == _activeSpec) return;
        ApplyStyleAndScaleGeometry(_activeStyle, _activeScale, _lyricsVisible, _hideArtwork, reposition: false);
        EnsurePlacementOnVisibleWorkArea();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isClosing) return;
        UpdateCardClip();
        if (_isAutoSecondarySession)
            PlaceForAutoSecondarySession();
        else if (!IsCardPullActive)
        {
            if (_initialDesktopBounds is { } initial)
                DesktopCardNativePlacement.Apply(new WindowInteropHelper(this).Handle, initial);
            EnsurePlacementOnVisibleWorkArea();
        }
        RefitUserCard();
        _initialDesktopBounds = null;
        SyncTickTimerState();
        SyncAmbientMotionSubscription();
        SyncFocusLayer();
        if (!IsCardPullActive) PlayEntranceMotion();
    }

    private void OnPresentationSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (_isClosing) return;
        if (e.PropertyName is null or nameof(AppSettings.Interaction))
        {
            if (Dispatcher.CheckAccess()) ApplyDesktopInteraction();
            else Dispatcher.InvokeAsync(ApplyDesktopInteraction);
        }
        if (e.PropertyName is null or nameof(AppSettings.FullPanelPresentation))
            RefreshCardPresentation(contrastChanged: false);
    }

    private void DesktopSystemParameters_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation))
            RefreshCardPresentation(contrastChanged: true);
    }

    private void RefreshCardPresentation(bool contrastChanged)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            if (contrastChanged)
            {
                // An idle track can keep the same cover and material throughout the system change.
                _hasPalette = false;
                RefreshDesktopResizeCursors();
                SyncStandbyContrast(SystemParameters.HighContrast);
            }
            ApplyColorFieldAppearance(animate: !contrastChanged && IsVisible);
            _deck?.InvalidateVisual();
            _zoomDeck?.InvalidateVisual();
            SyncDesktopMelody();
            SyncDitherGrain();
            ApplyWidescreenDrumRestPose();
            if (!HardwarePerformanceTierPolicy.CurrentBudget.AllowAmbientOrbDrift) ResetAmbientPose();
            SyncAmbientMotionSubscription();
        });
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _pointerAvoidance.Restore();
        _deck?.StopPullMotion();
        _deck?.DetachPress();
        _zoomDeck?.DetachPress();
        CloseTurntableZoom();
        _deck?.Cancel();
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
            _hwndSource.DpiChanged -= WindowHelper.OnPassiveWindowDpiChanged;
            _wndProcHooked = false;
            _hwndSource = null;
        }
        _tickTimer.Stop();
        _tickTimer.Tick -= TickTimer_Tick;
        _volumePillHideTimer.Stop();
        _resizeBadgeHideTimer.Stop();
        _resizeBadgeHideTimer.Tick -= OnResizeBadgeHideTimerTick;
        StopAmbientMotion();
        DesktopGradFlow.ReleaseResources();

        _paletteArtwork = null;
        _wideLyricsCylinderFadeMask = null;
        _portraitLyricsCylinderFadeMask = null;
        if (WideLyricsStageHost is not null) WideLyricsStageHost.OpacityMask = null;
        if (LyricsFadeHost is not null) LyricsFadeHost.OpacityMask = null;
        _snapshot = MediaSnapshot.Disconnected;
        FinishSleeveTransition();
        _desktopMelody?.ReleaseResources();
        ArtworkImage.Source = null;
        WideArtworkImage.Source = null;
        BarArtworkImage.Source = null;
        SquareArtworkImage.Source = null;
        AlbumLightEffect.Sync(CardSurface, PanelBackgroundLayer, false);
        ColorFieldDitherGrain.Effect = null;
        ColorFieldDitherGrain.Fill = null;

        _mediaSessionService.SnapshotChanged -= OnSnapshotChanged;
        _qqMusicFavorite.StateChanged -= OnFavoriteStateChanged;
        SettingsManager.DesktopCardSettingsChanged -= OnDesktopCardSettingsChanged;
        SettingsManager.SettingsChanged -= OnPresentationSettingsChanged;
        SystemParameters.StaticPropertyChanged -= DesktopSystemParameters_Changed;
        SettingsManager.LyricsSettingsChanged -= OnGlobalLyricsOrExperienceChanged;
        SettingsManager.TaskbarExperienceSettingsChanged -= OnGlobalLyricsOrExperienceChanged;
        HardwarePerformanceTierPolicy.TierChanged -= OnPerformanceTierChanged;
        if (MemoryPruneCoordinator.Current is { } pruneCoordinator)
            pruneCoordinator.LevelChanged -= OnPruneLevelChanged;
        Translations.LanguageChanged -= OnLanguageChanged;
        FocusLyricsWindow.PresentationChanged -= SyncFocusLayer;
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
            ApplyWidescreenDrumRestPose();
            if (!HardwarePerformanceTierPolicy.CurrentBudget.AllowAmbientOrbDrift) ResetAmbientPose();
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
            if (_pruneLevel >= MemoryPruneLevel.DisplayOff) _pointerAvoidance.Restore();
            SyncTickTimerState();
            SyncAmbientMotionSubscription();
        });
    }

    private void SyncTickTimerState()
    {
        bool shouldTick = !_isClosing && !_pointerAvoidance.IsHidden && IsLoaded && IsVisible && WindowState != WindowState.Minimized &&
            _snapshot.IsConnected && (_snapshot.IsPlaying || _seekConfirmation.IsPending) &&
            _pruneLevel < MemoryPruneLevel.DisplayOff;
        if (shouldTick && !_tickTimer.IsEnabled)
            _tickTimer.Start();
        else if (!shouldTick && _tickTimer.IsEnabled)
            _tickTimer.Stop();
    }

    private static MotionProfile DesktopMotion => FullPanelPresentationPolicy.ResolveMotion(
        MotionPolicy.ResolveCurrent(), SettingsManager.Current.FullPanelPresentation);

    private void PlayEntranceMotion()
    {
        if (!DesktopMotion.UseDecorativeEffects)
            return;

        CardRoot.Opacity = 0;
        CardScale.ScaleX = 0.978;
        CardScale.ScaleY = 0.978;
        CardTranslate.Y = 7;

        var duration = TimeSpan.FromMilliseconds(330);
        CardRoot.BeginAnimation(OpacityProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(195)) { EasingFunction = EaseOutCubic }));
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(0.978, 1, duration) { EasingFunction = EaseOutCubic }));
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(0.978, 1, duration) { EasingFunction = EaseOutCubic }));
        CardTranslate.BeginAnimation(TranslateTransform.YProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(7, 0, duration) { EasingFunction = EaseOutCubic }));
    }

    // The lyric bar uses the same static, centered record as the capsule at this size.
    private StandbySleeveArt? SpinningSleeve => _snapshot.Artwork is not null ? null : _activeStyle switch
    {
        DesktopCardStyle.SquareSleeve => SquareStandbySleeve,
        DesktopCardStyle.MinimalLyricBar => null,
        _ when _hideArtwork => null,
        DesktopCardStyle.LandscapeVinyl => null,
        DesktopCardStyle.FlagshipWidescreen => WideStandbySleeve,
        _ => StandbySleeveVisual
    };

    private bool SleeveCoversBackground => _activeStyle == DesktopCardStyle.SquareSleeve && _snapshot.Artwork is not null;
    private bool ShowsAmbientOrbs => _appliedVisualTheme != PlayerVisualTheme.SolidColor &&
        _desktopFlowMaterial is null && !SleeveCoversBackground;
    private bool CanAdvanceDesktopFlow => _desktopFlowMaterial is not null &&
        DesktopGradFlow.CanAdvanceFromHost(SettingsManager.Current.FullPanelPresentation.MotionIntensityPercent / 100d);

    internal static bool AllowsDesktopFrames(MemoryPruneLevel level, bool playing, bool visible, bool allowDrift, int fps) =>
        level == MemoryPruneLevel.None && playing && visible && allowDrift && fps > 0;

    private void SyncAmbientMotionSubscription()
    {
        var budget = HardwarePerformanceTierPolicy.CurrentBudget;
        bool orbsVisible = ShowsAmbientOrbs && budget.AllowAmbientOrbDrift;
        int contentFps = budget.AmbientOrbTargetFps > 0 ? budget.AmbientOrbTargetFps : 20;
        bool shouldRun = AllowsDesktopFrames(_pruneLevel, _snapshot.IsConnected && _snapshot.IsPlaying,
            !_isClosing && !_pointerAvoidance.IsHidden && IsVisible && WindowState != WindowState.Minimized, DesktopMotion.UseContinuousMotion, contentFps) &&
            (orbsVisible || CanAdvanceDesktopFlow || SpinningSleeve is not null || AnimatesDesktopMelody || ShowsRecord || AnimatesDeck) &&
            DesktopMotion.UseContinuousMotion;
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

    private void ResetAmbientPose()
    {
        ColorOrb1Shift.X = ColorOrb1Shift.Y = ColorOrb2Shift.X = ColorOrb2Shift.Y = 0;
        ColorOrb3Shift.X = ColorOrb3Shift.Y = 0;
        if (ColorFieldDitherGrain.Effect is SilverLightEffect silver) silver.Move(0, 0);
        if (SpinningSleeve is { } sleeve) sleeve.SheenAngle = 0;
    }

    private void StopAmbientMotion()
    {
        if (!_ambientSubscribed) return;
        CompositionTarget.Rendering -= OnAmbientRendering;
        _ambientSubscribed = false;
        ResetAmbientPose();
        if (!_isClosing && ShowsDesktopMelody)
            _desktopMelody!.SetReducedMotionPose(_snapshot.IsPlaying, isInterlude: false);
    }

    private void OnAmbientRendering(object? sender, EventArgs e)
    {
        var budget = HardwarePerformanceTierPolicy.CurrentBudget;
        bool orbsVisible = ShowsAmbientOrbs && budget.AllowAmbientOrbDrift;
        int contentFps = budget.AmbientOrbTargetFps > 0 ? budget.AmbientOrbTargetFps : 20;
        var sleeve = SpinningSleeve;
        if (!AllowsDesktopFrames(_pruneLevel, _snapshot.IsConnected && _snapshot.IsPlaying,
                !_isClosing && !_pointerAvoidance.IsHidden && IsVisible && WindowState != WindowState.Minimized, DesktopMotion.UseContinuousMotion, contentFps) ||
            (!orbsVisible && !CanAdvanceDesktopFlow && sleeve is null && !AnimatesDesktopMelody && !ShowsRecord && !AnimatesDeck))
        {
            StopAmbientMotion();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (now < _nextAmbientFrameTicks)
            return;

        long frameInterval = Stopwatch.Frequency / contentFps;
        _nextAmbientFrameTicks = Math.Max(_nextAmbientFrameTicks + frameInterval, now + frameInterval / 4);
        double dt = Math.Clamp(Stopwatch.GetElapsedTime(_lastAmbientFrameTicks, now).TotalSeconds, 0.0, 0.1);
        _lastAmbientFrameTicks = now;
        _ambientPhase += dt;
        if (_desktopFlowMaterial is not null)
            DesktopGradFlow.AdvanceFromHost(dt, SettingsManager.Current.FullPanelPresentation.MotionIntensityPercent / 100d);
        (_zoomDeck ?? _deck)?.Spin(dt);
        if (ShowsRecord)
            RecordSpin.Angle = (RecordSpin.Angle + dt * 20) % 360;
        if (AnimatesDesktopMelody)
        {
            // The desktop card has no audio capture session. Use the shared quiet fallback, never fake FFT data.
            var strength = SettingsManager.Current.FullPanelPresentation.MotionIntensityPercent / 100d;
            _desktopMelody!.UpdateFrame([], audioAvailable: false, playing: true, deltaSeconds: dt, motionStrength: strength);
        }

        // Gentle Rothko aurora breathing across the 3 light orbs (skipped when full-bleed SquareSleeve cover occludes them).
        if (orbsVisible)
        {
            double motion = SettingsManager.Current.FullPanelPresentation.MotionIntensityPercent / 100d;
            double phase = _ambientPhase * (Math.Tau / 24);
            if (ColorFieldDitherGrain.Effect is SilverLightEffect silver)
                silver.Move(Math.Sin(phase) * motion, Math.Cos(phase) * motion);
            else
            {
                ColorOrb1Shift.X = Math.Sin(phase) * 18 * motion;
                ColorOrb1Shift.Y = Math.Cos(phase) * 14 * motion;
                ColorOrb2Shift.X = Math.Cos(phase + 1.1) * 20 * motion;
                ColorOrb2Shift.Y = Math.Sin(phase + .6) * 16 * motion;
                double reflection = _ambientPhase * (Math.Tau / 20);
                ColorOrb3Shift.X = Math.Sin(reflection) * 9 * motion;
                ColorOrb3Shift.Y = Math.Cos(reflection) * 6 * motion;
            }
        }

        if (sleeve is not null)
            sleeve.SheenAngle = (_ambientPhase * 18.0) % 360.0;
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
            ApplyDesktopInteraction();
        }

        _underFocus = false;
        Topmost = _isAutoSecondarySession || settings.Topmost;
        UpdatePinVisual(Topmost);
        SyncFocusLayer();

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
        // The enlarged deck belongs to the old monitor. Restore the real card
        // before a settings reset moves it, even if the style stays Turntable.
        if (shouldReposition) CloseTurntableZoom();
        _hasSavedPosition = settings.Left.HasValue && settings.Top.HasValue;

        CancelScaleResetAnimation();
        var previousStyle = _activeStyle;
        ApplyStyleAndScaleGeometry(settings.Style, settings.Scale, settings.LyricsVisible, settings.HideArtwork, shouldReposition);
        if (previousStyle != _activeStyle || _desktopAppearance.FollowPanelMotion != settings.FollowPanelMotion ||
            _desktopAppearance.Material != settings.Material || _desktopAppearance.SolidColor != settings.SolidColor ||
            _desktopAppearance.DarkTextOnClear != settings.DarkTextOnClear)
        {
            _desktopAppearance = settings;
            _hasPalette = false;
            ApplyColorFieldAppearance(animate: false);
            SyncAmbientMotionSubscription();
        }

        if (_isAutoSecondarySession)
        {
            PlaceForAutoSecondarySession(showWindow: false);
        }
        else if (shouldReposition)
        {
            RestorePosition(settings);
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
    internal void ShowAutoSecondaryForFullscreen(DisplayMonitorInfo secondaryMonitor) =>
        ShowAutoSecondary(secondaryMonitor, null);

    /// <summary>按 DIP 工作区临时展示非激活卡片。 / Show a passive card in a DIP work area.</summary>
    internal void ShowAutoSecondaryForFullscreen(Rect secondaryWorkAreaDip) =>
        ShowAutoSecondary(null, secondaryWorkAreaDip);

    private void ShowAutoSecondary(DisplayMonitorInfo? monitor, Rect? workAreaDip)
    {
        if (_isClosing) return;
        CancelPendingAutoHide(forceClearOpacityAnimation: true);
        _isAutoSecondarySession = true;
        _autoSecondaryMonitor = monitor;
        _initialDesktopBounds = null;
        _autoSecondaryWorkAreaDip = workAreaDip;
        ShowActivated = false;

        // The HWND must exist before the first mixed-DPI move. SetupInitialState can
        // otherwise activate a hidden window before SourceInitialized installs protection.
        var interop = new WindowInteropHelper(this);
        if (interop.Handle == IntPtr.Zero)
        {
            Left = SystemParameters.WorkArea.Left;
            Top = SystemParameters.WorkArea.Top;
            interop.EnsureHandle();
        }
        EnsureWndProcHooked();
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(RefitUserCard, DispatcherPriority.Loaded);
        ApplyDesktopInteraction();
        ApplyDesktopCardSettings(SettingsManager.Current.DesktopCard, reposition: false);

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

        if (!IsVisible || !DesktopMotion.UseTransitions || SystemParameters.HighContrast)
        {
            _isAutoHideInFlight = false;
            Close();
            return;
        }

        _isAutoHideInFlight = true;
        var fade = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = EaseOutCubic
        });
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
        ApplyDesktopInteraction();
        ApplyDesktopCardSettings(settings, reposition: settings.Left.HasValue && settings.Top.HasValue);
    }

    internal void RefreshAutoSecondaryMonitor(DisplayMonitorInfo monitor)
    {
        if (_isClosing || !_isAutoSecondarySession || _autoSecondaryMonitor == monitor)
            return;
        _autoSecondaryMonitor = monitor;
        _autoSecondaryWorkAreaDip = null;
        ApplyDesktopCardSettings(SettingsManager.Current.DesktopCard);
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
                DesktopCardNativePlacement.Apply(handle, physical, topmost: !_underFocus,
                    show: showWindow && IsVisible);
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

    private static DesktopCardWorkArea ToWorkArea(MonitorUtil.MonitorInfo monitor) =>
        new(new System.Drawing.Rectangle((int)monitor.workArea.X, (int)monitor.workArea.Y,
            (int)monitor.workArea.Width, (int)monitor.workArea.Height), monitor.dpiX, monitor.dpiY);

    private static DesktopCardWorkArea[] CurrentWorkAreas() => MonitorUtil.GetMonitors().Select(ToWorkArea).ToArray();

    private bool SavedDisplayMissing(DesktopCardSettings settings) =>
        settings.Left is { } left && settings.Top is { } top &&
        DesktopCardPlacementPolicy.IsTemporarilyOffscreen(left, top, NativeMethods.GetDpiForSystem(),
            _activeSpec.WindowWidth, _activeSpec.WindowHeight, CurrentWorkAreas());

    private void PersistLayout(DesktopCardSettings updated, bool userMoved = false)
    {
        _settingsUpdateInFlight = true;
        try
        {
            // A temporary fallback on the primary screen must not overwrite the
            // preferred monitor on a close, a resize or a style change.
            if (!_isAutoSecondarySession && !userMoved && SavedDisplayMissing(updated))
                SettingsManager.SetDesktopCardSettings(updated);
            else
                SettingsManager.SetDesktopCardSettings(_isAutoSecondarySession ? updated : CapturePosition(updated));
        }
        finally
        {
            _settingsUpdateInFlight = false;
        }
    }

    private DesktopCardSettings CapturePosition(DesktopCardSettings current)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !NativeMethods.GetWindowRect(handle, out var rect))
            return current;

        var saved = DesktopCardPlacementPolicy.Capture(new(rect.Left, rect.Top), NativeMethods.GetDpiForSystem());
        return current with { Left = saved.Left, Top = saved.Top };
    }

    private void RestorePosition(DesktopCardSettings settings)
    {
        uint systemDpi = NativeMethods.GetDpiForSystem();
        var work = SystemParameters.WorkArea;
        double defaultLeft = work.Right - _activeSpec.WindowWidth - 26;
        double defaultTop = Math.Max(work.Top + 24, work.Bottom - _activeSpec.WindowHeight - 20);
        var monitors = CurrentWorkAreas();
        var position = settings.Left is { } left && settings.Top is { } top
            ? DesktopCardPlacementPolicy.Restore(left, top, systemDpi, monitors)
            : null;
        position ??= DesktopCardPlacementPolicy.Restore(defaultLeft, defaultTop, systemDpi, []);
        if (position is not { } origin) return;
        var bounds = DesktopBoundsAt(origin, systemDpi, monitors);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            _initialDesktopBounds = bounds;
            var initial = DesktopCardPlacementPolicy.Capture(origin, systemDpi);
            Left = initial.Left;
            Top = initial.Top;
            return;
        }

        _initialDesktopBounds = null;
        DesktopCardNativePlacement.Apply(handle, bounds);
        EnsurePlacementOnVisibleWorkArea();
    }

    private Rect DesktopBoundsAt(System.Drawing.Point origin, uint systemDpi, DesktopCardWorkArea[] monitors)
    {
        var bounds = DesktopCardPlacementPolicy.WindowAt(origin, systemDpi,
            _activeSpec.WindowWidth, _activeSpec.WindowHeight, monitors);
        return new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }

    private void EnsurePlacementOnVisibleWorkArea()
    {
        if (_isClosing || _isAutoSecondarySession || IsCardPullActive || WindowState != WindowState.Normal)
            return;

        // 等 HWND 创建后，再比较同一坐标系的 Win32 窗口和屏幕；不要混用 WPF DIP。
        // Wait for the HWND, then compare native window/monitor pixels rather than mixed-DPI WPF coordinates.
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !NativeMethods.GetWindowRect(handle, out var rect))
            return;

        var window = System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        var monitors = CurrentWorkAreas();
        if (DesktopCardPlacementPolicy.FindRecoveryPosition(
            window, _activeSpec.WindowWidth, _activeSpec.WindowHeight, monitors) is { } position)
        {
            DesktopCardNativePlacement.Apply(handle,
                DesktopBoundsAt(position, NativeMethods.GetDpiForSystem(), monitors));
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

    private Image? _outgoingSleeve;
    private PanelMelodyStage? _desktopMelody;
    private bool ShowsDesktopMelody => _desktopMelody?.Parent is Grid;
    private bool AnimatesDesktopMelody => ShowsDesktopMelody && _desktopMelody!.ActiveStyle != PanelMelodyStyle.Dots;
    private bool AnimatesDeck => (_zoomDeck ?? _deck)?.NeedsFrames == true;

    private void FinishSleeveTransition()
    {
        if (_outgoingSleeve is not { } layer) return;
        _outgoingSleeve = null;
        layer.BeginAnimation(OpacityProperty, null);
        if (layer.Parent is Grid parent) parent.Children.Remove(layer);
        layer.Source = null;
    }

    private void BlendPreviousSleeve(ImageSource? incoming)
    {
        FinishSleeveTransition();
        if (!IsVisible || incoming is null || _snapshot.Artwork is null ||
            !DesktopMotion.UseDecorativeEffects ||
            _pruneLevel >= MemoryPruneLevel.DisplayOff) return;
        var image = _activeStyle switch
        {
            DesktopCardStyle.FlagshipWidescreen or DesktopCardStyle.LandscapeVinyl => WideArtworkImage,
            DesktopCardStyle.SquareSleeve => SquareArtworkImage,
            DesktopCardStyle.MinimalLyricBar => BarArtworkImage,
            _ => ArtworkImage
        };
        if (!image.IsVisible || image.Parent is not Grid parent) return;

        // Only the current sleeve dissolves. Text, controls and hit targets stay fixed.
        var layer = new Image { Source = image.Source, Stretch = image.Stretch, IsHitTestVisible = false };
        if (IsLandscape)
        {
            layer.RenderTransformOrigin = image.RenderTransformOrigin;
            layer.RenderTransform = RecordSpin;
        }
        RenderOptions.SetBitmapScalingMode(layer, BitmapScalingMode.HighQuality);
        parent.Children.Insert(parent.Children.IndexOf(image) + 1, layer);
        _outgoingSleeve = layer;
        var fade = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(325)) { EasingFunction = EaseOutCubic });
        fade.Completed += (_, _) => { if (_outgoingSleeve == layer) FinishSleeveTransition(); };
        layer.BeginAnimation(OpacityProperty, fade);
    }

    private void SyncDesktopMelody()
    {
        var style = SettingsManager.Current.FullPanelPresentation.MelodyStyle;
        Grid? host = style == PanelMelodyStyle.Off || !_snapshot.IsConnected || !_lyricsVisible || _snapshot.Lyrics?.Document.Lines.Count > 0
            ? null : _activeStyle switch
            {
                DesktopCardStyle.PortraitVinyl => PortraitMelodyHost,
                DesktopCardStyle.FlagshipWidescreen or DesktopCardStyle.LandscapeVinyl => WideMelodyHost,
                _ => null
            };
        if (_desktopMelody?.Parent is Grid previous && previous != host)
            previous.Children.Remove(_desktopMelody);
        LyricsFadeHost.Visibility = host == PortraitMelodyHost ? Visibility.Hidden : Visibility.Visible;
        WideLyricRowsStack.Visibility = host == WideMelodyHost ? Visibility.Hidden : Visibility.Visible;
        if (host is null) return;

        var stage = _desktopMelody ??= new PanelMelodyStage();
        if (stage.Parent is null) host.Children.Add(stage);
        stage.SetHighContrastMode(SystemParameters.HighContrast);
        stage.ConfigurePalette(_activeColorField, animate: false);
        stage.SetDotsInLyricLine(SettingsManager.Current.FullPanelPresentation.DotsInLyricLine);
        stage.SetStyle(PanelMelodyPolicy.ResolveEffectiveStyle(style,
            _snapshot.Title, _snapshot.Artist), animate: false);
        if (!_ambientSubscribed || !_snapshot.IsPlaying)
            stage.SetReducedMotionPose(_snapshot.IsPlaying, isInterlude: false);
    }

    private void HandleDesktopSeekSnapshotChange(MediaSnapshot snapshot)
    {
        // WPF can retain capture if the player restores seeking before it processes the disabled slider.
        if (!PanelSeekConfirmation.SameTrack(_snapshot, snapshot) ||
            (_isSeeking && !CanSeekProgress(snapshot, hairline: _activeHairlineProgressHost is not null)))
        {
            CancelDesktopSeek();
        }
    }

    private void CancelDesktopSeek()
    {
        _seekDispatchVersion++;
        _seekConfirmation.Cancel();
        DismissSeekFeedback();
        CancelActiveHairlineSeek();
        _isSeeking = false;
        _lastScrubLyricPreviewTicks = 0;
        if (ProgressSlider.IsMouseCaptured)
            ProgressSlider.ReleaseMouseCapture();
        if (WideProgressSlider.IsMouseCaptured)
            WideProgressSlider.ReleaseMouseCapture();
    }

    private void ApplySnapshot(MediaSnapshot snapshot)
    {
        if (_isClosing) return;
        HandleDesktopSeekSnapshotChange(snapshot);
        if (!ReferenceEquals(_snapshot.Artwork, snapshot.Artwork))
            BlendPreviousSleeve(snapshot.IsConnected ? snapshot.Artwork : null);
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
            : (connected ? string.Empty : Translations.Get("DesktopCard.IdleArtist"));

        SourceNameText.Text = sourceName;
        SourceNameText.Opacity = playing ? 0.92 : (connected ? 0.80 : 0.72);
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
            StandbySleeveVisual.TonearmEngagement = playing ? 1.0 : (connected ? 0.35 : 0.0);
        }

        PlayPauseIcon.IsPlaying = playing;
        ArtworkHoverPlayIcon.IsPlaying = playing;
        PlayButton.IsEnabled = connected && snapshot.CanPlayPause;
        PreviousButton.IsEnabled = connected && snapshot.CanSkipPrevious;
        NextButton.IsEnabled = connected && snapshot.CanSkipNext;
        RepeatButton.IsEnabled = connected && CanRepeat(snapshot);
        RepeatButton.Visibility = connected && !CanRepeat(snapshot) && MediaRepeatAvailability.ShouldHideWhenUnavailable(snapshot.SourceId)
            ? Visibility.Collapsed : Visibility.Visible;
        UpdateRepeatVisual(snapshot.RepeatMode);

        ProgressSlider.IsEnabled = CanSeekProgress(snapshot, hairline: false);
        SyncMultiStyleSnapshot(snapshot, connected, playing, hasCover, sourceName, title, artist);
        SyncLandscapeRecord(animate: true);
        UpdateTimingAndLyrics(forceLyricUpdate: true);
        ApplyFavoriteState(_qqMusicFavorite.CurrentState);
        ApplyColorFieldAppearance(animate: _hasPalette && IsVisible);
        SyncDesktopMelody();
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
        if (presentation.Outcome == PanelSeekOutcome.TimedOut)
            ShowSeekFeedback();
        return _snapshot.Duration > 0
            ? Math.Clamp(presentation.Position, 0, _snapshot.Duration)
            : TaskbarExperiencePolicy.GetLyricPosition(_snapshot, DateTimeOffset.UtcNow);
    }

    private void UpdateTimingAndLyrics(bool forceLyricUpdate)
    {
        double duration = Math.Max(0, _snapshot.Duration);
        var activeSlider = UsesWideStage ? WideProgressSlider : ProgressSlider;
        double position = _isSeeking
            ? activeSlider.Value * duration
            : ResolveLivePositionSeconds();

        _deck?.UpdatePlayback(position);
        _zoomDeck?.UpdatePlayback(position);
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
        bool sameLine = ReferenceEquals(currentLine, _activeLyricLine);
        if (!forceLyricUpdate && !update.Changed && sameLine)
        {
            FollowDesktopLyrics(currentLine, position, playing: _snapshot.IsPlaying && !_isSeeking);
            return;
        }

        bool animateRoll = !forceLyricUpdate && currentLine is not null && !ReferenceEquals(currentLine, _activeLyricLine) &&
            DesktopMotion.UseTransitions && !SystemParameters.HighContrast;

        _activeLyricLine = currentLine;
        if (currentLine == null || !_snapshot.IsConnected || document is not { Lines.Count: > 0 })
            FollowDesktopLyrics(null, position, playing: false);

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
        bool seekable = _snapshot.CanSeek && document.SyncType != LyricsSyncType.Unsynced;
        _prevLyricSeekSeconds = seekable ? prev?.Start : null;
        _nextLyricSeekSeconds = seekable ? next?.Start : null;
        SyncMultiStyleLyrics(prev, currentLine, next, animateRoll, Translations.Get("Panel.FullPanel.LyricsEmpty"));
        if (currentLine != null)
            FollowDesktopLyrics(currentLine, position, playing: sameLine && _snapshot.IsPlaying && !_isSeeking);
    }

    private bool _hasCurrentTranslation;
    private void FollowDesktopLyrics(LyricLine? line, double position, bool playing)
    {
        if (_activeStyle == DesktopCardStyle.Turntable) return;
        double? progress = _snapshot.IsConnected && _lyricsVisible && line != null && _snapshot.Lyrics?.Document.SyncType != LyricsSyncType.Unsynced
            ? LyricHighlightPolicy.ResolveProgress(line, position) : null;
        var continuous = DesktopMotion.UseContinuousMotion && !SystemParameters.HighContrast;
        // The next-line preview and title fallback stay still. Only a translation
        // belonging to the current line shares its reading interval.
        var secondary = _hasCurrentTranslation ? progress : null;
        if (UsesWideStage)
        {
            WideCurrentLyricTextViewport.Follow(progress, continuous, playing);
            WideCurrentSubTextViewport.Follow(secondary, continuous, playing);
        }
        else if (_activeStyle == DesktopCardStyle.PortraitVinyl)
        {
            CurrentLyricTextViewport.Follow(progress, continuous, playing);
            CurrentSubLyricTextViewport.Follow(secondary, continuous, playing);
        }
        else if (_activeStyle == DesktopCardStyle.MinimalLyricBar)
        {
            BarPrimaryTextViewport.Follow(progress, continuous, playing);
            BarSecondaryTextViewport.Follow(secondary, continuous, playing);
        }
        else if (_activeStyle == DesktopCardStyle.SquareSleeve)
            SquareLyricTextViewport.Follow(progress, continuous, playing);
    }

    private static (LyricLine? Prev, LyricLine? Next) ResolveNeighborLines(LyricDocument document, LyricLine? current, double position)
    {
        var lines = document.Lines;
        var index = LyricLineIndexPolicy.FindIndex(lines, current?.Start ?? position);

        // A seek lands on the last line at its timestamp, including during instrumental gaps.
        // Keep both buttons on reachable lines and leave repeated lyrics at distinct times intact.
        LyricLine? Neighbor(int step)
        {
            for (int i = index + step; i >= 0 && i < lines.Count; i += step)
            {
                if (i + 1 < lines.Count && lines[i + 1].Start == lines[i].Start)
                    continue;
                if (!string.IsNullOrWhiteSpace(lines[i].Text))
                    return lines[i];
            }
            return null;
        }

        return (Neighbor(-1), Neighbor(1));
    }

    internal void RefreshAccent()
    {
        if (_isClosing) return;
        _hasPalette = false;
        ApplyColorFieldAppearance(animate: false);
    }

    private void ApplyColorFieldAppearance(bool animate)
    {
        var presentation = _desktopAppearance.ResolvePresentation(SettingsManager.Current.FullPanelPresentation);
        bool isSolidTheme = SystemParameters.HighContrast || presentation.VisualTheme == PlayerVisualTheme.SolidColor;
        bool focusPalette = presentation.UseFocusPalette && !SystemParameters.HighContrast;
        var resolvedSolidColor = SystemParameters.HighContrast ? SystemColors.WindowColor : isSolidTheme
            ? SolidCardThemePalette.ResolveEffectiveSolidColor(_snapshot.Artwork, presentation, focusPalette)
            : _appliedSolidSurfaceColor;

        var album = PanelColorFieldPolicy.CardAlbum.From(_snapshot);
        GradFlowMaterialSettings? flow = _desktopAppearance.UsesPanelMotion(presentation.VisualTheme,
            SystemParameters.HighContrast, SleeveCoversBackground) ? presentation.GetMaterial() : null;
        bool appearanceChanged = !_hasPalette ||
            _paletteAlbum.ChangesPalette(album) ||
            !ReferenceEquals(_paletteArtwork, _snapshot.Artwork) ||
            _appliedVisualTheme != presentation.VisualTheme || _desktopFlowMaterial != flow ||
            _appliedFocusPalette != focusPalette ||
            (isSolidTheme && (_appliedSolidFollowArtwork != presentation.SolidFollowArtwork || _appliedSolidSurfaceColor != resolvedSolidColor));
        if (!appearanceChanged)
        {
            if (_appliedLyricColor != presentation.CardLyricColor) UpdateCustomLyricInk();
            return;
        }

        _paletteArtwork = _snapshot.Artwork;
        _paletteAlbum = album;
        _hasPalette = true;
        if (flow is null && _desktopFlowMaterial is not null)
            DesktopGradFlow.Configure(PlayerVisualTheme.Default, null, false);
        _desktopFlowMaterial = flow;
        _appliedVisualTheme = presentation.VisualTheme;
        _appliedFocusPalette = focusPalette;
        _appliedSolidFollowArtwork = presentation.SolidFollowArtwork;
        _appliedSolidSurfaceColor = resolvedSolidColor;
        ApplyBackgroundMaterial(_desktopAppearance.BackgroundOpacity(SystemParameters.HighContrast));

        // A polarity change switches the surface and ink together, avoiding a light-on-light frame.
        // The sleeve itself can still dissolve independently.
        TimeSpan duration = animate && DesktopMotion.UseDecorativeEffects
            ? TimeSpan.FromMilliseconds(isSolidTheme ? 240 : 520)
            : TimeSpan.Zero;

        PanelColorFieldPolicy.ColorFieldPalette field;
        Color railPrimary;
        Color railSecondary;
        bool railChromatic;
        Color thumbAccent;
        Color thumbHighlight;
        bool wasNeutral = _activeColorField.UsesNeutralSolidInk;
        bool useAlbumInk = false;

        if (isSolidTheme)
        {
            var solidColor = resolvedSolidColor;
            field = SystemParameters.HighContrast ? SolidCardThemePalette.SystemPalette() : SolidCardThemePalette.BuildColorFieldPalette(solidColor,
                fromArtwork: presentation.SolidFollowArtwork && _snapshot.Artwork is not null,
                highContrast: SystemParameters.HighContrast);
            if (!PanelColorFieldPolicy.CanBlend(_activeColorField, field)) duration = TimeSpan.Zero;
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
            bool custom = flow is { FollowArtwork: false };
            var palette = custom ? PanelArtworkPalettePolicy.ResolveAccent(GradFlowMaterialSettings.ParseColor(flow!.Value.Color1))
                : PanelArtworkPalettePolicy.Resolve(_snapshot.Artwork);
            var extracted = !custom && BitmapHelper.UseAlbumArtAsAccentColor && _snapshot.Artwork is not null
                ? CapsuleGlowPolicy.ExtractArtworkProgressColors(_snapshot.Artwork)
                : null;
            Color primary = extracted?.Primary ?? palette.Accent;
            Color secondary = extracted?.Secondary ?? Mix(palette.Accent, palette.Highlight, 0.45);
            bool configuredAccent = !BitmapHelper.UseAlbumArtAsAccentColor && flow is not { FollowArtwork: false };
            if (configuredAccent && TryFindResource("AfAccentBrush") is SolidColorBrush configured)
                primary = secondary = configured.Color;
            if (flow is { } material)
            {
                Color? accent = _snapshot.Artwork is null ? null : palette.Accent;
                DesktopGradFlow.Configure(presentation.VisualTheme, accent, false,
                    material: material, useFocusPalette: focusPalette);
                // The simulated light sits on a dark ground even when the album cover is white.
                field = GradFlowSurface.ResolveMaterialField(presentation.VisualTheme, material, accent);
            }
            else
            {
                field = PanelColorFieldPolicy.ResolveCardStage(_snapshot.Artwork, primary, secondary,
                    PlayerVisualTheme.Default, SystemParameters.HighContrast, album);
            }
            if (_snapshot.Artwork is not null && flow is null && !SystemParameters.HighContrast)
            {
                if (field.PrintInk is { } print)
                    primary = secondary = print;
                useAlbumInk = field.PrintInk.HasValue || extracted is { IsChromatic: true };
                field = PanelColorFieldPolicy.FinishAlbumSurface(field, useAlbumInk ? primary : null);
            }
            if (focusPalette)
                field = PanelColorFieldPolicy.Soften(field);
            field = PanelColorFieldPolicy.EnsureActiveHeart(field);
            if (!PanelColorFieldPolicy.CanBlend(_activeColorField, field)) duration = TimeSpan.Zero;
            _activeColorField = field;

            if (ColorFieldOrbCanvas is not null)
                ColorFieldOrbCanvas.Visibility = flow is null ? Visibility.Visible : Visibility.Collapsed;
            if (CardTopSheenHost is not null)
                CardTopSheenHost.Visibility = Visibility.Visible;

            AnimateColor(ColorFieldGradStart, GradientStop.ColorProperty, field.FieldStart, duration);
            AnimateColor(ColorFieldGradMid, GradientStop.ColorProperty, field.FieldMid, duration);
            AnimateColor(ColorFieldGradEnd, GradientStop.ColorProperty, field.FieldEnd, duration);

            double separation = presentation.VisualTheme == PlayerVisualTheme.Default && !SystemParameters.HighContrast
                ? field.AccentSeparation : 0;
            byte accentAlpha = field.IsLightSurface ? (byte)0xB0 : (byte)Math.Round(0xA2 * (1 - .64 * separation));
            ApplyOrbStops(ColorOrb1Brush, field.AccentHighlight ?? field.Orb1Core, accentAlpha, duration);
            ApplyOrbStops(ColorOrb2Brush, field.Orb2Core, field.IsLightSurface ? (byte)0x84 : (byte)0xAE, duration);
            ApplyOrbStops(ColorOrb3Brush, field.ShadowUndertone ?? field.Orb3Core, field.IsLightSurface ? (byte)0x42 : (byte)0x98, duration);

            var sheenColor = Mix(field.Orb1Core, field.CardTopSheen, 0.45);
            AnimateColor(CardTopSheenStop0, GradientStop.ColorProperty, Alpha(sheenColor, field.IsLightSurface ? (byte)0x5A : (byte)0x38), duration);
            AnimateColor(CardTopSheenStop1, GradientStop.ColorProperty, Alpha(sheenColor, field.IsLightSurface ? (byte)0x20 : (byte)0x14), duration);

            if (configuredAccent && TryFindResource("AfAccentBrush") is SolidColorBrush accentBrush)
            {
                primary = secondary = accentBrush.Color;
                useAlbumInk = false;
            }
            railPrimary = configuredAccent ? primary : field.PaperRailInk ?? field.OverlayInk(primary);
            railSecondary = configuredAccent ? secondary : field.PaperRailInk ?? field.OverlayInk(secondary);
            railChromatic = useAlbumInk || (extracted?.IsChromatic ?? true);
            thumbAccent = configuredAccent ? primary : field.OverlayInk(palette.Accent);
            thumbHighlight = field.OverlayInk(palette.Highlight);
        }

        SyncDitherGrain();

        AnimateColor(CardContourBrush, SolidColorBrush.ColorProperty, isSolidTheme ? field.OuterAura : Alpha(field.OuterAura, 0x6E), duration);

        var rail = CapsuleGlowPolicy.ResolveProgressRailPalette(railPrimary, railSecondary, isDarkTheme: !field.IsLightSurface, isChromatic: railChromatic);
        bool neutralSolid = field.UsesNeutralSolidInk;
        TintResourceSolid("HiFiAccentSoft", field.IsLightSurface || SystemParameters.HighContrast ? field.DockInkStrong : thumbHighlight);
        TintResourceSolid("HiFiThumbStroke", field.DockInkStrong);
        TintResourceSolid("HiFiDockInkBrush", field.DockInk);
        TintResourceSolid("HiFiDockInkStrongBrush", field.DockInkStrong);
        _utilityOpacity = UtilityOpacity(field.FieldMid, field.DockInkStrong);
        UpdateUtilityActions(IsMouseOver, animate: false);
        if (field.UsesCloudPink || CurrentLyricText?.Effect is AlbumInkContour)
        {
            var contour = AlbumInkContour.Resolve(this, field.UsesCloudPink, field.DockInkStrong);
            WideCurrentLyricText.Effect = CurrentLyricText.Effect = BarPrimaryText.Effect = contour;
        }
        ApplyCurrentLyricInk(field, useAlbumInk);
        UpdateCustomLyricInk();
        TintResourceSolid("HiFiDockHoverBrush", field.DockHover);
        TintResourceSolid("HiFiDockDividerBrush", field.DockBorder);
        TintResourceSolid("HiFiContextLyricBrush", field.LyricContext);

        Color Overlay(byte alpha, byte red, byte green, byte blue) => neutralSolid
            ? Color.FromArgb(alpha, green, green, green)
            : Color.FromArgb(alpha, red, green, blue);
        var rimInk = Overlay(0xFF, 0x18, 0x16, 0x14);
        TintResourceSolid("CardVolumePillBgBrush", field.IsLightSurface ? Overlay(0xDC, 0xFA, 0xFA, 0xFC) : Overlay(0xD8, 0x14, 0x18, 0x22));
        TintResourceSolid("CardVolumePillBorderBrush", field.IsLightSurface ? Alpha(rimInk, 0x26) : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
        TintResourceSolid("CardResizeRimBrush", field.IsLightSurface
            ? Alpha(Mix(field.DockInkStrong, railPrimary, 0.36), 0xCC)
            : Alpha(Mix(field.LyricPeak, railPrimary, 0.28), 0xDC));
        TintResourceSolid("CardResizeGaugeTrackBrush", field.IsLightSurface
            ? Alpha(rimInk, 0x28)
            : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        TintResourceSolid("CardResizeDetentAccentBrush", field.IsLightSurface
            ? Mix(field.DockInkStrong, railPrimary, 0.52)
            : Mix(railPrimary, Colors.White, 0.45));
        TintResourceSolid("CardCoverRimBrush", field.IsLightSurface ? Alpha(rimInk, 0x36) : Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));

        // The square sleeve always puts its caption on a dark scrim, including on paper covers.
        // Drop local artwork overrides before the jacket restores its original or neutral brushes.
        if (!wasNeutral && !useAlbumInk)
        {
            Resources.Remove("CardSquareLyricInk");
            Resources.Remove("CardSquareProgressBrush");
        }

        if (wasNeutral != neutralSolid)
        {
            SyncOverlayInk("HiFiHeroAuraBrush");
            var jacket = Resources.MergedDictionaries.FirstOrDefault(d => d.Contains("CardJacketTitleInk"));
            if (jacket is not null)
                foreach (string key in jacket.Keys)
                    SyncOverlayInk(key);
            _lastOpticalResizeField = null;
            if (_resizeBadgeVisible)
                UpdateResizeScaleBadgeVisual(_activeScale);
            else if (_hoveredResizeEdge is not null)
                SyncDesktopResizeOpticalBrushes(_activeStyle);
        }

        if (useAlbumInk)
        {
            var squareRail = field.IsLightSurface
                ? CapsuleGlowPolicy.ResolveProgressRailPalette(railPrimary, railSecondary, isDarkTheme: true, useFocusPalette: focusPalette)
                : rail;
            Resources["CardSquareLyricInk"] = CreateFrozenBrush(field.IsLightSurface ? Alpha(squareRail.Body, 255) : field.LyricSung);
            var fill = new LinearGradientBrush(squareRail.Body, squareRail.Tip, 0);
            fill.Freeze();
            Resources["CardSquareProgressBrush"] = fill;
        }

        TintResourceGradient("HiFiPlayOrbFillBrush", [field.OrbButtonStart, field.OrbButtonEnd]);
        TintResourceGradient("HiFiPlayOrbBorderBrush", field.IsLightSurface
            ? [Color.FromArgb(0x72, 0xFF, 0xFF, 0xFF), Alpha(rimInk, 0x1A), Alpha(rimInk, 0x14)]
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
            TintResourceGradient("HiFiThumbFill", field.IsLightSurface ? [field.DockInkStrong, field.DockInkStrong] : [Mix(thumbHighlight, Colors.White, 0.45), Colors.White]);
            TintResourceSolid("HiFiThumbGlow", thumbAccent);
        }

        var bevelPearl = Mix(field.LyricPeak, Colors.White, 0.52);
        AnimateColor(CardInnerRimTop, GradientStop.ColorProperty,
            isSolidTheme
                ? (field.IsLightSurface ? Alpha(field.DockInkStrong, 0x28) : Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF))
                : (field.IsLightSurface ? Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF) : Alpha(bevelPearl, 0x34)), duration);
        AnimateColor(CardInnerRimMid, GradientStop.ColorProperty,
            isSolidTheme
                ? (field.IsLightSurface ? Alpha(field.DockInkStrong, 0x1C) : Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF))
                : (field.IsLightSurface ? Color.FromArgb(0x1E, 0x18, 0x16, 0x14) : Alpha(bevelPearl, 0x14)), duration);
        AnimateColor(CardInnerRimBottom, GradientStop.ColorProperty,
            isSolidTheme
                ? (field.IsLightSurface ? Alpha(field.DockInkStrong, 0x14) : Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF))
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

    private static Color NeutralInk(Color c) => Color.FromArgb(c.A, c.G, c.G, c.G);

    // Keep the authored brushes in the merged dictionaries, including all gradient geometry and stops.
    private void SyncOverlayInk(string key)
    {
        if (!_activeColorField.UsesNeutralSolidInk)
        {
            Resources.Remove(key);
            return;
        }

        if (Resources[key] is not Brush source)
            return;
        var copy = source.Clone();
        if (copy is SolidColorBrush solid)
            solid.Color = NeutralInk(solid.Color);
        else if (copy is GradientBrush gradient)
            foreach (var stop in gradient.GradientStops)
                stop.Color = NeutralInk(stop.Color);
        copy.Freeze();
        Resources[key] = copy;
    }

    private void ApplyCurrentLyricInk(PanelColorFieldPolicy.ColorFieldPalette field, bool useAlbumInk)
    {
        var primary = useAlbumInk ? field.LyricSung : field.DockInkStrong;
        var secondary = field.LyricContext;
        double minimumOpacity = 0;
        if (field.UsesNeutralSolidInk)
        {
            // 中性灰的线性红通道即相对亮度。为两层透明度合成的取整留余量，临界灰保留主次色差。
            // On gray, scRGB red is luminance. Allow for brush and element rounding while keeping a step between the two lines.
            const double targetContrast = 4.7;
            var background = field.FieldMid;
            double luminance = background.ScR + 0.05;
            bool darkInk = luminance / 0.05 > 1.05 / luminance;
            float target = (float)((darkInk ? luminance / targetContrast : luminance * targetContrast) - 0.05);
            int limit = Math.Clamp((int)Color.FromScRgb(1, target, target, target).R, 1, 254);
            if (darkInk)
            {
                // 尽量保留主句的炭黑色和八级明度差。/ Keep the original charcoal and eight levels of separation where possible.
                byte ink = (byte)Math.Clamp(limit - 8, 0, primary.R);
                primary = secondary = Color.FromRgb(ink, ink, ink);
            }
            else if (background.R + (secondary.R - background.R) * secondary.A / 255d < limit)
            {
                secondary = primary;
            }

            minimumOpacity = (limit - background.R) * 255d / ((secondary.R - background.R) * secondary.A);
        }

        else if (_appliedVisualTheme == PlayerVisualTheme.SolidColor || SystemParameters.HighContrast)
        {
            primary = field.DockInkStrong;
            secondary = field.LyricContext;
            minimumOpacity = SystemParameters.HighContrast ? 1 :
                SolidCardThemePalette.MinimumTextOpacity(secondary, field.FieldMid);
        }
        TintResourceSolid("CardCurrentLyricBrush", primary);
        TintResourceSolid("CardNeighborLyricBrush", useAlbumInk ? field.LyricContext : primary);
        TintResourceSolid("CardSecondaryLyricBrush", secondary);
        Resources["CardBarSubOpacity"] = Math.Max(0.72, minimumOpacity);
        Resources["CardWideSubOpacity"] = Math.Max(0.82, minimumOpacity);
        Resources["CardPortraitSubOpacity"] = Math.Max(0.78, minimumOpacity);
        Resources["CardSeekLyricOpacity"] = Math.Clamp(minimumOpacity * 0.82, field.IsLightSurface ? 0.65 : useAlbumInk ? 0.62 : 0.52, 0.82);
    }

    private void UpdateCustomLyricInk()
    {
        var chosen = SettingsManager.Current.FullPanelPresentation.CardLyricColor;
        if (chosen is null && _appliedLyricColor is null) return;
        _appliedLyricColor = chosen;
        // Title, artist and interlude fallbacks keep their original dynamic brushes.
        if (_hasCurrentLyric && CardLyricColor.Resolve(chosen, _activeColorField, SystemParameters.HighContrast) is { } ink)
        {
            CurrentLyricText.Foreground = WideCurrentLyricText.Foreground = BarPrimaryText.Foreground = CreateFrozenBrush(ink);
            // The lyric sits in the last third of either 128 DIP square caption
            // scrim. Allow for white artwork behind its lightest edge and 90% ink.
            var squareSurface = Color.FromRgb(0x54, 0x54, 0x54);
            var requested = SolidCardThemePalette.ParseSolidColor(chosen);
            SquareLyricText.Foreground = CreateFrozenBrush(CardLyricColor.Fit(requested, squareSurface, SquareLyricText.Opacity));
            return;
        }
        CurrentLyricText.SetResourceReference(TextBlock.ForegroundProperty, "CardCurrentLyricBrush");
        WideCurrentLyricText.SetResourceReference(TextBlock.ForegroundProperty, "CardCurrentLyricBrush");
        BarPrimaryText.SetResourceReference(TextBlock.ForegroundProperty, "CardCurrentLyricBrush");
        SquareLyricText.SetResourceReference(TextBlock.ForegroundProperty, "CardSquareLyricInk");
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
        if (Resources[key] is LinearGradientBrush source && source.GradientStops.Count == colors.Length)
        {
            // Preserve the designed angle, stop positions and opacity if WPF froze the brush after first use.
            var target = source.IsFrozen || source.GradientStops.Any(static stop => stop.IsFrozen)
                ? source.CloneCurrentValue()
                : source;
            for (int i = 0; i < colors.Length; i++)
                target.GradientStops[i].Color = colors[i];
            if (!ReferenceEquals(target, source))
                Resources[key] = target;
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
        target.BeginAnimation(property, DisplayRefreshRatePolicy.AtCurrentRate(new ColorAnimation(to, duration)
        {
            EasingFunction = EaseOutCubic
        }));
    }

    private static Color Alpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * t), 0, 255));

    private void ApplyBackgroundMaterial(double opacity)
    {
        // Never dim the text, controls or cover. The stacked shadows behind the
        // surface would otherwise form a second opaque rectangle on clear cards.
        ColorFieldBaseBrush.Opacity = opacity;
        var shadows = _activeStyle == DesktopCardStyle.Turntable || opacity < 1 ? Visibility.Collapsed : Visibility.Visible;
        ShadowLayer0.Visibility = ShadowLayer1.Visibility = ShadowLayer2.Visibility =
            ShadowLayer3.Visibility = ShadowLayer4.Visibility = ShadowLayer5.Visibility = shadows;
        CardContourGlow.Visibility = shadows;
    }

    private void SyncDitherGrain()
    {
        if (ColorFieldDitherGrain is null) return;
        bool defaultTheme = _appliedVisualTheme == PlayerVisualTheme.Default && !SystemParameters.HighContrast;
        bool enableDither = HardwarePerformanceTierPolicy.CurrentBudget.AllowBlueNoiseDither;
        AlbumLightEffect.Sync(CardSurface, PanelBackgroundLayer,
            defaultTheme && !SleeveCoversBackground && enableDither && _paletteArtwork is not null && !_activeColorField.UsesSilverLight);
        if (SilverLightEffect.Sync(ColorFieldDitherGrain, ColorFieldOrbCanvas, _activeColorField, defaultTheme, enableDither && !SleeveCoversBackground))
            return;
        if (!defaultTheme || SleeveCoversBackground || !enableDither)
        {
            ColorFieldDitherGrain.Opacity = 0;
            ColorFieldDitherGrain.Fill = null;
            return;
        }
        BlueNoiseDitherBrush.Apply(ColorFieldDitherGrain, System.Windows.Shapes.Shape.FillProperty, _activeColorField.IsLightSurface);
        ColorFieldDitherGrain.Opacity = _activeColorField.IsLightSurface ? 0.018 : 0.032;
    }

    private void UpdatePinVisual(bool topmost)
    {
        PinIcon.Symbol = topmost ? SymbolRegular.Pin20 : SymbolRegular.PinOff20;
        PinIcon.Filled = topmost;
        PinIcon.SetResourceReference(ForegroundProperty, "HiFiDockInkStrongBrush");
        PinIcon.Opacity = 1;
        PinButton.SetResourceReference(ToolTipProperty, topmost ? "Loc.DesktopCard.Unpin" : "Loc.DesktopCard.Pin");
        SyncMultiStylePin(topmost);
    }

    private void UpdateLyricsToggleTooltip(bool visible)
    {
        string key = visible ? "Loc.DesktopCard.LyricsHide" : "Loc.DesktopCard.LyricsShow";
        LyricsToggleButton.SetResourceReference(ToolTipProperty, key);
        WideLyricsToggleButton.SetResourceReference(ToolTipProperty, key);
    }

    private static bool CanRepeat(MediaSnapshot song) =>
        song.CanChangeRepeat && MediaRepeatAvailability.IsClickable(song.RepeatMode, song.SourceId);

    private void UpdateRepeatVisual(MediaRepeatMode mode)
    {
        RepeatButton.ToolTip = WideRepeatButton.ToolTip = TaskbarFullPanelWindow.PlaybackModeLabel(_snapshot);
        RepeatIcon.Glyph = WideRepeatIcon.Glyph = TaskbarFullPanelWindow.PlaybackModeGlyph(mode);
        System.Windows.Automation.AutomationProperties.SetName(RepeatButton, (string)RepeatButton.ToolTip);
        System.Windows.Automation.AutomationProperties.SetName(WideRepeatButton, (string)WideRepeatButton.ToolTip);
        RepeatIcon.IsRepeatOne = mode == MediaRepeatMode.One;
        bool active = mode is not (MediaRepeatMode.Off or MediaRepeatMode.Unavailable);
        RepeatIcon.SetResourceReference(ForegroundProperty, active ? "HiFiDockInkStrongBrush" : "HiFiDockInkBrush");
        RepeatIcon.Opacity = active ? 1.0 : 0.72;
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
        var visualKey = (state, _snapshot.IsConnected, _snapshot.SourceId, _activeColorField.HeartActive, _activeColorField.DockInk, _activeColorField.UsesNeutralSolidInk);
        if (_appliedFavoriteVisual == visualKey)
            return;
        _appliedFavoriteVisual = visualKey;

        FavoriteButton.Visibility = state.IsVisible && _snapshot.IsConnected ? Visibility.Visible : Visibility.Collapsed;
        FavoriteButton.IsEnabled = PlaybackFavoritePresentation.CanInvoke(state, _snapshot.SourceId);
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

        var tooltip = PlaybackFavoritePresentation.Tooltip(state, _snapshot.SourceId);
        PlaybackFavoritePresentation.ApplyDescription(FavoriteButton, tooltip);
        SyncMultiStyleFavorites(state, liked, activeBrush, tooltip);
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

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
        if (IsDesktopPositionLocked || e.ChangedButton != MouseButton.Left || IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
            return;

        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            bool knownOrigin = NativeMethods.GetWindowRect(handle, out var before);
            DragMove();
            if (knownOrigin && TryReturnToTaskbar(handle, before)) return;
            if (knownOrigin && NativeMethods.GetWindowRect(handle, out var after) &&
                (before.Left != after.Left || before.Top != after.Top))
                PersistCurrentPosition();
        }
        catch (InvalidOperationException)
        {
            // Ignore transient mouse release during drag start.
        }
    }

    private void PersistCurrentPosition()
    {
        if (_isClosing || _isAutoSecondarySession)
            return;

        PersistLayout(SettingsManager.Current.DesktopCard, userMoved: true);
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

    private double _utilityOpacity = 0.48;

    // Only fade the row once. Leave some headroom for the narrow anti-aliased strokes.
    internal static double UtilityOpacity(Color background, Color ink)
    {
        double low = 0.4, high = 0.96;
        for (int i = 0; i < 7; i++)
        {
            double opacity = (low + high) / 2;
            if (PanelArtworkPalettePolicy.ContrastRatio(background, Mix(background, ink, opacity)) < 3.8)
                low = opacity;
            else
                high = opacity;
        }
        return high;
    }

    private void UtilityFocus_Changed(object sender, DependencyPropertyChangedEventArgs e) =>
        UpdateUtilityActions(IsMouseOver, DesktopMotion.UseTransitions);

    private void UpdateUtilityActions(bool hovering, bool animate)
    {
        var host = _activeStyle switch
        {
            DesktopCardStyle.FlagshipWidescreen or DesktopCardStyle.LandscapeVinyl => WideTopActionsHost,
            DesktopCardStyle.MinimalLyricBar => BarUtilityActionsHost,
            DesktopCardStyle.SquareSleeve => SquareTopActionsHost,
            _ => TopActionsHost
        };
        if (host is null) return;
        bool active = hovering || host.IsKeyboardFocusWithin;
        double resting = _utilityOpacity;
        if (IsLandscape && !SystemParameters.HighContrast) resting = 0;
        if (host == SquareTopActionsHost)
        {
            resting = SquareArtworkImage.Source is null ? 0.56 : 0.90;
            UpdateSquarePinOpacity();
        }
        GlassControlMotion.Animate(host, OpacityProperty, active ? 0.98 : resting,
            TimeSpan.FromMilliseconds(active ? 160 : 220), animate);
    }

    private readonly DesktopPointerAvoidance _pointerAvoidance = new();

    private void SquareStageFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_isClosing || _activeStyle != DesktopCardStyle.SquareSleeve) return;
        if (SquareSleeveStage.IsKeyboardFocusWithin) ShowSquareControls(DesktopMotion.UseTransitions);
        else if (!IsMouseOver) HideSquareControls(DesktopMotion.UseTransitions);
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!_isClosing && !_isAutoHideInFlight && !_isResizing && !_isSeeking && !IsCardPullActive &&
            !StyleSwitcherPopup.IsOpen && _zoomHost == null && !SettingsManager.Current.Interaction.DesktopCardClickThrough && _pointerAvoidance.TryHide(this)) return;
        bool anim = DesktopMotion.Mode != MotionMode.Instant;
        var dur = TimeSpan.FromMilliseconds(180);
        GlassControlMotion.Animate(CardContourGlow, OpacityProperty, 0.78, dur, anim);
        UpdateUtilityActions(true, anim);
        ShowSquareControls(anim);
    }

    private void ShowSquareControls(bool anim)
    {
        if (_activeStyle == DesktopCardStyle.SquareSleeve)
        {
            _squareHoverVersion++;
            SquareHoverOverlay.Visibility = Visibility.Visible;
            SquareHoverTransportHost.IsHitTestVisible = true;
            GlassControlMotion.Animate(SquareHoverOverlay, OpacityProperty, 1.0, TimeSpan.FromMilliseconds(160), anim);
        }
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        bool anim = DesktopMotion.Mode != MotionMode.Instant;
        var dur = TimeSpan.FromMilliseconds(280);
        GlassControlMotion.Animate(CardContourGlow, OpacityProperty, 0.48, dur, anim);
        UpdateUtilityActions(false, anim);
        if (!_isResizing)
            ClearHoveredResizeIndicators();

        if (!SquareSleeveStage.IsKeyboardFocusWithin) HideSquareControls(anim);
    }

    private void HideSquareControls(bool anim)
    {
        var dur = TimeSpan.FromMilliseconds(280);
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
            if (!_isClosing && result.VolumePercent is { } percent)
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
        if ((_zoomDeck ?? _deck) is { } deck)
        {
            deck.ShowVolume(clamped);
            return;
        }
        VolumeFeedbackText.Text = $"{clamped}%";
        bool motion = DesktopMotion.Mode != MotionMode.Instant;
        GlassControlMotion.Animate(VolumeLevel, ScaleTransform.ScaleXProperty, clamped / 100.0,
            TimeSpan.FromMilliseconds(95), motion && VolumeFeedbackPill.IsVisible);
        if (!_volumePillHideTimer.IsEnabled)
            _volumeSlot?.BeginAnimation(OpacityProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(0, TimeSpan.FromMilliseconds(motion ? 65 : 0))));
        VolumeFeedbackIcon.Symbol = clamped == 0
            ? SymbolRegular.SpeakerMute20
            : clamped < 45
                ? SymbolRegular.Speaker120
                : SymbolRegular.Speaker220;

        ShowFeedbackPill(seekError: false);
    }

    private void ShowSeekFeedback(bool failed = false)
    {
        VolumeFeedbackText.Text = Translations.Get(failed ? "Panel.Feedback.SeekFailed" : PanelSeekConfirmation.UnconfirmedFeedback(_snapshot));
        ShowFeedbackPill(seekError: true);
    }

    private void DismissSeekFeedback()
    {
        if (VolumeFeedbackMeter.Visibility != Visibility.Collapsed || !_volumePillHideTimer.IsEnabled)
            return;
        _volumePillHideTimer.Stop();
        HideVolumeFeedbackPill();
    }

    private void ShowFeedbackPill(bool seekError, bool offerNetEase = false)
    {
        if (!offerNetEase) NetEaseSeekAction.Dismiss();
        VolumeFeedbackPill.IsHitTestVisible = offerNetEase;
        VolumeFeedbackPill.Height = seekError ? double.NaN : 20;
        VolumeFeedbackText.Visibility = offerNetEase ? Visibility.Collapsed : Visibility.Visible;
        VolumeFeedbackText.Width = seekError ? double.NaN : 36;
        VolumeFeedbackMeter.Visibility = VolumeFeedbackIcon.Visibility = seekError ? Visibility.Collapsed : Visibility.Visible;
        VolumeFeedbackText.MaxWidth = seekError ? Math.Max(120, _activeSpec.BaseWidth - 64) : double.PositiveInfinity;
        VolumeFeedbackText.TextWrapping = seekError ? TextWrapping.Wrap : TextWrapping.NoWrap;
        VolumeFeedbackText.TextAlignment = TextAlignment.Center;
        if (seekError)
        {
            VolumeFeedbackPill.HorizontalAlignment = HorizontalAlignment.Center;
            VolumeFeedbackPill.VerticalAlignment = VerticalAlignment.Center;
            VolumeFeedbackPill.Margin = new Thickness(0);
        }
        else
        {
            AnchorVolumeFeedbackPill(_activeStyle, _hideArtwork);
        }
        _volumePillVersion++;
        _volumePillHideTimer.Stop();
        _volumePillHideTimer.Interval = TimeSpan.FromMilliseconds(offerNetEase ? NetEaseSeekButton.OfferMilliseconds : seekError ? 2800 : 1250);
        _volumePillHideTimer.Start();
        if (seekError) CloseTurntableZoom();
        VolumeFeedbackPill.Visibility = Visibility.Visible;
        GlassControlMotion.Animate(VolumeFeedbackPill, OpacityProperty, 1.0, TimeSpan.FromMilliseconds(135), DesktopMotion.Mode != MotionMode.Instant);
    }

    private void HideVolumeFeedbackPill()
    {
        NetEaseSeekAction.Dismiss();
        VolumeFeedbackPill.IsHitTestVisible = false;
        int hideVersion = _volumePillVersion;
        bool motion = DesktopMotion.Mode != MotionMode.Instant;
        // Return to the live base opacity, including playback changes made while the meter was visible.
        _volumeSlot?.BeginAnimation(OpacityProperty, motion
            ? DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation { From = 0, Duration = TimeSpan.FromMilliseconds(185), FillBehavior = FillBehavior.Stop })
            : null);
        GlassControlMotion.Animate(VolumeFeedbackPill, OpacityProperty, 0, TimeSpan.FromMilliseconds(115), motion,
            completed: () =>
            {
                if (hideVersion == _volumePillVersion && !_volumePillHideTimer.IsEnabled)
                    VolumeFeedbackPill.Visibility = Visibility.Collapsed;
            });
    }

    private bool IsCurrentControlSource => !_isClosing && _buttonPress.SamePlayer && _snapshot.IsConnected &&
        _mediaSessionService.CurrentSnapshot is { IsConnected: true } selected &&
        selected.SourceId == _snapshot.SourceId;

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isClosing || e.Handled)
            return;
        if (_isSeeking && e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelDesktopSeek();
            UpdateTimingAndLyrics(forceLyricUpdate: true);
            return;
        }
        if (_isResizing && e.Key == Key.Escape)
        {
            e.Handled = true;
            FinishActiveResize(persist: false);
            return;
        }
        if (_deck != null && e.Key == Key.Escape && _deck.Cancel())
        {
            e.Handled = true;
            return;
        }
        if (StyleSwitcherPopup.IsOpen)
        {
            if (e.Key == Key.Escape)
            {
                StyleSwitcherPopup.IsOpen = false;
                e.Handled = true;
            }
            return;
        }
        if (_isSeeking || _isResizing) return;
        if (_deck != null && e.Key == Key.Z && !e.IsRepeat && Keyboard.Modifiers == ModifierKeys.None)
        {
            OpenTurntableZoom();
            e.Handled = true;
            return;
        }
        if (!IsCurrentControlSource)
            return;

        if (BarProgressHitHost.IsKeyboardFocused || SquareProgressHitHost.IsKeyboardFocused)
        {
            var target = PlaybackKeyboardRouting.SliderTarget(
                e.Key, _seekConfirmation.Peek(_snapshot, DateTimeOffset.UtcNow).Position, _snapshot.Duration);
            if (target.HasValue)
            {
                e.Handled = true;
                if (!e.IsRepeat && Keyboard.Modifiers == ModifierKeys.None && CanSeekProgress(_snapshot, hairline: true))
                    await CommitDesktopSeekAsync(target.Value);
                return;
            }
        }
        var action = PlaybackKeyboardRouting.Resolve(
            (Keyboard.FocusedElement ?? e.OriginalSource) as DependencyObject,
            e.Key, Keyboard.Modifiers, e.IsRepeat, desktop: true);
        try
        {
            switch (action)
            {
                case PanelKeyboardAction.TogglePlayback when _snapshot.CanPlayPause:
                    e.Handled = true;
                    await _mediaSessionService.ToggleDisplayedPlaybackAsync(_snapshot.IsPlaying);
                    break;
                case PanelKeyboardAction.PreviousTrack when _snapshot.CanSkipPrevious:
                    e.Handled = true;
                    await _mediaSessionService.SkipPreviousAsync();
                    break;
                case PanelKeyboardAction.NextTrack when _snapshot.CanSkipNext:
                    e.Handled = true;
                    await _mediaSessionService.SkipNextAsync();
                    break;
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[DesktopMusicCardWindow] Keyboard command failed: {exception}");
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
        var anchor = sender is FrameworkElement button && button.IsVisible &&
            PresentationSource.FromVisual(button) == PresentationSource.FromVisual(this) ? button : CardDeck;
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

        PersistLayout(SettingsManager.Current.DesktopCard);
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
        if (IsCurrentControlSource && _snapshot.CanPlayPause)
            await _mediaSessionService.ToggleDisplayedPlaybackAsync(_snapshot.IsPlaying);
    }

    private async void PreviousButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsCurrentControlSource && _snapshot.CanSkipPrevious)
            await _mediaSessionService.SkipPreviousAsync();
    }

    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsCurrentControlSource && _snapshot.CanSkipNext)
            await _mediaSessionService.SkipNextAsync();
    }

    private bool _repeatPending;

    private async void RepeatButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsCurrentControlSource || _repeatPending || !CanRepeat(_snapshot)) return;
        _repeatPending = true;
        try { await _mediaSessionService.CycleRepeatModeAsync(_snapshot.SourceId); }
        finally { _repeatPending = false; }
    }

    private async void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!IsCurrentControlSource || !_buttonPress.SameFavorite || _lastFavoriteState is not { } state)
                return;
            if (PlaybackFavoritePresentation.OpensSetup(state.Phase, _snapshot.SourceId))
            {
                Application.Current.Windows.OfType<MainWindow>().FirstOrDefault()?.OpenFavoriteSetupSettings();
                return;
            }
            await _qqMusicFavorite.InvokeFavoriteAsync(state);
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

        PersistLayout(SettingsManager.Current.DesktopCard with { LyricsVisible = visible });
    }

    private async void PrevLyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_buttonPress.LyricsForClick.Previous is { } target)
            await CommitDesktopSeekAsync(target);
    }

    private async void NextLyricButton_Click(object sender, RoutedEventArgs e)
    {
        if (_buttonPress.LyricsForClick.Next is { } target)
            await CommitDesktopSeekAsync(target);
    }

    private void ArtworkPlaybackButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!ArtworkPlaybackButton.IsEnabled || !DesktopMotion.UseTransitions) return;
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleXProperty, 0.975, TimeSpan.FromMilliseconds(90), true);
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleYProperty, 0.975, TimeSpan.FromMilliseconds(90), true);
    }

    private void ArtworkPlaybackButton_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleXProperty, 1.0, TimeSpan.FromMilliseconds(160), DesktopMotion.UseTransitions);
        GlassControlMotion.Animate(ArtworkPressScale, ScaleTransform.ScaleYProperty, 1.0, TimeSpan.FromMilliseconds(160), DesktopMotion.UseTransitions);
    }

    private void ArtworkActionInputChanged(object sender, RoutedEventArgs e)
    {
        bool show = ArtworkPlaybackButton.IsEnabled && (ArtworkPlaybackButton.IsMouseOver || ArtworkPlaybackButton.IsKeyboardFocused);
        GlassControlMotion.Animate(ArtworkHoverOverlay, OpacityProperty, show ? 1.0 : 0.0, TimeSpan.FromMilliseconds(160), DesktopMotion.UseTransitions);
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

        if (_isSeeking && (e.LeftButton != MouseButtonState.Pressed || !slider.IsMouseCaptured))
        {
            CancelDesktopSeek();
            UpdateTimingAndLyrics(forceLyricUpdate: true);
            return;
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

        var target = PlaybackKeyboardRouting.SliderTarget(
            e.Key, _seekConfirmation.Peek(_snapshot, DateTimeOffset.UtcNow).Position, _snapshot.Duration);
        if (!target.HasValue)
            return;
        e.Handled = true;
        if (Keyboard.Modifiers == ModifierKeys.None && !e.IsRepeat && !_isSeeking)
            await CommitDesktopSeekAsync(target.Value);
    }

    private async void NetEaseSeekAction_Click(object sender, RoutedEventArgs e)
    {
        var target = NetEaseSeekAction.TakeTarget(_snapshot, _mediaSessionService.CurrentSnapshot);
        DismissSeekFeedback();
        if (target is { } action)
            await CommitDesktopSeekAsync(action.Seconds, allowNetEaseWindow: action.AllowNetEaseWindow,
                dismissNetEasePromotion: action.DismissNetEasePromotion);
    }

    private async Task CommitDesktopSeekAsync(double targetSeconds, bool allowNetEaseWindow = false, bool dismissNetEasePromotion = false, bool resumeAfterVerified = false)
    {
        if (_isClosing || !_snapshot.CanSeek || _snapshot.Duration <= 0.1)
            return;

        DismissSeekFeedback();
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
        var intent = _mediaSessionService.BeginSeekRequest();
        var request = _seekConfirmation.Begin(track, clamped, DateTimeOffset.UtcNow, intent);
        if (request == 0)
            return;
        SyncTickTimerState();
        UpdateTimingAndLyrics(forceLyricUpdate: false);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_interactionLifetime.Token);
            timeout.CancelAfter(PanelSeekConfirmation.ConfirmationTimeout);
            var token = timeout.Token;
            bool CurrentRequest() => !_isClosing && dispatch == _seekDispatchVersion;
            var result = await _mediaSessionService.SeekWithReadbackAsync(clamped, CurrentRequest, intent, token,
                    allowNetEaseWindow, dismissNetEasePromotion)
                .WaitAsync(token);
            if (!intent.IsCurrent || !CurrentRequest())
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
                if (resumeAfterVerified && !confirmed.IsPlaying && confirmed.CanPlayPause &&
                    _mediaSessionService.CurrentSnapshot is { IsPlaying: false } latest && PanelSeekConfirmation.SameTrack(track, latest))
                    await _mediaSessionService.ToggleDisplayedPlaybackAsync(_snapshot.IsPlaying);
            }
            else if (result is SeekDispatchResult.NetEaseWindowRequired or SeekDispatchResult.NetEasePromotionBlocked &&
                     _seekConfirmation.Fail(request))
            {
                NetEaseSeekAction.Offer(track, intent, clamped, result);
                ShowFeedbackPill(seekError: true, offerNetEase: true);
                SyncTickTimerState();
                UpdateTimingAndLyrics(forceLyricUpdate: false);
            }
            else if (result == SeekDispatchResult.Failed && _seekConfirmation.Fail(request))
            {
                ShowSeekFeedback();
                SyncTickTimerState();
                UpdateTimingAndLyrics(forceLyricUpdate: false);
            }
        }
        catch (OperationCanceledException)
        {
            if (intent.IsCurrent && !_isClosing && dispatch == _seekDispatchVersion && _seekConfirmation.Fail(request))
            {
                ShowSeekFeedback();
                SyncTickTimerState();
                UpdateTimingAndLyrics(forceLyricUpdate: false);
            }
        }
        catch (Exception ex)
        {
            if (intent.IsCurrent && !_isClosing && dispatch == _seekDispatchVersion && _seekConfirmation.Fail(request))
            {
                ShowSeekFeedback(failed: true);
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

    internal static string FormatClockSeconds(int totalSeconds)
    {
        if (totalSeconds < 0) totalSeconds = 0;
        if (totalSeconds >= 3600)
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", totalSeconds / 3600, totalSeconds / 60 % 60, totalSeconds % 60);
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
