using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace AFMediaBar.Views.Windows;

/// <summary>任务栏外的完整媒体与音频面板。 / Full media and audio panel outside the taskbar.</summary>
public partial class TaskbarFullPanelWindow : LayeredGlassWindow
{
    private static readonly TimeSpan DeviceWheelApplyDelay =
        TimeSpan.FromMilliseconds(AudioApplyPolicy.OutputDevicePreviewDelayMilliseconds);
    private static readonly TimeSpan VolumeWheelApplyDelay =
        TimeSpan.FromMilliseconds(AudioApplyPolicy.ApplicationVolumeDelayMilliseconds);
    private readonly MediaSessionService _mediaSessionService;
    private readonly PlaybackButtonPress _buttonPress;
    private readonly AudioInteractionService _audioInteractionService;
    private readonly QQMusicFavoriteService _qqMusicFavorite;
    private readonly AudioMonitorService _audioMonitor;
    private readonly IDisplayMonitorService _displayMonitorService;
    private readonly UpdateService? _updateService;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _playbackModeTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DispatcherTimer? _closeFallbackTimer;
    private bool _qqModeChangePending;
    private readonly LyricLinePresenter _lyricPresenter = new();
    private string _lastPanelLyric = string.Empty;
    private MediaSnapshot _snapshot = MediaSnapshot.Disconnected;
    private int _snapshotRefreshQueued;
    private ApplicationVolumeSnapshot? _currentVolume;
    private bool _isLoadingDevices;
    private bool _isSeeking;
    private TaskbarFullPanelSettings _sections = TaskbarFullPanelSettings.Default;
    private bool _hasAppliedInitialSnapshot;
    private bool _isClosing;
    private long _panelExitVersion;
    private bool _awaitingFirstFrame;
    private DispatcherOperation? _deferredOpenRefresh;
    private int _deviceApplyVersion;
    private int _volumeApplyVersion;
    private Rect? _anchor;
    private Size _panelWorkArea = new(double.PositiveInfinity, double.PositiveInfinity);
    private string? _targetMonitorDeviceId;
    private IReadOnlyList<UnconnectedPlayerDiagnostic> _cachedDiagnostics = [];
    private string? _focusedPlayerId;
    private string? _selectedManualGuideId;
    private bool _forceGuideOpen;
    private bool _expandedRunningSteps;
    private bool _choosingOtherPlayer;
    private ConnectionPanelResolution? _pendingReconnect;
    private bool _sourceFollowDismissed;
    private bool _quickLaunchMenuOpen;
    private ContextMenu? _quickLaunchMenu;
    private PanelOnboardingBannerMode _onboardingBannerMode;
    private bool _firstRunRescanned;
    private readonly FirstRunPlayerScan _firstRunScan = new();
    private string? _connectionStatusKey;
    private ConnectionPanelResolution? _activeConnectionResolution;
    private (bool Light, Color FieldEnd, Color FieldMid, Color DockInkStrong, Color DockInk,
        bool WideTwoColumn, bool GuideVisible, bool StripVisible, bool BannerVisible,
        PanelOnboardingBannerMode BannerMode, bool FirstRunRescanned, int ChildrenVersion)? _lastConnectionOverlayThemeKey;
    private int _connectionOverlayChildrenVersion;
    private Color? _lastUpdateBadgeStrokeColor;

    internal string? TargetMonitorDeviceId => _targetMonitorDeviceId;
    internal event EventHandler? DeactivatingForClose;
    internal event Action<QuickLaunchEntry>? QuickLaunchRequested;

