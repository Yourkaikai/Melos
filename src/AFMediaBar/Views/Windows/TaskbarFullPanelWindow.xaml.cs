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
    private ApplicationVolumeSnapshot? _currentVolume;
    private bool _isLoadingDevices;
    private bool _isSeeking;
    private bool _audioControlsVisible;
    private bool _sectionMediaInfoVisible = true;
    private bool _hasAppliedInitialSnapshot;
    private bool _isClosing;
    private long _panelExitVersion;
    private long _deferredOpenRefreshVersion;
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
    private bool _awaitingReconnectCollapse;
    private bool _sourceFollowDismissed;
    private bool _quickLaunchMenuOpen;
    private PanelOnboardingBannerMode _onboardingBannerMode;
    private string? _onboardingBannerVersion;
    private bool? _firstRunSelectedWebFollow;
    private string? _onboardingFeedbackMessage;
    private string? _connectionStatusMessage;
    private ConnectionPanelResolution? _activeConnectionResolution;
    private (bool Light, Color FieldEnd, Color FieldMid, Color DockInkStrong, Color DockInk,
        bool WideTwoColumn, bool GuideVisible, bool StripVisible, bool BannerVisible,
        PanelOnboardingBannerMode BannerMode, bool? FirstRunWebFollow, int ChildrenVersion)? _lastConnectionOverlayThemeKey;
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
        InitializeComponent();
        InitializePanelVisuals();
        _mediaSessionService = mediaSessionService;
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
        ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected);
        ApplyFavoriteState(_qqMusicFavorite.CurrentState);
        ApplyFullPanelSettings(animate: false);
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
                Activate();
                ScheduleDeferredOpenRefresh();
            }
            else RequestClose();
            return;
        }

        _anchor = anchor;
        _targetMonitorDeviceId = targetMonitorDeviceId;
        ApplyMotionEffects();
        SyncPanelGlowColor();
        PreparePanelEntrance();
        Show();
        UpdateLayout();
        PositionNear(anchor, targetMonitorDeviceId);
        // The start state was set before Show; start now so the first rendered
        // frame participates in the reveal instead of painting a transparent frame.
        BeginOpenAnimation();
        _ = RefreshAudioAsync();
        Activate();
        ScheduleDeferredOpenRefresh();
    }

    /// <summary>
    /// 将可能枚举进程、音频会话或外部播放器的面板诊断与客户端红心刷新延后到后台优先级，
    /// 保证首帧展开流畅且不会在打开面板时阻塞与 Explorer 关联的 UI 线程。
    /// Defers diagnostic process/audio enumeration and client favorite refresh to Background priority
    /// so opening the panel keeps first-frame visuals crisp without stalling the Explorer-coupled UI thread.
    /// </summary>
    private void ScheduleDeferredOpenRefresh()
    {
        long version = ++_deferredOpenRefreshVersion;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing || !IsVisible || _surfaceDisposed || version != _deferredOpenRefreshVersion)
                return;

            RefreshConnectionPanelUi(refreshDiagnostics: true);
            _qqMusicFavorite.RefreshClientFavorite();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// 显式打开统一连接面板并聚焦到指定播放器（由托盘「找不到歌名？」或设置页「查看连接指引」调用）。
    /// Explicitly opens the unified connection panel focused on a specific player (invoked from tray or settings).
    /// </summary>
    public void FocusConnectionGuide(string? playerId = null)
    {
        _forceGuideOpen = true;
        _focusedPlayerId = string.IsNullOrWhiteSpace(playerId) ? null : playerId.Trim();
        _selectedManualGuideId = _focusedPlayerId;
        _expandedRunningSteps = !string.IsNullOrWhiteSpace(_focusedPlayerId);
        _sourceFollowDismissed = false;
        _connectionStatusMessage = null;
        RefreshConnectionPanelUi(refreshDiagnostics: true);
    }

    /// <summary>
    /// 仅在全新安装首次启动时展示顶部听歌习惯选择 + 轻手势引导条（关闭卡片或点跳过/知道了后不再出现）。
    /// Displays the one-shot dismissible first-run listening-habit and quick-gesture strip at the top of the glass card on brand-new installs only.
    /// </summary>
    public void ShowFirstRunOnboardingBanner()
    {
        _onboardingBannerMode = PanelOnboardingBannerMode.FirstRun;
        _onboardingBannerVersion = _updateService?.CurrentVersion;
        _firstRunSelectedWebFollow = null;
        _onboardingFeedbackMessage = null;
        MarkCurrentVersionSeen(_onboardingBannerVersion);
        ApplyOnboardingBannerState();
        LayoutConnectionOverlays();
        SyncConnectionOverlayTheme();
        SyncOnboardingStageOcclusion();
    }

    /// <summary>
    /// 在老版本升级后首次打开完整卡片时展示一次「已更新 · 新功能就绪」轻量条，支持就地试开新功能。
    /// Displays the one-shot "Updated · What's new" banner on the first panel open after an upgrade, with live try-it toggles.
    /// </summary>
    /// <param name="currentVersion">当前运行版本号（用于展示与持久化已阅标记）。/ Current application version for display and persistence.</param>
    public void ShowPostUpdateBanner(string? currentVersion)
    {
        _onboardingBannerMode = PanelOnboardingBannerMode.PostUpdate;
        _onboardingBannerVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? _updateService?.CurrentVersion
            : currentVersion.Trim();
        _firstRunSelectedWebFollow = null;
        _onboardingFeedbackMessage = null;
        MarkCurrentVersionSeen(_onboardingBannerVersion);
        ApplyOnboardingBannerState();
        LayoutConnectionOverlays();
        SyncConnectionOverlayTheme();
        SyncOnboardingStageOcclusion();
    }

    /// <summary>幂等关闭完整层，避免失活事件重入窗口关闭。 / Closes the full panel idempotently without deactivation reentrancy.</summary>
    internal void RequestClose()
    {
        if (_isClosing)
            return;

        if (_onboardingBannerMode != PanelOnboardingBannerMode.None)
        {
            MarkCurrentVersionSeen(_onboardingBannerVersion ?? _updateService?.CurrentVersion);
            _onboardingBannerMode = PanelOnboardingBannerMode.None;
            _onboardingFeedbackMessage = null;
            ApplyOnboardingBannerState();
        }
        _isClosing = true;
        _deferredOpenRefreshVersion++;
        long exitVersion = ++_panelExitVersion;
        CleanupPanelResizeForClose();
        if (AudioFlyoutPopup is not null) AudioFlyoutPopup.IsOpen = false;
        CloseOwnedPanelPreferences();
        if (MelodyHoverHintButton?.ContextMenu?.IsOpen == true) MelodyHoverHintButton.ContextMenu.IsOpen = false;
        PanelRoot.IsHitTestVisible = false;
        ConfigureProgressTimer();
        var motion = ResolvePanelMotion();
        if (!IsVisible || !motion.UseTransitions)
        {
            Close();
            return;
        }

        // Continue from the displayed state, including a close during entrance.
        GlassControlMotion.Animate(PanelRoot, OpacityProperty, 0, motion.ExitDuration, true);
        double endScale = motion.UseDecorativeEffects ? 0.985 : 1;
        GlassControlMotion.Animate(PanelScale, ScaleTransform.ScaleXProperty, endScale, motion.ExitDuration, true);
        var closeAnimation = new DoubleAnimation
        {
            From = PanelScale.ScaleY,
            To = endScale,
            Duration = motion.ExitDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        TrackPanelOutline(closeAnimation);
        closeAnimation.Completed += (_, _) =>
        {
            if (_isClosing && !_surfaceDisposed && exitVersion == _panelExitVersion)
                Close();
        };
        PanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, closeAnimation, HandoffBehavior.SnapshotAndReplace);

        // 安全兜底：防止个别显卡/合成器丢掉动画 Completed 回调导致窗口滞留在半关闭不可点击状态。
        // Safety fallback so a dropped compositor animation callback can never leave the card stuck half-closed.
        StopCloseFallbackTimer();
        var fallbackDelay = motion.ExitDuration + TimeSpan.FromMilliseconds(280);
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
        AnimatePanelOpen(ResolvePanelMotion());
        ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? _snapshot);
        ConfigureProgressTimer();
        _ = RefreshAudioCoreAsync(force: true);
        Activate();
    }

    private void PreparePanelEntrance()
    {
        var motion = ResolvePanelMotion();
        StopOutlineTracking();
        PanelRoot.BeginAnimation(OpacityProperty, null);
        PanelScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        PanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        PanelTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        PanelTranslate.BeginAnimation(TranslateTransform.YProperty, null);

        PanelRoot.Opacity = motion.UseTransitions ? 0 : 1;
        PanelRoot.IsHitTestVisible = true;
        PanelScale.ScaleX = motion.UseDecorativeEffects ? 1 - 0.015 * PanelMotionStrength : 1;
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
        var motion = ResolvePanelMotion();
        AnimatePanelOpen(motion);
    }

    private void AnimatePanelOpen(MotionProfile motion)
    {
        // One quiet expansion: the bottom edge stays anchored and the entire card
        // remains inside the HWND. Content shares this motion without a second stagger.
        var duration = motion.UseDecorativeEffects ? TimeSpan.FromMilliseconds(240) : motion.PanelDuration;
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
        var monitor = _displayMonitorService.ResolveFixedMonitor(targetMonitorDeviceId);
        var scaleX = Math.Max(1d / 96d, (monitor?.DpiX ?? 96) / 96d);
        var scaleY = Math.Max(1d / 96d, (monitor?.DpiY ?? 96) / 96d);
        var work = monitor?.WorkArea ?? Rect.Empty;
        if (work.Width <= 0 || work.Height <= 0)
            return;
        var available = new Size(work.Width / scaleX, work.Height / scaleY);
        if (_panelWorkArea != available)
        {
            _panelWorkArea = available;
            ApplyPanelDensity();
            UpdateLayout();
        }
        if (TrySyncFixedPanelEnvelope(anchor, work, scaleX, scaleY))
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
        PanelRoot.RenderTransformOrigin = _anchorEdge is { } edge
            ? TaskbarPopupPlacement.ResolveTransformOrigin(edge)
            : TaskbarPopupPlacement.ResolveTransformOrigin(work, anchor, origin, alignRight: false, _anchorEdge);
        // WPF Left/Top still use this window's previous DPI when it first opens on another screen.
        NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, 0,
            (int)Math.Round(origin.X), (int)Math.Round(origin.Y), 0, 0,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE);
    }

    private void PanelMonitorsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (IsVisible && !_isClosing && !_gpuResizeActive && !_isResizing && !_isSpringResetting &&
            _anchor is { } anchor && _targetMonitorDeviceId is { } monitor)
            PositionNear(anchor, monitor);
    });

    private void OnSnapshotChanged(object? sender, MediaSnapshot snapshot) =>
        Dispatcher.BeginInvoke(() => ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? snapshot));

    private static bool IsTimelineOnlyUpdate(MediaSnapshot previous, MediaSnapshot next) =>
        previous.IsConnected == next.IsConnected &&
        previous.IsPlaying == next.IsPlaying &&
        previous.IsAimpRemoteReadback == next.IsAimpRemoteReadback &&
        string.Equals(previous.SourceId, next.SourceId, StringComparison.Ordinal) &&
        string.Equals(previous.SourceName, next.SourceName, StringComparison.Ordinal) &&
        string.Equals(previous.Title, next.Title, StringComparison.Ordinal) &&
        string.Equals(previous.Artist, next.Artist, StringComparison.Ordinal) &&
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
        ReferenceEquals(previous.Lyrics, next.Lyrics) &&
        string.Equals(previous.LyricTimingKey, next.LyricTimingKey, StringComparison.Ordinal);

    private void ApplySnapshot(MediaSnapshot snapshot)
    {
        if (_isClosing)
            return;
        var previous = _snapshot;
        if (_aimpPlaybackIntent.IsActive)
            _aimpPlaybackIntent.Apply(snapshot, _aimpPlaybackIntent.CanConfirm(snapshot.TimelineUpdatedAt), DateTimeOffset.UtcNow);
        var sourceOrTrackChanged = snapshot.SourceId != previous.SourceId || snapshot.Title != previous.Title ||
            snapshot.Artist != previous.Artist || snapshot.IsAimpRemoteReadback != previous.IsAimpRemoteReadback;
        if (sourceOrTrackChanged)
            _pendingApplePlayback = null;
        var toggleLatchCleared = false;
        if (_toggleLatched && (!snapshot.IsConnected || sourceOrTrackChanged ||
                               snapshot.IsPlaying == _latchedPlaying ||
                               DateTimeOffset.UtcNow - _lastToggleSentUtc > PanelToggleLatchTimeout))
        {
            _toggleLatched = false;
            toggleLatchCleared = true;
        }
        if (_hasAppliedInitialSnapshot &&
            !toggleLatchCleared &&
            !_forceGuideOpen &&
            !_awaitingReconnectCollapse &&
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
        var trackChanged = sourceChanged || !string.Equals(snapshot.Title, previous.Title, StringComparison.Ordinal);
        _snapshot = snapshot;
        var hasTitleNow = ConnectionPanelStatePolicy.HasTitledTrack(snapshot);
        if (hasTitleNow && (!hadTitle || _awaitingReconnectCollapse || (_forceGuideOpen && trackChanged)))
        {
            _forceGuideOpen = false;
            _awaitingReconnectCollapse = false;
            _focusedPlayerId = null;
            _selectedManualGuideId = null;
            _expandedRunningSteps = false;
            _connectionStatusMessage = null;
        }
        if (trackChanged)
            _sourceFollowDismissed = false;
        if (sourceChanged) UpdatePlaybackModePolling();
        if (PanelLyricTimingTarget.FromSnapshot(previous) != PanelLyricTimingTarget.FromSnapshot(snapshot))
            LyricTimingTargetChanged?.Invoke();
        TitleText.Text = ResolvePanelTrackTitle();
        ArtistText.Text = ResolvePanelTrackSubtitle();
        ArtistText.Visibility = string.IsNullOrWhiteSpace(ArtistText.Text) ? Visibility.Collapsed : Visibility.Visible;
        ApplyLyricsSourceLine(snapshot);
        ArtworkImage.Source = snapshot.Artwork;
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
        ApplyFavoriteState(_qqMusicFavorite.CurrentState);
        if (_currentVolume is null && IsVisible)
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
            ApplyFullPanelSettings(animate: true);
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

    private void OnPanelSessionsChanged(IReadOnlyList<MediaSessionOption> options) =>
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
            TitleText.Text = ResolvePanelTrackTitle();
            ArtistText.Text = ResolvePanelTrackSubtitle();
            ArtistText.Visibility = string.IsNullOrWhiteSpace(ArtistText.Text) ? Visibility.Collapsed : Visibility.Visible;
            ApplyLyricsSourceLine(_snapshot);
            UpdatePanelPreferenceButtons();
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
                FavoriteButton.ToolTip = BuildFavoriteTooltip(favorite);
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

    private void UpdatePlaybackModeLabelAndGlyph(MediaRepeatMode mode)
    {
        var label = Translations.Get(PlaybackModeTextKey(mode));
        var hint = mode == MediaRepeatMode.Radar ? "Panel.Repeat.RadarToOne" : "Panel.Repeat.ClickToChange";
        RepeatButton.ToolTip = _snapshot.CanChangeRepeat ? Translations.Format(hint, label) : label;
        RepeatIcon.Glyph = mode switch
        {
            MediaRepeatMode.Shuffle => HiFiTransportGlyph.Shuffle,
            MediaRepeatMode.ShuffleAll => HiFiTransportGlyph.ShuffleAll,
            MediaRepeatMode.ShuffleOne => HiFiTransportGlyph.ShuffleOne,
            MediaRepeatMode.Radar => HiFiTransportGlyph.Radar,
            MediaRepeatMode.Off => HiFiTransportGlyph.Sequential,
            MediaRepeatMode.Once => HiFiTransportGlyph.Once,
            _ => HiFiTransportGlyph.Repeat
        };
    }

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
                new DoubleAnimation(0.55, TimeSpan.FromMilliseconds(250))
                {
                    EasingFunction = new PowerEase { Power = 3, EasingMode = EasingMode.EaseOut }
                });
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
        bool refreshAudio = settings.AudioControlsVisible && !_audioControlsVisible && IsVisible;
        _audioControlsVisible = settings.AudioControlsVisible;
        _sectionMediaInfoVisible = settings.MediaInfoVisible;
        var motion = ResolvePanelMotion();
        bool transition = animate && IsVisible && motion.UseTransitions;
        if (!settings.AudioControlsVisible) AudioFlyoutPopup.IsOpen = false;

        SetSectionVisibility(MediaInfoSection, settings.MediaInfoVisible && !PanelPreferences.HideArtwork);
        SetSectionVisibility(MediaControlsSection, settings.MediaControlsVisible);
        SetSectionVisibility(TransportButtons, settings.MediaControlsVisible);
        SetSectionVisibility(AudioControlsSection, settings.AudioControlsVisible);
        RefreshHeroDeckLayout();
        if (refreshAudio) _ = RefreshAudioAsync();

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
        if (_toggleLatched && DateTimeOffset.UtcNow - _lastToggleSentUtc >= PanelToggleLatchTimeout)
        {
            _toggleLatched = false;
            ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected);
        }
        if (IsVisible)
            _qqMusicFavorite.RefreshClientFavorite();
        RefreshTaskbarAnchor();
        ConfigureProgressTimer();
        if (MediaControlsSection.Visibility == Visibility.Visible)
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
            ShowAudioFeedback("Panel.Feedback.SeekUnconfirmed", error: true);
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

    private bool IsCurrentControlSource => !_isClosing && _snapshot.IsConnected &&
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
    private DateTimeOffset _lastToggleSentUtc = DateTimeOffset.MinValue;
    private bool _toggleLatched;
    private bool _latchedPlaying;
    private bool? _pendingApplePlayback;
    // An in-flight AIMP click can determine the next intent, but cannot replace the native icon or lyric clock.
    private readonly MediaPlaybackExpectation _aimpPlaybackIntent = new();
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
        var aimp = _snapshot.IsAimpRemoteReadback;
        var now = DateTimeOffset.UtcNow;
        var request = ++_playbackRequest;
        if (aimp && _aimpPlaybackIntent.HasExpired(now)) _aimpPlaybackIntent.Clear();
        var requested = aimp ? _aimpPlaybackIntent.PendingPlaying
            : apple ? _pendingApplePlayback : _toggleLatched ? _latchedPlaying : (bool?)null;
        var target = !(requested ?? _snapshot.IsPlaying);
        if (aimp)
        {
            _aimpPlaybackIntent.Arm(_snapshot, target, now);
        }
        else if (apple)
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
        _lastToggleSentUtc = DateTimeOffset.UtcNow;
        var sent = _mediaSessionService.SetPlaybackAsync(target);
        if (!apple && !aimp) LatchPanelLyricPlayback(target);
        SyncStandbyVisualState();
        SyncPanelGlowColor();
        UpdatePanelGlowFlow();
        bool accepted = await sent;
        if (_isClosing || request != _playbackRequest || _snapshot.SourceId != source ||
            _snapshot.IsAimpRemoteReadback != aimp) return;
        if (aimp)
        {
            if (accepted)
            {
                _aimpPlaybackIntent.MarkAimpDispatchAccepted();
            }
            else
            {
                _aimpPlaybackIntent.Clear();
                ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected);
            }
            return;
        }
        _pendingApplePlayback = null;
        if (apple || !accepted)
        {
            _toggleLatched = false;
            ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected);
        }
    }

    private async void PlayButton_Click(object sender, RoutedEventArgs e) => await TogglePlaybackOptimisticallyAsync();
    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsCurrentControlSource && _snapshot.CanSkipNext) await _mediaSessionService.SkipNextAsync();
    }
    private async void RepeatButton_Click(object sender, RoutedEventArgs e)
    {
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
    private bool _isVolumeMouseAdjusting;

    private void VolumeSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        _isVolumeMouseAdjusting = true;

    private async void VolumeSlider_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isVolumeMouseAdjusting)
            return;
        _isVolumeMouseAdjusting = false;
        if (!_isClosing && Mouse.LeftButton == MouseButtonState.Released)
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
        if (_isVolumeMouseAdjusting)
            return;
        _ = QueueVolumeApplyAsync(value, VolumeWheelApplyDelay);
    }

    private async void VolumeSlider_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isVolumeMouseAdjusting || _currentVolume is null)
            return;
        _isVolumeMouseAdjusting = false;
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
            VolumeSlider.IsEnabled = _currentVolume is not null;
            VolumeUnavailableText.ToolTip = null;
            MuteIconButton.IsEnabled = _currentVolume is not null;
            VolumeAvailableControls.Visibility = _currentVolume is not null ? Visibility.Visible : Visibility.Collapsed;
            VolumeUnavailableText.Visibility = _currentVolume is not null ? Visibility.Collapsed : Visibility.Visible;
            VolumeSlider.Value = _currentVolume?.VolumePercent ?? 0;
            VolumeText.Text = _currentVolume is null ? Translations.Get("Panel.Volume.Unavailable") : $"{_currentVolume.VolumePercent}%";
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

    private void AudioPopoverButton_Click(object sender, RoutedEventArgs e)
    {
        if (AudioFlyoutPopup is null) return;
        AudioFlyoutPopup.PopupAnimation = ResolvePanelMotion().UseTransitions
            ? System.Windows.Controls.Primitives.PopupAnimation.Fade : System.Windows.Controls.Primitives.PopupAnimation.None;
        AudioFlyoutPopup.IsOpen = !AudioFlyoutPopup.IsOpen;
        if (AudioFlyoutPopup.IsOpen)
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
    private async void MuteIconButton_Click(object sender, RoutedEventArgs e) => await ToggleMuteAsync();

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (_isClosing || _isResizing || _isSpringResetting || KeepsPanelOpen || _quickLaunchMenuOpen)
            return;

        DeactivatingForClose?.Invoke(this, EventArgs.Empty);
        RequestClose();
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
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
        StopCloseFallbackTimer();
        DisposeSolidColorThemeHooks();
        _displayMonitorService.MonitorsChanged -= PanelMonitorsChanged;
        if (DeviceCombo is not null)
        {
            DeviceCombo.IsDropDownOpen = false;
            DeviceCombo.ItemsSource = null;
        }
        if (AudioFlyoutPopup is not null)
        {
            AudioFlyoutPopup.IsOpen = false;
            AudioFlyoutPopup.PlacementTarget = null;
            AudioFlyoutPopup.Child = null;
        }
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
        if (ColorFieldDitherGrain is not null) ColorFieldDitherGrain.Fill = null;
        MelodyStage?.ReleaseResources();
        StandbySleeveVisual?.ReleaseResources();
        KineticLyricStage?.ReleaseResources();
        _mediaSessionService.SnapshotChanged -= OnSnapshotChanged;
        _mediaSessionService.SessionsChanged -= OnPanelSessionsChanged;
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
            UpdateMusicLightSubscription();
        });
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
        FavoriteButton.IsEnabled = state.CanToggle || OpensFavoriteSetup(state.Phase, _snapshot.SourceId);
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

        FavoriteButton.ToolTip = BuildFavoriteTooltip(state);
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private QQMusicFavoriteState? _lastFavoriteState;
    private (QQMusicFavoriteState State, bool IsConnected, string? SourceId, Color HeartActive, Color DockInk)? _appliedFavoriteVisual;

    /// <summary>
    /// 红心提示语：Ready 相位带出识别到的曲目（写操作前给用户过目"这颗心点到哪了"），其余相位各自说明
    /// 该做什么。语言切换后由 OnLanguageChanged 重算——提示语是代码拼的，绑定不会自己刷新它。
    /// The heart tooltip: the Ready phase carries the resolved track (so the user sees where the heart is about to land before a
    /// write), and every other phase says what to do next. A language change recomposes it in OnLanguageChanged — the tooltip is
    /// built in code and no binding refreshes it.
    /// </summary>
    private string BuildFavoriteTooltip(QQMusicFavoriteState state) => state.Phase switch
    {
        _ when state.AwaitingClientConfirmation => Translations.Get("Panel.FullPanel.Favorite.QQConfirmation"),
        _ when state.PendingLiked.HasValue => Translations.Get("Panel.FullPanel.Favorite.QQSyncing"),
        QQMusicFavoritePhase.Ready when state.WriteUnconfirmed => Translations.Get("Panel.FullPanel.Favorite.QQWriteUnconfirmed"),
        QQMusicFavoritePhase.ClientUnavailable when KugouClientControls.IsSource(_snapshot.SourceId) =>
            Translations.Get("Panel.FullPanel.Favorite.KugouClientUnavailable"),
        QQMusicFavoritePhase.ClientUnavailable when NetEaseTransport.IsSource(_snapshot.SourceId) =>
            Translations.Get("Panel.FullPanel.Favorite.NetEaseClientUnavailable"),
        QQMusicFavoritePhase.ClientUnavailable => Translations.Format("Panel.FullPanel.Favorite.ClientUnavailable", state.ClientName),
        QQMusicFavoritePhase.SpotifySetup => Translations.Get("Panel.FullPanel.Favorite.SpotifySetup"),
        QQMusicFavoritePhase.Resolving when state.ClientName.Length > 0 =>
            Translations.Format("Panel.FullPanel.Favorite.ClientResolving", state.ClientName),
        QQMusicFavoritePhase.Ready when state.ClientName.Length > 0 =>
            $"{state.ClientName} · {Translations.Get(state.Liked == true ? "Panel.FullPanel.Favorite.Unlike" : "Panel.FullPanel.Favorite.Like")} · {state.MatchedTitle}",
        QQMusicFavoritePhase.Ready when !string.IsNullOrEmpty(state.MatchedTitle) => string.Format(
            CultureInfo.CurrentCulture,
            "{0} · {1}",
            Translations.Get(state.Liked == true ? "Panel.FullPanel.Favorite.Unlike" : "Panel.FullPanel.Favorite.Like"),
            Translations.Format("Panel.FullPanel.Favorite.Matched", $"{state.MatchedTitle} — {state.MatchedArtist}")),
        QQMusicFavoritePhase.Ready => Translations.Get(state.Liked == true ? "Panel.FullPanel.Favorite.Unlike" : "Panel.FullPanel.Favorite.Like"),
        QQMusicFavoritePhase.Resolving => Translations.Get("Panel.FullPanel.Favorite.Resolving"),
        QQMusicFavoritePhase.NoMatch when NetEaseTransport.IsSource(_snapshot.SourceId) =>
            Translations.Get("Panel.FullPanel.Favorite.NetEaseNoMatch"),
        QQMusicFavoritePhase.NoMatch => Translations.Get("Panel.FullPanel.Favorite.NoMatch"),
        QQMusicFavoritePhase.LoginExpired when NetEaseTransport.IsSource(_snapshot.SourceId) =>
            Translations.Get("Panel.FullPanel.Favorite.NetEaseLoginExpired"),
        QQMusicFavoritePhase.LoginExpired => Translations.Get("Panel.FullPanel.Favorite.LoginExpired"),
        QQMusicFavoritePhase.Unconfigured => Translations.Get("Panel.FullPanel.Favorite.Unconfigured"),
        QQMusicFavoritePhase.Error => Translations.Get("Panel.FullPanel.Favorite.Error"),
        _ => Translations.Get("Panel.FullPanel.Favorite.Unconfigured")
    };

    private static bool OpensFavoriteSetup(QQMusicFavoritePhase phase, string? sourceId = null) =>
        phase is QQMusicFavoritePhase.Unconfigured
            or QQMusicFavoritePhase.LoginExpired
            or QQMusicFavoritePhase.SpotifySetup
        || (phase == QQMusicFavoritePhase.ClientUnavailable && NetEaseTransport.IsSource(sourceId));

    private async void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_lastFavoriteState is { } displayed)
            {
                if (OpensFavoriteSetup(displayed.Phase, _snapshot.SourceId))
                {
                    Application.Current.Windows.OfType<MainWindow>().FirstOrDefault()?.OpenFavoriteSetupSettings();
                    return;
                }

                await _qqMusicFavorite.ToggleLikeAsync(displayed);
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

    private void RefreshConnectionPanelUi(bool refreshDiagnostics)
    {
        if (_isClosing || ConnectionGuideOverlay is null || SourceFollowStrip is null)
            return;

        if (refreshDiagnostics)
            _cachedDiagnostics = _mediaSessionService.GetUnconnectedPlayerDiagnostics(OnSessionTitlesReady);

        var selectableSessions = _mediaSessionService.GetSelectableSessionsSnapshot(
            discoverWebPlayers: IsVisible && refreshDiagnostics,
            titlesReady: OnSessionTitlesReady);
        var hasManualSelection = _mediaSessionService.HasManualSelection;
        var resolution = ConnectionPanelStatePolicy.Resolve(
            _snapshot,
            _cachedDiagnostics,
            selectableSessions,
            hasManualSelection,
            _focusedPlayerId,
            _forceGuideOpen);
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
        ConnectionChipsPanel.Children.Clear();
        _connectionOverlayChildrenVersion++;
        ConnectionChipsPanel.Visibility = Visibility.Collapsed;
        ConnectionPrimaryActionButton.Visibility = Visibility.Collapsed;
        ConnectionCopyFlagsButton.Visibility = Visibility.Collapsed;
        ConnectionShowStepsButton.Visibility = Visibility.Collapsed;

        var hasQuickLaunch = QuickOpenMenuPolicy.Select(SettingsManager.Current.QuickLaunch).Count > 0;
        ConnectionOpenMusicAppButton.Visibility = hasQuickLaunch ? Visibility.Visible : Visibility.Collapsed;
        ConnectionBackToPlayerButton.Visibility = _forceGuideOpen && ConnectionPanelStatePolicy.HasTitledTrack(_snapshot)
            ? Visibility.Visible
            : Visibility.Collapsed;

        var diagnostic = resolution.Diagnostic;
        switch (resolution.State)
        {
            case ConnectionPanelState.RunningWithoutSmtc when diagnostic is not null:
                ConnectionHeadlineText.Text = Translations.Format("Panel.Connect.RunningHeadline", diagnostic.DisplayName);
                if (_expandedRunningSteps)
                {
                    ConnectionBodyText.Text = Translations.Get(diagnostic.GuideKey);
                    ConnectionPrimaryActionButton.Content = Translations.Get("Panel.Connect.ReconnectNow");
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
                ConnectionBodyText.Text = Translations.Get(diagnostic.GuideKey);
                ConnectionPrimaryActionButton.Content = Translations.Get("Panel.Connect.ReconnectNow");
                ConnectionPrimaryActionButton.Visibility = Visibility.Visible;
                break;

            case ConnectionPanelState.FilteredByAllowList when diagnostic is not null:
                ConnectionHeadlineText.Text = Translations.Format("Panel.Connect.FilteredHeadline", diagnostic.DisplayName);
                ConnectionBodyText.Text = Translations.Get("Media.Diagnostic.Guide.FilteredByAllowList");
                ConnectionPrimaryActionButton.Content = Translations.Format("Panel.Connect.AllowSingleSource", diagnostic.DisplayName);
                ConnectionPrimaryActionButton.Visibility = Visibility.Visible;
                break;

            case ConnectionPanelState.DesktopPausedBrowserPlaying:
                ConnectionHeadlineText.Text = Translations.Get("Panel.Connect.ChooseSourceHeadline");
                ConnectionBodyText.Text = Translations.Get("Panel.Connect.BrowserPlayingHint");
                foreach (var session in ConnectionPanelStatePolicy.OrderSelectableSessions(selectableSessions).Take(5))
                {
                    var captured = session;
                    var chip = new System.Windows.Controls.Button
                    {
                        Content = ConnectionPanelStatePolicy.FormatSessionChipLabel(captured),
                        Margin = new Thickness(0, 0, 6, 6),
                        Style = (Style)FindResource("HiFiConnectChipButton"),
                        Tag = captured.IsSelected ? "Active" : null
                    };
                    chip.Click += (_, _) => SelectFollowSession(captured.Key);
                    ConnectionChipsPanel.Children.Add(chip);
                }
                ConnectionChipsPanel.Visibility = Visibility.Visible;
                if (hasManualSelection)
                {
                    ConnectionPrimaryActionButton.Content = Translations.Get("Panel.Connect.RestoreAutoFollow");
                    ConnectionPrimaryActionButton.Visibility = Visibility.Visible;
                }
                break;

            default:
                RenderManualPlayerPicker();
                break;
        }

        if (!string.IsNullOrWhiteSpace(_connectionStatusMessage))
        {
            ConnectionStatusText.Text = _connectionStatusMessage;
            ConnectionStatusText.Visibility = Visibility.Visible;
        }
        else
        {
            ConnectionStatusText.Text = string.Empty;
            ConnectionStatusText.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderManualPlayerPicker()
    {
        ConnectionHeadlineText.Text = Translations.Get("Panel.Connect.NoPlayerHeadline");
        var selected = ConnectionPanelStatePolicy.FindManualGuide(_selectedManualGuideId);
        ConnectionBodyText.Text = selected is null
            ? Translations.Get("Panel.Connect.NoPlayerHint")
            : Translations.Get(selected.GuideKey);

        foreach (var option in ConnectionPanelStatePolicy.ManualGuideOptions)
        {
            var captured = option;
            var label = captured.DisplayNameKey is null
                ? captured.BrandName
                : Translations.Get(captured.DisplayNameKey);
            var chip = new System.Windows.Controls.Button
            {
                Content = label,
                Margin = new Thickness(0, 0, 6, 5),
                Style = (Style)FindResource("HiFiConnectChipButton"),
                Tag = string.Equals(selected?.Id, captured.Id, StringComparison.OrdinalIgnoreCase) ? "Active" : null
            };
            chip.Click += (_, _) =>
            {
                _selectedManualGuideId = captured.Id;
                _connectionStatusMessage = null;
                RefreshConnectionPanelUi(refreshDiagnostics: false);
            };
            ConnectionChipsPanel.Children.Add(chip);
        }

        ConnectionChipsPanel.Visibility = Visibility.Visible;
        if (selected is not null)
        {
            ConnectionPrimaryActionButton.Content = Translations.Get("Panel.Connect.ReconnectNow");
            ConnectionPrimaryActionButton.Visibility = Visibility.Visible;
            if (selected.ShowCopyWebFlagsButton)
                ConnectionCopyFlagsButton.Visibility = Visibility.Visible;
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
        if (FirstRunGuideBanner is not null)
        {
            if (wideTwoColumn)
            {
                FirstRunGuideBanner.Margin = new Thickness(leftInset + 24, 14, 48, 56);
                FirstRunGuideBanner.Padding = new Thickness(0);
                FirstRunGuideBanner.BorderThickness = new Thickness(0);
            }
            else if (HeroDeck.Height < 130)
            {
                FirstRunGuideBanner.Margin = new Thickness(14, 6, 48, 6);
                FirstRunGuideBanner.Padding = new Thickness(10, 6, 10, 6);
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
            ConnectionGuideScroll.Padding = new Thickness(24, 16, 48, 14);
    }

    private static readonly SolidColorBrush LightOverlayRimBrush = CreateFrozenBrush(Color.FromArgb(0x28, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkOverlayRimBrush = CreateFrozenBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightDismissSelectedBgBrush = CreateFrozenBrush(Color.FromArgb(0x16, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkDismissSelectedBgBrush = CreateFrozenBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));

    private static readonly SolidColorBrush LightOnboardingActiveBg = CreateFrozenBrush(Color.FromArgb(0x28, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkOnboardingActiveBg = CreateFrozenBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LightOnboardingActiveBorder = CreateFrozenBrush(Color.FromArgb(0x56, 0x14, 0x18, 0x20));
    private static readonly SolidColorBrush DarkOnboardingActiveBorder = CreateFrozenBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF));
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
            _firstRunSelectedWebFollow,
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
            ApplyConnectionButtonContrast(ConnectionCopyFlagsButton, isPrimary: false, isActive: false, light, stageStrongInk, stageSoftInk);
            ApplyConnectionButtonContrast(ConnectionShowStepsButton, isPrimary: false, isActive: false, light, stageStrongInk, stageSoftInk);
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

            bool dismissEmphasized = _onboardingBannerMode == PanelOnboardingBannerMode.PostUpdate || _firstRunSelectedWebFollow.HasValue;
            FirstRunGuideDismissButton.Foreground = dismissEmphasized ? stageStrongInk : stageSoftInk;
            FirstRunGuideDismissButton.Background = _firstRunSelectedWebFollow.HasValue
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
                        isActive: string.Equals(stateTag, "Active", StringComparison.Ordinal),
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
        bool isActive,
        bool isRecommended,
        bool lightSurface,
        Brush strongInk,
        Brush softInk)
    {
        if (isActive)
        {
            button.Background = lightSurface ? LightOnboardingActiveBg : DarkOnboardingActiveBg;
            button.BorderBrush = lightSurface ? LightOnboardingActiveBorder : DarkOnboardingActiveBorder;
            button.Foreground = strongInk;
            button.FontWeight = FontWeights.SemiBold;
            return;
        }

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

    private void SelectFollowSession(string sessionKey)
    {
        if (_isClosing || string.IsNullOrWhiteSpace(sessionKey))
            return;

        _mediaSessionService.SelectSession(sessionKey);
        _forceGuideOpen = false;
        _focusedPlayerId = null;
        _sourceFollowDismissed = false;
        _connectionStatusMessage = null;
        RefreshConnectionPanelUi(refreshDiagnostics: false);
    }

    private void RestoreAutoFollow()
    {
        if (_isClosing)
            return;

        _mediaSessionService.ClearManualSelection();
        _sourceFollowDismissed = false;
        _connectionStatusMessage = null;
        RefreshConnectionPanelUi(refreshDiagnostics: false);
    }

    private async void ConnectionPrimaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosing || _activeConnectionResolution is not { } resolution)
            return;

        if (resolution.State == ConnectionPanelState.FilteredByAllowList &&
            resolution.Diagnostic is { } filtered &&
            !string.IsNullOrWhiteSpace(filtered.SourceId))
        {
            _awaitingReconnectCollapse = true;
            _connectionStatusMessage = Translations.Format("Panel.Connect.Status.SourceAllowed", filtered.DisplayName);
            RefreshConnectionPanelUi(refreshDiagnostics: false);
            await _mediaSessionService.AllowSourceAndRefreshAsync(filtered.SourceId);
            if (!_isClosing)
                RefreshConnectionPanelUi(refreshDiagnostics: true);
            return;
        }

        if (resolution.State == ConnectionPanelState.DesktopPausedBrowserPlaying && _mediaSessionService.HasManualSelection)
        {
            RestoreAutoFollow();
            return;
        }

        _awaitingReconnectCollapse = true;
        _connectionStatusMessage = Translations.Get("Panel.Connect.Status.Reconnecting");
        RefreshConnectionPanelUi(refreshDiagnostics: false);
        await _mediaSessionService.ReconnectAsync();
        if (_isClosing)
            return;

        if (!ConnectionPanelStatePolicy.HasTitledTrack(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected))
        {
            _awaitingReconnectCollapse = false;
            _connectionStatusMessage = Translations.Get("Panel.Connect.Status.StillWaiting");
            RefreshConnectionPanelUi(refreshDiagnostics: true);
        }
    }

    private void ConnectionCopyFlagsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ConnectionPanelStatePolicy.ChromeMediaKeysFlagUrl);
            _connectionStatusMessage = Translations.Get("Panel.Connect.CopiedFlagsUrl");
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("ConnectionGuide", $"复制地址失败 / clipboard copy failed: {ex.Message}");
            _connectionStatusMessage = ConnectionPanelStatePolicy.ChromeMediaKeysFlagUrl;
        }

        RefreshConnectionPanelUi(refreshDiagnostics: false);
    }

    private void ConnectionShowStepsButton_Click(object sender, RoutedEventArgs e)
    {
        _expandedRunningSteps = true;
        _connectionStatusMessage = null;
        RefreshConnectionPanelUi(refreshDiagnostics: false);
    }

    private void ConnectionOpenMusicAppButton_Click(object sender, RoutedEventArgs e)
    {
        var entries = QuickOpenMenuPolicy.Select(SettingsManager.Current.QuickLaunch);
        if (entries.Count == 0)
            return;

        if (entries.Count == 1)
        {
            QuickLaunchRequested?.Invoke(entries[0]);
            return;
        }

        var menu = new ContextMenu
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
        menu.Closed += (_, _) => _quickLaunchMenuOpen = false;
        menu.IsOpen = true;
    }

    private void ConnectionBackToPlayerButton_Click(object sender, RoutedEventArgs e)
    {
        _forceGuideOpen = false;
        _focusedPlayerId = null;
        _selectedManualGuideId = null;
        _expandedRunningSteps = false;
        _connectionStatusMessage = null;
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

    private void FirstRunGuideBanner_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_onboardingBannerMode != PanelOnboardingBannerMode.None)
            LayoutConnectionOverlays();
    }

    private void FirstRunGuideDismissButton_Click(object sender, RoutedEventArgs e)
    {
        MarkCurrentVersionSeen(_onboardingBannerVersion ?? _updateService?.CurrentVersion);
        _onboardingBannerMode = PanelOnboardingBannerMode.None;
        _onboardingFeedbackMessage = null;
        ApplyOnboardingBannerState();
        LayoutConnectionOverlays();
    }

    private void SyncOnboardingStageOcclusion()
    {
        bool bannerVisible = _onboardingBannerMode != PanelOnboardingBannerMode.None;
        bool guideVisible = !bannerVisible && ConnectionGuideOverlay is { Visibility: Visibility.Visible };
        bool stageOccluded = bannerVisible || guideVisible;
        bool compactBannerOccludesDock = bannerVisible && HeroDeck is { Height: < 130 };
        bool dockOccluded = guideVisible || compactBannerOccludesDock;

        if (ReadingArea is not null)
        {
            ReadingArea.Opacity = stageOccluded ? 0 : 1;
            ReadingArea.IsHitTestVisible = !stageOccluded;
        }
        if (PanoramicCaption is not null)
            PanoramicCaption.Opacity = stageOccluded ? 0 : 1;
        if (TimelineRow is not null)
        {
            TimelineRow.Opacity = dockOccluded ? 0 : 1;
            TimelineRow.IsHitTestVisible = !dockOccluded;
        }
        if (CantileverDockHost is not null)
        {
            CantileverDockHost.Opacity = compactBannerOccludesDock ? 0 : 1;
            CantileverDockHost.IsHitTestVisible = !compactBannerOccludesDock;
        }
        if (ConnectionGuideOverlay is not null)
        {
            ConnectionGuideOverlay.Opacity = bannerVisible ? 0 : 1;
            ConnectionGuideOverlay.IsHitTestVisible = !bannerVisible;
        }
        if (SourceFollowStrip is not null)
        {
            SourceFollowStrip.Opacity = bannerVisible ? 0 : 1;
            SourceFollowStrip.IsHitTestVisible = !bannerVisible;
        }

        // PrevLyricHost 不透明度严格归歌词与旋律舞台所有，绝不在此越权复位，彻底根治间奏波纹压字；
        // 同时统一通知旋律样式按钮按覆盖层状态显隐，根治与顶部浮层重合。
        UpdateMelodyHoverHintVisibility(animate: false);
    }

    private void ApplyOnboardingBannerState()
    {
        if (FirstRunGuideBanner is null)
            return;

        if (_onboardingBannerMode == PanelOnboardingBannerMode.None)
        {
            FirstRunGuideBanner.Visibility = Visibility.Collapsed;
            FirstRunGuideActionsPanel?.Children.Clear();
            if (FirstRunGuideActionsPanel is not null)
                FirstRunGuideActionsPanel.Visibility = Visibility.Collapsed;
            SyncOnboardingStageOcclusion();
            return;
        }

        FirstRunGuideBanner.Visibility = Visibility.Visible;
        FirstRunGuideActionsPanel?.Children.Clear();
        _connectionOverlayChildrenVersion++;
        FirstRunGuideDismissButton.Style = TryFindResource("HiFiOnboardingDismissButton") as Style;

        if (_onboardingBannerMode == PanelOnboardingBannerMode.FirstRun)
        {
            if (FirstRunGuideEyebrowText is not null)
                FirstRunGuideEyebrowText.Text = Translations.Get("Onboarding.FirstRun.CardTitle");
            FirstRunGuideTitleText.Text = Translations.Get("Onboarding.FirstRun.ListeningTitle");
            FirstRunGuideBodyText.Text = string.IsNullOrWhiteSpace(_onboardingFeedbackMessage)
                ? Translations.Get("Onboarding.FirstRun.QuietTip")
                : _onboardingFeedbackMessage;
            FirstRunGuideDismissButton.Content = Translations.Get(
                _firstRunSelectedWebFollow.HasValue
                    ? "Onboarding.FirstRun.GotIt"
                    : "Onboarding.FirstRun.OptionSkip");

            if (FirstRunGuideActionsPanel is not null)
            {
                FirstRunGuideActionsPanel.Visibility = Visibility.Visible;
                var desktopLabel = Translations.Get("Onboarding.FirstRun.OptionDesktop");
                var webLabel = Translations.Get("Onboarding.FirstRun.OptionWeb");
                var desktopButton = CreateOnboardingActionButton(
                    desktopLabel,
                    stateTag: _firstRunSelectedWebFollow == false ? "Active" : (!_firstRunSelectedWebFollow.HasValue ? "Recommended" : null),
                    () => ApplyFirstRunListeningChoice(enableBrowserAutoFollow: false));
                var webButton = CreateOnboardingActionButton(
                    webLabel,
                    stateTag: _firstRunSelectedWebFollow == true ? "Active" : null,
                    () => ApplyFirstRunListeningChoice(enableBrowserAutoFollow: true));
                FirstRunGuideActionsPanel.Children.Add(desktopButton);
                FirstRunGuideActionsPanel.Children.Add(webButton);
            }
        }
        else if (_onboardingBannerMode == PanelOnboardingBannerMode.PostUpdate)
        {
            var displayVersion = UpdateVersionPolicy.FormatDisplay(_onboardingBannerVersion);
            if (string.IsNullOrWhiteSpace(displayVersion))
                displayVersion = string.IsNullOrWhiteSpace(_onboardingBannerVersion) ? "Melos" : _onboardingBannerVersion;

            if (FirstRunGuideEyebrowText is not null)
                FirstRunGuideEyebrowText.Text = Translations.Format("Onboarding.PostUpdate.Title", displayVersion);
            FirstRunGuideTitleText.Text = Translations.Get("Onboarding.PostUpdate.Headline");
            FirstRunGuideBodyText.Text = string.IsNullOrWhiteSpace(_onboardingFeedbackMessage)
                ? Translations.Get("Onboarding.PostUpdate.Body")
                : _onboardingFeedbackMessage;
            FirstRunGuideDismissButton.Content = Translations.Get("Onboarding.FirstRun.GotIt");

            if (FirstRunGuideActionsPanel is not null)
            {
                FirstRunGuideActionsPanel.Visibility = Visibility.Visible;
                bool albumCapsuleOn = SettingsManager.Current.TaskbarExperience.CapsuleBackgroundMode == CapsuleBackgroundMode.AlbumColor;
                bool browserFollowOn = SettingsManager.Current.SmtcSourceFilter.AutoFollowBrowserMedia;

                var capsuleLabel = Translations.Get(albumCapsuleOn
                    ? "Onboarding.PostUpdate.AlbumCapsuleActive"
                    : "Onboarding.PostUpdate.TryAlbumCapsule");
                var browserLabel = Translations.Get(browserFollowOn
                    ? "Onboarding.PostUpdate.BrowserFollowActive"
                    : "Onboarding.PostUpdate.EnableBrowserFollow");

                var capsuleButton = CreateOnboardingActionButton(
                    capsuleLabel,
                    stateTag: albumCapsuleOn ? "Active" : null,
                    TogglePostUpdateAlbumCapsule);
                var browserButton = CreateOnboardingActionButton(
                    browserLabel,
                    stateTag: browserFollowOn ? "Active" : null,
                    TogglePostUpdateBrowserFollow);
                FirstRunGuideActionsPanel.Children.Add(capsuleButton);
                FirstRunGuideActionsPanel.Children.Add(browserButton);
            }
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

    private void ApplyFirstRunListeningChoice(bool enableBrowserAutoFollow)
    {
        _firstRunSelectedWebFollow = enableBrowserAutoFollow;
        var current = SettingsManager.Current.SmtcSourceFilter.Normalize();
        if (current.AutoFollowBrowserMedia != enableBrowserAutoFollow)
            SettingsManager.SetSmtcSourceFilterSettings((current with { AutoFollowBrowserMedia = enableBrowserAutoFollow }).Normalize());

        if (enableBrowserAutoFollow)
            _mediaSessionService.ClearManualSelection();
        _mediaSessionService.RefreshNow();

        MarkCurrentVersionSeen(_onboardingBannerVersion ?? _updateService?.CurrentVersion);
        _onboardingFeedbackMessage = Translations.Get(enableBrowserAutoFollow
            ? "Onboarding.FirstRun.AppliedWeb"
            : "Onboarding.FirstRun.AppliedDesktop");
        ApplyOnboardingBannerState();
        LayoutConnectionOverlays();
        SyncConnectionOverlayTheme();
        SyncOnboardingStageOcclusion();
    }

    private void TogglePostUpdateAlbumCapsule()
    {
        var current = SettingsManager.Current.TaskbarExperience.Normalize();
        var nextMode = current.CapsuleBackgroundMode == CapsuleBackgroundMode.AlbumColor
            ? CapsuleBackgroundMode.Transparent
            : CapsuleBackgroundMode.AlbumColor;
        SettingsManager.SetTaskbarExperienceSettings((current with { CapsuleBackgroundMode = nextMode }).Normalize());
        MarkCurrentVersionSeen(_onboardingBannerVersion ?? _updateService?.CurrentVersion);
        _onboardingFeedbackMessage = Translations.Get(nextMode == CapsuleBackgroundMode.AlbumColor
            ? "Onboarding.PostUpdate.AlbumCapsuleFeedbackOn"
            : "Onboarding.PostUpdate.AlbumCapsuleFeedbackOff");
        ApplyOnboardingBannerState();
        LayoutConnectionOverlays();
        SyncConnectionOverlayTheme();
        SyncOnboardingStageOcclusion();
    }

    private void TogglePostUpdateBrowserFollow()
    {
        var current = SettingsManager.Current.SmtcSourceFilter.Normalize();
        bool next = !current.AutoFollowBrowserMedia;
        SettingsManager.SetSmtcSourceFilterSettings((current with { AutoFollowBrowserMedia = next }).Normalize());
        if (next)
            _mediaSessionService.ClearManualSelection();
        _mediaSessionService.RefreshNow();
        MarkCurrentVersionSeen(_onboardingBannerVersion ?? _updateService?.CurrentVersion);
        _onboardingFeedbackMessage = Translations.Get(next
            ? "Onboarding.PostUpdate.BrowserFollowFeedbackOn"
            : "Onboarding.PostUpdate.BrowserFollowFeedbackOff");
        ApplyOnboardingBannerState();
        LayoutConnectionOverlays();
        SyncConnectionOverlayTheme();
        SyncOnboardingStageOcclusion();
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

/// <summary>完整面板顶部轻量引导条模式。 / Top onboarding banner mode inside the full panel.</summary>
public enum PanelOnboardingBannerMode
{
    /// <summary>隐藏，不显示顶部引导条。 / Hidden.</summary>
    None = 0,

    /// <summary>全新下载首次启动：询问常用听歌方式并提供轻量手势提示。 / Brand-new install first run: asks listening habit alongside gesture hints.</summary>
    FirstRun = 1,

    /// <summary>老版本升级后首次打开面板：展示本版亮点与一键体验开关。 / Existing-user upgrade first panel open: shows highlights and live try-it toggles.</summary>
    PostUpdate = 2
}

/// <summary>统一连接面板的 6 态模式。 / Resolved 6-state mode of the unified connection panel.</summary>
public enum ConnectionPanelState
{
    /// <summary>1. 已收到真实非空曲名：正常展示播放器卡片，自动隐藏指引。 / 1. Real non-empty track title received: show player card and auto-hide guide.</summary>
    ConnectedWithTitle = 0,

    /// <summary>2. 仅检测到播放器运行（无活跃音频）：提示播放一首歌。 / 2. Player process detected without active audio: prompt to start playback.</summary>
    RunningWithoutSmtc = 1,

    /// <summary>3. 检测到活跃音频输出或空标题会话，仍无非空曲名：展示对应软件开启步骤 + 立即重连。 / 3. Active audio output or empty-title session without a real track title: show player-specific steps + reconnect.</summary>
    PlayingWithoutSmtc = 2,

    /// <summary>4. 被用户的来源允许列表拦截：提供一键仅放行此来源。 / 4. Blocked by user's source allow-list: offer one-click single-source allow.</summary>
    FilteredByAllowList = 3,

    /// <summary>5. 桌面暂停且网页/另一音源正在播放（或多源可选）：提供一键跟随与恢复自动跟随。 / 5. Desktop paused while browser/another source plays (or multi-source selection): offer one-click switch and restore auto-follow.</summary>
    DesktopPausedBrowserPlaying = 4,

    /// <summary>6. 未识别到任何已知播放器：提供手选软件或网页播放指引。 / 6. No known player detected: offer interactive player and web-playback guide picker.</summary>
    NoPlayerDetected = 5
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
/// <param name="State">解析得到的 6 态之一。/ Resolved 6-state mode.</param>
/// <param name="ShowFullGuideOverlay">是否展示覆盖右侧舞台的完整引导层（false 表示保持正常播放器卡片，仅按需叠加轻量切换条）。/ Whether to display the full guide overlay (false keeps the player card visible with an optional non-destructive switcher strip).</param>
/// <param name="Diagnostic">命中的运行中未连接播放器诊断（如有）。/ Matched running-player diagnostic, if any.</param>
/// <param name="ShowRestoreAutoFollow">是否提供「恢复自动跟随」动作。/ Whether to present the restore auto-follow action.</param>
public sealed record ConnectionPanelResolution(
    ConnectionPanelState State,
    bool ShowFullGuideOverlay,
    UnconnectedPlayerDiagnostic? Diagnostic,
    bool ShowRestoreAutoFollow);

/// <summary>
/// 纯策略：统一连接面板的 6 态判定、手动指引目录与会话芯片格式化。
/// Pure policy for the unified connection panel's 6-state loop, manual guide catalog, and session chip formatting.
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

    /// <summary>
    /// 判断是否应在升级后首次打开完整面板时展示一次「已更新 · 新功能就绪」轻量条。
    /// 仅对非首次安装的升级用户触发（<paramref name="lastSeenVersion"/> 为空表示来自无记录旧版，或低于当前版本）。
    /// Returns whether the one-shot "Updated · What's new" banner should appear on the next panel open
    /// (non-first-run upgrades only: <paramref name="lastSeenVersion"/> is null/blank from an older build or lower than <paramref name="currentVersion"/>).
    /// </summary>
    public static bool ShouldShowPostUpdateBanner(
        bool isFirstRun,
        string? lastSeenVersion,
        string? currentVersion,
        bool alreadyShown)
    {
        if (isFirstRun || alreadyShown)
            return false;

        if (!UpdateVersionPolicy.TryParse(currentVersion, out _))
            return false;

        if (string.IsNullOrWhiteSpace(lastSeenVersion))
            return true;

        return UpdateVersionPolicy.TryCompare(lastSeenVersion, currentVersion, out var comparison) && comparison < 0;
    }

    /// <summary>判断是否应在面板设置入口右上角显示静默更新小红点（仅在发现新版本或已就绪待安装时显示，不弹窗打扰）。 / Returns whether the subtle update red dot should appear (only when Available or Ready; zero popups).</summary>
    public static bool ShouldShowUpdateRedDot(UpdatePhase phase) =>
        phase is UpdatePhase.Available or UpdatePhase.Ready;

    /// <summary>判断当前快照是否已携带真实的非空歌名。 / Returns whether the snapshot carries a real non-empty track title.</summary>
    public static bool HasTitledTrack(MediaSnapshot? snapshot) =>
        snapshot is { IsConnected: true } && !string.IsNullOrWhiteSpace(snapshot.Title);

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
            title = string.Concat(title.AsSpan(0, maxTitleLength - 1), "…");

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
    /// 按当前播放快照、未连接播放器诊断、可选会话列表与用户手动聚焦状态，解析统一连接面板应呈现的 6 态之一。
    /// Resolves which of the 6 unified connection panel states should be presented from the live snapshot, diagnostics, selectable sessions, and focus state.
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

        var targetDiagnostic = !string.IsNullOrWhiteSpace(focusedPlayerId)
            ? diagnostics.FirstOrDefault(item => string.Equals(item.PlayerId, focusedPlayerId, StringComparison.OrdinalIgnoreCase))
            : diagnostics.FirstOrDefault();

        if (targetDiagnostic is not null)
        {
            if (targetDiagnostic.State == PlayerDiagnosticState.FilteredByAllowList || targetDiagnostic.IsFilteredByAllowList)
            {
                return new ConnectionPanelResolution(
                    ConnectionPanelState.FilteredByAllowList,
                    ShowFullGuideOverlay: true,
                    Diagnostic: targetDiagnostic,
                    ShowRestoreAutoFollow: hasManualSelection);
            }

            if (targetDiagnostic.State is PlayerDiagnosticState.PlayingWithoutSmtc or PlayerDiagnosticState.ConnectedEmptyTitle ||
                targetDiagnostic.HasAudioSession)
            {
                return new ConnectionPanelResolution(
                    ConnectionPanelState.PlayingWithoutSmtc,
                    ShowFullGuideOverlay: true,
                    Diagnostic: targetDiagnostic,
                    ShowRestoreAutoFollow: hasManualSelection);
            }
        }

        if (!hasTitle && selectableSessions.Any(IsTakeoverCandidate))
        {
            return new ConnectionPanelResolution(
                ConnectionPanelState.DesktopPausedBrowserPlaying,
                ShowFullGuideOverlay: true,
                Diagnostic: null,
                ShowRestoreAutoFollow: hasManualSelection);
        }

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