    public TaskbarFullPanelWindow(
        MediaSessionService mediaSessionService,
        AudioInteractionService audioInteractionService,
        WindowAppearanceService appearanceService,
        IDisplayMonitorService displayMonitorService,
        QQMusicFavoriteService qqMusicFavorite,
        AudioMonitorService audioMonitor,
        MemoryPruneCoordinator pruneCoordinator)
    {
        _pruneCoordinator = pruneCoordinator;
        _displaySuspended = pruneCoordinator.CurrentLevel >= MemoryPruneLevel.DisplayOff;
        using (new UiFreezeWatchdog.Operation("Panel.Template")) InitializeComponent();
        FocusLyricsWindow.FollowPresentation(this);
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Classes.Utils.WindowHelper.MarkCardAsToolWindow(handle);
            if (HwndSource.FromHwnd(handle) is { } source)
                source.DpiChanged += Classes.Utils.WindowHelper.OnPassiveWindowDpiChanged;
        };
        InitializePanelVisuals();
        _mediaSessionService = mediaSessionService;
        _buttonPress = new PlaybackButtonPress(this, mediaSessionService, audioMonitor, lyrics: selected =>
            selected.CanSeek && PanelSeekConfirmation.SameTrack(_snapshot, selected)
                ? new(_prevLyricSeekSeconds, _nextLyricSeekSeconds, _next2LyricSeekSeconds)
                : default, favorite: () => _lastFavoriteState);
        _audioInteractionService = audioInteractionService;
        _displayMonitorService = displayMonitorService;
        _displayMonitorService.MonitorsChanged += PanelMonitorsChanged;
        _qqMusicFavorite = qqMusicFavorite;
        _audioMonitor = audioMonitor;
        _updateService = App.Services.GetService<UpdateService>();
        InitializePanelPreferences();
        InitializePanelLyricMotion();
        InitializePanelInteractions();
        ApplyMotionEffects();
        appearanceService.AttachCustomRoundedSurface(this);
        _mediaSessionService.SnapshotChanged += OnSnapshotChanged;
        _mediaSessionService.SessionsChanged += OnPanelSessionsChanged;
        _mediaSessionService.SystemMediaAvailabilityChanged += OnSystemMediaAvailabilityChanged;
        _mediaSessionService.StandaloneTitleChanged += OnStandaloneTitleChanged;
        _qqMusicFavorite.StateChanged += OnFavoriteStateChanged;
        SettingsManager.TaskbarExperienceSettingsChanged += OnTaskbarExperienceSettingsChanged;
        SettingsManager.ExtraFeaturesSettingsChanged += OnExtraFeaturesSettingsChanged;
        HardwarePerformanceTierPolicy.TierChanged += OnPanelPerformanceTierChanged;
        Translations.LanguageChanged += OnLanguageChanged;
        if (_updateService is not null)
        {
            _updateService.UpdateStateChanged += OnUpdateStateChanged;
            ApplyUpdateBadge(_updateService.CurrentState);
        }
        Closed += OnClosed;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _playbackModeTimer.Tick += PlaybackModeTimer_Tick;
        RepeatButton.IsVisibleChanged += RepeatButton_VisibilityChanged;
        _timer.Tick += Timer_Tick;
        ConfigureProgressTimer();
        _pruneCoordinator.LevelChanged += PanelPruneLevelChanged;
        using (new UiFreezeWatchdog.Operation("Panel.Snapshot"))
            ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected);
        ApplyFavoriteState(_qqMusicFavorite.CurrentState);
        using (new UiFreezeWatchdog.Operation("Panel.Settings")) ApplyFullPanelSettings(animate: false);
    }

    public void ToggleNear(Rect anchor, string targetMonitorDeviceId)
    {
        // Existing callers supply coordinates expressed at the target monitor's DPI.
        var monitor = _displayMonitorService.ResolveFixedMonitor(targetMonitorDeviceId);
        anchor.Scale((monitor?.DpiX ?? 96) / 96d, (monitor?.DpiY ?? 96) / 96d);
        ToggleNearPhysical(anchor, targetMonitorDeviceId);
    }

    private void ToggleNearPhysical(Rect anchor, string targetMonitorDeviceId, bool showOnly = false)
    {
        ++_showRequest;
        if (_isClosing)
        {
            if (IsVisible && !_surfaceDisposed)
                ReversePanelClose();
            return;
        }

        if (IsVisible)
        {
            if (showOnly)
            {
                _anchor = anchor;
                _targetMonitorDeviceId = targetMonitorDeviceId;
                UpdateLayout();
                PositionNear(anchor, targetMonitorDeviceId);
                _ = ActivatePanelAsync();
                ScheduleDeferredOpenRefresh();
            }
            else RequestClose();
            return;
        }

        bool fromClick = _clickForeground.HasValue;
        _anchor = anchor;
        _targetMonitorDeviceId = targetMonitorDeviceId;
        if (!fromClick) PreparePanelSurface();
        ShowActivated = false;
        _awaitingFirstFrame = true;
        using (new UiFreezeWatchdog.Operation("Panel.Show")) Show();
        using (new UiFreezeWatchdog.Operation("Panel.Layout")) UpdateLayout();
        using (new UiFreezeWatchdog.Operation("Panel.Position")) PositionNear(anchor, targetMonitorDeviceId);
        // The start state was set before Show; start now so the first rendered
        // frame participates in the reveal instead of painting a transparent frame.
        using (new UiFreezeWatchdog.Operation("Panel.Entrance")) BeginOpenAnimation();
        if (_awaitingFirstFrame) UiFreezeWatchdog.MarkPanel("AwaitFirstFrame");
        if (!fromClick)
        {
            _ = ActivatePanelAsync();
            ScheduleDeferredOpenRefresh();
        }
    }

    // One continuation after WPF has painted. A continuous input stream can
    // indefinitely starve Background, leaving the card at its initial scale.
    internal const DispatcherPriority PanelTransitionPriority = DispatcherPriority.Loaded;

    protected override void OnContentRendered(EventArgs e)
    {
        if (!_awaitingFirstFrame)
        {
            base.OnContentRendered(e);
            return;
        }
        _awaitingFirstFrame = false;
        using (new UiFreezeWatchdog.Operation("Panel.FirstFrame")) base.OnContentRendered(e);
        if (_surfaceDisposed || _isClosing || !IsVisible) return;
        UiFreezeWatchdog.MarkPanel("FirstFrame");
        if (_clickForeground is not { } foreground) return;
        long exit = _panelExitVersion;
        Dispatcher.BeginInvoke(() =>
        {
            bool Retired() => _surfaceDisposed || _isClosing || !IsVisible || exit != _panelExitVersion;
            if (Retired()) return;
            // Keep focus on the window the user was working in.
            if (!IsActive) _passiveForeground = foreground;
            _clickForeground = null;
            // The user may have switched apps while we painted the non-activating window.
            if (!IsActive && NativeMethods.GetForegroundWindow() != foreground && !KeepsPanelOpen && !_quickLaunchMenuOpen)
            {
                RequestClose();
                return;
            }
            // Resume only the visible controls here. Audio and player probes stay deferred.
            using var operation = new UiFreezeWatchdog.Operation("Panel.ResumeMotion");
            ResumeTaskbarScale();
            UpdatePlaybackMotion();
            RefreshPanelLyricRendering();
            UiFreezeWatchdog.MarkPanel("MotionResumed");
            ScheduleDeferredOpenRefresh();
        }, PanelTransitionPriority);
    }

    private async Task<bool> ActivatePanelAsync()
    {
        long exit = _panelExitVersion;
        bool Current() => exit == _panelExitVersion && !_isClosing && !_surfaceDisposed &&
            IsVisible && _panelPreferencesWindow is null && !Dispatcher.HasShutdownStarted;
        if (!Current()) return false;
        if (IsActive) return true;

        if (_anchorEdge.HasValue)
        {
            // Taskbar cards stay passive until a direct press inside the card.
            // This also covers a disappearing anchor and a close reversed mid-flight.
            _passiveForeground = NativeMethods.GetForegroundWindow();
            UiFreezeWatchdog.MarkPanel("ShownWithoutActivation");
            return false;
        }
        if (SettingsActivationGuard.Capture() is { } queue &&
            (queue.IsHung || !await SettingsActivationGuard.CanActivateAsync(
                () => Current() && SettingsActivationGuard.Capture() == queue, queue.Responsive)))
            return false;
        return ActivateCurrent();

        bool ActivateCurrent()
        {
            using var operation = new UiFreezeWatchdog.Operation("Panel.Activate");
            return Current() && !_anchorEdge.HasValue && (IsActive || Activate());
        }
    }

    /// <summary>
    /// 将可能枚举进程、音频会话或外部播放器的面板诊断与客户端红心刷新延后到后台优先级，
    /// 避免在打开面板时阻塞首帧。
    /// Defers diagnostic process/audio enumeration and client favorite refresh to Background priority
    /// so opening the panel keeps first-frame visuals crisp without stalling the first frame.
    /// </summary>
    private void ScheduleDeferredOpenRefresh()
    {
        // A blocked Background queue must not retain a closed card per click.
        if (_deferredOpenRefresh is not null) return;
        _deferredOpenRefresh = Dispatcher.BeginInvoke(() =>
        {
            _deferredOpenRefresh = null;
            if (_isClosing || !IsVisible || _surfaceDisposed)
                return;

            using (new UiFreezeWatchdog.Operation("Panel.Audio")) _ = RefreshAudioAsync();
            using (new UiFreezeWatchdog.Operation("Panel.Diagnostics")) RefreshConnectionPanelUi(refreshDiagnostics: true);
            using (new UiFreezeWatchdog.Operation("Panel.Favorite")) _qqMusicFavorite.RefreshClientFavorite();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// 显式打开统一连接面板并聚焦到指定播放器（由托盘「找不到歌名？」或设置页「查看连接指引」调用）。
    /// Explicitly opens the unified connection panel focused on a specific player (invoked from tray or settings).
    /// </summary>
    public void FocusConnectionGuide(string? playerId = null)
    {
        if (_onboardingBannerMode != PanelOnboardingBannerMode.None)
            DismissOnboarding();
        _forceGuideOpen = true;
        _choosingOtherPlayer = false;
        _focusedPlayerId = string.IsNullOrWhiteSpace(playerId) ? null : playerId.Trim();
        _selectedManualGuideId = _focusedPlayerId;
        _expandedRunningSteps = !string.IsNullOrWhiteSpace(_focusedPlayerId);
        _sourceFollowDismissed = false;
        ResetConnectionFeedback();
        RefreshConnectionPanelUi(refreshDiagnostics: true);
    }

    /// <summary>
    /// 首次使用时根据播放状态显示连接帮助或胶囊手势。
    /// Offers connection help or capsule controls depending on the current playback session.
    /// </summary>
    public void ShowFirstRunOnboardingBanner()
    {
        _onboardingBannerMode = PanelOnboardingBannerMode.FirstRun;
        _firstRunRescanned = false;
        MarkCurrentVersionSeen(_updateService?.CurrentVersion);
        ApplyOnboardingBannerState();
        LayoutConnectionOverlays();
        SyncConnectionOverlayTheme();
        SyncOnboardingStageOcclusion();
    }

    /// <summary>幂等关闭完整层，避免失活事件重入窗口关闭。 / Closes the full panel idempotently without deactivation reentrancy.</summary>
    internal void RequestClose()
    {
        if (_isClosing || (_panelPreferencesWindow is { MaterialDialogActive: true } settings && ReferenceEquals(settings.Owner, this)))
            return;

        using var operation = new UiFreezeWatchdog.Operation("Panel.Closing");
        if (_onboardingBannerMode != PanelOnboardingBannerMode.None)
        {
            _onboardingBannerMode = PanelOnboardingBannerMode.None;
            ApplyOnboardingBannerState();
        }
        _isClosing = true;
        _passiveForeground = null;
        _clickForeground = null;
        _awaitingFirstFrame = false;
        // Closing can reverse before OnClosed. Discard unsubmitted input without losing player confirmation.
        CancelPanelSeeking(includeSubmitted: false);
        RetirePendingReconnect();
        CancelDeferredOpenRefresh();
        long exitVersion = ++_panelExitVersion;
        CleanupPanelResizeForClose();
        if (AudioFlyoutPopup is not null) SetAudioDock(false, false);
        CloseOwnedPanelPreferences();
        if (_quickLaunchMenu is { } quick) quick.IsOpen = false;
        if (MelodyHoverHintButton?.ContextMenu?.IsOpen == true) MelodyHoverHintButton.ContextMenu.IsOpen = false;
        PanelRoot.IsHitTestVisible = false;
        ConfigureProgressTimer();
        RefreshPanelLyricRendering();
        UpdatePlaybackMotion();
        var motion = WindowTransition();
        if (!IsVisible || !motion.UseTransitions)
        {
            Close();
            return;
        }

        double exitScale = _anchorEdge.HasValue ? TaskbarScale(ResolveContentMotion(), PanelMotionStrength) : 1;
        var exitDuration = exitScale < 1 ? TimeSpan.FromMilliseconds(224) :
            motion.UseDecorativeEffects ? TimeSpan.FromMilliseconds(401) : motion.ExitDuration;
        void QueueClose()
        {
            // Do not destroy a top-level HWND inside a WPF animation callback.
            Dispatcher.BeginInvoke(() =>
            {
                if (!_isClosing || _surfaceDisposed || exitVersion != _panelExitVersion) return;
                using var closing = new UiFreezeWatchdog.Operation("Panel.Close");
                Close();
            }, PanelTransitionPriority);
        }
        if (exitScale < 1)
        {
            // Collapse toward the same pivot without clipping or resizing the HWND.
            PanelStack.Clip = null;
            var shrink = new SineEase { EasingMode = EasingMode.EaseInOut };
            var fade = new CubicEase { EasingMode = EasingMode.EaseIn };
            shrink.Freeze();
            fade.Freeze();
            AnimateTaskbarScale(Math.Min(PanelScale.ScaleX, exitScale), exitDuration, true, shrink);
            GlassControlMotion.Animate(PanelRoot, OpacityProperty, 0, exitDuration, true, completed: QueueClose, easing: fade);
        }
        else if (!motion.UseDecorativeEffects)
        {
            PanelStack.Clip = null;
            GlassControlMotion.Animate(PanelRoot, OpacityProperty, 0, exitDuration, true, completed: QueueClose);
        }
        else
        {
            RevealPanel(false, motion, exitDuration);
            GlassControlMotion.Animate(PanelRoot, OpacityProperty, 0, TimeSpan.FromMilliseconds(exitDuration.TotalMilliseconds * .72), true, delay: TimeSpan.FromMilliseconds(exitDuration.TotalMilliseconds * .28));
            double endScale = 1 - .075 * Math.Clamp(PanelMotionStrength, 0, 1);
            GlassControlMotion.Animate(PanelScale, ScaleTransform.ScaleXProperty, endScale, exitDuration, true);
            var closeAnimation = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation
            {
                From = PanelScale.ScaleY,
                To = endScale,
                Duration = exitDuration,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
            TrackPanelOutline(closeAnimation);
            closeAnimation.Completed += (_, _) => QueueClose();
            PanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, closeAnimation, HandoffBehavior.SnapshotAndReplace);
        }

        // 安全兜底：防止个别显卡/合成器丢掉动画 Completed 回调导致窗口滞留在半关闭不可点击状态。
        // Safety fallback so a dropped compositor animation callback can never leave the card stuck half-closed.
        StopCloseFallbackTimer();
        var fallbackDelay = exitDuration + TimeSpan.FromMilliseconds(280);
        var closeFallback = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = fallbackDelay };
        _closeFallbackTimer = closeFallback;
        closeFallback.Tick += (_, _) =>
        {
            StopCloseFallbackTimer();
            if (_isClosing && !_surfaceDisposed && exitVersion == _panelExitVersion)
                Close();
        };
        closeFallback.Start();
    }

    private void CancelDeferredOpenRefresh()
    {
        _deferredOpenRefresh?.Abort();
        _deferredOpenRefresh = null;
    }

    private void StopCloseFallbackTimer()
    {
        if (_closeFallbackTimer is null) return;
        _closeFallbackTimer.Stop();
        _closeFallbackTimer = null;
    }

    private void ReversePanelClose()
    {
        StopCloseFallbackTimer();
        _isClosing = false;
        _panelExitVersion++;
        PanelRoot.IsHitTestVisible = true;
        // Esc may have removed the pin while the closing animation suppressed
        // preference notifications. A rapid second click must honor that change.
        if (_lastPanelPreferences.StayOpen != IsPanelPinned)
        {
            _lastPanelPreferences = _lastPanelPreferences with { StayOpen = IsPanelPinned };
            UpdatePanelPreferenceButtons();
        }
        if (_panelFixedEnvelopeActive)
        {
            _activePanelScale = PanelPreferences.Normalize().PanelScale;
            RepositionAfterLegacyStripChange();
        }
        AnimatePanelOpen(WindowTransition());
        ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? _snapshot);
        ConfigureProgressTimer();
        UpdatePlaybackMotion();
        RefreshPanelLyricRendering();
        ScheduleDeferredOpenRefresh();
        if (_anchorTaskbar is null) _ = ActivatePanelAsync();
        else if (!IsActive) _passiveForeground = NativeMethods.GetForegroundWindow();
    }

    // Keep the taskbar card at fixed native bounds during open and close.
    internal static MotionProfile TransitionFor(MotionProfile profile, bool taskbar) =>
        taskbar && profile.UseDecorativeEffects
            ? MotionPolicy.Resolve(clientAreaAnimation: true, highContrast: false, lowPerformance: true)
            : profile;

    private MotionProfile WindowTransition() => TransitionFor(ResolvePanelMotion(), _anchorEdge.HasValue);

    private void PreparePanelSurface()
    {
        using var prepare = new UiFreezeWatchdog.Operation("Panel.Prepare");
        ApplyMotionEffects();
        SyncPanelGlowColor();
        PreparePanelEntrance();
    }

    private void PreparePanelEntrance()
    {
        var motion = WindowTransition();
        StopOutlineTracking();
        PanelRoot.BeginAnimation(OpacityProperty, null);
        PanelScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        PanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        PanelTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        PanelTranslate.BeginAnimation(TranslateTransform.YProperty, null);

        PanelRoot.Opacity = motion.UseTransitions ? 0 : 1;
        PanelRoot.IsHitTestVisible = true;
        var content = ResolveContentMotion();
        PanelScale.ScaleX = _anchorEdge.HasValue
            ? TaskbarScale(content, PanelMotionStrength)
            : EntranceScale(content, PanelMotionStrength);
        PanelScale.ScaleY = PanelScale.ScaleX;
        PanelTranslate.X = 0;
        PanelTranslate.Y = 0;
        RestoreEntranceContent();
    }

    private void BeginOpenAnimation()
    {
        if (_isClosing || _surfaceDisposed) return;
        PreparePanelEntrance();
        UpdatePanelOutline();
        UpdatePlaybackMotion();
        AnimatePanelOpen(WindowTransition());
    }

    private Point _panelPivot = new(.5, 1);
    private Size _panelSeed = new(304, 36);

    private void SetPanelSeed(Rect anchor, Rect card, TaskbarEdge edge)
    {
        _panelPivot = TaskbarPopupPlacement.PanelPivot(anchor, card, edge);
        _panelSeed = new Size(anchor.Width / Math.Max(.01, WorkAreaScale.ScaleX),
                              anchor.Height / Math.Max(.01, WorkAreaScale.ScaleY));
    }

    // Animate a local outline. Text keeps its proportions and the native window
    // stays fixed, even while the capsule is flush against a work-area boundary.
    private void RevealPanel(bool opening, MotionProfile motion, TimeSpan duration)
    {
        var size = PanelStack.RenderSize;
        if (!motion.UseDecorativeEffects || PanelMotionStrength <= 0 || size.Width < 1 || size.Height < 1)
        {
            PanelStack.Clip = null;
            return;
        }
        double strength = Math.Clamp(PanelMotionStrength, 0, 1);
        double dx = strength * Math.Max(0, size.Width - Math.Max(36, _panelSeed.Width));
        double dy = strength * Math.Max(0, size.Height - Math.Max(36, _panelSeed.Height));
        var seed = new Rect(dx * _panelPivot.X, dy * _panelPivot.Y, size.Width - dx, size.Height - dy);
        var whole = new Rect(-22, -22, size.Width + 44, size.Height + 48);
        var from = (PanelStack.Clip as RectangleGeometry)?.Rect ?? (opening ? seed : whole);
        // PanelRoot already fades in over the expanding clip. A second delayed fade on
        // the main content would leave a nearly opaque empty card when artwork is hidden.
        bool reversing = PanelStack.Clip is RectangleGeometry;
        void FadeContent(UIElement element, double delay)
        {
            if (element.Visibility != Visibility.Visible) return;
            double rest = (double)element.GetAnimationBaseValue(OpacityProperty);
            double start = reversing || !opening ? element.Opacity : rest * (1 - strength);
            var fade = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop });
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(start, TimeSpan.Zero));
            if (opening && !reversing)
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(start, TimeSpan.FromMilliseconds(delay)));
            double end = opening ? rest : rest * (1 - strength);
            fade.KeyFrames.Add(new SplineDoubleKeyFrame(end,
                TimeSpan.FromMilliseconds(opening ? delay + 175 : 145), new KeySpline(.26, .12, .2, 1)));
            if (!opening) fade.KeyFrames.Add(new LinearDoubleKeyFrame(end, duration + TimeSpan.FromMilliseconds(100)));
            fade.Freeze();
            element.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        }
        if (!opening || reversing)
        {
            FadeContent(MediaTextPanel, 0);
            FadeContent(PanoramicCaption, 0);
            FadeContent(CantileverDockHost, 0);
            FadeContent(TimelineAvailable, 0);
            FadeContent(LyricTheaterRoot, 0);
        }
        FadeContent(PanelTranslationButton, 202);
        FadeContent(PanelFocusButton, 202);
        FadeContent(PanelMoreButton, 202);
        var clip = new RectangleGeometry(from, 18, 18);
        PanelStack.Clip = clip;
        var reveal = DisplayRefreshRatePolicy.AtCurrentRate(new RectAnimation(from, opening ? whole : seed, duration)
        {
            EasingFunction = opening ? new QuarticEase { EasingMode = EasingMode.EaseOut }
                : new CubicEase { EasingMode = EasingMode.EaseInOut }
        });
        if (opening) reveal.Completed += (_, _) =>
        {
            if (ReferenceEquals(PanelStack.Clip, clip)) PanelStack.Clip = null;
        };
        clip.BeginAnimation(RectangleGeometry.RectProperty, reveal);
    }

    // Keep the coupled surface stationary. Reverse from the visible opacity instead of replaying a full fade.
    internal static TimeSpan TaskbarFadeIn(double opacity, double strength) =>
        TimeSpan.FromMilliseconds((130 + 72 * Math.Clamp(strength, 0, 1)) *
            Math.Sqrt(1 - Math.Clamp(opacity, 0, 1)));

    internal static double EntranceScale(MotionProfile content, double strength) =>
        content.UseDecorativeEffects ? 1 - .085 * Math.Clamp(strength, 0, 1) : 1;

    internal static double TaskbarScale(MotionProfile content, double strength) =>
        content.UseDecorativeEffects ? 1 - .24 * Math.Clamp(strength, 0, 1) : 1;

    // The popup stays at its final HWND bounds. Animate just its local transform
    // about the anchor edge after the click's first frame, without a moving clip.
    private void ResumeTaskbarScale()
    {
        if (!_anchorEdge.HasValue || _clickForeground.HasValue) return;
        bool animate = ResolveContentMotion().UseDecorativeEffects && PanelMotionStrength > 0;
        var ease = new SineEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        // Also replace a just-started close clock whose first tick still reads 1.
        AnimateTaskbarScale(1, TimeSpan.FromMilliseconds(320), animate, ease);
    }

    private void AnimateTaskbarScale(double scale, TimeSpan duration, bool animate, IEasingFunction ease)
    {
        GlassControlMotion.Animate(PanelScale, ScaleTransform.ScaleXProperty, scale, duration, animate, easing: ease);
        GlassControlMotion.Animate(PanelScale, ScaleTransform.ScaleYProperty, scale, duration, animate, easing: ease);
    }

    private void AnimatePanelOpen(MotionProfile motion)
    {
        if (_anchorEdge.HasValue && motion.UseTransitions && ResolveContentMotion().UseDecorativeEffects)
        {
            PanelStack.Clip = null;
            var ease = new SineEase { EasingMode = EasingMode.EaseOut };
            ease.Freeze();
            GlassControlMotion.Animate(PanelRoot, OpacityProperty, 1,
                TaskbarFadeIn(PanelRoot.Opacity, PanelMotionStrength), true, easing: ease);
            ResumeTaskbarScale();
            return;
        }
        var duration = motion.UseDecorativeEffects ? TimeSpan.FromMilliseconds(482) : motion.PanelDuration;
        RevealPanel(true, motion, duration);
        GlassControlMotion.Animate(PanelRoot, OpacityProperty, 1,
            motion.UseDecorativeEffects ? TimeSpan.FromMilliseconds(160) : duration, motion.UseTransitions);
        GlassControlMotion.Animate(PanelScale, ScaleTransform.ScaleXProperty, 1, duration, motion.UseTransitions);
        GlassControlMotion.Animate(PanelScale, ScaleTransform.ScaleYProperty, 1, duration, motion.UseTransitions);
    }

    private void ApplyMotionEffects()
    {
        DeviceCombo.ApplyTemplate();
        if (DeviceCombo.Template.FindName("PART_Popup", DeviceCombo) is System.Windows.Controls.Primitives.Popup popup)
            popup.PopupAnimation = ResolvePanelMotion().UseTransitions
                ? System.Windows.Controls.Primitives.PopupAnimation.Fade
                : System.Windows.Controls.Primitives.PopupAnimation.None;
        UpdatePanelGlowFlow();
        RefreshTrackTransitionPolicy();
    }

    private void ArtworkActionInputChanged(object sender, RoutedEventArgs e) => UpdateArtworkAction((UIElement)sender);
    private void ArtworkActionStateChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateArtworkAction((UIElement)sender);

    private void UpdateArtworkAction(UIElement button)
    {
        bool active = button.IsEnabled && (button.IsMouseOver || button.IsKeyboardFocused);
        GlassControlMotion.Animate(ArtworkHoverOverlay, OpacityProperty, active ? 1 : 0,
            TimeSpan.FromMilliseconds(active ? 150 : 190), IsVisible && ResolvePanelMotion().UseTransitions);
    }

    private void PositionNear(Rect anchor, string targetMonitorDeviceId)
    {
        if (_gpuResizeActive)
            return;
        if (_panelGrab.HasValue) return;
        if (_displayMonitorService.ResolveFixedMonitor(_pinnedPlacement?.DeviceId ?? targetMonitorDeviceId) is { } monitor)
            PlacePanel(anchor, monitor);
    }

    private void PlacePanel(Rect anchor, DisplayMonitorInfo monitor, PanelDrop? drop = null)
    {
        var scaleX = monitor.DpiX > 0 ? monitor.DpiX / 96d : 1d;
        var scaleY = monitor.DpiY > 0 ? monitor.DpiY / 96d : 1d;
        var work = monitor.WorkArea;
        if (work.Width <= 0 || work.Height <= 0)
            return;
        if (_pinnedPlacement is { } pinned)
            _pinnedPlacement = pinned with { DeviceId = monitor.DeviceId };
        if (drop is null && !_pinnedPlacement.HasValue && (_workAreaAnchor || _anchorTaskbar is { CanAnchorPanel: false }))
        {
            double x = _workAreaAnchor ? work.Left + work.Width / 2 : Math.Clamp(anchor.Left, work.Left, work.Right);
            double y = Math.Clamp(anchor.Top, work.Top, work.Bottom);
            anchor = _anchorEdge switch
            {
                TaskbarEdge.Top => new Rect(x, work.Top, 1, 1),
                TaskbarEdge.Left => new Rect(work.Left, y, 1, 1),
                TaskbarEdge.Right => new Rect(work.Right, y, 1, 1),
                _ => new Rect(x, work.Bottom, 1, 1)
            };
            _anchor = anchor;
        }
        var available = new Size(work.Width / scaleX, work.Height / scaleY);
        if (_panelWorkArea != available)
        {
            _panelWorkArea = available;
            ApplyPanelDensity();
            UpdateLayout();
        }
        if (TrySyncFixedPanelEnvelope(anchor, work, scaleX, scaleY, monitor.DeviceId, drop))
            return;
        double stripExtraHeight = GetSourceFollowStripExtraHeight();
        var height = (HeroDeck.Height + stripExtraHeight) * WorkAreaScale.ScaleY + PanelRoot.Margin.Top + PanelRoot.Margin.Bottom;
        if (height > available.Height + 0.5 || Width > available.Width + 0.5)
        {
            var clampedLayout = FullPanelResizePolicy.ResolveLayout(
                HeroDeck.Width,
                HeroDeck.Height,
                stripExtraHeight,
                _activePanelScale,
                available);
            _effectivePanelScale = clampedLayout.EffectiveScale;
            PanelRoot.Margin = new Thickness(
                clampedLayout.MarginHorizontal,
                clampedLayout.MarginTop,
                clampedLayout.MarginHorizontal,
                clampedLayout.MarginBottom);
            WorkAreaScale.ScaleX = WorkAreaScale.ScaleY = clampedLayout.EffectiveScale;
            Width = clampedLayout.WindowWidth;
            UpdateLayout();
            height = clampedLayout.WindowHeight;
        }
        var gap = _anchorEdge is TaskbarEdge.Left or TaskbarEdge.Right ? 8 * scaleX : 8 * scaleY;
        var origin = TaskbarPopupPlacement.CalculateOrigin(work, anchor,
            new Size(Math.Ceiling(Width * scaleX), Math.Ceiling(height * scaleY)), gap, alignRight: false, _anchorEdge);
        var physicalCard = new Rect(origin.X / scaleX + PanelRoot.Margin.Left, origin.Y / scaleY + PanelRoot.Margin.Top,
            HeroDeck.Width * WorkAreaScale.ScaleX, height - PanelRoot.Margin.Top - PanelRoot.Margin.Bottom);
        var physicalSeed = new Rect(anchor.X / scaleX, anchor.Y / scaleY, anchor.Width / scaleX, anchor.Height / scaleY);
        var revealEdge = TaskbarPopupPlacement.ResolveAnchorEdge(work, anchor, _anchorEdge);
        if (revealEdge is TaskbarEdge.Top or TaskbarEdge.Bottom)
            revealEdge = origin.Y < anchor.Top ? TaskbarEdge.Bottom : TaskbarEdge.Top;
        SetPanelSeed(physicalSeed, physicalCard, revealEdge);
        PanelRoot.RenderTransformOrigin = _panelPivot;
        // WPF Left/Top still use this window's previous DPI when it first opens on another screen.
        NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, 0,
            (int)Math.Round(origin.X), (int)Math.Round(origin.Y), 0, 0,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE);
    }

    private void PanelMonitorsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (_isClosing || _surfaceDisposed || !IsVisible) return;
        // A DPI notification from this HWND is normal while crossing displays.
        // An actual topology change may instead have removed the captured screen.
        if (ReferenceEquals(sender, _displayMonitorService))
        {
            _lastEnvPhysW = -1;
            if (_panelGrab.HasValue) EndPanelDrag(commit: false, reposition: false);
        }
        // A topology change can otherwise be lost while the resize envelope
        // owns the pointer. Restore the user's requested scale on the new screen.
        if (_pinnedPlacement.HasValue && (_isResizing || _isSpringResetting))
            CancelResizeForPanelPlacement();
        if (!_gpuResizeActive && !_isResizing && !_isSpringResetting &&
            _anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
            PositionNear(anchor, monitor);
    });

    private void OnSnapshotChanged(object? sender, MediaSnapshot snapshot)
    {
        // BUG-573: the service publishes CurrentSnapshot before raising the event.
        // A busy dispatcher needs one refresh, without retaining each old artwork.
        if (Interlocked.Exchange(ref _snapshotRefreshQueued, 1) != 0) return;
        Dispatcher.BeginInvoke(ApplyLatestSnapshot);
    }

    private void ApplyLatestSnapshot()
    {
        // A notification arriving during ApplySnapshot must be able to queue the next frame.
        Interlocked.Exchange(ref _snapshotRefreshQueued, 0);
        if (_isClosing || _surfaceDisposed) return;
        if (_mediaSessionService.CurrentSnapshot is { } latest) ApplySnapshot(latest);
    }

    internal static bool IsTimelineOnlyUpdate(MediaSnapshot previous, MediaSnapshot next) =>
        PlaybackIdentity.Matches(previous, next) &&
        previous.IsPlaying == next.IsPlaying &&
        previous.IsPlaybackChanging == next.IsPlaybackChanging &&
        string.Equals(previous.SourceId, next.SourceId, StringComparison.Ordinal) &&
        string.Equals(previous.SourceName, next.SourceName, StringComparison.Ordinal) &&
        previous.Duration.Equals(next.Duration) &&
        previous.PlaybackRate.Equals(next.PlaybackRate) &&
        previous.CanPlayPause == next.CanPlayPause &&
        previous.CanSkipPrevious == next.CanSkipPrevious &&
        previous.CanSkipNext == next.CanSkipNext &&
        previous.CanSeek == next.CanSeek &&
        previous.CanChangeRepeat == next.CanChangeRepeat &&
        previous.RepeatMode == next.RepeatMode &&
        previous.LyricTimingOffsetTenths == next.LyricTimingOffsetTenths &&
        ReferenceEquals(previous.Artwork, next.Artwork) &&
        !PanelColorFieldPolicy.CardAlbum.From(previous).ChangesPalette(PanelColorFieldPolicy.CardAlbum.From(next)) &&
        ReferenceEquals(previous.Lyrics, next.Lyrics) &&
        string.Equals(previous.LyricTimingKey, next.LyricTimingKey, StringComparison.Ordinal);

    private void ApplySnapshot(MediaSnapshot snapshot)
    {
        if (_isClosing)
            return;
        if (_pointerSeekIntent?.IsCurrent == false)
            EndPointerSeek();
        var previous = _snapshot;
        var sameRecording = PlaybackIdentity.Matches(previous, snapshot);
        if (!sameRecording)
            _pendingApplePlayback = null;
        var toggleLatchCleared = false;
        if (_toggleLatched && (!snapshot.IsConnected || !sameRecording ||
                               snapshot.IsPlaying == _latchedPlaying ||
                               Stopwatch.GetElapsedTime(_lastToggleSent) > PanelToggleLatchTimeout))
        {
            _toggleLatched = false;
            toggleLatchCleared = true;
        }
        if (_hasAppliedInitialSnapshot &&
            !toggleLatchCleared &&
            (!_forceGuideOpen || GuidePlayerId is not null) &&
            _pendingReconnect is null &&
            !_fadeIncomingArtwork &&
            IsTimelineOnlyUpdate(previous, snapshot))
        {
            _snapshot = snapshot;
            UpdateProgress();
            UpdateLyrics();
            return;
        }
        _hasAppliedInitialSnapshot = true;
        HandleInteractionSnapshotChange(snapshot);
        BeginTrackPresentationTransition(snapshot);
        var hadTitle = ConnectionPanelStatePolicy.HasTitledTrack(previous);
        var sourceChanged = snapshot.SourceId != previous.SourceId;
        var trackChanged = !sameRecording;
        _snapshot = snapshot;
        var hasTitleNow = ConnectionPanelStatePolicy.HasTitledTrack(snapshot);
        if (hasTitleNow && GuidePlayerId is null &&
            (!hadTitle || _pendingReconnect is not null || (_forceGuideOpen && trackChanged)))
            ClearConnectionGuide();
        if (trackChanged)
            _sourceFollowDismissed = false;
        if (sourceChanged) UpdatePlaybackModePolling();
        if (previous.IsPlaybackChanging != snapshot.IsPlaybackChanging)
            SetPlaybackWait(snapshot.IsPlaybackChanging);
        if (_showingPlaybackChange && !snapshot.IsPlaybackChanging) HideAudioFeedback();
        if (snapshot.IsPlaybackChanging && (!previous.IsPlaybackChanging || trackChanged))
            ShowAudioFeedback(snapshot.Position > 0 && !trackChanged ? "Panel.Feedback.Buffering" : "Panel.Feedback.Loading");
        else if (sourceChanged && hadTitle && snapshot.IsConnected && !string.IsNullOrWhiteSpace(snapshot.SourceName))
            ShowAudioFeedback("Panel.Feedback.SwitchedSource", false, snapshot.SourceName);
        if (PanelLyricTimingTarget.FromSnapshot(previous) != PanelLyricTimingTarget.FromSnapshot(snapshot))
            LyricTimingTargetChanged?.Invoke();
        TitleText.Text = ResolvePanelTrackTitle();
        ArtistText.Text = ResolvePanelTrackSubtitle();
        ArtistText.Visibility = string.IsNullOrWhiteSpace(ArtistText.Text) ? Visibility.Collapsed : Visibility.Visible;
        ApplyLyricsSourceLine(snapshot);
        if (!ReferenceEquals(ArtworkImage.Source, snapshot.Artwork))
        {
            ArtworkImage.Source = snapshot.Artwork;
            RefreshGearInk();
        }
        ArtworkImageClipHost.Visibility = snapshot.Artwork is null ? Visibility.Collapsed : Visibility.Visible;
        // Keep the matte vinyl sleeve visible underneath while incoming artwork cross-dissolves in, eliminating blank flashes.
        ArtworkPlaceholder.Visibility = snapshot.Artwork is null || _fadeIncomingArtwork ? Visibility.Visible : Visibility.Collapsed;
        SetButtonAvailability(PreviousButton, snapshot.CanSkipPrevious);
        SetButtonAvailability(NextButton, snapshot.CanSkipNext);
        SetButtonAvailability(PlayButton, snapshot.IsConnected && snapshot.CanPlayPause);
        bool canClickRepeat = snapshot.CanChangeRepeat && MediaRepeatAvailability.IsClickable(snapshot.RepeatMode, snapshot.SourceId);
        // 浏览器标签页会话或零插件 foobar2000 不支持循环模式切换时直接隐藏按钮，避免展示点了无反应的死按钮。
        // Hide the repeat button when repeat control is unavailable on browsers or plugin-free foobar2000 instead of leaving a dead button.
        RepeatButton.Visibility = snapshot.IsConnected && !canClickRepeat &&
            MediaRepeatAvailability.ShouldHideWhenUnavailable(snapshot.SourceId)
            ? Visibility.Collapsed
            : Visibility.Visible;
        SetButtonAvailability(RepeatButton, canClickRepeat);
        UpdatePlaybackModeLabelAndGlyph(snapshot.RepeatMode);
        UpdateRepeatButtonVisual(snapshot.RepeatMode);
        bool displayedPlaying = _toggleLatched ? _latchedPlaying : snapshot.IsPlaying;
        ShowPlaybackAction(displayedPlaying);
        UpdatePanelGlowFlow();
        ProgressSlider.IsEnabled = snapshot.CanSeek && snapshot.Duration > 0;
        if (!ProgressSlider.IsEnabled && _cueOwner is { } owner) HideCue(owner);
        TimelineAvailable.Visibility = snapshot.Duration > 0 ? Visibility.Visible : Visibility.Collapsed;
        TimelineUnavailableText.Visibility = snapshot.Duration > 0 ? Visibility.Collapsed : Visibility.Visible;
        _isWritingProgress = true;
        try { ProgressSlider.Maximum = Math.Max(1, snapshot.Duration); }
        finally { _isWritingProgress = false; }
        DurationText.Text = FormatTime(snapshot.Duration);
        UpdateProgress();
        UpdateLyrics();
        SyncStandbyVisualState();
        SyncQQMusicLegacyNotice();
        SyncPanelGlowColor();
        if (_onboardingBannerMode == PanelOnboardingBannerMode.FirstRun && hadTitle != hasTitleNow)
            RefreshOnboarding();
        ApplyFavoriteState(_qqMusicFavorite.CurrentState);
        if (!_displaySuspended && _currentVolume is null && IsVisible && !_clickForeground.HasValue)
            _ = RefreshAudioAsync();
        CompleteTrackPresentationTransition();
    }

    private string ResolvePanelTrackTitle()
    {
        if (!_snapshot.IsConnected)
            return Translations.Get("Panel.FullPanel.NoMedia");

        return string.IsNullOrWhiteSpace(_snapshot.Title)
            ? Translations.Get("Panel.FullPanel.Untitled")
            : _snapshot.Title;
    }

    private string ResolvePanelTrackSubtitle()
    {
        if (!_snapshot.IsConnected)
            return Translations.Get("Panel.FullPanel.WaitingForMedia");

        return string.IsNullOrWhiteSpace(_snapshot.Artist) ? _snapshot.SourceName : _snapshot.Artist;
    }

    private void SyncStandbyVisualState()
    {
        bool connected = _snapshot.IsConnected;
        if (CompactTrackHeader is not null)
        {
            var content = FullPanelContentLayout.Resolve(_sections, PanelPreferences);
            CompactTrackHeader.Visibility = content.ShowTrackHeader(_snapshot.Lyrics?.Document.Lines.Count > 0)
                ? Visibility.Visible : Visibility.Collapsed;
        }
        bool playing = connected && (_toggleLatched ? _latchedPlaying : _snapshot.IsPlaying);
        if (StandbySleeveVisual is not null)
        {
            StandbySleeveVisual.IsConnected = connected;
            StandbySleeveVisual.IsPlaying = playing;
            StandbySleeveVisual.UseFocusPalette = UsesFocusPalette;
            StandbySleeveVisual.HighContrastMode = SystemParameters.HighContrast;

            // Smooth mechanical tonearm sweep: parked on rest (0.0) -> poised beside rim (0.22) -> stylus on groove (1.0)
            double targetEngagement = !connected ? 0.0 : (playing ? 1.0 : 0.22);
            bool animateArm = IsVisible && !_isClosing && ResolvePanelMotion().UseTransitions && !SystemParameters.HighContrast;
            GlassControlMotion.Animate(
                StandbySleeveVisual,
                StandbySleeveArt.TonearmEngagementProperty,
                targetEngagement,
                TimeSpan.FromMilliseconds(460),
                animateArm);
        }

        if (StandbyStageHost is not null)
        {
            // 统一连接面板独立于歌词与控制区显隐；由它接管无曲名待机态，不再依赖 LyricsVisible。
            // The unified connection panel owns disconnected/untitled states independently of LyricsVisible or MediaControlsSection.
            StandbyStageHost.Visibility = Visibility.Collapsed;
        }

        RefreshConnectionPanelUi(refreshDiagnostics: false);

        if (PanelLyricsToggle is not null)
            PanelLyricsToggle.Opacity = connected ? 1.0 : 0.60;
    }

    private void OnTaskbarExperienceSettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_surfaceDisposed || _isClosing) return;
            ApplyFullPanelSettings(animate: true);
            RepositionAfterLegacyStripChange();
            if (!_isClosing && _onboardingBannerMode != PanelOnboardingBannerMode.None)
            {
                ApplyOnboardingBannerState();
                SyncConnectionOverlayTheme();
            }
        });

    private void OnExtraFeaturesSettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosing)
            {
                RefreshConnectionPanelUi(refreshDiagnostics: false);
                if (_onboardingBannerMode != PanelOnboardingBannerMode.None)
                {
                    ApplyOnboardingBannerState();
                    SyncConnectionOverlayTheme();
                }
            }
        });

    private void OnPanelSessionsChanged(IReadOnlyList<MediaSessionOption> options) => RefreshVisibleGuide();

    private void OnSystemMediaAvailabilityChanged() => RefreshVisibleGuide();

    private void RefreshVisibleGuide() =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing || !IsVisible)
                return;

            bool needsDiagnosticRefresh = !ConnectionPanelStatePolicy.HasTitledTrack(_snapshot) || _forceGuideOpen;
            RefreshConnectionPanelUi(refreshDiagnostics: needsDiagnosticRefresh);
        });

    /// <summary>
    /// Recomputes text composed in code after a language change. Bound text refreshes from WPF resources.
    /// </summary>
    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_surfaceDisposed || _isClosing) return;
            TitleText.Text = ResolvePanelTrackTitle();
            ArtistText.Text = ResolvePanelTrackSubtitle();
            ArtistText.Visibility = string.IsNullOrWhiteSpace(ArtistText.Text) ? Visibility.Collapsed : Visibility.Visible;
            ApplyLyricsSourceLine(_snapshot);
            ApplyVolumeToUi();
            SyncQQMusicLegacyNotice();
            UpdatePanelPreferenceButtons();
            if (_updateService != null) ApplyUpdateBadge(_updateService.CurrentState);
            UpdatePlaybackModeLabelAndGlyph(_snapshot.RepeatMode);
            UpdateLyrics();
            RefreshConnectionPanelUi(refreshDiagnostics: false);
            if (_onboardingBannerMode != PanelOnboardingBannerMode.None)
            {
                ApplyOnboardingBannerState();
                LayoutConnectionOverlays();
                SyncConnectionOverlayTheme();
            }
            // 红心提示语由代码拼接，语言切换后必须重算；无状态（按钮还没渲染过）时跳过。
            // The heart tooltip is composed in code and must be recomposed after a language change; skipped when no state has
            // been rendered yet.
            _appliedFavoriteVisual = null;
            if (_lastFavoriteState is { } favorite)
            {
                ApplyFavoriteState(favorite);
            }
        });

    private static string PlaybackModeTextKey(MediaRepeatMode mode) => mode switch
    {
        MediaRepeatMode.Shuffle => "Panel.Repeat.Shuffle",
        MediaRepeatMode.ShuffleAll => "Panel.Repeat.ShuffleAll",
        MediaRepeatMode.ShuffleOne => "Panel.Repeat.ShuffleOne",
        MediaRepeatMode.Radar => "Panel.Repeat.Radar",
        MediaRepeatMode.One => "Panel.Repeat.One",
        MediaRepeatMode.Once => "Panel.Repeat.Once",
        MediaRepeatMode.All => "Panel.Repeat.All",
        MediaRepeatMode.Off => "Panel.Repeat.Sequential",
        _ => "Panel.Repeat.Unavailable"
    };

    internal static string PlaybackModeLabel(MediaSnapshot snapshot)
    {
        var mode = snapshot.RepeatMode;
        var unavailableKey = NetEaseTransport.IsSource(snapshot.SourceId)
            ? "Panel.Repeat.NetEaseUnavailable"
            : "Panel.Repeat.Unavailable";
        var label = Translations.Get(mode == MediaRepeatMode.Unavailable ? unavailableKey : PlaybackModeTextKey(mode));
        var hint = mode == MediaRepeatMode.Radar ? "Panel.Repeat.RadarToOne" : "Panel.Repeat.ClickToChange";
        return snapshot.CanChangeRepeat ? Translations.Format(hint, label) : label;
    }

    private void UpdatePlaybackModeLabelAndGlyph(MediaRepeatMode mode)
    {
        RepeatButton.ToolTip = PlaybackModeLabel(_snapshot);
        RepeatIcon.Glyph = PlaybackModeGlyph(mode);
    }

    internal static HiFiTransportGlyph PlaybackModeGlyph(MediaRepeatMode mode) => mode switch
        {
            MediaRepeatMode.Shuffle => HiFiTransportGlyph.Shuffle,
            MediaRepeatMode.ShuffleAll => HiFiTransportGlyph.ShuffleAll,
            MediaRepeatMode.ShuffleOne => HiFiTransportGlyph.ShuffleOne,
            MediaRepeatMode.Radar => HiFiTransportGlyph.Radar,
            MediaRepeatMode.Off => HiFiTransportGlyph.Sequential,
            MediaRepeatMode.Once => HiFiTransportGlyph.Once,
            _ => HiFiTransportGlyph.Repeat
        };

    private void UpdateRepeatButtonVisual(MediaRepeatMode mode, bool animate = false, TimeSpan? duration = null)
    {
        RepeatIcon.IsRepeatOne = mode == MediaRepeatMode.One;
        bool active = mode is not (MediaRepeatMode.Off or MediaRepeatMode.Unavailable);
        RepeatButton.ClearValue(BackgroundProperty);
        RepeatButton.ClearValue(BorderBrushProperty);
        if (RepeatIcon is not null)
        {
            var ink = active ? "HiFiDockInkStrongBrush" : "HiFiDockInkBrush";
            if (!ReferenceEquals(RepeatIcon.Foreground, TryFindResource(ink)))
                RepeatIcon.SetResourceReference(ForegroundProperty, ink);
            double opacity = active ? 1.0 : 0.80;
            if (animate || RepeatIcon.Opacity != opacity)
                GlassControlMotion.Animate(RepeatIcon, OpacityProperty, opacity, duration ?? TimeSpan.Zero, animate);
        }
    }

    /// <summary>
    /// 显示当前曲目的歌词来源。
    /// Shows the lyric source of the current track.
    ///
    /// 没有歌词时整行收起：这一行的存在意义是回答"这句歌词是哪来的"，没有歌词时它没有可回答的问题。
    /// 当播放器本身已提供来源徽章（如 QQ音乐）且与歌词来源一致时，抑制冗余重复，保持信息层级简洁纯粹。
    /// The line collapses without lyrics: its whole point is to answer "where did this lyric come from", and without lyrics there
    /// is no such question. When the player already provides a source badge matching the lyric provider, suppress the redundant
    /// duplicate to maintain a clean visual hierarchy.
    /// </summary>
    private void ApplyLyricsSourceLine(MediaSnapshot snapshot)
    {
        if (snapshot.Lyrics is not { } lyrics || string.IsNullOrWhiteSpace(lyrics.Source))
        {
            LyricsSourceText.Text = string.Empty;
            LyricsSourceText.Visibility = Visibility.Collapsed;
            return;
        }

        var sourceDisplayName = LyricsSourceCatalog.GetDisplayName(lyrics.Source);

        // 若当前播放会话已有来源徽章（如 QQ音乐、网易云等），且歌词提供方与该播放器一致，
        // 则不再在旁边重复显示"歌词来源：QQ 音乐"，保持元数据区极致清爽。
        if (IsSameSourceProvider(snapshot.SourceName, sourceDisplayName))
        {
            LyricsSourceText.Text = string.Empty;
            LyricsSourceText.Visibility = Visibility.Collapsed;
            return;
        }

        var wasHidden = LyricsSourceText.Visibility != Visibility.Visible;
        var prefix = string.IsNullOrWhiteSpace(snapshot.SourceName) ? string.Empty : "· ";
        LyricsSourceText.Text = prefix + Translations.Format(
            "Panel.FullPanel.LyricsSource",
            sourceDisplayName);
        LyricsSourceText.Visibility = Visibility.Visible;

        // 从隐藏切到可见时做一个微入场淡入。/ A subtle fade-in entrance when transitioning from hidden to visible.
        if (wasHidden && ResolvePanelMotion().UseTransitions)
        {
            LyricsSourceText.Opacity = 0;
            LyricsSourceText.BeginAnimation(OpacityProperty,
                DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(0.55, TimeSpan.FromMilliseconds(250))
                {
                    EasingFunction = new PowerEase { Power = 3, EasingMode = EasingMode.EaseOut }
                }));
        }
    }

    private static bool IsSameSourceProvider(string? sessionSource, string? lyricsSource)
    {
        if (string.IsNullOrWhiteSpace(sessionSource) || string.IsNullOrWhiteSpace(lyricsSource))
            return false;

        var s1 = sessionSource.Replace(" ", string.Empty).ToLowerInvariant();
        var s2 = lyricsSource.Replace(" ", string.Empty).ToLowerInvariant();
        return s1.Contains(s2) || s2.Contains(s1);
    }

    private void SyncPanelGlowColor()
    {
        ApplyCapsuleGlassAppearance();
        SyncConnectionOverlayTheme();
    }

    private void ApplyFullPanelSettings(bool animate)
    {
        if (_isClosing)
            return;

        var settings = SettingsManager.Current.TaskbarExperience.FullPanel.Normalize();
        bool refreshAudio = settings.AudioControlsVisible && !_sections.AudioControlsVisible && IsVisible;
        bool transportChanged = settings.MediaControlsVisible != _sections.MediaControlsVisible;
        _sections = settings;
        if (transportChanged && !settings.MediaControlsVisible)
            CancelPanelSeeking();
        var motion = ResolvePanelMotion();
        bool transition = animate && IsVisible && motion.UseTransitions;
        if (!settings.AudioControlsVisible) SetAudioDock(false, false);

        SetSectionVisibility(MediaInfoSection, settings.MediaInfoVisible && !PanelPreferences.HideArtwork);
        // Lyrics, transport and the audio trigger share a container but have independent visibility.
        SetSectionVisibility(MediaControlsSection, settings.MediaControlsVisible || settings.AudioControlsVisible || PanelPreferences.LyricsVisible);
        SetSectionVisibility(TransportButtons, settings.MediaControlsVisible);
        SetSectionVisibility(AudioControlsSection, settings.AudioControlsVisible);
        RefreshHeroDeckLayout();
        if (transportChanged)
        {
            UpdateLyrics();
            if (settings.MediaControlsVisible)
                UpdateProgress();
            ConfigureProgressTimer();
        }
        if (refreshAudio && !_clickForeground.HasValue) _ = RefreshAudioAsync();

        void SetSectionVisibility(UIElement section, bool visible)
        {
            bool wasVisible = section.Visibility == Visibility.Visible;
            if (!wasVisible && visible)
            {
                GlassControlMotion.Animate(section, OpacityProperty, 0, TimeSpan.Zero, false);
                section.Visibility = Visibility.Visible;
            }
            section.IsHitTestVisible = visible;
            bool fade = transition && section.IsVisible;
            GlassControlMotion.Animate(section, OpacityProperty, visible ? 1 : 0,
                visible ? motion.FastDuration : motion.ExitDuration, fade, completed: () =>
                {
                    if (visible) return;
                    section.Visibility = Visibility.Collapsed;
                    RefreshHeroDeckLayout();
                });
        }
    }

    private Task RefreshAudioAsync() => RefreshAudioCoreAsync();

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (_toggleLatched && Stopwatch.GetElapsedTime(_lastToggleSent) >= PanelToggleLatchTimeout)
        {
            _toggleLatched = false;
            ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected);
        }
        if (IsVisible)
            _qqMusicFavorite.RefreshClientFavorite();
        if (CanDismissPassivePanel)
        {
            var foreground = NativeMethods.GetForegroundWindow();
            if (foreground != 0 && foreground != _passiveForeground)
            {
                RequestClose();
                return;
            }
        }
        RefreshTaskbarAnchor();
        ConfigureProgressTimer();
        if (_sections.MediaControlsVisible || _seekConfirmation.IsPending)
            UpdateProgress();
        UpdateLyrics();
    }

    /// <summary>
    /// 更新完整面板中的实时歌词卡片。
    /// Updates the live lyrics card in the full panel.
    /// </summary>
    private void UpdateLyrics()
    {
        UpdatePanelLyricLine();
    }

    private void UpdateProgress()
    {
        ConfigureProgressTimer();
        var presentation = _seekConfirmation.Read(_snapshot, DateTimeOffset.UtcNow);
        var position = presentation.Position;
        if (!_isSeeking && !_isKeyboardSeeking && Math.Abs(ProgressSlider.Value - position) > 0.00001)
        {
            _isWritingProgress = true;
            try { ProgressSlider.Value = position; }
            finally { _isWritingProgress = false; }
        }
        DisplayPositionText(_isSeeking || _isKeyboardSeeking ? ProgressSlider.Value : position);
        if (presentation.Outcome == PanelSeekOutcome.TimedOut)
            ShowAudioFeedback(PanelSeekConfirmation.UnconfirmedFeedback(_snapshot), error: true);
    }

    private static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            seconds = 0;
        long total = (long)Math.Min(seconds, TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond);
        long minutes = total / 60;
        return minutes >= 60
            ? $"{minutes / 60}:{minutes % 60:00}:{total % 60:00}"
            : $"{minutes}:{total % 60:00}";
    }

    private static void SetButtonAvailability(System.Windows.Controls.Button button, bool enabled)
    {
        // 只写 IsEnabled：禁用视觉交给模板触发器的 0.4 档。此前这里同时写本地 Opacity=0.32，
        // 依赖属性"本地值 > 模板触发器"的优先级让它永远压过模板精心定下的 0.4——
        // 循环键在 QQ 音乐等 CanChangeRepeat=false 的会话上就以 0.32 渲染，深底上接近隐身。
        // Write IsEnabled only; the disabled look belongs to the template trigger's 0.4 step. This used to also
        // assign a local Opacity=0.32, and dependency-property precedence (local value > template trigger) let it
        // override the template's researched 0.4 forever — the repeat key rendered at 0.32 on sessions like QQ
        // Music's (CanChangeRepeat=false), nearly invisible on the dark body.
        button.IsEnabled = enabled;
    }

    private bool IsCurrentControlSource => !_isClosing && _buttonPress.SamePlayer && _snapshot.IsConnected &&
        _mediaSessionService.CurrentSnapshot?.SourceId == _snapshot.SourceId;

    private async void PreviousButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsCurrentControlSource && _snapshot.CanSkipPrevious) await _mediaSessionService.SkipPreviousAsync();
    }
    /// <summary>
    /// 播放/暂停的乐观闩锁：QQ 音乐对 SMTC 状态的上报滞后约 10 秒（实测：点暂停 0.3 秒内音频已停、点恢复约 10 秒才出声，
    /// PlaybackStatus 都要 ~10 秒才翻转），跟着快照画图标会让按钮看起来毫无反应。点按即翻图标并闩住所信状态，
    /// 快照追上（或 15 秒兜底）后交还。
    /// Optimistic latch for play/pause: QQ Music reports its SMTC status ~10 s late (measured: audio stops within 0.3 s of a
    /// pause click and resumes only after ~10 s, with PlaybackStatus flipping at the ~10 s mark either way), so painting the
    /// icon from the snapshot makes the button look dead. Flip on click, latch the believed state, and hand control back when
    /// the snapshot catches up — or at the 15 s backstop.
    /// </summary>
    private static readonly TimeSpan PanelToggleLatchTimeout = MediaPlaybackExpectation.ConfirmationTimeout;
    private long _lastToggleSent;
    private bool _toggleLatched;
    private bool _latchedPlaying;
    private bool? _pendingApplePlayback;
    private int _playbackRequest;
    private bool? _showingPauseAction;

    private void ShowPlaybackAction(bool playing)
    {
        PanelPlayPauseMorph.IsPlaying = playing;
        ArtworkHoverPlayIcon.IsPlaying = playing;
        if (_showingPauseAction == playing) return;
        _showingPauseAction = playing;
        var label = playing ? "Loc.Common.Pause" : "Loc.Common.Play";
        PlayButton.SetResourceReference(ToolTipProperty, label);
        PlayButton.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, label);
    }

    /// <summary>
    /// 乐观播放/暂停：意图取自当前呈现的状态（闩锁或快照），图标立即翻转并发送绝对命令。
    /// 按钮与封面点击绑定共用这一条路径，任何入口都不再对滞后会话发盲切换。
    /// Optimistic play/pause: the intent comes from the currently presented state (latch or snapshot); the icon
    /// flips immediately and an absolute command goes out. The button and the artwork click binding share this
    /// one path, so no entry point blind-toggles a lagging session any more.
    /// </summary>
    private async Task TogglePlaybackOptimisticallyAsync()
    {
        if (!IsCurrentControlSource || !_snapshot.CanPlayPause)
            return;
        var source = _snapshot.SourceId;
        var apple = NativeMediaTransport.IsAppleMusic(source);
        var request = ++_playbackRequest;
        var requested = apple ? _pendingApplePlayback : _toggleLatched ? _latchedPlaying : (bool?)null;
        var target = !(requested ?? _snapshot.IsPlaying);
        if (apple)
        {
            // Keep rapid click intents ordered while Connecting; the native readback owns the icon and lyrics.
            _pendingApplePlayback = target;
        }
        else
        {
            _latchedPlaying = target;
            _toggleLatched = true;
            ShowPlaybackAction(target);
        }
        _lastToggleSent = Stopwatch.GetTimestamp();
        var sent = _mediaSessionService.SetPlaybackAsync(target);
        if (!apple) LatchPanelLyricPlayback(target);
        SyncStandbyVisualState();
        SyncPanelGlowColor();
        UpdatePanelGlowFlow();
        bool accepted = await sent;
        if (_isClosing || request != _playbackRequest || _snapshot.SourceId != source) return;
        _pendingApplePlayback = null;
        if (apple || !accepted)
        {
            _toggleLatched = false;
            ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected);
            if (!accepted && _snapshot.SourceId == source && _snapshot.IsPlaying != target)
                ShowAudioFeedback("Panel.Feedback.TransportFailed", error: true);
        }
    }

    private async void PlayButton_Click(object sender, RoutedEventArgs e) => await TogglePlaybackOptimisticallyAsync();
    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsCurrentControlSource && _snapshot.CanSkipNext) await _mediaSessionService.SkipNextAsync();
    }
    private async void RepeatButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsCurrentControlSource) return;
        var source = _snapshot.SourceId;
        if (!MediaRepeatAvailability.IsQQMusic(source))
        {
            await _mediaSessionService.CycleRepeatModeAsync(source);
            return;
        }
        if (_qqModeChangePending) return;
        _qqModeChangePending = true;
        var before = _snapshot.RepeatMode;
        ShowAudioFeedback("Panel.Repeat.Changing");
        try
        {
            await _mediaSessionService.CycleRepeatModeAsync(source);
            var after = _mediaSessionService.CurrentSnapshot;
            if (!IsVisible || _isClosing || after?.SourceId != source) return;
            if (after.RepeatMode != before && after.RepeatMode != MediaRepeatMode.Unavailable)
                ShowAudioFeedback(PlaybackModeTextKey(after.RepeatMode));
            else
                ShowAudioFeedback("Panel.Repeat.QQUnconfirmed", error: true);
        }
        finally { _qqModeChangePending = false; }
    }

    private void RepeatButton_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdatePlaybackModePolling();

    private void UpdatePlaybackModePolling()
    {
        _playbackModeTimer.IsEnabled = !_displaySuspended && !_isClosing && RepeatButton.IsVisible &&
            (MediaRepeatAvailability.UsesNativeMode(_snapshot.SourceId) || SpotifyTransport.IsDesktopSource(_snapshot.SourceId));
        if (_playbackModeTimer.IsEnabled)
            _ = _mediaSessionService.RefreshPlaybackModeAsync();
    }

    private void PlaybackModeTimer_Tick(object? sender, EventArgs e) => _ = _mediaSessionService.RefreshPlaybackModeAsync();

    /// <summary>
    /// 下拉展开时只在列表为空时补载（面板刚打开、初始加载还没回来）：绝不能在下拉开着期间重设
    /// ItemsSource/SelectedItem——那会重建条目宿主，把刚弹出的下拉直接顶没（用户实测"点一下
    /// 不弹出下拉"）。列表就绪由面板每次打开时的 RefreshAudioAsync 负责，展开动作零干扰。
    /// The dropdown refreshes only when its list is still empty (the panel just opened and the initial
    /// load has not returned): never reassign ItemsSource/SelectedItem while the popup is open — that
    /// rebuilds the items host and collapses the freshly opened dropdown (user-reported "clicking does
    /// not pop the dropdown"). A populated list is guaranteed by RefreshAudioAsync on every panel open,
    /// so expanding the dropdown touches nothing.
    /// </summary>
    private async void DeviceCombo_DropDownOpened(object sender, EventArgs e)
    {
        if (DeviceCombo.Items.Count == 0)
            await RefreshAudioAsync();
    }
    private async void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoadingDevices && DeviceCombo.SelectedItem is AudioDeviceOption device)
        {
            var version = ++_deviceApplyVersion;
            await ApplyOutputDeviceAsync(device, version, TimeSpan.Zero);
        }
    }

    private void DeviceCombo_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DeviceCombo.IsDropDownOpen || e.Delta == 0) return;
        var devices = DeviceCombo.Items.OfType<AudioDeviceOption>().ToList();
        var signedSteps = TrayWheelPolicy.GetDeviceSteps(e.Delta);
        if (devices.Count == 0 || signedSteps == 0)
            return;

        var current = DeviceCombo.SelectedItem is AudioDeviceOption selected
            ? Math.Max(0, devices.IndexOf(selected))
            : 0;
        var target = devices[WheelInput.MoveCircular(current, signedSteps, devices.Count)];
        _isLoadingDevices = true;
        try
        {
            DeviceCombo.SelectedItem = target;
        }
        finally
        {
            _isLoadingDevices = false;
        }

        var version = ++_deviceApplyVersion;
        _ = ApplyOutputDeviceAsync(target, version, DeviceWheelApplyDelay);
        e.Handled = true;
    }

    private Task ApplyOutputDeviceAsync(AudioDeviceOption device, int version, TimeSpan delay) =>
        ApplyOutputDeviceCoreAsync(device, version, delay);

    /// <summary>鼠标正按住音量滑块（拖动中）：拖动期间的 ValueChanged 不逐格下发，落点仍由松手路径统一应用。
    /// Mouse is holding the volume slider (dragging): ValueChanged stays passive so per-tick changes do not spam
    /// the mixer; the release path applies the landing value as before.</summary>
    private ApplicationVolumeSnapshot? _volumeDragStart;

    private void VolumeSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isClosing || _currentVolume is not { } volume) return;
        _volumeDragStart = volume;
        _volumeApplyVersion++;
        _pendingMuteTarget = null;
    }

    private async void VolumeSlider_LostMouseCapture(object sender, MouseEventArgs e)
    {
        ReviewPanelFocusAfterPopup();
        if (_volumeDragStart is not { } start)
            return;
        _volumeDragStart = null;
        if (!_isClosing && Mouse.LeftButton == MouseButtonState.Released &&
            start.SameRoute(_currentVolume))
            await QueueVolumeApplyAsync((int)Math.Round(VolumeSlider.Value), TimeSpan.Zero);
        else
            ApplyVolumeToUi();
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // 鼠标（拖动/点选/滚轮）各有自己的下发路径，程序化回写被 _isLoadingDevices 挡住；
        // 能走到这里的改动来自键盘，与滚轮同一去抖节奏下发，百分号文本即时跟手。
        // Mouse paths (drag / click-to-point / wheel) apply on their own and programmatic writes are gated by
        // _isLoadingDevices; what reaches here comes from the keyboard, debounced like the wheel, with the
        // percentage text following immediately.
        if (VolumeText is null || _isApplyingAudioUi || _isLoadingDevices || _currentVolume is null)
            return;

        var value = (int)Math.Round(e.NewValue);
        VolumeText.Text = $"{value}%";
        if (_volumeDragStart is not null)
            return;
        _ = QueueVolumeApplyAsync(value, VolumeWheelApplyDelay);
    }

    private async void VolumeSlider_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_volumeDragStart is not { } start)
            return;
        _volumeDragStart = null;
        if (!start.SameRoute(_currentVolume))
        {
            ApplyVolumeToUi();
            return;
        }
        var value = (int)Math.Round(VolumeSlider.Value);
        VolumeText.Text = $"{value}%";
        await QueueVolumeApplyAsync(value, TimeSpan.Zero);
    }

    private void VolumeSlider_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_currentVolume is null)
            return;

        var steps = TrayWheelPolicy.GetVolumeSteps(e.Delta);
        if (steps == 0)
            return;
        var value = Math.Clamp((int)Math.Round(VolumeSlider.Value) + steps * 2, 0, 100);
        _isApplyingAudioUi = true;
        try { VolumeSlider.Value = value; VolumeText.Text = $"{value}%"; }
        finally { _isApplyingAudioUi = false; }
        _ = QueueVolumeApplyAsync(value, VolumeWheelApplyDelay);
        e.Handled = true;
    }

    private Task QueueVolumeApplyAsync(int value, TimeSpan delay) => QueueVolumeCoreAsync(value, delay);

    /// <summary>把当前应用音量快照落到控件上：滑块可用性/数值、百分比文本与静音图标字形。
    /// Applies the current application-volume snapshot to the controls: slider availability/value, the
    /// percentage text, and the mute glyph.</summary>
    private void ApplyVolumeToUi()
    {
        _isApplyingAudioUi = true;
        try
        {
            // Keep the user's preview across late mixer reads, but never transfer it to another process.
            if (_volumeDragStart is { } start && !start.SameRoute(_currentVolume))
            {
                _volumeDragStart = null;
                if (VolumeSlider.IsMouseCaptureWithin && Mouse.Captured is UIElement captured)
                    captured.ReleaseMouseCapture();
            }
            VolumeSlider.IsEnabled = _currentVolume is not null;
            VolumeUnavailableText.ToolTip = null;
            MuteIconButton.IsEnabled = _currentVolume is not null;
            VolumeAvailableControls.Visibility = _currentVolume is not null ? Visibility.Visible : Visibility.Collapsed;
            VolumeUnavailableText.Visibility = _currentVolume is not null ? Visibility.Collapsed : Visibility.Visible;
            if (_volumeDragStart is null)
            {
                VolumeSlider.Value = _currentVolume?.VolumePercent ?? 0;
                VolumeText.Text = _currentVolume is null ? Translations.Get("Panel.Volume.Unavailable") : $"{_currentVolume.VolumePercent}%";
            }
            var speakerSymbol = _currentVolume is { IsMuted: true } ? SymbolRegular.SpeakerMute20 : SymbolRegular.Speaker220;
            MuteIcon.Symbol = speakerSymbol;
            if (AudioTriggerIcon is not null)
                AudioTriggerIcon.Symbol = speakerSymbol;
            if (AudioPopoverButton is not null)
                AudioPopoverButton.ToolTip = _currentVolume is null
                    ? Translations.Get("Panel.FullPanel.Volume")
                    : $"{Translations.Get("Panel.FullPanel.Volume")} · {_currentVolume.VolumePercent}%";
        }
        finally { _isApplyingAudioUi = false; }
    }

    private bool _audioDockOpen;

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (_audioDockOpen && !AudioFlyoutPopup.IsMouseOver && !DeviceCombo.IsDropDownOpen)
            SetAudioDock(false, ResolvePanelMotion().UseTransitions);
        base.OnPreviewMouseDown(e);
    }

    private void SetAudioDock(bool open, bool animate)
    {
        if (_audioDockOpen == open && (animate || AudioFlyoutPopup.Visibility != Visibility.Visible)) return;
        _audioDockOpen = open;
        if (!open) DeviceCombo.IsDropDownOpen = false;
        var duration = TimeSpan.FromMilliseconds(open ? 307 : 254);
        if (open && AudioFlyoutPopup.Visibility != Visibility.Visible)
        {
            AudioSlide.X = 9;
            AudioFlyoutPopup.Visibility = Visibility.Visible;
        }
        AudioFlyoutPopup.IsHitTestVisible = open;
        AudioFlyoutPopup.IsEnabled = open;
        void Swap(UIElement layer)
        {
            layer.IsHitTestVisible = !open;
            layer.IsEnabled = !open;
            GlassControlMotion.Animate(layer, OpacityProperty, open ? 0 : 1, TimeSpan.FromMilliseconds(open ? 105 : 158),
                animate, delay: TimeSpan.FromMilliseconds(open ? 0 : 87));
        }
        Swap(DockSurface);
        Swap(DockActions);
        if (PlaybackTimeHost.Parent == CantileverDockHost || !open) Swap(PlaybackTimeHost);
        GlassControlMotion.Animate(AudioSlide, TranslateTransform.XProperty, open ? 0 : 9, duration, animate);
        GlassControlMotion.Animate(AudioFlyoutPopup, OpacityProperty, open ? 1 : 0,
            TimeSpan.FromMilliseconds(open ? 196 : 108), animate,
            delay: TimeSpan.FromMilliseconds(open ? 83 : 0), completed: () =>
            {
                if (!_audioDockOpen) AudioFlyoutPopup.Visibility = Visibility.Collapsed;
            });
    }

    private void AudioPopoverButton_Click(object sender, RoutedEventArgs e)
    {
        SetAudioDock(!_audioDockOpen, ResolvePanelMotion().UseTransitions);
        if (!_audioDockOpen && InputManager.Current.MostRecentInputDevice is KeyboardDevice)
            AudioPopoverButton.Focus();
        if (_audioDockOpen)
        {
            if (DeviceCombo.Items.Count == 0 || _currentVolume is null)
                _ = RefreshAudioCoreAsync(force: _currentVolume is null);
            if (InputManager.Current.MostRecentInputDevice is KeyboardDevice)
            {
                AudioControlsSection.Focus();
                AudioControlsSection.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
        }
        e.Handled = true;
    }

    private void HeroSection_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        RefreshHeroDeckLayout();

    private void RefreshHeroDeckLayout()
    {
        if (HeroDeck is null || MediaInfoSection is null || MediaControlsSection is null || MediaTextPanel is null)
            return;

        ApplyPanelDensity();
        var infoVisible = MediaInfoSection.Visibility == Visibility.Visible;
        var controlsVisible = MediaControlsSection.Visibility == Visibility.Visible;
        var dockVisible = TransportButtons.Visibility == Visibility.Visible || AudioControlsSection.Visibility == Visibility.Visible;
        var captionVisible = PanoramicCaption?.Visibility == Visibility.Visible;
        var guideVisible = ConnectionGuideOverlay?.Visibility == Visibility.Visible;
        HeroDeck.Visibility = infoVisible || controlsVisible || dockVisible || captionVisible || guideVisible ? Visibility.Visible : Visibility.Collapsed;
        LayoutConnectionOverlays();
    }

    /// <summary>
    /// 齿轮图标 = 打开设备下拉：它看上去可点（用户反馈"点了没反应"），现在它的行为与
    /// 用户预期一致——展开旁边的设备选择框。
    /// The gear icon looked clickable but did nothing (user-reported); it now matches expectations —
    /// expanding the device dropdown beside it.
    /// </summary>
    private void DeviceIconButton_Click(object sender, RoutedEventArgs e)
    {
        DeviceCombo.IsDropDownOpen = true;
    }

    /// <summary>
    /// 扬声器图标 = 静音切换：对当前媒体来源的进程下发 SetMute，然后重读快照落 UI——
    /// 不信任本地翻转值（系统策略可能改写会话状态）。滑块数值照旧显示真实音量。
    /// The speaker icon toggles mute: it sends SetMute for the current media source's process and re-reads
    /// the snapshot to update the UI — the local flip is never trusted (system policy may override session
    /// state). The slider keeps showing the real volume.
    /// </summary>
    private async void MuteIconButton_Click(object sender, RoutedEventArgs e)
    {
        if (_buttonPress.SameVolume) await ToggleMuteAsync();
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        bool KeepOpen() => _isClosing || _isResizing || _isSpringResetting || _surfaceDisposed ||
            KeepsPanelOpen || _quickLaunchMenuOpen;
        if (KeepOpen())
            return;

        // Record the press now, but never synchronously destroy this HWND from WM_ACTIVATE.
        // Without transitions RequestClose goes straight to Close, re-entering the current input handler.
        DeactivatingForClose?.Invoke(this, EventArgs.Empty);
        long version = _panelExitVersion;
        Dispatcher.BeginInvoke(() =>
        {
            if (version == _panelExitVersion && IsVisible && !IsActive && !KeepOpen())
                RequestClose();
        }, PanelTransitionPriority);
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_panelGrab.HasValue && e.Key == Key.Escape)
        {
            EndPanelDrag(commit: false);
            e.Handled = true;
            return;
        }
        if ((_isSeeking || _isKeyboardSeeking) && e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelPanelSeeking();
            UpdateProgress();
            UpdateLyrics();
            return;
        }
        if (_isResizing && e.Key == Key.Escape)
        {
            CancelActivePanelResize(restoreStartScale: true);
            e.Handled = true;
            return;
        }
        try { await HandlePanelShortcutAsync(e); }
        catch (Exception exception)
        {
            Debug.WriteLine($"[TaskbarFullPanelWindow] Keyboard command failed: {exception}");
        }
    }

    /// <summary>标记窗口已进入关闭流程，覆盖所有外部关闭入口。 / Marks the window as closing for every external close path.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _isClosing = true;
        base.OnClosing(e);
        if (e.Cancel)
            _isClosing = false;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        using var operation = new UiFreezeWatchdog.Operation("Panel.Cleanup");
        _awaitingFirstFrame = false;
        UiFreezeWatchdog.MarkPanel("Closed");
        RetirePendingReconnect();
        StopCloseFallbackTimer();
        CancelDeferredOpenRefresh();
        DisposeSolidColorThemeHooks();
        _displayMonitorService.MonitorsChanged -= PanelMonitorsChanged;
        if (DeviceCombo is not null)
        {
            DeviceCombo.IsDropDownOpen = false;
            DeviceCombo.ItemsSource = null;
        }
        if (AudioFlyoutPopup is not null) SetAudioDock(false, false);
        DisposePanelLyrics();
        DisposePanelInteractions();
        DisposePanelResize();
        DisposePanelPreferences();
        StopTrackPresentationTransitions();
        _deviceApplyVersion++;
        _volumeApplyVersion++;
        _timer.Stop();
        _timer.Tick -= Timer_Tick;
        _playbackModeTimer.Stop();
        _playbackModeTimer.Tick -= PlaybackModeTimer_Tick;
        if (RepeatButton is not null)
            RepeatButton.IsVisibleChanged -= RepeatButton_VisibilityChanged;
        StopPanelVisuals();
        StopPanelGlowFlowForClose();
        _paletteArtwork = null;
        _snapshot = MediaSnapshot.Disconnected;
        _translationDocument = null;
        _paletteDestinations.Clear();
        _cardTopSheenHost = null;
        _colorOrbSilkScale = null;
        _playbackAura = null;
        if (ArtworkImage is not null) ArtworkImage.Source = null;
        if (PanoramicPortrait is not null)
        {
            PanoramicPortrait.Content = null;
            PanoramicPortrait.ContentTemplate = null;
        }
        if (PanoramicBackdrop is not null)
        {
            foreach (var child in PanoramicBackdrop.Children.OfType<System.Windows.Shapes.Shape>())
                child.Fill = null;
            PanoramicBackdrop.Children.Clear();
        }
        if (ColorFieldDitherGrain is not null)
        {
            ColorFieldDitherGrain.Effect = null;
            ColorFieldDitherGrain.Fill = null;
        }
        MelodyStage?.ReleaseResources();
        StandbySleeveVisual?.ReleaseResources();
        KineticLyricStage?.ReleaseResources();
        _mediaSessionService.SnapshotChanged -= OnSnapshotChanged;
        _mediaSessionService.SessionsChanged -= OnPanelSessionsChanged;
        _mediaSessionService.SystemMediaAvailabilityChanged -= OnSystemMediaAvailabilityChanged;
        _mediaSessionService.StandaloneTitleChanged -= OnStandaloneTitleChanged;
        _qqMusicFavorite.StateChanged -= OnFavoriteStateChanged;
        SettingsManager.TaskbarExperienceSettingsChanged -= OnTaskbarExperienceSettingsChanged;
        SettingsManager.ExtraFeaturesSettingsChanged -= OnExtraFeaturesSettingsChanged;
        HardwarePerformanceTierPolicy.TierChanged -= OnPanelPerformanceTierChanged;
        Translations.LanguageChanged -= OnLanguageChanged;
        if (_updateService is not null)
            _updateService.UpdateStateChanged -= OnUpdateStateChanged;
        Closed -= OnClosed;
        Resources.MergedDictionaries.Clear();
        Resources.Clear();
        Content = null;
    }

    private void OnPanelPerformanceTierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e)
    {
        if (_isClosing || _surfaceDisposed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing || _surfaceDisposed) return;
            SyncColorFieldDitherVeil(_activeColorField, animate: false, TimeSpan.Zero);
            RefreshPanelMotion();
            UpdatePlaybackMotion();
        });
    }

    private void RefreshPanelMotion()
    {
        StopPlaybackMotion();
        SettlePanelLyricTransition();
        ApplyRestingDrumGeometry();
        ApplyMotionEffects();
        UpdateGearVisibility();
        RefreshGearInk();
        _panelPreferencesWindow?.RefreshMotion();
    }

    private void OnFavoriteStateChanged(object? sender, QQMusicFavoriteState state) =>
        ApplyFavoriteState(state);

    /// <summary>
    /// 点击后立即绘制请求的红心状态，账号读回后落定或恢复。
    /// Draw the requested heart on click, then settle or restore it after account readback.
    /// </summary>
    private void ApplyFavoriteState(QQMusicFavoriteState state)
    {
        _lastFavoriteState = state;
        var visualKey = (state, _snapshot.IsConnected, _snapshot.SourceId, _activeColorField.HeartActive, _activeColorField.DockInk);
        if (_appliedFavoriteVisual == visualKey)
            return;
        _appliedFavoriteVisual = visualKey;

        FavoriteButton.Visibility = state.IsVisible && _snapshot.IsConnected ? Visibility.Visible : Visibility.Collapsed;
        FavoriteButton.IsEnabled = PlaybackFavoritePresentation.CanInvoke(state, _snapshot.SourceId);
        FavoriteButton.Opacity = state.IsBusy && !state.PendingLiked.HasValue ? 0.7 : 1;

        if ((state.PendingLiked ?? state.Liked) == true)
        {
            var heartBrush = CreateFrozenBrush(_activeColorField.HeartActive);
            FavoriteIcon.Foreground = heartBrush;
            FavoriteIcon.Fill = heartBrush;
            FavoriteIcon.Opacity = 1.0;
        }
        else
        {
            FavoriteIcon.Foreground = CreateFrozenBrush(_activeColorField.DockInk);
            FavoriteIcon.Fill = Brushes.Transparent;
            FavoriteIcon.Opacity = 0.84;
        }

        PlaybackFavoritePresentation.ApplyDescription(FavoriteButton, PlaybackFavoritePresentation.Tooltip(state, _snapshot.SourceId));
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private QQMusicFavoriteState? _lastFavoriteState;
    private (QQMusicFavoriteState State, bool IsConnected, string? SourceId, Color HeartActive, Color DockInk)? _appliedFavoriteVisual;

    private async void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (IsCurrentControlSource && _buttonPress.SameFavorite && _lastFavoriteState is { } displayed)
            {
                if (PlaybackFavoritePresentation.OpensSetup(displayed.Phase, _snapshot.SourceId))
                {
                    Application.Current.Windows.OfType<MainWindow>().FirstOrDefault()?.OpenFavoriteSetupSettings();
                    return;
                }

                await _qqMusicFavorite.InvokeFavoriteAsync(displayed);
            }
        }
        catch (Exception ex)
        {
            // async void 事件处理器的兜底：ToggleLikeAsync 内部已把失败塌缩进状态机，这里只挡住
            // 未预期异常不让它打断应用。
            // The async-void handler's backstop: ToggleLikeAsync already collapses failures into the state machine; this only
            // stops an unexpected exception from taking down the app.
            AppLogService.Current?.Info("QQMusicLike", $"红心点击异常 / heart click error: {ex.Message}");
        }
    }

    private string? GuidePlayerId => string.Equals(_selectedManualGuideId, "web", StringComparison.OrdinalIgnoreCase)
        ? "web" : _selectedManualGuideId;

    private void RefreshConnectionPanelUi(bool refreshDiagnostics)
    {
        if (_isClosing || ConnectionGuideOverlay is null || SourceFollowStrip is null)
            return;

        if (refreshDiagnostics)
            _cachedDiagnostics = _mediaSessionService.GetUnconnectedPlayerDiagnostics(OnSessionTitlesReady);

        ApplyConnectionSessions(_mediaSessionService.GetSelectableSessionsSnapshot(
            discoverWebPlayers: IsVisible && refreshDiagnostics,
            titlesReady: OnSessionTitlesReady));
    }

    private void OnStandaloneTitleChanged(string sourceId)
    {
        if (_isClosing || !IsVisible || GuidePlayerId is not { } target ||
            !RunningPlayerDiagnosticPolicy.MatchesGuidePlayer(target, sourceId)) return;

        var filter = SettingsManager.Current.SmtcSourceFilter;
        ApplyConnectionSessions(_mediaSessionService.CurrentSessionOptions
            .Where(session => MediaSourceFilterPolicy.IsAllowed(session.SourceId, filter)).ToArray());
    }

    private void ApplyConnectionSessions(IReadOnlyList<MediaSessionOption> selectableSessions)
    {
        var hasManualSelection = _mediaSessionService.HasManualSelection;
        var filter = SettingsManager.Current.SmtcSourceFilter;
        // A title from the currently pinned tab must not hide a second browser the user can choose.
        if (GuidePlayerId is { } target && ConnectionPanelStatePolicy.HasGuideTitle(_snapshot, target) &&
            (target != "web" || !selectableSessions.Any(s => ConnectionPanelStatePolicy.IsWebChoice(s, filter))))
            ClearConnectionGuide();
        var resolution = ConnectionPanelStatePolicy.ResolveGuide(_snapshot, _cachedDiagnostics, selectableSessions,
            hasManualSelection, _focusedPlayerId, _forceGuideOpen, _choosingOtherPlayer, GuidePlayerId, filter);
        if (GuidePlayerId == "web" && resolution.TargetChoices is not null)
            ResetConnectionFeedback();
        _activeConnectionResolution = resolution;

        bool stripWasVisible = SourceFollowStrip.Visibility == Visibility.Visible;
        if (resolution.ShowFullGuideOverlay)
        {
            SourceFollowStrip.Visibility = Visibility.Collapsed;
            RenderConnectionGuideOverlay(resolution, selectableSessions, hasManualSelection);
            ConnectionGuideOverlay.Visibility = Visibility.Visible;
            if (HeroDeck.Visibility != Visibility.Visible)
                HeroDeck.Visibility = Visibility.Visible;
        }
        else
        {
            ConnectionGuideOverlay.Visibility = Visibility.Collapsed;
            RenderSourceFollowStrip(resolution, selectableSessions, hasManualSelection);
        }

        LayoutConnectionOverlays();
        SyncConnectionOverlayTheme();
        SyncOnboardingStageOcclusion();
        if (stripWasVisible != (SourceFollowStrip.Visibility == Visibility.Visible) && IsVisible &&
            _anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
        {
            UpdateLayout();
            PositionNear(anchor, monitor);
        }
    }

    private void OnSessionTitlesReady()
    {
        if (!_isClosing && IsVisible) RefreshConnectionPanelUi(refreshDiagnostics: true);
    }

    private void RenderSourceFollowStrip(
        ConnectionPanelResolution resolution,
        IReadOnlyList<MediaSessionOption> selectableSessions,
        bool hasManualSelection)
    {
        bool showSwitcher = resolution.State == ConnectionPanelState.DesktopPausedBrowserPlaying && !_sourceFollowDismissed;
        bool showManualResetOnly = resolution.State == ConnectionPanelState.ConnectedWithTitle && hasManualSelection && !_sourceFollowDismissed;
        if (!showSwitcher && !showManualResetOnly)
        {
            SourceFollowStrip.Visibility = Visibility.Collapsed;
            return;
        }

        SourceFollowPromptText.Text = showSwitcher
            ? Translations.Get("Panel.Connect.ChooseSourceHeadline")
            : Translations.Get("Panel.Connect.ManualFollowActive");
        SourceFollowButtonsPanel.Children.Clear();
        _connectionOverlayChildrenVersion++;

        if (showSwitcher)
        {
            foreach (var session in ConnectionPanelStatePolicy.OrderSelectableSessions(selectableSessions).Take(4))
            {
                var captured = session;
                var button = new System.Windows.Controls.Button
                {
                    Content = ConnectionPanelStatePolicy.FormatSessionChipLabel(captured),
                    Margin = new Thickness(0, 0, 6, 4),
                    Style = (Style)FindResource("HiFiConnectChipButton"),
                    Tag = captured.IsSelected ? "Active" : null
                };
                button.Click += (_, _) => SelectFollowSession(captured.Key);
                SourceFollowButtonsPanel.Children.Add(button);
            }
        }

        if (hasManualSelection)
        {
            var restoreButton = new System.Windows.Controls.Button
            {
                Content = Translations.Get("Panel.Connect.RestoreAutoFollow"),
                Margin = new Thickness(0, 0, 6, 4),
                Style = (Style)FindResource("HiFiConnectPrimaryPillButton")
            };
            restoreButton.Click += (_, _) => RestoreAutoFollow();
            SourceFollowButtonsPanel.Children.Add(restoreButton);
        }

        SourceFollowStrip.Visibility = Visibility.Visible;
    }

    private void RenderConnectionGuideOverlay(
        ConnectionPanelResolution resolution,
        IReadOnlyList<MediaSessionOption> selectableSessions,
        bool hasManualSelection)
    {
        var focusedGuide = ConnectionChipsPanel.IsKeyboardFocusWithin &&
            Keyboard.FocusedElement is System.Windows.Controls.Button { CommandParameter: string id } ? id : null;
        bool showRestore = resolution.ShowRestoreAutoFollow && hasManualSelection &&
            (resolution.State is ConnectionPanelState.DesktopPausedBrowserPlaying or ConnectionPanelState.ConnectedEmptyTitle ||
             _mediaSessionService.IsWaitingForManualBrowser);
        bool webGuide = GuidePlayerId == "web";
        bool moveFocus = ConnectionPrimaryActionButton.IsKeyboardFocused ||
            (!showRestore && ConnectionRestoreAutoFollowButton.IsKeyboardFocused);
        ConnectionChipsPanel.Children.Clear();
        _connectionOverlayChildrenVersion++;
        ConnectionChipsPanel.Visibility = Visibility.Collapsed;
        ConnectionPrimaryActionButton.Visibility = Visibility.Collapsed;
        ConnectionPrimaryActionButton.IsEnabled = _pendingReconnect is null;
        // A queued Invoke still belongs to the original button when the guide changes.
        ConnectionRestoreAutoFollowButton.Visibility = showRestore ? Visibility.Visible : Visibility.Collapsed;
        ConnectionRestoreAutoFollowButton.IsEnabled = _pendingReconnect is null;
        var filter = SettingsManager.Current.SmtcSourceFilter;
        ConnectionAllowListButton.Visibility = filter.Enabled ? Visibility.Visible : Visibility.Collapsed;
        ConnectionCopyFlagsButton.Visibility = Visibility.Collapsed;
        ConnectionShowStepsButton.Visibility = Visibility.Collapsed;
        ConnectionOtherPlayersButton.Visibility = webGuide || resolution.CanChooseOtherPlayer ? Visibility.Visible : Visibility.Collapsed;
        ConnectionOtherPlayersButton.Content = Translations.Get(!webGuide && resolution.State == ConnectionPanelState.NoPlayerDetected
            ? "Panel.Connect.BackToSuggestion" : "Panel.Connect.OtherPlayers");
        ArrangeWebGuide(webGuide);

        UpdateConnectionLaunch();
        ConnectionBackToPlayerButton.Visibility = (_forceGuideOpen || GuidePlayerId is not null) && ConnectionPanelStatePolicy.HasTitledTrack(_snapshot)
            ? Visibility.Visible
            : Visibility.Collapsed;

        var diagnostic = resolution.Diagnostic;
        string? guideKey = null;
        switch (resolution.State)
        {
            case ConnectionPanelState.RunningWithoutSmtc when diagnostic is not null:
                ConnectionHeadlineText.Text = Translations.Format("Panel.Connect.RunningHeadline", diagnostic.DisplayName);
                if (_expandedRunningSteps)
                {
                    ConnectionBodyText.Text = Translations.Get(diagnostic.NextStepKey);
                    ConnectionPrimaryActionButton.Content = Translations.Get("Media.Diagnostic.Refresh");
                    ConnectionPrimaryActionButton.Visibility = Visibility.Visible;
                }
                else
                {
                    ConnectionBodyText.Text = Translations.Get("Panel.Connect.RunningBody");
                    ConnectionShowStepsButton.Visibility = Visibility.Visible;
                }
                break;

            case ConnectionPanelState.PlayingWithoutSmtc when diagnostic is not null:
                ConnectionHeadlineText.Text = Translations.Format("Panel.Connect.PlayingHeadline", diagnostic.DisplayName);
                ConnectionBodyText.Text = Translations.Get(diagnostic.NextStepKey);
                ConnectionPrimaryActionButton.Content = Translations.Get("Media.Diagnostic.Refresh");
                ConnectionPrimaryActionButton.Visibility = Visibility.Visible;
                break;

            case ConnectionPanelState.FilteredByAllowList when diagnostic is not null:
                ConnectionHeadlineText.Text = Translations.Format("Panel.Connect.FilteredHeadline", diagnostic.DisplayName);
                ConnectionBodyText.Text = Translations.Get(diagnostic.NextStepKey);
                ConnectionPrimaryActionButton.Content = Translations.Format("Panel.Connect.AllowSingleSource", diagnostic.DisplayName);
                ConnectionPrimaryActionButton.Visibility = Visibility.Visible;
                break;

            case ConnectionPanelState.ConnectedEmptyTitle:
            case ConnectionPanelState.DesktopPausedBrowserPlaying:
                if (resolution.UntitledPlayer is { } player)
                {
                    ConnectionHeadlineText.Text = Translations.Format("Panel.Connect.ConnectedHeadline", player);
                    ConnectionBodyText.Text = Translations.Get("Panel.Connect.TitlePendingHint");
                    ConnectionPrimaryActionButton.Content = Translations.Get("Media.Diagnostic.Refresh");
                    ConnectionPrimaryActionButton.Visibility = Visibility.Visible;
                }
                else
                {
                    ConnectionHeadlineText.Text = Translations.Get("Panel.Connect.ChooseSourceHeadline");
                    ConnectionBodyText.Text = Translations.Get(resolution.TargetChoices is null
                        ? ConnectionPanelStatePolicy.SourceChoiceHint(selectableSessions)
                        : GuidePlayerId == "web" ? "Panel.Connect.WebReady" : "Panel.Connect.TargetReady");
                }
                IEnumerable<MediaSessionOption> choices = ConnectionPanelStatePolicy.OrderSelectableSessions(resolution.TargetChoices ?? selectableSessions);
                if (resolution.UntitledPlayer is not null)
                    choices = choices.Where(session => !session.IsSelected && !string.IsNullOrWhiteSpace(session.TrackTitle));
                foreach (var session in resolution.TargetChoices is not null ? choices : choices.Take(5))
                {
                    var captured = session;
                    var chip = new System.Windows.Controls.Button
                    {
                        Content = ConnectionPanelStatePolicy.FormatSessionChipLabel(captured),
                        Margin = new Thickness(0, 0, 6, 6),
                        Style = (Style)FindResource("HiFiConnectChipButton"),
                        Tag = captured.IsSelected ? "Active" : null
                    };
                    if (resolution.TargetChoices is not null)
                    {
                        var label = string.IsNullOrWhiteSpace(captured.TrackTitle)
                            ? captured.DisplayName : $"{captured.DisplayName} · {captured.TrackTitle.Trim()}";
                        chip.CommandParameter = captured.Key;
                        chip.Content = new System.Windows.Controls.TextBlock
                        {
                            Text = label, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                            LineHeight = 18, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 36
                        };
                        chip.ToolTip = label;
                        System.Windows.Automation.AutomationProperties.SetName(chip, label);
                        chip.Click += (_, _) =>
                        {
                            if (ReferenceEquals(resolution, _activeConnectionResolution)) SelectTargetSession(captured);
                        };
                    }
                    else
                    {
                        chip.Click += (_, _) => SelectFollowSession(captured.Key);
                    }
                    ConnectionChipsPanel.Children.Add(chip);
                }
                if (ConnectionChipsPanel.Children.Count > 0) ConnectionChipsPanel.Visibility = Visibility.Visible;
                if (resolution.TargetChoices is not null && focusedGuide is not null)
                {
                    var buttons = ConnectionChipsPanel.Children.OfType<System.Windows.Controls.Button>();
                    (buttons.FirstOrDefault(button => Equals(button.CommandParameter, focusedGuide)) ?? buttons.FirstOrDefault())?.Focus();
                }
                break;

            default:
                guideKey = RenderManualPlayerPicker(focusedGuide, selectableSessions);
                break;
        }

        bool serviceDisabled = _mediaSessionService.SystemMediaServiceDisabled && GuidePlayerId is null &&
            resolution.State is ConnectionPanelState.NoPlayerDetected or ConnectionPanelState.RunningWithoutSmtc
                or ConnectionPanelState.PlayingWithoutSmtc;
        if (serviceDisabled)
        {
            ConnectionHeadlineText.Text = Translations.Get("Panel.Connect.ServiceDisabled");
            ConnectionBodyText.Text = Translations.Get("Media.Diagnostic.ServiceDisabled");
            ConnectionShowStepsButton.Visibility = Visibility.Collapsed;
            ConnectionPrimaryActionButton.Content = Translations.Get("Media.Diagnostic.Refresh");
            ConnectionPrimaryActionButton.Visibility = Visibility.Visible;
        }
        if (webGuide) ConnectionHeadlineText.Text = Translations.Get("Panel.Connect.WebPlayback");
        System.Windows.Automation.AutomationProperties.SetHelpText(ConnectionPrimaryActionButton,
            webGuide && ConnectionPrimaryActionButton.Visibility == Visibility.Visible ? ConnectionBodyText.Text : string.Empty);
        System.Windows.Automation.AutomationProperties.SetHelpText(ConnectionAllowListButton,
            guideKey == "Panel.Connect.WebAllowList" ? ConnectionBodyText.Text : string.Empty);
        if ((moveFocus || (webGuide && focusedGuide is not null && resolution.TargetChoices is null)) && _pendingReconnect is null)
        {
            var target = guideKey == "Panel.Connect.WebAllowList" ? ConnectionAllowListButton
                : ConnectionPrimaryActionButton.IsVisible && ConnectionPrimaryActionButton.IsEnabled
                ? ConnectionPrimaryActionButton : ConnectionChipsPanel.Children.OfType<System.Windows.Controls.Button>().FirstOrDefault();
            target?.Focus();
        }

        var status = serviceDisabled && _pendingReconnect is null ? null : _connectionStatusKey;
        if (status == "Panel.Connect.Status.StillWaiting")
        {
            if ((resolution.State == ConnectionPanelState.DesktopPausedBrowserPlaying && resolution.UntitledPlayer is null) ||
                resolution.State == ConnectionPanelState.FilteredByAllowList || guideKey == "Panel.Connect.WebReady")
                status = null;
            else if (resolution.State == ConnectionPanelState.ConnectedEmptyTitle)
                status = "Panel.Connect.Status.WaitingForTitle";
            else if (resolution.State == ConnectionPanelState.PlayingWithoutSmtc && diagnostic?.PlayerId == "spotify")
                status = "Panel.Connect.Status.SpotifyCheck";
            else if (filter.Enabled && guideKey != "Panel.Connect.WebEnabled" && resolution.State == ConnectionPanelState.NoPlayerDetected &&
                     _mediaSessionService.CurrentDiscoveredSources.Any(source => !MediaSourceFilterPolicy.IsAllowed(source.SourceId, filter)))
                status = "Panel.Connect.Status.CheckAllowList";
        }
        if (status is not null)
        {
            ConnectionStatusText.Text = status == ConnectionPanelStatePolicy.ChromeMediaKeysFlagUrl ? status : Translations.Get(status);
            ConnectionStatusText.Visibility = Visibility.Visible;
        }
        else
        {
            ConnectionStatusText.Text = string.Empty;
            ConnectionStatusText.Visibility = Visibility.Collapsed;
        }
    }

    // Reuse the original controls. Change the reading order only on entering/leaving the explicit web guide.
    private void ArrangeWebGuide(bool webGuide)
    {
        if (ConnectionGuideScroll?.Content is not System.Windows.Controls.StackPanel stack) return;
        if (webGuide && ConnectionHeadlineText.Parent == stack)
        {
            var heading = new System.Windows.Controls.DockPanel();
            ConnectionActionsPanel.Children.Remove(ConnectionOtherPlayersButton);
            System.Windows.Controls.DockPanel.SetDock(ConnectionOtherPlayersButton, System.Windows.Controls.Dock.Right);
            heading.Children.Add(ConnectionOtherPlayersButton);
            stack.Children.Remove(ConnectionHeadlineText);
            heading.Children.Add(ConnectionHeadlineText);
            stack.Children.Insert(0, heading);
            stack.Children.Remove(ConnectionBodyText);
            stack.Children.Add(ConnectionBodyText);
        }
        else if (!webGuide && ConnectionHeadlineText.Parent is System.Windows.Controls.DockPanel heading)
        {
            heading.Children.Clear();
            stack.Children.Remove(heading);
            stack.Children.Insert(0, ConnectionHeadlineText);
            stack.Children.Remove(ConnectionBodyText);
            stack.Children.Insert(1, ConnectionBodyText);
            ConnectionActionsPanel.Children.Insert(ConnectionActionsPanel.Children.IndexOf(ConnectionOpenMusicAppButton),
                ConnectionOtherPlayersButton);
        }
    }

    private string RenderManualPlayerPicker(string? focusedGuide, IReadOnlyList<MediaSessionOption> selectableSessions)
    {
        ConnectionHeadlineText.Text = Translations.Get("Panel.Connect.NoPlayerHeadline");
        var selected = ConnectionPanelStatePolicy.FindManualGuide(_selectedManualGuideId);
        var filter = SettingsManager.Current.SmtcSourceFilter;
        var guideKey = selected is { ShowCopyWebFlagsButton: true }
            ? ConnectionPanelStatePolicy.WebGuideKey(filter, selectableSessions, _mediaSessionService.CurrentDiscoveredSources)
            : selected?.GuideKey ?? "Panel.Connect.NoPlayerHint";
        ConnectionBodyText.Text = Translations.Get(guideKey);

        if (selected is not { ShowCopyWebFlagsButton: true })
            RenderPlayerChoices(focusedGuide, selected);
        if (selected is not null && guideKey is not ("Panel.Connect.WebReady" or "Panel.Connect.WebAllowList"))
        {
            var offerEnableWebSources = ConnectionPanelStatePolicy.ShouldOfferEnableWebSourcesAction(
                selected, filter.AllowOtherMediaSources);
            ConnectionPrimaryActionButton.Content = Translations.Get(
                offerEnableWebSources ? "Panel.Connect.EnableWebSources" : "Media.Diagnostic.Refresh");
            ConnectionPrimaryActionButton.Visibility = Visibility.Visible;
            if (guideKey == "Panel.Connect.WebEnabled")
                ConnectionCopyFlagsButton.Visibility = Visibility.Visible;
        }
        return guideKey;
    }

    private void RenderPlayerChoices(string? focusedGuide, ManualConnectionGuideOption? selected)
    {
        foreach (var option in ConnectionPanelStatePolicy.ManualGuideOptions)
        {
            var captured = option;
            var label = captured.DisplayNameKey is null
                ? captured.BrandName
                : Translations.Get(captured.DisplayNameKey);
            var chip = new System.Windows.Controls.Button
            {
                Content = label,
                CommandParameter = captured.Id,
                Margin = new Thickness(0, 0, 6, 5),
                Style = (Style)FindResource("HiFiConnectChipButton"),
                Tag = string.Equals(selected?.Id, captured.Id, StringComparison.OrdinalIgnoreCase) ? "Active" : null
            };
            if (chip.Tag is not null)
                System.Windows.Automation.AutomationProperties.SetHelpText(chip, ConnectionBodyText.Text);
            chip.Click += (_, _) =>
            {
                if (_isClosing || chip.Parent != ConnectionChipsPanel) return;
                _selectedManualGuideId = captured.Id;
                ResetConnectionFeedback();
                RefreshConnectionPanelUi(refreshDiagnostics: false);
                if (captured.ShowCopyWebFlagsButton) ConnectionGuideScroll.ScrollToTop();
            };
            ConnectionChipsPanel.Children.Add(chip);
        }

        ConnectionChipsPanel.Visibility = Visibility.Visible;
        if (focusedGuide is not null)
        {
            var buttons = ConnectionChipsPanel.Children.OfType<System.Windows.Controls.Button>();
            (buttons.FirstOrDefault(chip => Equals(chip.CommandParameter, focusedGuide))
                ?? buttons.FirstOrDefault(chip => Equals(chip.CommandParameter, selected?.Id)))?.Focus();
        }
    }

    private bool IsWideColorFieldLayout() =>
        HeroDeck is { Width: >= 460, Height: >= 180 } &&
        MediaInfoSection.Visibility == Visibility.Visible &&
        !_showSquareSleeve &&
        (HeroDeck.Width - MediaInfoSection.Width) >= 320;

    private void LayoutConnectionOverlays()
    {
        if (HeroDeck is null || ConnectionGuideOverlay is null || SourceFollowStrip is null)
            return;

        bool wideTwoColumn = IsWideColorFieldLayout();
        double leftInset = wideTwoColumn ? MediaInfoSection.Width : 0;
        ConnectionGuideOverlay.Margin = new Thickness(leftInset, 0, 0, 0);
        if (FirstRunGuideBanner is { Visibility: Visibility.Visible })
        {
            bool compactGuide = HeroDeck.Height < 180;
            FirstRunGuideEyebrow.Visibility = compactGuide ? Visibility.Collapsed : Visibility.Visible;
            FirstRunGuideTitleText.FontSize = compactGuide ? 15 : 17;
            FirstRunGuideActionsPanel.Margin = new Thickness(0, compactGuide ? 3 : 9, 0, 0);
            FirstRunGuideBodyText.Margin = new Thickness(0, compactGuide ? 2 : 5, 0, 0);
            PositionGuideHeading(FirstRunGuideTitleText, compactGuide);
            if (wideTwoColumn)
            {
                FirstRunGuideBanner.Margin = new Thickness(leftInset + 24, 14, 48, 56);
                FirstRunGuideBanner.Padding = new Thickness(0);
                FirstRunGuideBanner.BorderThickness = new Thickness(0);
            }
            else if (compactGuide)
            {
                FirstRunGuideBanner.Margin = new Thickness(14, 4, 48, 4);
                FirstRunGuideBanner.Padding = new Thickness(10, 2, 10, 2);
                FirstRunGuideBanner.BorderThickness = new Thickness(1);
            }
            else if (_showSquareSleeve)
            {
                FirstRunGuideBanner.Margin = new Thickness(16, 44, 16, 58);
                FirstRunGuideBanner.Padding = new Thickness(14, 12, 14, 12);
                FirstRunGuideBanner.BorderThickness = new Thickness(1);
            }
            else
            {
                FirstRunGuideBanner.Margin = new Thickness(16, 14, 48, 56);
                FirstRunGuideBanner.Padding = new Thickness(14, 12, 14, 12);
                FirstRunGuideBanner.BorderThickness = new Thickness(1);
            }
        }
        SourceFollowStrip.Width = HeroDeck.Width;
        SourceFollowStrip.Margin = new Thickness(0, 0, 0, 8);
        if (ConnectionGuideScroll is not null)
            ConnectionGuideScroll.Padding = GuidePlayerId == "web" && HeroDeck.Height < 180
                ? new Thickness(24, 10, 48, 10) : new Thickness(24, 16, 48, 14);
    }

    private static readonly SolidColorBrush LightOverlayRimBrush = CreateFrozenBrush(Color.FromArgb(0x28, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkOverlayRimBrush = CreateFrozenBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightDismissSelectedBgBrush = CreateFrozenBrush(Color.FromArgb(0x16, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkDismissSelectedBgBrush = CreateFrozenBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));

    private static readonly SolidColorBrush LightOnboardingRecBg = CreateFrozenBrush(Color.FromArgb(0x18, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkOnboardingRecBg = CreateFrozenBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightOnboardingRecBorder = CreateFrozenBrush(Color.FromArgb(0x34, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkOnboardingRecBorder = CreateFrozenBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightOnboardingIdleBg = CreateFrozenBrush(Color.FromArgb(0x0E, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkOnboardingIdleBg = CreateFrozenBrush(Color.FromArgb(0x13, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightOnboardingIdleBorder = CreateFrozenBrush(Color.FromArgb(0x22, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkOnboardingIdleBorder = CreateFrozenBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));

    private static readonly SolidColorBrush LightConnectPrimaryBg = CreateFrozenBrush(Color.FromArgb(0x26, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkConnectPrimaryBg = CreateFrozenBrush(Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightConnectPrimaryBorder = CreateFrozenBrush(Color.FromArgb(0x4E, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkConnectPrimaryBorder = CreateFrozenBrush(Color.FromArgb(0x74, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightConnectActiveBg = CreateFrozenBrush(Color.FromArgb(0x20, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkConnectActiveBg = CreateFrozenBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightConnectActiveBorder = CreateFrozenBrush(Color.FromArgb(0x48, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkConnectActiveBorder = CreateFrozenBrush(Color.FromArgb(0x6E, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightConnectIdleBg = CreateFrozenBrush(Color.FromArgb(0x0F, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkConnectIdleBg = CreateFrozenBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightConnectIdleBorder = CreateFrozenBrush(Color.FromArgb(0x22, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkConnectIdleBorder = CreateFrozenBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));

    private void SyncConnectionOverlayTheme()
    {
        if (ConnectionGuideOverlay is null || SourceFollowStrip is null)
            return;

        var fieldMid = _activeColorField.FieldMid;
        if (UpdateBadgeDot is not null && _lastUpdateBadgeStrokeColor != fieldMid)
        {
            _lastUpdateBadgeStrokeColor = fieldMid;
            UpdateBadgeDot.Stroke = CreateFrozenBrush(fieldMid);
        }
        SyncPanelResizeBadgeSurface();

        bool guideVisible = ConnectionGuideOverlay.Visibility == Visibility.Visible;
        bool stripVisible = SourceFollowStrip.Visibility == Visibility.Visible;
        bool bannerVisible = FirstRunGuideBanner is { Visibility: Visibility.Visible };
        if (!guideVisible && !stripVisible && !bannerVisible)
        {
            _lastConnectionOverlayThemeKey = null;
            return;
        }

        bool light = _activeColorField.IsLightSurface;
        var fieldBase = _activeColorField.FieldEnd;
        bool wideTwoColumn = IsWideColorFieldLayout();
        var themeKey = (
            light,
            fieldBase,
            fieldMid,
            _activeColorField.DockInkStrong,
            _activeColorField.DockInk,
            wideTwoColumn,
            guideVisible,
            stripVisible,
            bannerVisible,
            _onboardingBannerMode,
            _firstRunRescanned,
            _connectionOverlayChildrenVersion);
        if (_lastConnectionOverlayThemeKey == themeKey)
            return;
        _lastConnectionOverlayThemeKey = themeKey;

        var rimBrush = light ? LightOverlayRimBrush : DarkOverlayRimBrush;
        var stageStrongInk = CreateFrozenBrush(_activeColorField.DockInkStrong);
        var stageSoftInk = CreateFrozenBrush(_activeColorField.DockInk);

        if (guideVisible)
        {
            ConnectionGuideOverlay.Background = CreateFrozenBrush(Color.FromArgb(light ? (byte)0xEA : (byte)0xDF, fieldBase.R, fieldBase.G, fieldBase.B));
            ConnectionHeadlineText.Foreground = stageStrongInk;
            ConnectionBodyText.Foreground = stageSoftInk;
            ConnectionStatusText.Foreground = stageSoftInk;

            ApplyConnectionButtonContrast(ConnectionPrimaryActionButton, isPrimary: true, isActive: false, light, stageStrongInk, stageSoftInk);
            ApplyConnectionButtonContrast(ConnectionRestoreAutoFollowButton,
                isPrimary: ConnectionPrimaryActionButton.Visibility != Visibility.Visible, isActive: false, light, stageStrongInk, stageSoftInk);
            bool webBlocked = GuidePlayerId == "web" && ConnectionPrimaryActionButton.Visibility == Visibility.Collapsed &&
                ConnectionChipsPanel.Visibility == Visibility.Collapsed;
            ApplyConnectionButtonContrast(ConnectionAllowListButton, isPrimary: webBlocked, isActive: false, light, stageStrongInk, stageSoftInk);
            ApplyConnectionButtonContrast(ConnectionCopyFlagsButton, isPrimary: false, isActive: false, light, stageStrongInk, stageSoftInk);
            ApplyConnectionButtonContrast(ConnectionShowStepsButton, isPrimary: false, isActive: false, light, stageStrongInk, stageSoftInk);
            ApplyConnectionButtonContrast(ConnectionOtherPlayersButton, isPrimary: false, isActive: false, light, stageStrongInk, stageSoftInk);
            ApplyConnectionButtonContrast(ConnectionOpenMusicAppButton, isPrimary: false, isActive: false, light, stageStrongInk, stageSoftInk);
            ApplyConnectionButtonContrast(ConnectionBackToPlayerButton, isPrimary: false, isActive: false, light, stageStrongInk, stageSoftInk);

            foreach (var child in ConnectionChipsPanel.Children.OfType<System.Windows.Controls.Button>())
                ApplyConnectionButtonContrast(child, isPrimary: false, isActive: string.Equals(child.Tag as string, "Active", StringComparison.Ordinal), light, stageStrongInk, stageSoftInk);
        }

        if (stripVisible)
        {
            SourceFollowStrip.Background = CreateFrozenBrush(Color.FromArgb(light ? (byte)0xF4 : (byte)0xEC, fieldMid.R, fieldMid.G, fieldMid.B));
            SourceFollowStrip.BorderBrush = rimBrush;
            SourceFollowPromptText.Foreground = stageStrongInk;
            SourceFollowDismissButton.Foreground = stageSoftInk;

            foreach (var child in SourceFollowButtonsPanel.Children.OfType<System.Windows.Controls.Button>())
            {
                bool isPrimary = ReferenceEquals(child.Style, TryFindResource("HiFiConnectPrimaryPillButton"));
                ApplyConnectionButtonContrast(child, isPrimary, isActive: string.Equals(child.Tag as string, "Active", StringComparison.Ordinal), light, stageStrongInk, stageSoftInk);
            }
        }

        if (bannerVisible && FirstRunGuideBanner is not null)
        {
            if (wideTwoColumn)
            {
                FirstRunGuideBanner.Background = Brushes.Transparent;
                FirstRunGuideBanner.BorderBrush = Brushes.Transparent;
            }
            else
            {
                FirstRunGuideBanner.Background = CreateFrozenBrush(Color.FromArgb(light ? (byte)0xE6 : (byte)0xD8, fieldBase.R, fieldBase.G, fieldBase.B));
                FirstRunGuideBanner.BorderBrush = rimBrush;
            }

            if (OnboardingEyebrowDot is not null)
                OnboardingEyebrowDot.Fill = stageStrongInk;
            if (FirstRunGuideEyebrowText is not null)
                FirstRunGuideEyebrowText.Foreground = stageSoftInk;
            FirstRunGuideTitleText.Foreground = stageStrongInk;
            FirstRunGuideBodyText.Foreground = stageSoftInk;

            FirstRunGuideDismissButton.Foreground = _firstRunRescanned ? stageStrongInk : stageSoftInk;
            FirstRunGuideDismissButton.Background = _firstRunRescanned
                ? (light ? LightDismissSelectedBgBrush : DarkDismissSelectedBgBrush)
                : Brushes.Transparent;
            FirstRunGuideDismissButton.BorderBrush = Brushes.Transparent;

            if (FirstRunGuideActionsPanel is not null)
            {
                foreach (var child in FirstRunGuideActionsPanel.Children.OfType<System.Windows.Controls.Button>())
                {
                    var stateTag = child.Tag as string;
                    ApplyOnboardingChoiceVisual(
                        child,
                        isRecommended: string.Equals(stateTag, "Recommended", StringComparison.Ordinal),
                        light,
                        stageStrongInk,
                        stageSoftInk);
                }
            }
        }
    }

    private static void ApplyOnboardingChoiceVisual(
        System.Windows.Controls.Button button,
        bool isRecommended,
        bool lightSurface,
        Brush strongInk,
        Brush softInk)
    {
        if (isRecommended)
        {
            button.Background = lightSurface ? LightOnboardingRecBg : DarkOnboardingRecBg;
            button.BorderBrush = lightSurface ? LightOnboardingRecBorder : DarkOnboardingRecBorder;
            button.Foreground = strongInk;
            button.FontWeight = FontWeights.Medium;
            return;
        }

        button.Background = lightSurface ? LightOnboardingIdleBg : DarkOnboardingIdleBg;
        button.BorderBrush = lightSurface ? LightOnboardingIdleBorder : DarkOnboardingIdleBorder;
        button.Foreground = softInk;
        button.FontWeight = FontWeights.Medium;
    }

    private static void ApplyConnectionButtonContrast(
        System.Windows.Controls.Button button,
        bool isPrimary,
        bool isActive,
        bool lightSurface,
        Brush strongInk,
        Brush softInk)
    {
        if (isPrimary)
        {
            button.Background = lightSurface ? LightConnectPrimaryBg : DarkConnectPrimaryBg;
            button.Foreground = strongInk;
            button.BorderBrush = lightSurface ? LightConnectPrimaryBorder : DarkConnectPrimaryBorder;
            button.FontWeight = FontWeights.SemiBold;
            return;
        }

        if (isActive)
        {
            button.Background = lightSurface ? LightConnectActiveBg : DarkConnectActiveBg;
            button.Foreground = strongInk;
            button.BorderBrush = lightSurface ? LightConnectActiveBorder : DarkConnectActiveBorder;
            button.FontWeight = FontWeights.SemiBold;
            return;
        }

        button.Background = lightSurface ? LightConnectIdleBg : DarkConnectIdleBg;
        button.Foreground = softInk;
        button.BorderBrush = lightSurface ? LightConnectIdleBorder : DarkConnectIdleBorder;
        button.FontWeight = FontWeights.Medium;
    }

    private void SelectTargetSession(MediaSessionOption shown)
    {
        if (_isClosing || GuidePlayerId is not { } target || _activeConnectionResolution?.TargetChoices is null)
            return;

        // A queued activation can arrive after the session disappeared or its permission changed.
        var available = _mediaSessionService.GetSelectableSessionsSnapshot(titlesReady: OnSessionTitlesReady);
        if (ConnectionPanelStatePolicy.GuideChoices(target, available, SettingsManager.Current.SmtcSourceFilter).Any(option =>
                option.Key == shown.Key && option.SourceId == shown.SourceId && option.TrackTitle == shown.TrackTitle))
            SelectFollowSession(shown.Key);
        else
            ApplyConnectionSessions(available);
    }

    private void SelectFollowSession(string sessionKey)
    {
        if (_isClosing || string.IsNullOrWhiteSpace(sessionKey))
            return;

        _mediaSessionService.SelectSession(sessionKey);
        ClearConnectionGuide();
        _sourceFollowDismissed = false;
        RefreshConnectionPanelUi(refreshDiagnostics: false);
    }

    private void RestoreAutoFollow()
    {
        if (_isClosing)
            return;

        _mediaSessionService.ClearManualSelection();
        _sourceFollowDismissed = false;
        ResetConnectionFeedback();
        RefreshConnectionPanelUi(refreshDiagnostics: false);
    }

    private void RetirePendingReconnect()
    {
        if (_pendingReconnect is null) return;
        ResetConnectionFeedback();
        // Reversing the close must redraw the guide even if playback only advanced its position.
        _hasAppliedInitialSnapshot = false;
    }

    private void ResetConnectionFeedback()
    {
        _pendingReconnect = null;
        _connectionStatusKey = null;
    }

    private void ConnectionOtherPlayersButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing || _activeConnectionResolution is not { } resolution ||
            (!resolution.CanChooseOtherPlayer && GuidePlayerId != "web")) return;
        if (resolution.TargetChoices is not null || GuidePlayerId == "web")
        {
            _forceGuideOpen = true;
            _choosingOtherPlayer = true;
        }
        else
        {
            _choosingOtherPlayer = !_choosingOtherPlayer;
        }
        _selectedManualGuideId = _choosingOtherPlayer ? null : _focusedPlayerId;
        ResetConnectionFeedback();
        RefreshConnectionPanelUi(refreshDiagnostics: false);
        ConnectionGuideScroll.ScrollToTop();
        var target = _choosingOtherPlayer
            ? ConnectionChipsPanel.Children.OfType<System.Windows.Controls.Button>().FirstOrDefault()
            : ConnectionShowStepsButton.IsVisible ? ConnectionShowStepsButton : ConnectionPrimaryActionButton;
        target?.Focus();
    }

    private void ConnectionAllowListButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing) return;
        Application.Current.Windows.OfType<MainWindow>().FirstOrDefault()?.OpenSourceFilterSettings();
    }

    private (long Window, int Source, double Offset) ConnectionFeedbackPosition =>
        (_panelExitVersion, _mediaSessionService.TransportSourceVersion, ConnectionGuideScroll?.VerticalOffset ?? 0);

    private void RevealConnectionStatus()
    {
        if (!_isClosing && ConnectionGuideOverlay is { Visibility: Visibility.Visible } &&
            ConnectionStatusText is { Visibility: Visibility.Visible, Text.Length: > 0 })
            ConnectionStatusText.BringIntoView();
    }

    private void ConnectionRestoreAutoFollowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing || _pendingReconnect is not null || ConnectionRestoreAutoFollowButton.Visibility != Visibility.Visible ||
            _activeConnectionResolution is not { ShowFullGuideOverlay: true, ShowRestoreAutoFollow: true } resolution ||
            !_mediaSessionService.HasManualSelection ||
            (resolution.State is not (ConnectionPanelState.DesktopPausedBrowserPlaying or ConnectionPanelState.ConnectedEmptyTitle) &&
             !_mediaSessionService.IsWaitingForManualBrowser))
            return;
        RestoreAutoFollow();
    }

    private async void ConnectionPrimaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing || _pendingReconnect is not null || ConnectionPrimaryActionButton is { Visibility: not Visibility.Visible } ||
            _activeConnectionResolution is not { ShowFullGuideOverlay: true, TargetChoices: null } resolution)
            return;

        var position = ConnectionFeedbackPosition;
        _pendingReconnect = resolution;
        _connectionStatusKey = "Panel.Connect.Status.Reconnecting";
        RefreshConnectionPanelUi(refreshDiagnostics: false);
        if (!ReferenceEquals(_pendingReconnect, resolution)) return;
        if (resolution.State == ConnectionPanelState.FilteredByAllowList &&
            resolution.Diagnostic is { } filtered && !string.IsNullOrWhiteSpace(filtered.SourceId))
        {
            await _mediaSessionService.AllowSourceAndRefreshAsync(filtered.SourceId);
        }
        else
        {
            var filter = SettingsManager.Current.SmtcSourceFilter;
            if (resolution.State == ConnectionPanelState.NoPlayerDetected &&
                ConnectionPanelStatePolicy.ShouldOfferEnableWebSourcesAction(
                    ConnectionPanelStatePolicy.FindManualGuide(_selectedManualGuideId), filter.AllowOtherMediaSources))
                SettingsManager.SetSmtcSourceFilterSettings(filter with { AllowOtherMediaSources = true });
            await _mediaSessionService.ReconnectAsync();
        }

        // A title, a new guide choice or a manual selection can supersede this scan while it is running.
        if (_isClosing || position.Window != _panelExitVersion || !ReferenceEquals(_pendingReconnect, resolution)) return;
        _pendingReconnect = null;
        if (_connectionStatusKey == "Panel.Connect.Status.Reconnecting")
            _connectionStatusKey = ConnectionPanelStatePolicy.HasGuideTitle(_mediaSessionService.CurrentSnapshot, GuidePlayerId)
                ? null : "Panel.Connect.Status.StillWaiting";
        RefreshConnectionPanelUi(refreshDiagnostics: true);
        // A late response must not move a new panel, another source, or a guide the user scrolled.
        if (_connectionStatusKey == "Panel.Connect.Status.StillWaiting" && position == ConnectionFeedbackPosition)
            RevealConnectionStatus();
    }

    private void ConnectionCopyFlagsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ConnectionPanelStatePolicy.ChromeMediaKeysFlagUrl);
            _connectionStatusKey = "Panel.Connect.CopiedFlagsUrl";
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("ConnectionGuide", $"复制地址失败 / clipboard copy failed: {ex.Message}");
            _connectionStatusKey = ConnectionPanelStatePolicy.ChromeMediaKeysFlagUrl;
        }

        RefreshConnectionPanelUi(refreshDiagnostics: false);
        RevealConnectionStatus();
    }

    private void ConnectionShowStepsButton_Click(object sender, RoutedEventArgs e)
    {
        _expandedRunningSteps = true;
        ResetConnectionFeedback();
        RefreshConnectionPanelUi(refreshDiagnostics: false);
    }

    private string? _probedGuide;
    private IReadOnlyList<QuickLaunchEntry> _installedGuidePlayers = [];
    private int _launchProbeVersion;

    private ManualConnectionGuideOption? LaunchGuide =>
        ConnectionPanelStatePolicy.FindManualGuide(GuidePlayerId) is { ShowCopyWebFlagsButton: false } guide ? guide : null;

    private ConnectionLaunchPlan CurrentLaunchPlan(ManualConnectionGuideOption? guide) =>
        ConnectionLaunchPolicy.Resolve(guide?.Id, SettingsManager.Current.QuickLaunch,
            guide is not null && _probedGuide == guide.Id ? _installedGuidePlayers : []);

    private void UpdateConnectionLaunch()
    {
        var guide = LaunchGuide;
        if (guide?.Id != _probedGuide)
        {
            _probedGuide = null;
            _installedGuidePlayers = [];
        }
        var plan = CurrentLaunchPlan(guide);
        PresentLaunchAction(guide, plan);
        if (guide is null) return;
        if (_probedGuide == guide.Id || plan.Direct is not null ||
            plan.Menu.Any(entry => ConnectionLaunchPolicy.Matches(guide.Id, entry))) return;

        _probedGuide = guide.Id;
        _installedGuidePlayers = [];
        _ = ProbeGuideLaunchAsync(guide, ++_launchProbeVersion);
    }

    private async Task ProbeGuideLaunchAsync(ManualConnectionGuideOption guide, int version)
    {
        var installed = await Task.Run(() => ConnectionLaunchPolicy.FindInstalled(guide.Id));
        if (_isClosing || version != _launchProbeVersion || _probedGuide != guide.Id || LaunchGuide != guide) return;
        _installedGuidePlayers = installed;
        PresentLaunchAction(guide, CurrentLaunchPlan(guide));
    }

    private void PresentLaunchAction(ManualConnectionGuideOption? guide, ConnectionLaunchPlan plan)
    {
        ConnectionOpenMusicAppButton.Visibility = plan.Visible ? Visibility.Visible : Visibility.Collapsed;
        ConnectionOpenMusicAppButton.Content = guide is null
            ? Translations.Get("Panel.Connect.OpenMusicApp")
            : plan.Direct is not null
                ? Translations.Format("Panel.Connect.OpenSelected",
                    guide.DisplayNameKey is null ? guide.BrandName : Translations.Get(guide.DisplayNameKey))
                : Translations.Get("Panel.Connect.ChooseLaunch");
    }

    private void ConnectionOpenMusicAppButton_Click(object sender, RoutedEventArgs e)
    {
        var guide = LaunchGuide;
        var plan = CurrentLaunchPlan(guide);
        if (!plan.Visible) return;
        if (plan.Direct is { } direct)
        {
            QuickLaunchRequested?.Invoke(direct);
            return;
        }
        var entries = plan.Menu;

        if (_quickLaunchMenu is { } previous) previous.IsOpen = false;
        var menu = _quickLaunchMenu = new ContextMenu
        {
            PlacementTarget = ConnectionOpenMusicAppButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Top,
            Style = TryFindResource("HiFiPanelOptionsMenu") as Style
        };
        foreach (var entry in entries.Take(QuickOpenMenuPolicy.MaximumItems))
        {
            var captured = entry;
            var item = new Wpf.Ui.Controls.MenuItem { Header = captured.DisplayName };
            item.Click += (_, _) => QuickLaunchRequested?.Invoke(captured);
            menu.Items.Add(item);
        }

        menu.Opened += (_, _) => _quickLaunchMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            if (!ReferenceEquals(menu, _quickLaunchMenu)) return;
            _quickLaunchMenu = null;
            _quickLaunchMenuOpen = false;
            ReviewPanelFocusAfterPopup();
        };
        menu.IsOpen = true;
    }

    private void ClearConnectionGuide()
    {
        _forceGuideOpen = false;
        _choosingOtherPlayer = false;
        _focusedPlayerId = null;
        _selectedManualGuideId = null;
        _probedGuide = null;
        _expandedRunningSteps = false;
        ResetConnectionFeedback();
    }

    private void ConnectionBackToPlayerButton_Click(object sender, RoutedEventArgs e)
    {
        ClearConnectionGuide();
        RefreshConnectionPanelUi(refreshDiagnostics: false);
    }

    private void SourceFollowDismissButton_Click(object sender, RoutedEventArgs e)
    {
        _sourceFollowDismissed = true;
        SourceFollowStrip.Visibility = Visibility.Collapsed;
        SyncOnboardingStageOcclusion();
        if (IsVisible && _anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
        {
            UpdateLayout();
            PositionNear(anchor, monitor);
        }
    }

    private void SourceFollowStrip_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged && IsVisible && !_gpuResizeActive && !_isResizing && !_isSpringResetting &&
            SourceFollowStrip.Visibility == Visibility.Visible &&
            _anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
            PositionNear(anchor, monitor);
    }

    // A short card has room for only two rows. Keep the heading and exit together above the actions.
    private static void PositionGuideHeading(FrameworkElement heading, bool compact)
    {
        Grid.SetRow(heading, compact ? 0 : 1);
        Grid.SetColumnSpan(heading, compact ? 1 : 2);
        heading.Margin = new Thickness(0, compact ? 0 : 6, 0, 0);
    }

    private void FirstRunGuideBanner_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_onboardingBannerMode != PanelOnboardingBannerMode.None)
            LayoutConnectionOverlays();
    }

    private void FirstRunGuideDismissButton_Click(object sender, RoutedEventArgs e) => DismissOnboarding();

    private void DismissOnboarding()
    {
        _onboardingBannerMode = PanelOnboardingBannerMode.None;
        ApplyOnboardingBannerState();
        LayoutConnectionOverlays();
    }

    private void SyncOnboardingStageOcclusion()
    {
        bool bannerVisible = _onboardingBannerMode != PanelOnboardingBannerMode.None;
        bool guideVisible = !bannerVisible && ConnectionGuideOverlay is { Visibility: Visibility.Visible };
        bool stageOccluded = bannerVisible || guideVisible;
        bool compactBannerOccludesDock = bannerVisible && HeroDeck is { Height: < 180 };
        bool dockOccluded = guideVisible || compactBannerOccludesDock;

        if (ArtworkBorder is not null)
        {
            // The guide can describe another player. Keep its untitled sleeve neutral without replacing the session.
            bool vinylOnly = guideVisible && !ConnectionPanelStatePolicy.HasTitledTrack(_snapshot);
            bool wasVinylOnly = ArtworkBorder.Visibility == Visibility.Collapsed;
            ArtworkBorder.Visibility = vinylOnly ? Visibility.Collapsed : Visibility.Visible;
            if (vinylOnly || wasVinylOnly)
                ArtworkPlaceholder.Visibility = vinylOnly || _snapshot.Artwork is null || _fadeIncomingArtwork
                    ? Visibility.Visible : Visibility.Collapsed;
            SyncSleeveCaptionVisibility();
        }
        SetOccluded(ReadingArea, stageOccluded);
        SetOccluded(PanoramicCaption, stageOccluded);
        SetOccluded(TimelineRow, dockOccluded);
        SetOccluded(CantileverDockHost, dockOccluded);
        UpdatePlaybackMotion();
        SetOccluded(ConnectionGuideOverlay, bannerVisible);
        SetOccluded(SourceFollowStrip, bannerVisible);

        static void SetOccluded(UIElement? region, bool occluded)
        {
            if (region is null)
                return;

            // Preserve the layout and each child's own enabled state. Opacity and hit testing alone still allow Tab.
            region.Opacity = occluded ? 0 : 1;
            region.IsHitTestVisible = !occluded;
            region.IsEnabled = !occluded;
        }

        // PrevLyricHost 不透明度严格归歌词与旋律舞台所有，绝不在此越权复位，彻底根治间奏波纹压字；
        // 同时统一通知旋律样式按钮按覆盖层状态显隐，根治与顶部浮层重合。
        SyncMelodyShortcut();
    }

    private void ApplyOnboardingBannerState()
    {
        if (FirstRunGuideBanner is null)
            return;

        FirstRunGuideActionsPanel.Children.Clear();
        FirstRunGuideActionsPanel.Visibility = Visibility.Collapsed;
        if (_onboardingBannerMode == PanelOnboardingBannerMode.None)
        {
            FirstRunGuideBanner.Visibility = Visibility.Collapsed;
            SyncOnboardingStageOcclusion();
            return;
        }

        FirstRunGuideBanner.Visibility = Visibility.Visible;
        _connectionOverlayChildrenVersion++;
        FirstRunGuideDismissButton.Style = TryFindResource("HiFiOnboardingDismissButton") as Style;
        FirstRunGuideDismissButton.Content = Translations.Get("Onboarding.FirstRun.GotIt");

        bool connected = ConnectionPanelStatePolicy.HasTitledTrack(_snapshot);
        FirstRunGuideEyebrowText.Text = Translations.Get("Onboarding.FirstRun.CardTitle");
        FirstRunGuideTitleText.Text = Translations.Get(connected
            ? "Onboarding.FirstRun.ConnectedTitle"
            : "Onboarding.FirstRun.ListeningTitle");
        FirstRunGuideBodyText.Text = Translations.Get(connected
            ? "Onboarding.FirstRun.CardGestures"
            : _firstRunScan.IsRunning ? "Panel.Connect.Status.Reconnecting"
            : _firstRunRescanned ? "Onboarding.FirstRun.AppliedDesktop" : "Onboarding.FirstRun.QuietTip");
        if (!connected)
        {
            FirstRunGuideDismissButton.Content = Translations.Get("Onboarding.FirstRun.OptionSkip");
            FirstRunGuideActionsPanel.Visibility = Visibility.Visible;
            var scanButton = CreateOnboardingActionButton(
                Translations.Get("Onboarding.FirstRun.OptionDesktop"), "Recommended", RescanPlayers);
            scanButton.IsEnabled = !_firstRunScan.IsRunning;
            FirstRunGuideActionsPanel.Children.Add(scanButton);
            FirstRunGuideActionsPanel.Children.Add(CreateOnboardingActionButton(
                Translations.Get("Media.Diagnostic.OpenGuide"), null, () => FocusConnectionGuide()));
        }

        SyncOnboardingStageOcclusion();
    }

    private System.Windows.Controls.Button CreateOnboardingActionButton(
        string label,
        string? stateTag,
        Action onClick)
    {
        var button = new System.Windows.Controls.Button
        {
            Content = label,
            Margin = new Thickness(0, 0, 8, 4),
            Style = TryFindResource("HiFiOnboardingChoiceButton") as Style,
            Tag = stateTag
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private async void RescanPlayers() =>
        await _firstRunScan.RunAsync(
            _mediaSessionService.ReconnectAsync,
            () => !_isClosing && !_surfaceDisposed && IsVisible &&
                _onboardingBannerMode == PanelOnboardingBannerMode.FirstRun &&
                !ConnectionPanelStatePolicy.HasTitledTrack(_snapshot),
            () =>
            {
                _firstRunRescanned = !_firstRunScan.IsRunning;
                RefreshOnboarding();
            });

    private void RefreshOnboarding()
    {
        ApplyOnboardingBannerState();
        LayoutConnectionOverlays();
        SyncConnectionOverlayTheme();
    }

    private static void MarkCurrentVersionSeen(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return;

        var trimmed = version.Trim();
        var current = SettingsManager.Current.Update.Normalize();
        if (string.Equals(current.LastSeenVersion, trimmed, StringComparison.Ordinal))
            return;

        SettingsManager.SetUpdateSettings(current with { LastSeenVersion = trimmed });
    }

    private void OnUpdateStateChanged(UpdateState state) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosing)
                ApplyUpdateBadge(state);
        });

    private void ApplyUpdateBadge(UpdateState state)
    {
        if (UpdateBadgeDot is null)
            return;

        bool showDot = ConnectionPanelStatePolicy.ShouldShowUpdateRedDot(state.Phase);
        UpdateBadgeDot.Visibility = showDot ? Visibility.Visible : Visibility.Collapsed;
        if (PanelMoreButton is not null)
        {
            var baseTip = Translations.Get("Panel.Utility.Settings");
            if (showDot)
            {
                var notice = UpdatePresentationPolicy.ResolveNavigationNoticeText(state);
                PanelMoreButton.ToolTip = string.IsNullOrWhiteSpace(notice)
                    ? baseTip
                    : $"{baseTip} · {notice}";
            }
            else
            {
                PanelMoreButton.ToolTip = baseTip;
            }
        }
    }
}

/// <summary>One user-initiated reconnect at a time, owned by the visible first-run card.</summary>
internal sealed class FirstRunPlayerScan
{
    internal bool IsRunning { get; private set; }

    internal async Task RunAsync(Func<Task> reconnect, Func<bool> isCurrent, Action refresh)
    {
        if (IsRunning || !isCurrent()) return;

        IsRunning = true;
        refresh();
        try
        {
            // A metadata refresh cannot discover a missing media directory or wake standalone players.
            await reconnect();
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Warn("ConnectionGuide", $"Player scan failed: {ex.Message}");
        }
        finally
        {
            IsRunning = false;
            if (isCurrent()) refresh();
        }
    }
}

/// <summary>完整面板顶部轻量引导条模式。 / Top onboarding banner mode inside the full panel.</summary>
public enum PanelOnboardingBannerMode
{
    /// <summary>隐藏，不显示顶部引导条。 / Hidden.</summary>
    None = 0,

    /// <summary>首次启动时提供播放器检测或手势提示。 / First run offers player discovery or gesture hints.</summary>
    FirstRun = 1
}

/// <summary>统一连接面板的 7 态模式。 / Resolved 7-state mode of the unified connection panel.</summary>
public enum ConnectionPanelState
{
    /// <summary>1. 已收到真实非空曲名：正常展示播放器卡片，自动隐藏指引。 / 1. Real non-empty track title received: show player card and auto-hide guide.</summary>
    ConnectedWithTitle = 0,

    /// <summary>2. 仅检测到播放器运行（无活跃音频）：提示播放一首歌。 / 2. Player process detected without active audio: prompt to start playback.</summary>
    RunningWithoutSmtc = 1,

    /// <summary>3. 检测到音频活动但尚未连接，显示接入步骤和重新检测按钮。 / 3. Audio activity without a connection. Offer setup steps and a re-scan.</summary>
    PlayingWithoutSmtc = 2,

    /// <summary>4. 被用户的来源允许列表拦截：提供一键仅放行此来源。 / 4. Blocked by user's source allow-list: offer one-click single-source allow.</summary>
    FilteredByAllowList = 3,

    /// <summary>5. 桌面暂停且网页/另一音源正在播放（或多源可选）：提供一键跟随与恢复自动跟随。 / 5. Desktop paused while browser/another source plays (or multi-source selection): offer one-click switch and restore auto-follow.</summary>
    DesktopPausedBrowserPlaying = 4,

    /// <summary>6. 未识别到任何已知播放器：提供手选软件或网页播放指引。 / 6. No known player detected: offer interactive player and web-playback guide picker.</summary>
    NoPlayerDetected = 5,

    /// <summary>7. 已连接但尚未收到歌名。 / 7. Connected, waiting for a track title.</summary>
    ConnectedEmptyTitle = 6
}

/// <summary>状态 6 手动选择器中的音乐软件或网页指引条目。 / Manual guide entry for the State-6 player and web-playback picker.</summary>
/// <param name="Id">稳定标识（与 <see cref="UnconnectedPlayerDiagnostic.PlayerId"/> 一致）。/ Stable identifier matching <see cref="UnconnectedPlayerDiagnostic.PlayerId"/>.</param>
/// <param name="DisplayNameKey">本地化名称键（为空时使用 <paramref name="BrandName"/>）。/ Localization key for the display name, or null to use <paramref name="BrandName"/>.</param>
/// <param name="BrandName">跨语言统一的软件品牌名。/ Brand name shared across locales.</param>
/// <param name="GuideKey">已核验开启步骤的本地化键。/ Localization key of the verified setup instructions.</param>
/// <param name="ShowCopyWebFlagsButton">是否展示一键复制浏览器媒体键标志地址按钮。/ Whether to show the one-click copy browser flags URL action.</param>
public sealed record ManualConnectionGuideOption(
    string Id,
    string? DisplayNameKey,
    string BrandName,
    string GuideKey,
    bool ShowCopyWebFlagsButton = false);

/// <summary>统一连接面板一次解析后的呈现决策。 / Presentation decision produced by one evaluation of the unified connection panel.</summary>
/// <param name="State">解析得到的 7 态之一。/ Resolved 7-state mode.</param>
/// <param name="ShowFullGuideOverlay">是否展示覆盖右侧舞台的完整引导层（false 表示保持正常播放器卡片，仅按需叠加轻量切换条）。/ Whether to display the full guide overlay (false keeps the player card visible with an optional non-destructive switcher strip).</param>
/// <param name="Diagnostic">命中的运行中未连接播放器诊断（如有）。/ Matched running-player diagnostic, if any.</param>
/// <param name="ShowRestoreAutoFollow">是否提供「恢复自动跟随」动作。/ Whether to present the restore auto-follow action.</param>
public sealed record ConnectionPanelResolution(
    ConnectionPanelState State,
    bool ShowFullGuideOverlay,
    UnconnectedPlayerDiagnostic? Diagnostic,
    bool ShowRestoreAutoFollow)
{
    internal string? UntitledPlayer { get; init; }
    internal IReadOnlyList<MediaSessionOption>? TargetChoices { get; init; }
    internal bool CanChooseOtherPlayer => Diagnostic is not null || UntitledPlayer is not null || TargetChoices is not null;

    // Retain the suggestion so the picker can return to the player that has not sent its title yet.
    internal ConnectionPanelResolution WithPlayerPicker(bool open) =>
        open && ShowFullGuideOverlay && CanChooseOtherPlayer
            ? this with { State = ConnectionPanelState.NoPlayerDetected }
            : this;
}

/// <summary>
/// 纯策略：统一连接面板的状态判定、手动指引目录与会话芯片格式化。
/// Pure policy for the unified connection panel's state resolution, manual guide catalog, and session chip formatting.
/// </summary>
public static class ConnectionPanelStatePolicy
{
    /// <summary>Chrome 浏览器硬件媒体键处理开关地址（供一键复制）。 / Chrome hardware media key handling flags URL for one-click copy.</summary>
    public const string ChromeMediaKeysFlagUrl = "chrome://flags/#hardware-media-key-handling";

    /// <summary>状态 6 中可供用户手选的常见播放器与网页播放指引目录。 / Verified catalog of manual player and web-playback guides for State 6.</summary>
    public static IReadOnlyList<ManualConnectionGuideOption> ManualGuideOptions { get; } =
    [
        new("web", "Panel.Connect.WebPlayback", "Web", "Panel.Connect.WebGuide", ShowCopyWebFlagsButton: true),
        new("netease", "Service.MediaSource.NetEaseCloudMusic", "NetEase", "Media.Diagnostic.Guide.NetEase"),
        new("qqmusic", "Service.MediaSource.QQMusic", "QQ Music", "Media.Diagnostic.Guide.QQMusic"),
        new("spotify", null, "Spotify", "Media.Diagnostic.Guide.Spotify"),
        new("youtubemusic", null, "YouTube Music", "Media.Diagnostic.Guide.YouTubeMusic"),
        new("lxmusic", "Service.MediaSource.LxMusic", "LX Music", "Media.Diagnostic.Guide.LxMusic"),
        new("kugou", "Service.MediaSource.Kugou", "KuGou", "Media.Diagnostic.Guide.Kugou"),
        new("sodamusic", "Service.MediaSource.SodaMusic", "Soda Music", "Media.Diagnostic.Guide.SodaMusic"),
        new("foobar2000", null, "foobar2000", "Media.Diagnostic.Guide.Foobar2000"),
        new("musicbee", null, "MusicBee", "Media.Diagnostic.Guide.MusicBee"),
        new("aimp", null, "AIMP", "Media.Diagnostic.Guide.Aimp")
    ];

    /// <summary>判断是否应在全新安装首次启动时自动展开一次原生玻璃卡片手势引导（升级与二次启动绝不展示）。 / Returns whether the one-shot native first-run onboarding glass card should open (brand-new installs only).</summary>
    public static bool ShouldShowFirstRunOnboardingCard(bool isFirstRun, bool alreadyShown) =>
        isFirstRun && !alreadyShown;

    /// <summary>判断是否应在面板设置入口右上角显示静默更新小红点（仅在发现新版本或已就绪待安装时显示，不弹窗打扰）。 / Returns whether the subtle update red dot should appear (only when Available or Ready; zero popups).</summary>
    public static bool ShouldShowUpdateRedDot(UpdatePhase phase) =>
        phase is UpdatePhase.Available or UpdatePhase.Ready;

    /// <summary>判断当前快照是否已携带真实的非空歌名。 / Returns whether the snapshot carries a real non-empty track title.</summary>
    public static bool HasTitledTrack(MediaSnapshot? snapshot) =>
        snapshot is { IsConnected: true } && !string.IsNullOrWhiteSpace(snapshot.Title);

    /// <summary>判断是否应在「网页播放」手动指引中提供一键开启「允许浏览器网页与其他播放器」主按钮。 / Returns whether the Web playback guide should present the one-click action to enable web browsers and other players.</summary>
    public static bool ShouldOfferEnableWebSourcesAction(
        ManualConnectionGuideOption? selectedGuide,
        bool allowOtherMediaSources) =>
        selectedGuide is { ShowCopyWebFlagsButton: true } && !allowOtherMediaSources;

    /// <summary>按标识查找状态 6 手动指引条目。 / Looks up a manual guide entry by stable identifier.</summary>
    public static ManualConnectionGuideOption? FindManualGuide(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : ManualGuideOptions.FirstOrDefault(option => string.Equals(option.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>格式化状态 5 的会话芯片文本（例如 `QQ 音乐 · 晴天` 或 `Chrome · 视频标题`）。 / Formats a State-5 session chip label (e.g. `QQ Music · Track` or `Chrome · Video Title`).</summary>
    public static string FormatSessionChipLabel(MediaSessionOption option)
    {
        var title = option.TrackTitle?.Trim();
        if (string.IsNullOrWhiteSpace(title))
            return option.DisplayName;

        const int maxTitleLength = 22;
        if (title.Length > maxTitleLength)
            title = string.Concat(title.AsSpan(0, MarqueeTextBoundary.SnapBackward(title, maxTitleLength - 1)), "…");

        return $"{option.DisplayName} · {title}";
    }

    /// <summary>
    /// 判断会话是否值得作为待机/切源的一键接管候选：除了时间轴新鲜的播放中会话，也涵盖虽未每秒刷新时间轴但
    /// 明确处于 Playing 且带非空曲名的浏览器音乐标签页（例如部分网页版音乐站），同时绝不打扰已暂停标签页。
    /// Returns whether a session qualifies as a one-click takeover candidate: fresh playing sessions plus browser
    /// sessions claiming Playing with a real track title (covering web music sites that do not tick timeline every second),
    /// while never nagging about paused browser tabs.
    /// </summary>
    public static bool IsTakeoverCandidate(MediaSessionOption option) =>
        option.IsPlaying ||
        (option.IsBrowser && option.IsClaimedPlaying && !string.IsNullOrWhiteSpace(option.TrackTitle));

    internal static bool HasGuideTitle(MediaSnapshot? snapshot, string? playerId) =>
        HasTitledTrack(snapshot) && (playerId is null || (playerId == "web"
            ? MediaSourceKindPolicy.IsBrowser(snapshot!.SourceId)
            : RunningPlayerDiagnosticPolicy.MatchesGuidePlayer(playerId, snapshot!.SourceId)));

    internal static ConnectionPanelResolution ResolveGuide(
        MediaSnapshot snapshot, IReadOnlyList<UnconnectedPlayerDiagnostic> diagnostics,
        IReadOnlyList<MediaSessionOption> sessions, bool hasManualSelection, string? focusedPlayerId,
        bool forceGuideOpen, bool choosingOtherPlayer, string? target, SmtcSourceFilterSettings filter = default)
    {
        if (target is not null && GuideChoices(target, sessions, filter) is { Count: > 0 } choices)
            return new ConnectionPanelResolution(ConnectionPanelState.DesktopPausedBrowserPlaying, true, null, hasManualSelection)
                { TargetChoices = choices };

        // Keep the route back to an untitled player or a previous diagnostic while browsing other guides.
        if (choosingOtherPlayer)
            sessions = sessions.Where(session => session.IsSelected).ToArray();
        else if (target is not null)
        {
            sessions = sessions.Where(s => s.IsSelected && RunningPlayerDiagnosticPolicy.MatchesGuidePlayer(target, s.SourceId)).ToArray();
            focusedPlayerId = target;
        }
        return Resolve(snapshot, diagnostics, sessions, hasManualSelection, focusedPlayerId,
            forceGuideOpen || target is not null).WithPlayerPicker(choosingOtherPlayer);
    }

    internal static IReadOnlyList<MediaSessionOption> GuideChoices(string playerId, IReadOnlyList<MediaSessionOption> sessions,
        SmtcSourceFilterSettings filter = default) =>
        sessions.Where(session => playerId == "web" ? IsWebChoice(session, filter) :
            !session.IsSelected && !string.IsNullOrWhiteSpace(session.TrackTitle) &&
            RunningPlayerDiagnosticPolicy.MatchesGuidePlayer(playerId, session.SourceId)).ToArray();

    // Explicit web guide only. Paused or untitled tabs can be chosen but never take over automatically.
    internal static bool IsWebChoice(MediaSessionOption session, SmtcSourceFilterSettings filter) =>
        filter.AllowOtherMediaSources && !session.IsSelected && !string.IsNullOrWhiteSpace(session.Key) &&
        MediaSourceKindPolicy.IsBrowser(session.SourceId) && MediaSourceFilterPolicy.IsAllowed(session.SourceId, filter);

    internal static string WebGuideKey(SmtcSourceFilterSettings filter, IReadOnlyList<MediaSessionOption> sessions,
        IReadOnlyList<MediaSourceDescriptor> discovered)
    {
        if (!filter.AllowOtherMediaSources) return "Panel.Connect.WebGuide";
        // Verified YouTube Music and dedicated PWAs do not imply an ordinary tab is available.
        if (sessions.Any(s => IsWebChoice(s, filter)))
            return "Panel.Connect.WebReady";
        if (filter.Enabled && (filter.AllowedSourceIds?.Any(MediaSourceKindPolicy.IsBrowser) != true ||
            discovered.Any(s => MediaSourceKindPolicy.IsBrowser(s.SourceId) && !MediaSourceFilterPolicy.IsAllowed(s.SourceId, filter))))
            return "Panel.Connect.WebAllowList";
        return "Panel.Connect.WebEnabled";
    }

    internal static string SourceChoiceHint(IReadOnlyList<MediaSessionOption> sessions)
    {
        var hasBrowser = false;
        foreach (var session in sessions)
        {
            if (session.IsSelected || !IsTakeoverCandidate(session)) continue;
            if (!MediaSourceKindPolicy.IsBrowser(session.SourceId)) return "Panel.Connect.PlayerChoiceHint";
            hasBrowser = true;
        }
        return hasBrowser ? "Panel.Connect.BrowserPlayingHint" : "Panel.Connect.PlayerChoiceHint";
    }

    /// <summary>
    /// 按接管优先级排列可选会话：未选中的可接管播放中会话排最前，其次为当前选中会话，其余按原序排列。
    /// Orders selectable sessions so unselected playing takeover candidates appear first, followed by the selected session.
    /// </summary>
    public static IReadOnlyList<MediaSessionOption> OrderSelectableSessions(IReadOnlyList<MediaSessionOption> sessions) =>
        sessions
            .OrderByDescending(option => !option.IsSelected && IsTakeoverCandidate(option))
            .ThenByDescending(option => option.IsSelected)
            .ThenByDescending(IsTakeoverCandidate)
            .ToArray();

    /// <summary>
    /// 按当前播放快照、未连接播放器诊断、可选会话列表与用户手动聚焦状态，解析统一连接面板应呈现的 7 态之一。
    /// Resolves which of the 7 unified connection panel states should be presented from the live snapshot, diagnostics, selectable sessions, and focus state.
    /// </summary>
    public static ConnectionPanelResolution Resolve(
        MediaSnapshot snapshot,
        IReadOnlyList<UnconnectedPlayerDiagnostic> diagnostics,
        IReadOnlyList<MediaSessionOption> selectableSessions,
        bool hasManualSelection,
        string? focusedPlayerId = null,
        bool forceGuideOpen = false)
    {
        bool hasTitle = HasTitledTrack(snapshot);
        bool hasOtherPlayingSession = selectableSessions.Any(option => !option.IsSelected && IsTakeoverCandidate(option));

        if (hasTitle && !forceGuideOpen)
        {
            if (!snapshot.IsPlaying && hasOtherPlayingSession)
            {
                return new ConnectionPanelResolution(
                    ConnectionPanelState.DesktopPausedBrowserPlaying,
                    ShowFullGuideOverlay: false,
                    Diagnostic: null,
                    ShowRestoreAutoFollow: hasManualSelection);
            }

            return new ConnectionPanelResolution(
                ConnectionPanelState.ConnectedWithTitle,
                ShowFullGuideOverlay: false,
                Diagnostic: null,
                ShowRestoreAutoFollow: hasManualSelection);
        }

        var selected = selectableSessions.FirstOrDefault(s => s.IsSelected &&
            (string.IsNullOrWhiteSpace(snapshot.SourceId) || string.Equals(s.SourceId, snapshot.SourceId, StringComparison.OrdinalIgnoreCase)));
        var sourceId = string.IsNullOrWhiteSpace(snapshot.SourceId) ? selected?.SourceId : snapshot.SourceId;
        bool Matches(string playerId) => !string.IsNullOrWhiteSpace(sourceId) &&
            RunningPlayerDiagnosticPolicy.MatchesGuidePlayer(playerId, sourceId);
        var focused = !string.IsNullOrWhiteSpace(focusedPlayerId);
        bool currentUntitled = !hasTitle && snapshot.IsConnected;
        var targetDiagnostic = focused
            ? diagnostics.FirstOrDefault(item => string.Equals(item.PlayerId, focusedPlayerId, StringComparison.OrdinalIgnoreCase))
            : currentUntitled && !string.IsNullOrWhiteSpace(sourceId)
                ? diagnostics.FirstOrDefault(item => Matches(item.PlayerId))
                : diagnostics.FirstOrDefault();

        if (targetDiagnostic?.EffectiveState == PlayerDiagnosticState.FilteredByAllowList)
            return new(ConnectionPanelState.FilteredByAllowList, true, targetDiagnostic, hasManualSelection);

        // The current session can arrive before the next diagnostic scan. Do not send a connected
        // player back through first-time setup or attribute a different player's session to a named guide.
        bool selectedUntitled = currentUntitled && (!focused || Matches(focusedPlayerId!)) &&
            (targetDiagnostic is null || Matches(targetDiagnostic.PlayerId));
        if (targetDiagnostic?.EffectiveState == PlayerDiagnosticState.ConnectedEmptyTitle || selectedUntitled)
        {
            var player = targetDiagnostic?.DisplayName ?? selected?.DisplayName ?? snapshot.SourceName;
            if (!string.IsNullOrWhiteSpace(player) && (!hasOtherPlayingSession || focused))
                return new(ConnectionPanelState.ConnectedEmptyTitle, true, targetDiagnostic, hasManualSelection)
                    { UntitledPlayer = player };
        }
        else if (targetDiagnostic?.EffectiveState == PlayerDiagnosticState.PlayingWithoutSmtc)
            return new(ConnectionPanelState.PlayingWithoutSmtc, true, targetDiagnostic, hasManualSelection);

        if (!hasTitle && hasOtherPlayingSession)
            return new(ConnectionPanelState.DesktopPausedBrowserPlaying, true, null, hasManualSelection);

        if (targetDiagnostic is not null)
        {
            return new ConnectionPanelResolution(
                ConnectionPanelState.RunningWithoutSmtc,
                ShowFullGuideOverlay: true,
                Diagnostic: targetDiagnostic,
                ShowRestoreAutoFollow: hasManualSelection);
        }

        return new ConnectionPanelResolution(
            ConnectionPanelState.NoPlayerDetected,
            ShowFullGuideOverlay: true,
            Diagnostic: null,
            ShowRestoreAutoFollow: hasManualSelection);
    }
}
