// The media bar docked into the Explorer taskbar, ported from FluentFlyout's TaskbarWindow
// (https://github.com/ManualDinosaur/FluentFlyout, GPL-3.0-or-later).

using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Settings;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Utils;
using AFMediaBar.ViewModels.Windows;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Views.Windows;

/// <summary>
/// 本进程的透明顶层窗口对齐任务栏，媒体栏通过 Canvas 放置并用 SetWindowRgn 裁剪。
/// A local transparent popup spans the taskbar; the media bar is placed on a canvas
/// and clipped with SetWindowRgn so the rest of the taskbar remains visible and click-through.
/// </summary>
public partial class TaskbarWindow : Window
{
    // The hard limit also governs icon probes, dragging and corner eligibility.
    internal const double EdgePaddingDip = 6.0;
    private const double AutoEdgeInsetDip = 12.0;

    private static int ScaleInset(double dip, double dpiScale) =>
        (int)Math.Round(dip * Math.Max(1.0, double.IsFinite(dpiScale) ? dpiScale : 1.0));

    internal static int ResolveEdgePaddingPixels(double dpiScale) => ScaleInset(EdgePaddingDip, dpiScale);

    // BUG-664: only borrow spare space at a physical edge. Calculate clamps this offset
    // for each size, including the animation's larger paint envelope. Never save it.
    internal static int ResolvePlacementOffset(
        TaskbarBarPosition configured, TaskbarBarPosition anchor, int manualPadding,
        TaskbarPrimaryRange slot, int primaryLength, double dpiScale, bool corner)
    {
        if (corner || configured != TaskbarBarPosition.Auto || manualPadding != 0)
            return manualPadding;

        int edge = ResolveEdgePaddingPixels(dpiScale);
        return anchor switch
        {
            TaskbarBarPosition.Start when slot.Start == edge => ScaleInset(AutoEdgeInsetDip, dpiScale) - edge,
            TaskbarBarPosition.End when primaryLength - slot.End == edge => edge - ScaleInset(AutoEdgeInsetDip, dpiScale),
            _ => 0
        };
    }

    /// <summary>
    /// 关闭图标避让时解锁整条任务栏的可用主轴区间（仅保留 6 DIP 边缘呼吸留白）。
    /// Unlocks the full usable taskbar primary span (minus crisp 6-DIP edge padding) when icon avoidance is turned off.
    /// </summary>
    internal static TaskbarPrimaryRange ResolveFullUsableRange(int primaryLength, double dpiScale)
    {
        if (primaryLength <= 0)
            return default;

        var edgePadding = ResolveEdgePaddingPixels(dpiScale);
        var start = Math.Min(edgePadding, primaryLength);
        var end = Math.Max(start, primaryLength - edgePadding);
        return new TaskbarPrimaryRange(start, end);
    }

    // Even the compact vertical layout needs a whole cover. Keep the existing empty-slot
    // handling for visibility, recovery and the tray hint, including drag previews.
    internal static TaskbarPrimaryRange ResolveUsableRange(TaskbarPrimaryRange range, LayoutOrientation orientation, double dpiScale) =>
        orientation == LayoutOrientation.Vertical && range.Length / dpiScale < TaskbarVerticalLayout.MinimumCoverHeightDip
            ? default : range;

    // Cap both axes after rounding. At 175% a 450 px slot can round-trip
    // through WPF as 450.00000000000006 px and otherwise steal a pixel.
    internal static int FitPhysicalPixels(double dip, double scale, int limit) =>
        Math.Min((int)Math.Ceiling(dip * scale), Math.Max(1, limit));

    private static readonly TimeSpan EnvironmentChangeProbeCooldown = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TaskbarMotionProbeCooldown = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan TaskbarMotionSampleInterval = TimeSpan.FromMilliseconds(24);
    private static readonly TimeSpan TaskbarPostRevealVerifyDelay = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan TaskbarHiddenTrimDelay = TimeSpan.FromSeconds(30);
    // Keep the existing 14 ms direct-manipulation budget on ordinary displays.
    // On fast displays a small move shouldn't wait for several frames.
    internal static long DragIntervalTicks(int rate) =>
        Math.Min(Stopwatch.Frequency * 14 / 1000, Stopwatch.Frequency / Math.Clamp(rate, 30, 240));
    private const int DragImmediateStepPixels = 48;

    private readonly ITaskbarDockService _taskBarService;
    private readonly WindowAppearanceService _appearanceService;
    private readonly string _targetMonitorDeviceId;
    private readonly TaskbarOccupiedAreaService _occupiedAreaService;
    private readonly TaskbarLengthConstraintsService _lengthConstraints;
    private readonly MainWindowViewModel _viewModel;
    private readonly MediaSessionService _mediaSessions;
    private readonly QQMusicFavoriteService _favorites;
    private readonly PlaybackButtonPress _favoritePress;
    private readonly ITaskbarWindowHostActions _hostActions;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _spectrumTimer;
    private readonly DispatcherTimer _outputDeviceApplyTimer;
    private readonly DispatcherTimer _quickLaunchApplyTimer;
    private readonly DispatcherTimer _volumeApplyTimer;
    private readonly DispatcherTimer _taskbarMotionSettleTimer;
    private readonly DispatcherTimer _taskbarPostRevealVerifyTimer;
    private readonly DispatcherTimer _taskbarButtonsSettleTimer = new(DispatcherPriority.Input);
    private long _buttonsChangedAt;
    private readonly DispatcherTimer _expansionConfirmTimer = new(DispatcherPriority.Input)
        { Interval = TimeSpan.FromMilliseconds(380) };
    private readonly DispatcherTimer _taskbarHiddenTrimTimer;
    private readonly GlobalInteractionRouter _interactionRouter;
    private readonly AudioInteractionService _audioInteractionService;
    private readonly MediaSourceActivationService _sourceActivationService;
    private readonly SystemMetricsMonitorService _metricsMonitor;
    private TaskbarCompactFlyoutWindow? _compactFlyout;

    internal event EventHandler? CompactFlyoutVisibilityChanged;
    internal bool IsCompactFlyoutVisible => _compactFlyout is { IsVisible: true };
    internal bool HasHiddenCompactFlyout => _compactFlyout is { IsVisible: false };
    private readonly MemoryPruneCoordinator _memoryPruneCoordinator;
    private IDisposable? _metricsSubscription;
    private int _metricsSubscriptionGeneration;

    /// <summary>当前生效的后台剪枝档位；只在恢复计时器时用来判断该不该真正启动它们。
    /// The background prune level currently in effect, only consulted while restoring timers to decide whether they should really start.</summary>
    private MemoryPruneLevel _backgroundPruneLevel = MemoryPruneLevel.None;

    /// <summary>全屏游戏探测的当前判定与 2 秒轮询计时器：前台为独占/无边框全屏时，向控件下发
    /// 装饰动画挂起。判定逻辑在 FullscreenSuspensionPolicy（有单测），这里只做原生查询与传达。
    /// The fullscreen-game probe's current verdict and its 2-second polling timer: while an exclusive or
    /// borderless fullscreen window is foreground, decorative animations suspend on the control. The decision
    /// lives in FullscreenSuspensionPolicy (unit-tested); this only performs the native queries and forwards.
    /// </summary>
    private bool _fullscreenGameFocused;
    private bool _fullscreenCoversTaskbar;
    private TaskbarDockService.DockBinding? _recheckAfterFullscreen;
    private IntPtr _foregroundBoundsHook;
    private IntPtr _foregroundHideHook;
    private IntPtr _foregroundCloakHook;
    private IntPtr _watchedForeground;
    private static readonly TimeSpan FullscreenPollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FullscreenChangeDelay = TimeSpan.FromMilliseconds(64);
    private DispatcherTimer _fullscreenProbeTimer = null!;

    private IntPtr _lastTaskbarHandle;
    private IntPtr _windowHandle;
    private HwndSource? _windowSource;
    private bool _positionUpdateInProgress;
    private int _taskbarMotionEventQueued;
    private int _taskbarChildEventQueued;
    private int _foregroundSampleTickCounter;
    private (IntPtr WindowHandle, bool HasRect, int Left, int Top, int Right, int Bottom)? _lastAppliedPaintRegion;
    private LostPaintLimit? _lostPaintLimit;

    private bool _isClosing;
    private bool _isEnvironmentSuspended;
    private bool _setupComplete;
    private TaskbarMotionState _taskbarMotionState;
    private IntPtr _taskbarLocationHook;
    private IntPtr _taskbarForegroundHook;
    private IntPtr _dockReorderHook;
    private readonly DockOrderQueue _dockOrderQueue = new();
    private IntPtr _hookedTaskbarHandle;
    private WinEventProc? _taskbarLocationCallback;
    private bool _environmentLayoutQueued;
    private bool _settingLayoutQueued;
    private bool _isDragging;
    private bool _isDragPending;
    private bool _isTaskManagerClickPending;
    private long _leftWheelPress;
    private long _rightWheelPress;
    private DateTime _skipOccupiedAreaProbeUntilUtc;
    private TimeSpan RemainingProbeCooldown
    {
        get
        {
            var delay = _skipOccupiedAreaProbeUntilUtc - DateTime.UtcNow;
            if (delay <= EnvironmentChangeProbeCooldown) return delay;
            _skipOccupiedAreaProbeUntilUtc = DateTime.MinValue;
            return TimeSpan.Zero;
        }
    }
    private TaskbarSafeRangeSnapshot? _lastStableSafeRange;
    private TaskbarFreeRangeCalculator.PendingProbe _pendingRangeProbe;
    private readonly TaskbarOccupiedAreaService.ColdProbeCheck _coldProbeCheck;
    private readonly TaskbarOccupiedAreaService.ColdProbeCheck _shellProbeCheck;

    private bool WantsCorner => SettingsManager.Current.TaskbarExperience.TaskbarCornerEnabled &&
        CurrentTaskbarEdge == TaskbarEdge.Bottom && _appliedOrientation == LayoutOrientation.Horizontal;

    // Corner mode needs positive evidence that it won't cover Start, widgets or third-party icons.
    private bool AvoidTaskbarIcons => SettingsManager.Current.TaskbarBarAvoidIcons || WantsCorner;

    internal static bool FreeCorner(TaskbarPrimaryRange slot, double dpi, double minimumWidth) =>
        slot.Length > 0 && slot.Start <= ResolveEdgePaddingPixels(dpi) &&
        slot.Length >= Math.Ceiling(Math.Max(1, minimumWidth) * dpi);

    private double? CornerMinimumWidth(TaskbarClientViewport viewport) =>
        WantsCorner && !_isDragging
            ? MediaControl.CornerMinimumPrimaryLength((viewport.ClientOnScreen.Bottom - viewport.ClientOnScreen.Top) / viewport.DpiScale)
            : null;

    // BUG-1389: sizing and placement may reclaim only the left inset of a confirmed corner slot.
    internal static TaskbarPrimaryRange ResolveCornerRange(
        TaskbarPrimaryRange slot, double dpi, double? minimumWidth, out bool corner)
    {
        corner = minimumWidth is double width && FreeCorner(slot, dpi, width);
        return corner ? new TaskbarPrimaryRange(0, slot.End) : slot;
    }

    private void CornerTarget_Click(object sender, RoutedEventArgs e)
    {
        if (IsBackgroundPruned) _memoryPruneCoordinator.RecoverMissedDisplayOn();
        if (!CanAnchorPanel || !WantsCorner || !MediaControl.IsTaskbarCorner || _isDragging ||
            !SettingsManager.Current.TaskbarExperience.FullLayerEnabled) return;
        if (_leftWheelPress != 0 && _leftWheelPress == _mouseInputMonitor.LastLeftButtonPressId) return;
        if (MediaControl.IsUpdateOverlayActive)
        {
            UpdateOverlayRestoreRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (!_lastSnapshot.IsConnected)
        {
            ScheduleOpenFullPanelRequested(_mouseInputMonitor.LastLeftButtonPressId);
            return;
        }
        _mediaBarLeftReleaseId = _mouseInputMonitor.LastLeftButtonPressId;
        try { MediaControl.ActivateCorner(); }
        finally { _mediaBarLeftReleaseId = 0; }
    }

    internal bool HasNoTaskbarSpace => !IsTaskbarPresentationSuspended && !HostUnavailable &&
        SettingsManager.Current.TaskbarBarEnabled && AvoidTaskbarIcons &&
        _lastStableSafeRange is { } slot && slot.TaskbarHandle == _lastTaskbarHandle &&
        ShouldShowSpaceHint(slot.Orientation, slot.Range.Length / slot.DpiScale, _lastDesiredSizeRequest,
            MediaControl.ShouldHideTaskbarWindow);

    internal static bool ShouldShowSpaceHint(LayoutOrientation orientation, double availableDip,
        MediaBarSizeRequest? request, bool restLayerEmpty)
    {
        if (request?.Orientation != orientation)
            return false;

        // Vertical idle always requests a square. Its empty state means the idle note was turned off.
        if (orientation == LayoutOrientation.Vertical)
            return availableDip == 0 && !restLayerEmpty;

        // Horizontal requests are measured before clipping. No idle items request zero width.
        // A zero slot keeps the previous layout, while a narrow slot may still fit compact controls.
        return (availableDip == 0 || restLayerEmpty) && request.Width > availableDip;
    }

    private IReadOnlyList<TaskbarPrimaryRange>? _expansionProbe;
    private bool _isSystemTaskbarCentered = TaskbarAutoPositionPolicy.ReadSystemTaskbarCentered();
    private TaskbarBarPosition _resolvedPosition = TaskbarBarPosition.Start;
    private bool _taskbarButtonsMoved;
    private bool _deferredTaskbarButtonsRefresh;
    private long _lastTaskbarButtonsRefreshTicks;
    private long _lastTaskbarChildBandFingerprint;
    private bool _hasSafePlacement;
    private WindowMode? _appliedWindowMode;
    private LayoutOrientation? _appliedOrientation;
    private TaskbarEdge? _appliedTaskbarEdge;
    private double _appliedLengthScalePercent = double.NaN;
    private double _appliedThicknessScalePercent = double.NaN;
    private int _appliedMediaFontSizePercent = -1;
    private int _dragStartCursorPrimary;
    private int _dragStartBarPrimary;
    private int _dragPrimaryLimit;
    private TaskbarDragPlacement? _dragPreview;
    private long _lastDragLayoutTicks;
    private readonly DispatcherTimer _dragTail = new(DispatcherPriority.Input);
    private int _lastAppliedDragCursorPrimary;
    private int _pendingDragCursorPrimary;
    private bool _hasPendingDragCursor;
    private MediaBarSizeRequest? _pendingSizeRequest;
    private MediaBarSizeRequest? _lastDesiredSizeRequest;
    private readonly AudioMonitorService _audioMonitorService;
    private readonly NativeMouseInputMonitor _mouseInputMonitor;
    private readonly AdaptiveForegroundSamplingSession _foregroundSamplingSession;
    private readonly float[] _spectrumBands = new float[SpectrumComponentSettings.MaximumBandCount];
    private readonly float[] _voiceprintBands = new float[PanelMelodyPolicy.MelodyBandCount];
    private readonly float[] _kineticWaveBands = new float[12];
    private long _spectrumSamplePeriod = Stopwatch.Frequency / SpectrumComponentSettings.Default.RefreshRateHz;
    private long _nextSpectrumSample;
    private long _nextMusicLightSample;
    private Rect _lastExteriorPaintBounds = Rect.Empty;
    private MediaSnapshot _lastSnapshot = MediaSnapshot.Disconnected;
    private IReadOnlyList<AudioDeviceOption> _outputDevices = Array.Empty<AudioDeviceOption>();
    private int _outputDevicesVersion = -1;
    private int _outputSelectionVersion;
    private (AudioDeviceOption Device, int Output, string? DefaultId, FlyoutPresentation? Menu)? _pendingOutputDevice;
    private QuickLaunchEntry? _pendingQuickLaunch;
    private readonly TaskbarVolumeSession _volume = new();
    private Task<ApplicationVolumeSnapshot?>? _pendingVolumeRead;
    private readonly PanelAudioCommandQueue _volumeWrites = new();
    private int? _lastWheelVolumePercent;
    private long _lastWheelVolumeTick;
    private int _wheelVolumeGeneration;
    private int _metricCycleIndex;
    private int _metricSampleCount;
    private IReadOnlyList<MetricKind> _subscribedMetricKinds = [];
    private TimeSpan? _subscribedMetricInterval;

    public event EventHandler<long>? OpenFullPanelRequested;
    internal event EventHandler<string?>? ConnectionGuideRequested;
    internal event EventHandler? SessionsMenuRefreshing;
    private long _mediaBarLeftPressId;
    private long _mediaBarLeftReleaseId;

    /// <summary>
    /// 创建任务栏媒体宿主并连接其基础设施动作。
    /// Creates the taskbar media host and connects its infrastructure actions.
    /// </summary>
    public TaskbarWindow(
        ITaskbarDockService taskBarService,
        string targetMonitorDeviceId,
        MainWindowViewModel viewModel,
        ITaskbarWindowHostActions hostActions,
        WindowAppearanceService appearanceService,
        TaskbarOccupiedAreaService occupiedAreaService,
        TaskbarLengthConstraintsService lengthConstraints,
        GlobalInteractionRouter interactionRouter,
        AudioInteractionService audioInteractionService,
        AudioMonitorService audioMonitorService,
        MediaSourceActivationService sourceActivationService,
        SystemMetricsMonitorService metricsMonitor,
        ScreenBackgroundSampler screenBackgroundSampler,
        NativeMouseInputMonitor mouseInputMonitor,
        MemoryPruneCoordinator memoryPruneCoordinator,
        MediaSessionService mediaSessions,
        QQMusicFavoriteService favorites)
    {
        WindowHelper.SetNoActivate(this);
        InitializeComponent();
        MediaControl.DockedSystemStyle = App.CurrentTaskbarStyle;

        _appearanceService = appearanceService;
        _targetMonitorDeviceId = targetMonitorDeviceId;
        _mouseInputMonitor = mouseInputMonitor;
        DataContext = viewModel;
        ContextMenuHelper.AttachOutsideClickDismissal(PlayerMenu);
        appearanceService.Attach(PlayerMenu, this);
        CornerTarget.MouseEnter += (_, e) => MediaControl.CornerPointer(e, true);
        CornerTarget.MouseLeave += (_, e) => MediaControl.CornerPointer(e, false);
        CornerTarget.PreviewMouseWheel += (_, e) =>
        {
            if (!MediaControl.DispatchCornerWheel(e.Delta)) return;
            if (e.LeftButton == MouseButtonState.Pressed) _leftWheelPress = _mouseInputMonitor.LastLeftButtonPressId;
            e.Handled = true;
        };
        MediaControl.SuppressedClickSource = () => _mediaBarLeftReleaseId != 0 && _mediaBarLeftReleaseId == _leftWheelPress;
        InitializeCapsuleMotion();
        _mediaSessions = mediaSessions;
        _favorites = favorites;
        _favoritePress = new PlaybackButtonPress(MediaControl.TaskbarFavoriteHoverSurface, mediaSessions,
            favorite: () => MediaControl.DisplayedFavoriteState);
        _favorites.StateChanged += OnFavoriteStateChanged;
        MediaControl.FavoriteRequested += OnFavoriteRequested;
        MediaControl.TaskbarFavoriteHoverSurface.MouseEnter += OnFavoriteHover;
        MediaControl.ApplyFavoriteState(_favorites.CurrentState);
        MediaControl.RequestPlaybackAsync = viewModel.SetPlaybackAsync;
        MediaControl.SkipPreviousRequested += MediaControl_SkipPreviousRequested;
        MediaControl.SkipNextRequested += MediaControl_SkipNextRequested;
        MediaControl.ActivateSourceRequested += MediaControl_ActivateSourceRequested;
        MediaControl.CoverPlayerRequested += MediaControl_CoverPlayerRequested;
        MediaControl.OpenFullPanelRequested += MediaControl_OpenFullPanelRequested;
        MediaControl.OutputDeviceMenuRequested += MediaControl_OutputDeviceMenuRequested;
        MediaControl.OutputDeviceWheelRequested += MediaControl_OutputDeviceWheelRequested;
        MediaControl.VolumeMenuRequested += MediaControl_VolumeMenuRequested;
        MediaControl.VolumeWheelRequested += MediaControl_VolumeWheelRequested;
        MediaControl.QuickLaunchMenuRequested += MediaControl_QuickLaunchMenuRequested;
        MediaControl.QuickLaunchWheelRequested += MediaControl_QuickLaunchWheelRequested;
        MediaControl.OpenTaskManagerRequested += MediaControl_OpenTaskManagerRequested;
        MediaControl.WheelRequested += MediaControl_WheelRequested;
        MediaControl.DesiredSizeChanged += MediaControl_DesiredSizeChanged;
        MediaControl.OutputDeviceInfoRequested += MediaControl_OutputDeviceInfoRequested;
        MediaControl.VolumeInfoRequested += MediaControl_VolumeInfoRequested;
        MediaControl.ProgressSeekPrewarmRequested += MediaControl_ProgressSeekPrewarmRequested;
        MediaControl.ProgressSeekRequested += MediaControl_ProgressSeekRequested;
        MediaControl.UpdateOverlayRestoreRequested += MediaControl_UpdateOverlayRestoreRequested;

        _taskBarService = taskBarService;
        _occupiedAreaService = occupiedAreaService;
        _coldProbeCheck = new(new DispatcherSynchronizationContext(Dispatcher, DispatcherPriority.Background));
        _shellProbeCheck = new(new DispatcherSynchronizationContext(Dispatcher, DispatcherPriority.Input));
        _occupiedAreaService.SafeRangesUpdated += OccupiedAreaService_SafeRangesUpdated;
        _lengthConstraints = lengthConstraints;
        _viewModel = viewModel;
        _hostActions = hostActions;
        _interactionRouter = interactionRouter;
        _audioInteractionService = audioInteractionService;
        _audioMonitorService = audioMonitorService;
        _sourceActivationService = sourceActivationService;
        _metricsMonitor = metricsMonitor;
        _memoryPruneCoordinator = memoryPruneCoordinator;
        _foregroundSamplingSession = new AdaptiveForegroundSamplingSession(
            screenBackgroundSampler,
            Dispatcher,
            GetAdaptiveForegroundSampleBounds,
            MediaControl.ApplyAdaptiveForegroundDecision);

        _timer = new DispatcherTimer();
        _timer.Interval = ResolvePositionTimerInterval(HardwarePerformanceTierPolicy.CurrentTier); // slow auto-update for display changes
        _timer.Tick += PositionTimer_Tick;
        _timer.Start();

        // Shell 展开期间 Background 优先级可能被布局与合成工作饿住，表现成任务栏已经出现而媒体栏迟到近一秒。
        // Input priority keeps the bounded stability probe responsive without running it at re-entrant Send priority.
        _dockPressRecheck.Tick += RecheckAfterTaskbarPress;
        _shellExitCheck.Tick += VerifyShellExit;
        _seekRecoveryTimer.Tick += RecheckDockDuringSeek;
        _visibilityRetryTimer.Tick += (_, _) =>
        {
            _visibilityRetryTimer.Stop();
            if (!HostUnavailable && !IsBackgroundPruned && CanPresentCapsule)
                ApplyMediaBarVisibility(verifyNative: true);
        };
        _mediaSessions.SeekDispatchChanged += OnSeekDispatchChanged;
        _dragTail.Tick += FlushDragTail;
        _taskbarMotionSettleTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TaskbarMotionSampleInterval };
        _taskbarMotionSettleTimer.Tick += (_, _) => ObserveTaskbarMotion(fromSettleTimer: true);
        _taskbarPostRevealVerifyTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TaskbarPostRevealVerifyDelay };
        _taskbarPostRevealVerifyTimer.Tick += (_, _) =>
        {
            _taskbarPostRevealVerifyTimer.Stop();
            _taskbarPostRevealVerifyTimer.Interval = TaskbarPostRevealVerifyDelay;
            if (IsBackgroundPruned || _isClosing || _isEnvironmentSuspended || _isDragging || IsTaskbarPresentationSuspended || _lastTaskbarHandle == IntPtr.Zero)
                return;

            _coldProbeCheck.Tick();
            // Recheck the actual child placement after reveal without forcing another move if already aligned.
            UpdatePosition();
        };
        _taskbarButtonsSettleTimer.Tick += (_, _) =>
        {
            _taskbarButtonsSettleTimer.Stop();
            _buttonsChangedAt = 0;
            RefreshTaskbarButtons(_lastTaskbarHandle);
        };
        _expansionConfirmTimer.Tick += (_, _) =>
        {
            _expansionConfirmTimer.Stop();
            if (_expansionProbe is not null && !HoldingShell) UpdatePosition();
        };
        _taskbarHiddenTrimTimer = new DispatcherTimer { Interval = TaskbarHiddenTrimDelay };
        _taskbarHiddenTrimTimer.Tick += (_, _) =>
        {
            _taskbarHiddenTrimTimer.Stop();
            if (!_isClosing && _taskbarMotionState.IsHidden && !_taskbarMotionState.IsMoving)
                _memoryPruneCoordinator.RequestTrim(MemoryTrimTrigger.TaskbarHidden);
        };

        // 后台剪枝：宿主自己订阅档位变化，按档位停掉或恢复自己的计时器与指标订阅。
        // 窗口由 MainWindow 构造（不是容器构造的），因此它不能作为参与者被注入，而是订阅协调器的事件——订阅在 OnClosed 里解除，
        // 否则每次重建任务栏（Explorer 重启）都会留下一个不会释放的窗口引用。
        // Background pruning: the host subscribes to the level changes itself and stops or restores its own timers and metrics subscription from them.
        // The window is built by MainWindow rather than by the container, so it cannot be injected as a participant; instead it subscribes to the
        // coordinator's event, and unsubscribes in OnClosed, because every taskbar rebuild after an Explorer restart would otherwise leave a window
        // reference behind that never gets released.
        _memoryPruneCoordinator.LevelChanged += MemoryPruneCoordinator_LevelChanged;
        _backgroundPruneLevel = _memoryPruneCoordinator.CurrentLevel;

        // 长度补间由 CompositionTarget.Rendering 驱动（见 StartSizeAnimation / AdvanceSizeAnimation）：
        // 帧与渲染节拍同步，帧间隔用 Stopwatch 实测，不再依赖 16 ms DispatcherTimer 的节拍对齐。
        // The size tween is driven by CompositionTarget.Rendering (see StartSizeAnimation / AdvanceSizeAnimation):
        // frames land on the render cadence and the frame delta is measured with a Stopwatch instead of assuming a 16 ms tick.
        _spectrumTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(16, (int)Math.Round(1000d / ResolveEffectiveSpectrumHz()))) };
        _spectrumTimer.Tick += SampleTaskbarAudio;
        MediaControl.AudioPresentationChanged += OnAudioPresentationChanged;
        IsVisibleChanged += OnAudioHostVisibilityChanged;
        HardwarePerformanceTierPolicy.TierChanged += HardwarePerformanceTierPolicy_TierChanged;
        UpdateAudioSampling();

        // 窗口也可能在档位已经生效时被创建（屏幕关闭期间 Explorer 重建了任务栏）：那时不能等下一次档位变化，
        // 否则刚启动的计时器会一直转到一个没人看得见的窗口上。这里只走"停"的一侧，不触发恢复路径。
        // The window can also be created while a level already holds, when Explorer rebuilds the taskbar during a dark screen. It must not wait for the
        // next level change there, or the timers that just started would keep running for a window nobody can see. Only the stopping side runs here.
        // 全屏游戏探测：2 秒一次的前台窗口分类（纯 user32/shell32 查询，微秒级），变化才下发控件。
        // Fullscreen-game probe: a 2-second foreground window classification (pure user32/shell32 queries,
        // microseconds each), forwarded to the control only on change.
        _fullscreenProbeTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = FullscreenPollInterval };
        _fullscreenProbeTimer.Tick += (_, _) =>
        {
            // Bound the lifetime even if the menu was destroyed without a hide event.
            if (_closingFlyout is { } closing && closing.Expired(Environment.TickCount64))
            {
                StopClosingFlyoutWatch();
                if (_independentDock == closing.Dock && !DisplayMonitorService.IsVisibleOnDesktop(closing.Window))
                    RecheckAfterShellChange(closing.Dock);
            }
            ProbeFullscreenForeground();
            // A long-lived flyout can outlast both the foreground event and the
            // short reorder burst. Reuse this input-priority tick, without a new hook.
            if (_independentDock is { } pending && _pressedDock is null &&
                (HoldingShell || _blockedDock == pending || _nativePlacement.AwaitingOrder == pending) &&
                !_fullscreenCoversTaskbar && !IsTaskbarPresentationSuspended && !IsBackgroundPruned && !_isDragging)
                QueueDockOrderRepair(pending);
            _fullscreenProbeTimer.Interval = FullscreenPollInterval;
        };
        if (IsBackgroundPruned)
            ApplyBackgroundPruneLevel(_backgroundPruneLevel);
        else
            _fullscreenProbeTimer.Start();

        _outputDeviceApplyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AudioApplyPolicy.OutputDevicePreviewDelayMilliseconds) };
        _outputDeviceApplyTimer.Tick += async (_, _) =>
        {
            _outputDeviceApplyTimer.Stop();
            var pending = _pendingOutputDevice;
            _pendingOutputDevice = null;
            if (pending is { } preview)
                await ApplyTaskbarOutputDeviceAsync(preview.Device, preview.Output, preview.DefaultId, preview.Menu);
        };
        _quickLaunchApplyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AudioApplyPolicy.OutputDevicePreviewDelayMilliseconds) };
        _quickLaunchApplyTimer.Tick += async (_, _) =>
        {
            _quickLaunchApplyTimer.Stop();
            var pending = _pendingQuickLaunch;
            _pendingQuickLaunch = null;
            if (pending is not null && !_isClosing && !_lastSnapshot.IsConnected)
            {
                if (_compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.QuickLaunch) == true)
                    _compactFlyout?.Dismiss();
                await LaunchPlayerAsync(pending);
            }
        };
        _volumeApplyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AudioApplyPolicy.ApplicationVolumeDelayMilliseconds) };
        _volumeApplyTimer.Tick += async (_, _) =>
        {
            _volumeApplyTimer.Stop();
            if (_volume.TakePending() is { } write && !_isClosing)
            {
                await ApplyTaskbarVolumeAsync(write);
            }
        };
        _audioMonitorService.DefaultOutputChanged += OnDefaultOutputChanged;
        _volume.ResetForOutput(_audioMonitorService.DefaultOutputVersion);
        SettingsManager.ExtraFeaturesSettingsChanged += SettingsManager_ExtraFeaturesSettingsChanged;
        ApplyExtraFeaturesSettings();

        // 在 Show() 创建原生 HWND 前尽量将窗口初位落在目标任务栏所在显示器内，使混合 DPI 副屏首帧即按目标屏 DPI 初始化。
        // Pre-position on the target taskbar monitor before Show() creates the HWND so mixed-DPI secondary taskbars initialize at native DPI.
        TrySeedInitialMonitorPosition();

        Loaded += Window_Loaded;

        Show();
        // 2026-09-25 出现过一次"进程活着但一个窗口都没创建"的无头运行（媒体管线正常、UI 全无，
        // 日志无任何异常），干净重启才恢复。这条启动痕迹把"窗口到底建没建"变成可从日志直接回答的问题。
        // A 2026-09-25 session ran headless — the process was alive with a working media pipeline yet not a
        // single window was created (no exceptions logged), and only a clean restart recovered it. This startup
        // trace turns "was the window actually created?" into a question the log alone can answer.
        AppLogService.Current?.Info("TaskbarWindow",
            $"已显示 / shown: rect={Width:0}x{Height:0} @ {Left:0},{Top:0}");
    }

    private Point? _initialPhysicalOrigin;

    private void TrySeedInitialMonitorPosition()
    {
        try
        {
            var taskbarHandle = _taskBarService.GetSelectedTaskbarHandle(_targetMonitorDeviceId, out _);
            if (taskbarHandle == IntPtr.Zero || !_taskBarService.TryGetTaskbarRect(taskbarHandle, out var taskbarRect))
                return;

            var primaryTaskbar = FindWindow("Shell_TrayWnd", null);
            var primaryDpi = primaryTaskbar != IntPtr.Zero ? _taskBarService.GetTaskbarDpiScale(primaryTaskbar) : 1.0;
            if (!double.IsFinite(primaryDpi) || primaryDpi <= 0)
                primaryDpi = 1.0;

            WindowStartupLocation = WindowStartupLocation.Manual;
            var owner = _taskBarService.GetTaskbarMonitorBounds(taskbarHandle, taskbarRect);
            var targetDpi = taskbarHandle == primaryTaskbar ? primaryDpi : _taskBarService.GetTaskbarDpiScale(taskbarHandle);
            var origin = TaskbarMonitorPolicy.InitialOrigin(taskbarRect, owner, new Size(Width, Height), primaryDpi, targetDpi);
            Left = origin.X;
            Top = origin.Y;
            if (double.IsFinite(targetDpi) && targetDpi > 0)
                _initialPhysicalOrigin = new Point(origin.X * targetDpi, origin.Y * targetDpi);
        }
        catch
        {
            // Keep default startup location if the taskbar handle is unavailable before Loaded.
        }
    }

    private (double DpiScaleX, double DpiScaleY) ResolveCanvasDpiScale(double fallbackDpiScale)
    {
        if (PresentationSource.FromVisual(this) is not null)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            if (double.IsFinite(dpi.DpiScaleX) && dpi.DpiScaleX > 0 &&
                double.IsFinite(dpi.DpiScaleY) && dpi.DpiScaleY > 0)
            {
                return (dpi.DpiScaleX, dpi.DpiScaleY);
            }
        }

        return (fallbackDpiScale, fallbackDpiScale);
    }

    /// <summary>初始化任务栏宿主窗口句柄和消息钩子。/ Initializes the taskbar-host handle and message hook.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromDependencyObject(this) is HwndSource source)
        {
            _windowSource = source;
            _windowHandle = source.Handle;
            // Per-monitor DIP rectangles may overlap. Correct an ambiguous seed once,
            // while our own window is still hidden and before recovery hooks are armed.
            if (_initialPhysicalOrigin is { } seed && GetWindowRect(_windowHandle, out var created) &&
                (Math.Abs(created.Left - seed.X) > 1 || Math.Abs(created.Top - seed.Y) > 1))
                NativeMethods.SetWindowPos(_windowHandle, 0, (int)Math.Round(seed.X), (int)Math.Round(seed.Y), 0, 0,
                    SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOSIZE);
            _initialPhysicalOrigin = null;
            source.AddHook(WindowProc);
        }
        ApplyCapsuleAlphaSurface();
    }

    // A monitor change can retire our popup while WPF has a layout pass queued. Window's
    // GetWindowMinMax calls FailFast if its composition target is gone, before it checks
    // for a detached source. Reject that pass before entering either base override.
    private bool HasLiveLayoutTarget => CanEnterWindowLayout(_isClosing,
        _windowSource ?? PresentationSource.FromVisual(this) as HwndSource);

    internal static bool CanEnterWindowLayout(bool closing, HwndSource? source) =>
        !closing && source is { IsDisposed: false, CompositionTarget: not null };

    protected override Size MeasureOverride(Size availableSize) =>
        HasLiveLayoutTarget ? base.MeasureOverride(availableSize) : default;

    protected override Size ArrangeOverride(Size arrangeBounds) =>
        HasLiveLayoutTarget ? base.ArrangeOverride(arrangeBounds) : arrangeBounds;

    private bool? _alphaSurfaceDark;

    private void ApplyCapsuleAlphaSurface()
    {
        if (_isClosing || _windowHandle == IntPtr.Zero) return;
        // Share the expanded card's corner fix. Only WPF owns the capsule and light;
        // an Accent/DWM backing must not fill its rectangular paint margin.
        using (new UiFreezeWatchdog.Operation("Taskbar.Surface"))
            _appearanceService.ApplyPerPixelSurface(this);
        _alphaSurfaceDark = Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme() == Wpf.Ui.Appearance.ApplicationTheme.Dark;
        // DWM/主题重设后强制失效区域缓存并重申 SetWindowRgn，防止整条任务栏宽度的透明窗口残留拦截点击。
        // Invalidate the region cache and re-assert SetWindowRgn after DWM/theme updates so the full-taskbar popup never blocks taskbar clicks.
        _lastAppliedPaintRegion = null;
        if (_setupComplete && !_isEnvironmentSuspended && !IsTaskbarPresentationSuspended)
        {
            Dispatcher.BeginInvoke(UpdatePosition, DispatcherPriority.Background);
        }
        else
        {
            ApplyCapsulePaintRegion(_windowHandle, default, 1.0);
        }
    }

    /// <summary>任务栏正在自动隐藏/显示，或已经缩进屏幕边缘时，宿主不参与布局与输入。/ While the taskbar is moving or hidden at the screen edge, the host takes no part in layout or input.</summary>
    private bool _capsuleDisabled;
    private TaskbarDockService.DockBinding? _independentDock;
    internal bool HasIndependentDock => _independentDock.HasValue;

    private object? _pendingDock;
    private long _retryDockAfter;
    private bool IsTaskbarPresentationSuspended => _capsuleDisabled || _taskbarMotionState.IsMoving || _taskbarMotionState.IsHidden;

    internal TaskbarRecoveryPolicy.Target HostBinding
    {
        get
        {
            if (_isClosing || _windowHandle == IntPtr.Zero)
                return new(_targetMonitorDeviceId, IntPtr.Zero);
            if (_independentDock is { } dock)
                return new(_targetMonitorDeviceId, dock.IsCurrent ? dock.Tray : IntPtr.Zero);
            // Preserve the local host while a busy tray is being probed.
            return new(_targetMonitorDeviceId, _lastTaskbarHandle);
        }
    }

    internal bool CanAnchorPanel => !_capsuleDisabled && !HostUnavailable && SettingsManager.Current.TaskbarBarEnabled && !IsBackgroundPruned &&
        _independentDock.HasValue && CanPresentCapsule && _lastAppliedPaintRegion is { HasRect: true } &&
        IsVisible && PresentationSource.FromVisual(this) is not null;

    private bool HostUnavailable => _isClosing || _isEnvironmentSuspended;

    // Painting, hit testing and visibility must all agree, even for a late frame during shell recovery.
    private bool CanPresentCapsule => !HiddenByFloatingCapsule && CanPresentDock;
    private bool CanPresentDock => TaskbarHostVisibilityPolicy.ResolveForPlacement(
        _taskbarMotionState, MediaControl.ShouldHideTaskbarWindow, _hasSafePlacement,
        TryGetConfirmedTaskbarViewport(out _), HostUnavailable, SettingsManager.Current.TaskbarBarEnabled,
        _fullscreenCoversTaskbar) == TaskbarHostVisibility.Visible;

    private void RegisterTaskbarLocationHook(IntPtr taskbarHandle)
    {
        if (taskbarHandle != IntPtr.Zero && taskbarHandle == _hookedTaskbarHandle && _taskbarLocationHook != IntPtr.Zero)
            return;

        UnregisterTaskbarLocationHook();
        if (taskbarHandle == IntPtr.Zero || IsBackgroundPruned) return;
        _taskbarLocationCallback ??= (hook, eventType, hwnd, objectId, childId, eventThread, _) =>
        {
            if (_isClosing || _isEnvironmentSuspended || _capsuleDisabled || IsBackgroundPruned) return;
            // The out-of-context hook runs on our dispatcher. Coalesce resize bursts;
            // never classify windows, move the dock or change focus in the callback.
            if (_closingFlyout is { } closing &&
                closing.Matches(hook, eventType, hwnd, objectId, childId, _independentDock, Environment.TickCount64))
            {
                _shellBand.NoteHide(closing.Dock, true, eventType, Environment.TickCount64);
                StopClosingFlyoutWatch();
                RecheckAfterShellChange(closing.Dock);
                return;
            }
            bool watchedEvent = hook != IntPtr.Zero &&
                (hook == _foregroundBoundsHook || hook == _foregroundHideHook || hook == _foregroundCloakHook);
            if (eventType == EVENT_SYSTEM_FOREGROUND || watchedEvent)
            {
                if ((eventType == EVENT_SYSTEM_FOREGROUND ||
                     (hwnd == _watchedForeground && objectId == OBJID_WINDOW && childId == 0)) &&
                    _fullscreenProbeTimer.IsEnabled && _fullscreenProbeTimer.Interval == FullscreenPollInterval)
                    _fullscreenProbeTimer.Interval = FullscreenChangeDelay;
                if (watchedEvent)
                {
                    if (eventType is EVENT_OBJECT_HIDE or EVENT_OBJECT_CLOAKED && hwnd == _watchedForeground &&
                        objectId == OBJID_WINDOW && childId == 0 && _independentDock is { } activeDock)
                    {
                        _shellBand.NoteHide(activeDock, false, eventType, Environment.TickCount64);
                        RecheckAfterShellChange(activeDock);
                    }
                    return;
                }
                // BUG-699: Win/Esc and clicking away from a flyout may deliver only
                // a foreground change. The returning window need not belong to Explorer.
                if (hook != IntPtr.Zero && hook == _taskbarForegroundHook &&
                    objectId == OBJID_WINDOW && childId == 0 &&
                    _independentDock is { } bound && bound.Tray == _hookedTaskbarHandle &&
                    !IsTaskbarPresentationSuspended && !_isDragging && CanRecheckDock(bound) && !_fullscreenCoversTaskbar)
                {
                    RefreshForegroundWatch();
                    RecheckAfterShellChange(bound);
                }
                return;
            }
            // BUG-686: the shell changed Z order, not the taskbar rectangle or its buttons.
            if (TaskbarHostMessagePolicy.IsDesktopReorder(eventType, hwnd, objectId, childId))
            {
                if (_independentDock is { } current && current.Tray == _hookedTaskbarHandle &&
                    ((hook == _taskbarLocationHook && current.ThreadId == eventThread) ||
                     TaskbarHostMessagePolicy.IsCrossThreadDockReorder(hook, _dockReorderHook, eventThread, _pressedDock, current)))
                    QueueDockOrderRepair(current);
                return;
            }
            // The temporary desktop hook must never trigger a button scan or a layout change.
            if (hook == IntPtr.Zero || hook != _taskbarLocationHook) return;
            if (eventType == EVENT_OBJECT_HIDE && objectId == OBJID_WINDOW && childId == 0 &&
                _independentDock is { } notificationDock && IsNotificationOverflow(notificationDock, hwnd))
            {
                RecheckAfterShellChange(notificationDock);
                return;
            }
            if (_independentDock is { } dock && hwnd != IntPtr.Zero &&
                TaskbarHostMessagePolicy.IsDockOrderEvent(eventType, hwnd == dock.Tray,
                    eventType == EVENT_OBJECT_FOCUS && hwnd != dock.Tray && GetAncestor(hwnd, GA_ROOT) == dock.Tray))
                QueueDockOrderRepair(dock);
            if (!TaskbarHostMessagePolicy.IsLayoutEvent(eventType, objectId)) return;

            if (hwnd == _lastTaskbarHandle && eventType is EVENT_OBJECT_LOCATIONCHANGE or EVENT_OBJECT_SHOW or EVENT_OBJECT_HIDE)
            {
                // 合并高频位置钩子并用 Input 优先级派发，避免 Send 优先级与 Explorer 任务栏消息队列互等卡死。
                // Coalesce bursty taskbar motion events at Input priority instead of re-entrant Send priority to avoid Explorer deadlocks.
                if (Interlocked.Exchange(ref _taskbarMotionEventQueued, 1) == 0)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        Interlocked.Exchange(ref _taskbarMotionEventQueued, 0);
                        ObserveTaskbarMotion();
                    }, DispatcherPriority.Input);
                }
                return;
            }

            var tray = _lastTaskbarHandle;
            if (tray != IntPtr.Zero && hwnd != IntPtr.Zero && hwnd != _windowHandle &&
                AvoidTaskbarIcons &&
                (hwnd == tray ? eventType == EVENT_OBJECT_REORDER : IsTaskbarLayoutChild(hwnd, tray)))
            {
                // Left-aligned, Win10 classic, third-party, and vertical taskbars shift buttons or the tray band without moving Shell_TrayWnd itself.
                // 防抖合并子控件高频移动事件，防止游戏闪烁/托盘刷新时持续冲击任务栏重排。
                if (Interlocked.Exchange(ref _taskbarChildEventQueued, 1) == 0)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        Interlocked.Exchange(ref _taskbarChildEventQueued, 0);
                        if (HostUnavailable || IsBackgroundPruned || _capsuleDisabled || tray != _lastTaskbarHandle)
                            return;
                        RestrictMovingStart(tray);
                        if (HoldingShell) return;
                        long now = Environment.TickCount64;
                        if (!_taskbarButtonsSettleTimer.IsEnabled) _buttonsChangedAt = now;
                        // Debounce only expensive UIA work, never the native clip.
                        // Once the deadline passes, let the pending tick run.
                        var delay = ButtonSettleDelay(now - _buttonsChangedAt);
                        if (delay > 0)
                        {
                            _taskbarButtonsSettleTimer.Interval = TimeSpan.FromMilliseconds(delay);
                            _taskbarButtonsSettleTimer.Start();
                        }
                    }, DispatcherPriority.Input);
                }
            }
        };

        var threadId = GetWindowThreadProcessId(taskbarHandle, out var processId);
        if (threadId == 0 || processId == 0)
            return;

        _taskbarLocationHook = SetWinEventHook(
            EVENT_OBJECT_SHOW,
            EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            _taskbarLocationCallback,
            unchecked((uint)processId),
            threadId,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        if (_taskbarLocationHook == IntPtr.Zero) return;
        _hookedTaskbarHandle = taskbarHandle;
        _taskbarForegroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _taskbarLocationCallback, 0, 0, WINEVENT_OUTOFCONTEXT);
    }

    // BUG-1387: focus can return to an app long before Start finishes fading.
    // Transfer the two existing thread hooks only for that outgoing shell flyout.
    internal readonly record struct ClosingFlyout(nint Window, nint Hide, nint Cloak,
        TaskbarDockService.DockBinding Dock, long Started)
    {
        internal bool Expired(long now) => now - Started >= FullscreenPollInterval.TotalMilliseconds;

        // A zero watch is normal for Melos settings. Only a real detach,
        // a stale binding or the same menu reopening cancels the pending exit.
        internal bool KeepUntilHidden(nint nextWatch, TaskbarDockService.DockBinding? current, long now) =>
            Window != nextWatch && current == Dock && !Expired(now);

        internal bool Matches(nint hook, uint type, nint window, int objectId, int childId,
            TaskbarDockService.DockBinding? current, long now) =>
            hook != 0 && window == Window && objectId == OBJID_WINDOW && childId == 0 && current == Dock && !Expired(now) &&
            ((type == EVENT_OBJECT_HIDE && hook == Hide) || (type == EVENT_OBJECT_CLOAKED && hook == Cloak));
    }

    private ClosingFlyout? _closingFlyout;

    private void StopClosingFlyoutWatch()
    {
        if (_closingFlyout is not { } closing) return;
        _closingFlyout = null;
        if (closing.Hide != 0) UnhookWinEvent(closing.Hide);
        if (closing.Cloak != 0) UnhookWinEvent(closing.Cloak);
    }

    // F11 and video fullscreen can resize the same HWND without changing focus.
    // Observe only that foreground thread, never global location changes.
    private void WatchForegroundBounds(IntPtr hwnd, uint threadId, bool detaching = false)
    {
        if (_closingFlyout is { } pending && !pending.KeepUntilHidden(hwnd, _independentDock, Environment.TickCount64))
            StopClosingFlyoutWatch();
        if (_watchedForeground == hwnd && (_foregroundBoundsHook != IntPtr.Zero || hwnd == IntPtr.Zero))
            return;
        // BUG-1396: Start may yield to the tray, a transient empty foreground,
        // then our own settings. None of those transitions is an unregistration.
        if (!detaching && hwnd != _watchedForeground && _independentDock is { } dock &&
            (_foregroundHideHook != 0 || _foregroundCloakHook != 0) &&
            DisplayMonitorService.IsVisibleOnDesktop(_watchedForeground) &&
            _watchedForeground != dock.Tray && GetAncestor(_watchedForeground, GA_ROOT) != dock.Tray &&
            GetWindowThreadProcessId(_watchedForeground, out int previousPid) != 0 &&
            TaskbarOverlayOwnerPolicy.IsShellOwned(TaskbarOccupiedAreaProbe.ReadProcessName(previousPid)))
        {
            StopClosingFlyoutWatch();
            _closingFlyout = new(_watchedForeground, _foregroundHideHook, _foregroundCloakHook, dock, Environment.TickCount64);
            _foregroundHideHook = _foregroundCloakHook = 0;
        }
        if (_foregroundBoundsHook != IntPtr.Zero)
            UnhookWinEvent(_foregroundBoundsHook);
        _foregroundBoundsHook = IntPtr.Zero;
        if (_foregroundHideHook != IntPtr.Zero)
            UnhookWinEvent(_foregroundHideHook);
        _foregroundHideHook = IntPtr.Zero;
        if (_foregroundCloakHook != IntPtr.Zero)
            UnhookWinEvent(_foregroundCloakHook);
        _foregroundCloakHook = IntPtr.Zero;
        _watchedForeground = hwnd;
        if (hwnd != IntPtr.Zero && threadId != 0 && _taskbarLocationCallback != null && _taskbarLocationHook != IntPtr.Zero)
        {
            _foregroundBoundsHook = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE,
                IntPtr.Zero, _taskbarLocationCallback, 0, threadId, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            _foregroundHideHook = SetWinEventHook(EVENT_OBJECT_HIDE, EVENT_OBJECT_HIDE,
                IntPtr.Zero, _taskbarLocationCallback, 0, threadId, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            // Start/Search can lose their DWM surface without losing WS_VISIBLE or firing HIDE.
            _foregroundCloakHook = SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_CLOAKED,
                IntPtr.Zero, _taskbarLocationCallback, 0, threadId, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        }
    }

    private readonly DispatcherTimer _dockPressRecheck = new(DispatcherPriority.Render);
    private TaskbarDockService.DockBinding? _pressedDock;
    private int _remainingDockPressChecks;
    private int _dockFramesLeft;
    private long _dockFrameDeadline;

    private bool CanRecheckDock(TaskbarDockService.DockBinding dock) =>
        TaskbarHostMessagePolicy.CanRecheckDock(IsVisible, _nativePlacement.AwaitingOrder, dock) ||
        _shellBand.Holds(dock) || _blockedDock == dock || HasNoTaskbarSpace ||
        (CanPresentCapsule && _lastAppliedPaintRegion is { HasRect: true } clip && clip.WindowHandle == dock.Child);

    // An empty *layout* in a narrow slot does not mean the user disabled idle content.
    // Allow remeasurement only. PositionBar and CanPresentCapsule still gate display.
    private bool CanRemeasureAfterShell => !HiddenByFloatingCapsule &&
        (!MediaControl.ShouldHideTaskbarWindow || HasNoTaskbarSpace);

    internal void ObserveTaskbarPress(NativeMouseButtonEventArgs press)
    {
        if (_independentDock is not { } dock || HostUnavailable || IsTaskbarPresentationSuspended ||
            _isDragging || !CanRecheckDock(dock) || !_taskbarMotionState.HasObservation ||
            _fullscreenCoversTaskbar || IsBackgroundPruned)
            return;

        var point = new POINT { X = press.ScreenX, Y = press.ScreenY };
        RECT overflow = default;
        if (!DesktopPointerAvoidance.ContainsPointer(_taskbarMotionState.LastRect, point))
        {
            var target = GetAncestor(WindowFromPoint(point), GA_ROOT);
            if (!IsNotificationOverflow(dock, target) || !IsWindowVisible(target) ||
                !GetWindowRect(target, out overflow) || !DesktopPointerAvoidance.ContainsPointer(overflow, point)) return;
        }
        var menuPress = ObserveMenuPress(dock, point, press.PressId);
        _mouseInputMonitor.WatchTaskbarRelease(press.PressId, (upX, upY) =>
        {
            var released = new POINT { X = upX, Y = upY };
            if (_independentDock == dock && _taskbarMotionState.HasObservation &&
                (DesktopPointerAvoidance.ContainsPointer(_taskbarMotionState.LastRect, released) ||
                 DesktopPointerAvoidance.ContainsPointer(overflow, released)))
            {
                if (menuPress != null)
                    CompleteMenuPress(dock, menuPress, released, _mouseInputMonitor.LastLeftButtonPressId);
                RecheckAfterShellChange(dock);
            }
        });
        RecheckAfterShellChange(dock);
        PrepareMenuFrame(dock, point);
    }

    private TaskbarDockService.DockBinding? _wakeAfterShellChange;
    private TaskbarDockService.DockBinding? _verifyShellDock;
    // The six order checks end at 288 ms. Explorer can expose the controls
    // later, after the 500 ms occupancy wake limit. Never poll from this timer.
    private readonly DispatcherTimer _shellExitCheck = new(DispatcherPriority.Input)
        { Interval = TimeSpan.FromMilliseconds(560) };

    private bool _shellCheckFollowUp;
    private long _shellCheckStartedAt;
    private bool _verifyAfterRecovery;
    private void ScheduleShellExitCheck(TaskbarDockService.DockBinding dock, bool restored = false, bool followUp = false)
    {
        // A release can arrive at the very end of the press window. Check
        // relative to the latest input or confirmed return, never a reorder.
        if (!followUp)
        {
            _shellCheckStartedAt = Environment.TickCount64;
            _verifyAfterRecovery = restored || (_verifyShellDock == dock && _verifyAfterRecovery);
        }
        _verifyShellDock = dock;
        _shellCheckFollowUp = followUp;
        _shellExitCheck.Stop();
        _shellExitCheck.Start();
    }

    private void VerifyShellExit(object? sender, EventArgs args)
    {
        _shellExitCheck.Stop();
        var target = _verifyShellDock;
        bool followUp = _shellCheckFollowUp;
        _verifyShellDock = null;
        if (target is not { } dock || _independentDock != dock || HostUnavailable || IsBackgroundPruned ||
            _isDragging || _fullscreenCoversTaskbar || IsTaskbarPresentationSuspended ||
            _hostActions.IsEnvironmentRecovering || !SettingsManager.Current.TaskbarBarEnabled ||
            !CanRemeasureAfterShell || !dock.IsCurrent) return;
        if (HoldForSystemMenu(dock)) return;
        bool ordered = TaskbarDockService.HasConfirmedOrder(dock);
        bool clipped = CanPresentCapsule && _lastAppliedPaintRegion is { HasRect: true } region &&
            region.WindowHandle == dock.Child && MatchesNativePaintRegion(region);
        bool visible = IsVisible && IsWindowVisible(dock.Child);
        var hit = visible && clipped ? ReadShellHit(dock) : ShellHit.Unknown;
        bool inputSuspended = visible && clipped && hit != ShellHit.Other && HasTransparentInput(dock.Child);
        ReportShellSurface(dock, followUp ? "retry" : "check", ordered, clipped, hit);
        if (ordered && clipped && !_taskbarButtonsMoved && _blockedDock != dock && _nativePlacement.AwaitingOrder != dock &&
            visible && !inputSuspended && hit != ShellHit.Tray) return;

        if (Environment.TickCount64 >= _nextShellExitReport)
        {
            _nextShellExitReport = Environment.TickCount64 + 5_000;
            AppLogService.Current?.Info("Taskbar", !ordered ? "Dock recheck: order" :
                !clipped ? "Dock recheck: region" :
                _taskbarButtonsMoved ? "Dock recheck: controls" :
                hit == ShellHit.Tray || inputSuspended ? "Dock recheck: hit" : "Dock recheck: visibility");
        }
        // Do not trust the managed cache after native clipping was lost. A
        // same-sized layout would otherwise skip the very write we need.
        if (!clipped && _lastAppliedPaintRegion is { HasRect: true }) InvalidateLostPaint();
        if (ordered && clipped && !_taskbarButtonsMoved && (inputSuspended || (hit == ShellHit.Tray && !followUp)))
        {
            RestoreDockSurfaceInput();
            // InvalidateVisual alone can leave an unchanged region cached. A
            // confirmed cover still hitting Explorer gets one native rewrite,
            // using only the newly measured safe slot, never the whole tray.
            if (!followUp && hit == ShellHit.Tray && !inputSuspended) _lastAppliedPaintRegion = null;
        }
        if (ordered && _blockedDock != dock)
            _occupiedAreaService.WakeAfterShellChange(dock.Tray, _shellProbeCheck);
        CalculateAndSetPosition(dock.Tray, dock.Child);
        if (CanPresentCapsule) ApplyMediaBarVisibility(verifyNative: true);
        if (!followUp && _verifyShellDock is null && _independentDock == dock && !HoldingShell &&
            !HostUnavailable && !IsBackgroundPruned && !HasNoTaskbarSpace)
            ScheduleShellExitCheck(dock, followUp: true);
    }

    private static bool HasTransparentInput(nint hwnd) => (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TRANSPARENT) != 0;

    // WM_STYLECHANGED can arrive after the press checks have expired, without
    // any position change. Ignore changes if pass-through is already off.
    internal static bool IsInputSuspensionMessage(nint hwnd, int msg, nint index) =>
        msg == 0x007D && unchecked((int)index) == GWL_EXSTYLE && HasTransparentInput(hwnd);

    private void RestoreDockSurfaceInput()
    {
        // During auto-hide this popup was deliberately click-through.
        // A successful resize cannot restore its native input style.
        RestoreTaskbarInput();
        MediaControl.InvalidateVisual();
        InvalidateVisual();
    }

    private void RecheckAfterShellChange(TaskbarDockService.DockBinding dock)
    {
        // Never acquire the occupancy service lock inside the WinEvent callback.
        if (_independentDock == dock && (_nativePlacement.AwaitingOrder == dock ||
            _blockedDock == dock || _dockOrderDeferred))
            _wakeAfterShellChange = dock;
        BeginDockOrderChecks(dock);
        // Empty Win10 tray clicks need not change focus or layout. Conversely
        // dismissing a flyout by keyboard may have no matching mouse event.
        if (_pressedDock == dock && !HoldingShell) ScheduleShellExitCheck(dock);
    }

    private void BeginDockOrderChecks(TaskbarDockService.DockBinding dock)
    {
        if (HostUnavailable || IsTaskbarPresentationSuspended || _isDragging || !CanRecheckDock(dock) ||
            _fullscreenCoversTaskbar || IsBackgroundPruned || _independentDock != dock) return;
        // A second press or a flyout closing just before the deadline needs its own settling time.
        if (_pressedDock != dock) StopDockReorderHook();
        _pressedDock = dock;
        _shellBand.RestartTail();
        // BUG-1378: Start can raise the tray from outside its owning thread.
        // Observe desktop reorders only for the existing six checks, never renew on reorder.
        if (_dockReorderHook == IntPtr.Zero && _taskbarLocationCallback != null &&
            _taskbarLocationHook != IntPtr.Zero && dock.Tray == _hookedTaskbarHandle)
            _dockReorderHook = SetWinEventHook(EVENT_OBJECT_REORDER, EVENT_OBJECT_REORDER,
                IntPtr.Zero, _taskbarLocationCallback, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        QueueDockOrderRepair(dock);
        // Explorer can raise the tray after the first repair, between timer ticks.
        // Cover the early transition even on high-refresh screens. The timer also
        // detaches if rendering stalls.
        if (_dockFramesLeft == 0) CompositionTarget.Rendering += CheckDockBeforeRender;
        _dockFramesLeft = TaskbarHostMessagePolicy.DockFrameLimit;
        _dockFrameDeadline = Environment.TickCount64 + TaskbarHostMessagePolicy.DockFrameWindowMs;
        // A first reorder can precede the final flyout transition. It must not
        // cancel the remaining checks. Bound the whole burst to six ticks.
        _remainingDockPressChecks = 6;
        _dockPressRecheck.Interval = TaskbarHostMessagePolicy.DockOrderDelay(_remainingDockPressChecks);
        _dockPressRecheck.Stop();
        _dockPressRecheck.Start();
    }

    private void StopDockReorderHook()
    {
        var hook = _dockReorderHook;
        _dockReorderHook = IntPtr.Zero;
        if (hook != IntPtr.Zero) UnhookWinEvent(hook);
    }

    private void StopDockFrameChecks()
    {
        if (_dockFramesLeft == 0) return;
        CompositionTarget.Rendering -= CheckDockBeforeRender;
        _dockFramesLeft = 0;
    }

    private void CheckDockBeforeRender(object? sender, EventArgs e)
    {
        if (_dockFramesLeft == 0) return;
        if (_pressedDock is not { } dock || Environment.TickCount64 >= _dockFrameDeadline)
        {
            StopDockFrameChecks();
            return;
        }
        if (_dockFramesLeft == 1) StopDockFrameChecks();
        else _dockFramesLeft--;
        RepairDockOrderIfCurrent(dock, allowReveal: false);
    }

    private void RecheckAfterTaskbarPress(object? sender, EventArgs e)
    {
        if (Environment.TickCount64 >= _dockFrameDeadline) StopDockFrameChecks();
        if (_pressedDock is { } dock && _independentDock == dock && !HostUnavailable &&
            !IsTaskbarPresentationSuspended && !_isDragging && CanRecheckDock(dock) &&
            !_fullscreenCoversTaskbar && !IsBackgroundPruned)
        {
            QueueDockOrderRepair(dock);
            if (--_remainingDockPressChecks > 0)
            {
                _dockPressRecheck.Interval = TaskbarHostMessagePolicy.DockOrderDelay(_remainingDockPressChecks);
                return;
            }
            // Longer checks only while the system owns this tray. Leave no
            // desktop reorder hook or frame subscription running in the tail.
            StopDockReorderHook();
            StopDockFrameChecks();
            int delay = _shellBand.NextDelay(dock);
            if (delay > 0)
            {
                _dockPressRecheck.Interval = TimeSpan.FromMilliseconds(delay);
                return;
            }
        }
        _dockPressRecheck.Stop();
        StopDockFrameChecks();
        StopDockReorderHook();
        _pressedDock = null;
    }

    // Activating Explorer can raise the taskbar without changing its rectangle.
    // Coalesce callbacks and never reposition inside the hook.
    private void QueueDockOrderRepair(TaskbarDockService.DockBinding dock)
    {
        // Check the burst here. Its last timer tick clears _pressedDock before
        // the posted operation runs, but that final remeasurement is still due.
        if (_independentDock != dock || (_pressedDock != dock && !CanRecheckDock(dock))) return;
        _dockOrderQueue.Post(Dispatcher, dock, _pressedDock == dock ? DispatcherPriority.Render : DispatcherPriority.Input,
            current => RepairDockOrderIfCurrent(current, allowReveal: true));
    }

    // WinEvent notifications and the posted mouse callback both arrive on this dispatcher.
    // A pending Input callback must not swallow a subsequent pre-render request.
    internal sealed class DockOrderQueue
    {
        private DispatcherOperation? _pending;
        private TaskbarDockService.DockBinding _binding;
        internal bool Repairing { get; private set; }

        internal void Post(Dispatcher dispatcher, TaskbarDockService.DockBinding dock, DispatcherPriority priority,
            Action<TaskbarDockService.DockBinding> repair)
        {
            if (_pending is { Status: DispatcherOperationStatus.Pending } pending)
            {
                if (_binding == dock)
                {
                    if (pending.Priority < priority) pending.Priority = priority;
                    return;
                }
                pending.Abort();
            }
            _binding = dock;
            _pending = dispatcher.BeginInvoke(() =>
            {
                _pending = null;
                Repairing = true;
                try { repair(dock); }
                finally { Repairing = false; }
            }, priority);
        }

        internal void Cancel()
        {
            _pending?.Abort();
            _pending = null;
        }
    }

    private void RepairDockOrderIfCurrent(TaskbarDockService.DockBinding dock, bool allowReveal)
    {
        if (_independentDock != dock || dock.Tray != _lastTaskbarHandle || dock.Child != _windowHandle ||
            HostUnavailable || IsTaskbarPresentationSuspended || _isDragging ||
            _fullscreenCoversTaskbar || IsBackgroundPruned) return;
        if (!allowReveal)
        {
            // Rendering can observe the return edge but must not consume it.
            if (_shellBand.Holds(dock) || TaskbarDockService.IsTrayElevatedBand(dock.Tray, dock.Child))
            {
                QueueDockOrderRepair(dock);
                return;
            }
        }
        else
        {
            bool wasHeld = _shellBand.Holds(dock);
            if (HoldForSystemMenu(dock)) return;
            if (wasHeld)
            {
                if (!_hostActions.IsEnvironmentRecovering && SettingsManager.Current.TaskbarBarEnabled &&
                    CanRemeasureAfterShell)
                    CalculateAndSetPosition(dock.Tray, dock.Child);
                return;
            }
        }
        bool wake = allowReveal && _wakeAfterShellChange == dock;
        if (wake) _wakeAfterShellChange = null;
        if (wake && _verifyShellDock != dock) ScheduleShellExitCheck(dock);
        if (!IsVisible)
        {
            if (allowReveal && CanRecheckDock(dock) &&
                !_hostActions.IsEnvironmentRecovering && SettingsManager.Current.TaskbarBarEnabled &&
                CanRemeasureAfterShell)
            {
                // A foreground event often precedes the return of the tray itself.
                // Reserve the wake until placement confirms that transition.
                if (wake && _blockedDock != dock) _occupiedAreaService.WakeAfterShellChange(dock.Tray, _shellProbeCheck);
                CalculateAndSetPosition(dock.Tray, dock.Child);
            }
            return;
        }
        if (allowReveal && CanPresentCapsule && _lastAppliedPaintRegion is { HasRect: true } clip &&
            clip.WindowHandle == dock.Child && !MatchesNativePaintRegion(clip))
        {
            // A native hide can also clear the clip. Repair that first, otherwise
            // the visibility probe quite correctly refuses to reveal the popup.
            InvalidateLostPaint();
            CalculateAndSetPosition(dock.Tray, dock.Child);
            if (_independentDock == dock && IsVisible && CanPresentCapsule)
                ApplyMediaBarVisibility(verifyNative: true);
            return;
        }
        if (!IsWindowVisible(dock.Child))
        {
            // Never change visibility or layout from a rendering callback.
            if (allowReveal) ApplyMediaBarVisibility(verifyNative: true);
            return;
        }
        bool aligned = TaskbarDockService.AlignIndependent(dock, default, move: false);
        if (!allowReveal) return;
        if (!aligned) ReportDockOrderBlock(dock);
        else if (_blockedDock == dock || (wake && _nativePlacement.AwaitingOrder == dock))
        {
            // WPF can remain visible for several seconds under the protected
            // taskbar. A successful reorder alone does not renew the input area.
            CalculateAndSetPosition(dock.Tray, dock.Child);
        }
        // Do not wait for a quiet foreground interval. Repeated focus changes
        // can keep postponing the delayed hit check even when the tray is ready.
        if (aligned && HasTransparentInput(dock.Child) && !_taskbarButtonsMoved &&
            !_hostActions.IsEnvironmentRecovering && !HoldingShell && IsVisible && IsWindowVisible(dock.Child) && CanPresentCapsule &&
            _independentDock == dock && _lastAppliedPaintRegion is { HasRect: true } current &&
            current.WindowHandle == dock.Child && MatchesNativePaintRegion(current) &&
            TaskbarDockService.HasConfirmedOrder(dock) && ReadShellHit(dock) != ShellHit.Other)
            RestoreDockSurfaceInput();
    }

    private TaskbarDockService.DockBinding? _blockedDock;
    private long _nextShellExitReport;
    private long _nextDockOrderReport;
    private bool _reportDockRecovery;

    private void ReportDockOrderBlock(TaskbarDockService.DockBinding dock)
    {
        // BUG-1401: only logging is throttled, never the next Start/Search cycle.
        _blockedDock = dock;
        long now = Environment.TickCount64;
        if (now < _nextDockOrderReport) return;
        _nextDockOrderReport = now + 30_000;
        _reportDockRecovery = true;
        AppLogService.Current?.Info("Taskbar", $"Dock reorder blocked: sameBand={TaskbarDockService.SameDockBand(dock)} " +
            $"visible={IsWindowVisible(dock.Child)} safe={_hasSafePlacement} awaiting={_nativePlacement.AwaitingOrder == dock} " +
            $"band={TaskbarDockService.ObservedBand(dock.Tray)} trayTop={TaskbarDockService.IsTopmost(dock.Tray)} " +
            $"childTop={TaskbarDockService.IsTopmost(dock.Child)}.");
    }

    private void ReportDockRecovery(TaskbarDockService.DockBinding dock)
    {
        if (!_reportDockRecovery || _blockedDock is not null || _independentDock != dock ||
            !IsVisible || !CanPresentCapsule || !IsWindowVisible(dock.Child) ||
            _lastAppliedPaintRegion is not { HasRect: true } applied || applied.WindowHandle != dock.Child ||
            !MatchesNativePaintRegion(applied) || !TaskbarDockService.HasConfirmedOrder(dock) ||
            ReadShellHit(dock) == ShellHit.Tray) return;
        _reportDockRecovery = false;
        AppLogService.Current?.Info("Taskbar", "Dock reorder recovered.");
    }

    private static bool IsTaskbarLayoutChild(IntPtr hwnd, IntPtr taskbarHandle)
    {
        var current = GetParent(hwnd);
        var belongsToTaskbar = false;
        for (var depth = 0; current != IntPtr.Zero && depth < 6; depth++)
        {
            if (current == taskbarHandle)
            {
                belongsToTaskbar = true;
                break;
            }
            current = GetParent(current);
        }

        if (!belongsToTaskbar)
            return false;

        var buffer = new System.Text.StringBuilder(128);
        if (GetClassName(hwnd, buffer, buffer.Capacity) <= 0)
            return false;

        return TaskbarHostMessagePolicy.IsLayoutChildClass(buffer.ToString());
    }

    private void UnregisterTaskbarLocationHook()
    {
        StopClosingFlyoutWatch();
        WatchForegroundBounds(IntPtr.Zero, 0, detaching: true);
        ResetShellWatch();
        _foregroundWatchRefresh?.Abort();
        _foregroundWatchRefresh = null;
        _expansionConfirmTimer.Stop();
        _blockedDock = null;
        _reportDockRecovery = false;
        _shellExitCheck.Stop();
        _verifyShellDock = null;
        _shellProbeCheck.Cancel();
        _visibilityRetryTimer.Stop();
        StopSeekRecovery();
        _dockOrderQueue.Cancel();
        _recheckAfterFullscreen = null;
        _dockPressRecheck.Stop();
        StopDockFrameChecks();
        StopDockReorderHook();
        _pressedDock = null;
        _wakeAfterShellChange = null;
        _taskbarButtonsSettleTimer.Stop();
        if (_taskbarForegroundHook != IntPtr.Zero)
        {
            UnhookWinEvent(_taskbarForegroundHook);
            _taskbarForegroundHook = IntPtr.Zero;
        }
        if (_taskbarLocationHook == IntPtr.Zero)
            return;

        UnhookWinEvent(_taskbarLocationHook);
        _taskbarLocationHook = IntPtr.Zero;
        _hookedTaskbarHandle = IntPtr.Zero;
    }

    /// <summary>按硬件性能档位解析任务栏子控件未变几何时的 WinEvent 重探冷却时间，防止游戏/大内存应用闪烁进度条时反复触发跨进程 UIA 扫描。 / Resolves cooldown for unchanged-band taskbar button WinEvents per tier so flashing game/app progress bars never thrash Explorer UIA.</summary>
    internal static TimeSpan ResolveTaskbarButtonsRefreshCooldown(HardwarePerformanceTier tier) => tier switch
    {
        HardwarePerformanceTier.Minimal => TimeSpan.FromMilliseconds(2500),
        HardwarePerformanceTier.Efficiency => TimeSpan.FromMilliseconds(1800),
        _ => TimeSpan.FromMilliseconds(900)
    };

    internal static int ButtonSettleDelay(long elapsedMs) =>
        (int)Math.Clamp(400 - Math.Max(0, elapsedMs), 0, 150);

    internal static bool ShouldSkipTaskbarButtonsRefresh(
        bool bandFingerprintMatched,
        long lastRefreshTicks,
        long nowTicks,
        TimeSpan cooldown)
    {
        if (!bandFingerprintMatched || lastRefreshTicks == 0)
            return false;
        return Stopwatch.GetElapsedTime(lastRefreshTicks, nowTicks) < cooldown;
    }

    private static bool TryComputeTaskbarChildBandFingerprint(IntPtr tray, out long fingerprint)
    {
        fingerprint = 0;
        if (tray == IntPtr.Zero)
            return false;

        var hash = new HashCode();
        int matched = 0;
        foreach (var className in new[] { "Start", "ReBarWindow32", "TrayNotifyWnd" })
        {
            var child = FindWindowEx(tray, IntPtr.Zero, className, null);
            if (child == IntPtr.Zero || !GetWindowRect(child, out var rect))
                continue;
            hash.Add(className, StringComparer.Ordinal);
            hash.Add(rect.Left);
            hash.Add(rect.Top);
            hash.Add(rect.Right);
            hash.Add(rect.Bottom);
            matched++;
            if (string.Equals(className, "ReBarWindow32", StringComparison.Ordinal))
            {
                var taskSw = FindWindowEx(child, IntPtr.Zero, "MSTaskSwWClass", null);
                if (taskSw != IntPtr.Zero && GetWindowRect(taskSw, out var swRect))
                {
                    hash.Add(swRect.Left);
                    hash.Add(swRect.Top);
                    hash.Add(swRect.Right);
                    hash.Add(swRect.Bottom);
                    var taskList = FindWindowEx(taskSw, IntPtr.Zero, "MSTaskListWClass", null);
                    if (taskList != IntPtr.Zero && GetWindowRect(taskList, out var listRect))
                    {
                        hash.Add(listRect.Left);
                        hash.Add(listRect.Top);
                        hash.Add(listRect.Right);
                        hash.Add(listRect.Bottom);
                    }
                }
            }
        }

        if (matched == 0)
            return false;
        fingerprint = hash.ToHashCode();
        return true;
    }

    // The debounce is for expensive UIA reads. A verified button or tray move into
    // our painted pixels must shrink the native region before that timer fires.
    private void RestrictMovingStart(nint tray)
    {
        if (!AvoidTaskbarIcons || _isDragging || !IsVisible || HoldingShell ||
            _fullscreenCoversTaskbar || IsTaskbarPresentationSuspended ||
            _independentDock is not { } dock || dock.Tray != tray ||
            _lastStableSafeRange is not { Orientation: LayoutOrientation.Horizontal } slot ||
            slot.TaskbarHandle != tray || !TryGetConfirmedTaskbarViewport(out var viewport) ||
            slot.DpiScale != viewport.DpiScale || _lastAppliedPaintRegion is not { HasRect: true } paint ||
            paint.WindowHandle != dock.Child)
            return;
        var buttons = TaskbarOccupiedAreaProbe.ReadLiveButtons(tray, viewport.ClientOnScreen, viewport.DpiScale,
            _isSystemTaskbarCentered);
        var limited = buttons.Limit(slot.Range);
        if (limited == slot.Range) return;
        _lastStableSafeRange = slot.Restrict(buttons);
        _expansionProbe = null;
        if (_positionUpdateInProgress || (paint.Left >= limited.Start && paint.Right <= limited.End && limited.Length > 0)) return;
        bool hadSurface = CanPresentCapsule;
        var rect = PositionBar(animationFrame: true);
        ApplyCapsulePaintRegion(dock.Child, rect, viewport.DpiScale);
        UpdateRegionRecovery(dock, hadSurface, _nativePlacement.AwaitingOrder == dock);
        ApplyMediaBarVisibility();
    }

    private bool RefreshTaskbarButtons(IntPtr tray)
    {
        if (IsBackgroundPruned || _isClosing || _isEnvironmentSuspended || tray == IntPtr.Zero || tray != _lastTaskbarHandle ||
            !AvoidTaskbarIcons)
            return false;
        if (HoldingShell) return false; // exit always remeasures this tray
        if (_fullscreenCoversTaskbar && _hasSafePlacement)
        {
            _deferredTaskbarButtonsRefresh = true;
            return false;
        }

        long nowTicks = Stopwatch.GetTimestamp();
        if (TryComputeTaskbarChildBandFingerprint(tray, out var fingerprint))
        {
            bool unchanged = _lastTaskbarButtonsRefreshTicks != 0 && fingerprint == _lastTaskbarChildBandFingerprint;
            var cooldown = ResolveTaskbarButtonsRefreshCooldown(HardwarePerformanceTierPolicy.CurrentTier);
            if (unchanged && TaskbarOccupiedAreaProbe.HasXamlTaskbarHost(tray))
                cooldown = TimeSpan.FromMilliseconds(350);
            if (ShouldSkipTaskbarButtonsRefresh(unchanged, _lastTaskbarButtonsRefreshTicks, nowTicks, cooldown))
            {
                // The outer band can stay fixed while the buttons inside it change.
                // Coalesce these events into one trailing check without restarting its clock.
                if (!_taskbarButtonsSettleTimer.IsEnabled)
                {
                    _taskbarButtonsSettleTimer.Interval = cooldown - Stopwatch.GetElapsedTime(_lastTaskbarButtonsRefreshTicks, nowTicks)
                        + TimeSpan.FromMilliseconds(1);
                    _taskbarButtonsSettleTimer.Start();
                }
                return false;
            }
            // A slow reader must survive a stream of XAML child events.
            // RestrictMovingStart already clipped exposed pixels at input priority.
            if (unchanged && _occupiedAreaService.HasPendingRead(tray))
            {
                if (!_taskbarButtonsSettleTimer.IsEnabled)
                {
                    _taskbarButtonsSettleTimer.Interval = TimeSpan.FromMilliseconds(350);
                    _taskbarButtonsSettleTimer.Start();
                }
                return false;
            }
            _lastTaskbarChildBandFingerprint = fingerprint;
        }

        _lastTaskbarButtonsRefreshTicks = nowTicks;
        _deferredTaskbarButtonsRefresh = false;
        _taskbarButtonsMoved = true;
        _occupiedAreaService.InvalidateCache(tray);
        UpdatePosition();
        return true;
    }

    /// <summary>
    /// 观察 Shell 任务栏的物理矩形。只要矩形仍在变化，就冻结本窗口的尺寸、位置、采样和输入；连续两个样本稳定后再一次性恢复
    /// （含重新断言几何与显隐，因此调用方不需要区分"钩子触发"与"计时器采样"）。
    /// Observes the Shell taskbar's physical rectangle. Any continuing change freezes this window's size, position, sampling, and input;
    /// ordinary work resumes in one step only after two consecutive stable samples, geometry and visibility included, so callers do not have to
    /// tell hook events and timer samples apart.
    /// </summary>
    private void ObserveTaskbarMotion(bool fromSettleTimer = false)
    {
        if (HostUnavailable || IsBackgroundPruned || _capsuleDisabled || _lastTaskbarHandle == IntPtr.Zero)
            return;
        if (_independentDock is { } dock && (!dock.IsCurrent || !IsWindowVisible(dock.Tray)))
        {
            // A popup does not inherit its tray's hide or destruction.
            _taskbarMotionSettleTimer.Stop();
            if (!_taskbarMotionState.IsHidden || _taskbarMotionState.IsMoving)
            {
                var previous = _taskbarMotionState;
                _taskbarMotionState = previous with { IsHidden = true, IsMoving = false };
                ApplyTaskbarPresentationState(previous);
            }
            if (!dock.IsCurrent && !_hostActions.IsEnvironmentRecovering)
                Dispatcher.BeginInvoke(_hostActions.RequestTaskbarHostReload, DispatcherPriority.Background);
            return;
        }
        if (!_taskBarService.TryGetTaskbarRect(_lastTaskbarHandle, out var taskbarRect))
        {
            // A suspended host skips UpdatePosition, so a vanished taskbar cannot be recovered
            // by polling its stale HWND. Leave the fast settle loop and use normal shell recovery.
            _taskbarMotionSettleTimer.Stop();
            if (IsTaskbarPresentationSuspended && !_hostActions.IsEnvironmentRecovering)
                Dispatcher.BeginInvoke(_hostActions.RequestTaskbarHostReload, DispatcherPriority.Background);
            return;
        }
        ObserveTaskbarMotion(taskbarRect, fromSettleTimer);
    }

    private static void PauseMotionSamples(ref TaskbarMotionState state, DispatcherTimer timer)
    {
        timer.Stop();
        if (state.IsMoving)
            state = state with { StableSamples = 0 };
    }

    internal static bool PrepareTaskbarMotionSample(ref TaskbarMotionState state, RECT rect,
        bool fromSettleTimer, DispatcherTimer timer)
    {
        if (TaskbarMotionPolicy.ShouldAdvanceObservation(state, rect, fromSettleTimer))
            return true;

        // A successful GetWindowRect can still report an empty rectangle. Stop 50 ms
        // sampling while unavailable. The slow position tick and WinEvents keep running.
        if (!TaskbarMotionPolicy.IsValid(rect))
        {
            PauseMotionSamples(ref state, timer);
        }
        else if (state.IsMoving && !timer.IsEnabled)
        {
            // A returning tray may have the exact last rectangle. A non-timer observation
            // restarts verification but cannot count toward the two timed stable samples.
            timer.Start();
        }
        return false;
    }

    private void ObserveTaskbarMotion(RECT taskbarRect, bool fromSettleTimer)
    {
        if (IsBackgroundPruned || !PrepareTaskbarMotionSample(ref _taskbarMotionState, taskbarRect,
                fromSettleTimer, _taskbarMotionSettleTimer))
            return;

        var previous = _taskbarMotionState;
        var monitorBounds = _taskBarService.GetTaskbarMonitorBounds(_lastTaskbarHandle, taskbarRect);
        if (monitorBounds.Width <= 0 || monitorBounds.Height <= 0)
        {
            PauseMotionSamples(ref _taskbarMotionState, _taskbarMotionSettleTimer);
            return;
        }
        _taskbarMotionState = TaskbarMotionPolicy.Observe(previous, taskbarRect, monitorBounds);

        if (_taskbarMotionState.IsMoving)
        {
            if (!previous.LastRect.Equals(taskbarRect))
                _skipOccupiedAreaProbeUntilUtc = DateTime.UtcNow + TaskbarMotionProbeCooldown;
            _taskbarMotionSettleTimer.Stop();
            _taskbarMotionSettleTimer.Start();
        }
        else
        {
            _taskbarMotionSettleTimer.Stop();
        }

        if (previous.IsMoving == _taskbarMotionState.IsMoving && previous.IsHidden == _taskbarMotionState.IsHidden)
            return;

        ApplyTaskbarPresentationState(previous);
    }

    // Do not spend the only post-reveal verification tick inside the motion cooldown.
    internal static TimeSpan RevealVerificationDelay(TimeSpan cooldownRemaining) =>
        cooldownRemaining < TaskbarPostRevealVerifyDelay || cooldownRemaining > EnvironmentChangeProbeCooldown ? TaskbarPostRevealVerifyDelay
            : TimeSpan.FromMilliseconds(Math.Ceiling(cooldownRemaining.TotalMilliseconds) + 1);

    private void ApplyTaskbarPresentationState(TaskbarMotionState previous)
    {
        if (IsTaskbarPresentationSuspended)
        {
            if (MediaControl.IsHoldingTrackGap) CommitTaskbarTrackGap();
            ResetShellWatch();
            _expansionConfirmTimer.Stop();
            // 运动开始后旧几何不再有资格恢复可见；必须等稳定矩形重新完成一次 PositionBar 才能显示。
            // Once motion starts the old geometry is no longer eligible for presentation; a stable rectangle must complete PositionBar once before reveal.
            // A captured long press is now driving its own floating window. Keep the
            // original viewport and capture until release, but clear the entire hit region.
            if (CanFinishHiddenPull && _cardPhase == CardPhase.Held && MediaControl.IsMouseCaptured)
            {
                ApplyCapsulePaintRegion(_windowHandle, default, 1);
                return;
            }
            SuspendTaskbarInput();
            _taskbarPostRevealVerifyTimer.Stop();
            StopSizeAnimation();
            UpdateAudioSampling();
            DisposeMetricsSubscription();
            _foregroundSamplingSession.Invalidate(clearDecision: false);
            // Moving the shell is expected when an independent menu gets focus.
            // Let the menu handle dismissal (outside click, Escape or host teardown).
            // In particular the tray can own this same compact flyout.

            if (_taskbarMotionState.IsHidden && !_taskbarMotionState.IsMoving)
            {
                _timer.Interval = TimeSpan.FromMilliseconds(350);
                _taskbarHiddenTrimTimer.Stop();
                _taskbarHiddenTrimTimer.Start();
                if (!previous.IsHidden)
                    AppLogService.Current?.Info("Taskbar", $"任务栏已自动隐藏，宿主暂停 / taskbar auto-hidden; host suspended: {_targetMonitorDeviceId}");
            }
            else
            {
                _taskbarHiddenTrimTimer.Stop();
            }

            // 显隐判据在 ApplyMediaBarVisibility 只有一处：收起、展开与稳定隐藏整段都不呈现宿主。
            // ApplyMediaBarVisibility is the sole visibility authority: the host is not presented anywhere in the hide, reveal, or settled-hidden span.
            ApplyMediaBarVisibility();
            UpdateAudioSampling();
            return;
        }

        _taskbarHiddenTrimTimer.Stop();
        _timer.Interval = ResolvePositionTimerInterval(HardwarePerformanceTierPolicy.CurrentTier);
        if (_lastStableSafeRange is null)
            _skipOccupiedAreaProbeUntilUtc = DateTime.MinValue;
        InvalidateNativeTaskbarPlacement();
        _lastAppliedPaintRegion = null;
        if (previous.IsHidden || previous.IsMoving)
        {
            AppLogService.Current?.Info("Taskbar", $"任务栏动画稳定，宿主恢复 / taskbar motion settled; host resumed: {_targetMonitorDeviceId}");
            _taskbarPostRevealVerifyTimer.Stop();
            _taskbarPostRevealVerifyTimer.Interval = RevealVerificationDelay(RemainingProbeCooldown);
            _taskbarPostRevealVerifyTimer.Start();
        }

        // 先恢复定位、输入区与长度，最后才显示窗口。反过来会先画出收起位置的旧帧，用户看到的就是屏幕边缘卡出一截。
        // Restore placement, input region, and length before making the window visible. Reversing the order paints one old hidden-position frame,
        // which is exactly the sliver seen stuck at the screen edge.
        ResumeOperationalTimers();

        if (_pendingSizeRequest is not null && _appliedOrientation is not null)
        {
            _pendingSizeRequest = null;
            _sizeDeferredForSafeRange = true;
        }

        // 重显后总是先验证寄主客户区；延后的长度由 PositionBar 在安全区间可用时重放。
        // Always verify the revealed host's client viewport; PositionBar replays deferred length once its safe range is ready.
        UpdatePosition();

        ApplyMediaBarVisibility();
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == MenuFrameCursor.Query)
        {
            handled = true;
            ReplyToMenuCursor(hwnd, wParam, lParam);
            return IntPtr.Zero;
        }
        // BUG-1410: after the tray has settled a later Z-order/region change
        // may reach only this popup. Post one coalesced check, never reposition
        // inside WM_WINDOWPOSCHANGED or feed our own repair back into the queue.
        // After a long menu this may be the sole return signal. Re-read the
        // band on the dispatcher even when the old clip has disappeared.
        if (((msg == 0x0047 && !_sizeAnimationFrameCallbackActive) || IsInputSuspensionMessage(hwnd, msg, wParam)) &&
            !_positionUpdateInProgress && !_dockOrderQueue.Repairing &&
            !_isDragging &&
            !HostUnavailable && !IsBackgroundPruned && !_fullscreenCoversTaskbar &&
            !IsTaskbarPresentationSuspended && _independentDock is { } current && current.Child == hwnd &&
            (_shellBand.Holds(current) || (_lastAppliedPaintRegion is { HasRect: true } && CanPresentCapsule)))
            QueueDockOrderRepair(current);
        if (TaskbarHostMessagePolicy.ShouldPreventMouseActivation(msg))
        {
            handled = true;
            return new IntPtr(TaskbarHostMessagePolicy.MaNoActivate);
        }
        if (TaskbarHostMessagePolicy.ShouldReleasePointerCapture(msg, wParam))
        {
            ReleaseAllTaskbarPointerCaptures();
            return IntPtr.Zero;
        }
        if (msg is 0x031A or 0x031E) // WM_THEMECHANGED / WM_DWMCOMPOSITIONCHANGED
            Dispatcher.BeginInvoke(ApplyCapsuleAlphaSurface, DispatcherPriority.ContextIdle);
        // The expanded paint region includes light only. Keep its margin transparent to input.
        if (msg == 0x0084 && !_isDragging && _cardPhase != CardPhase.Held) // WM_NCHITTEST
        {
            if (!CanPresentCapsule || _lastAppliedPaintRegion is not { HasRect: true } ||
                PresentationSource.FromVisual(MediaControl) is null ||
                MediaControl.ActualWidth <= 0 || MediaControl.ActualHeight <= 0)
            {
                handled = true;
                return new IntPtr(-1); // HTTRANSPARENT
            }

            long packed = lParam.ToInt64();
            try
            {
                var screenPoint = new Point(unchecked((short)(packed & 0xFFFF)),
                    unchecked((short)((packed >> 16) & 0xFFFF)));
                if (CornerTarget.IsVisible && MediaControl.IsTaskbarCorner &&
                    new Rect(CornerTarget.RenderSize).Contains(CornerTarget.PointFromScreen(screenPoint)))
                {
                    handled = true;
                    return new IntPtr(1); // HTCLIENT, including the final physical pixel.
                }
                var point = MediaControl.PointFromScreen(screenPoint);
                if (point.X < 0 || point.Y < 0 || point.X >= MediaControl.ActualWidth || point.Y >= MediaControl.ActualHeight)
                {
                    handled = true;
                    return new IntPtr(-1); // HTTRANSPARENT
                }
            }
            catch (InvalidOperationException)
            {
                handled = true;
                return new IntPtr(-1); // HTTRANSPARENT
            }
        }
        if (msg == NativeMethods.WM_MOUSEHWHEEL && !_isClosing)
        {
            long packedWheel = wParam.ToInt64();
            var horizontalDelta = unchecked((short)((packedWheel >> 16) & 0xFFFF));
            var shiftHeld = GlobalWheelGesturePolicy.IsShiftHeld(
                (packedWheel & NativeMethods.MK_SHIFT) != 0,
                (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0);
            if (horizontalDelta != 0 && shiftHeld && MediaControl.TryHandleShiftHorizontalWheel(horizontalDelta))
            {
                handled = true;
                return IntPtr.Zero;
            }
        }
        if (msg == WM_DESTROY)
        {
            CancelCardGesture();
            DismissCapsuleGuide();
            // Native teardown need not pass through OnClosing.
            _isClosing = true;
            _coldProbeCheck.Cancel();
            _shellProbeCheck.Cancel();
            return IntPtr.Zero;
        }
        if (msg == WM_NCDESTROY)
        {
            // Retire pending work before the dispatcher can deliver another media callback.
            _isClosing = true;
            _pendingDock = null;
            _independentDock = null;
            _windowHandle = IntPtr.Zero;
            _dragTail.Stop();
            _isDragging = false;
            _isDragPending = false;
            _isTaskManagerClickPending = false;
            _dragPreview = null;
            _hasPendingDragCursor = false;
            InvalidateNativeTaskbarPlacement();
            _lastAppliedPaintRegion = null;
            _timer.Stop();
            StopSizeAnimation();
            _spectrumTimer.Stop();
            _fullscreenProbeTimer?.Stop();
            DismissGameCapsule();
            CloseFloatingCapsule();
            _taskbarMotionSettleTimer.Stop();
            _taskbarPostRevealVerifyTimer.Stop();
            _taskbarButtonsSettleTimer.Stop();
            _taskbarHiddenTrimTimer.Stop();
            UnregisterTaskbarLocationHook();
            DisposeMetricsSubscription();
            _outputDeviceApplyTimer.Stop();
            _pendingOutputDevice = null;
            _outputSelectionVersion++;
            _quickLaunchApplyTimer.Stop();
            _volumeApplyTimer.Stop();
            _compactFlyout?.Dismiss();
            _foregroundSamplingSession.Invalidate(clearDecision: false);
            return IntPtr.Zero;
        }

        if (_setupComplete &&
            TaskbarHostMessagePolicy.IsTaskbarSettingChange(
                msg,
                wParam,
                msg == TaskbarHostMessagePolicy.WmSettingChange && lParam != IntPtr.Zero
                    ? Marshal.PtrToStringAuto(lParam)
                    : null))
        {
            _isSystemTaskbarCentered = TaskbarAutoPositionPolicy.ReadSystemTaskbarCentered();
            _lastStableSafeRange = null;
            _expansionProbe = null;
            _occupiedAreaService.InvalidateCache();
            if (!_settingLayoutQueued)
            {
                _settingLayoutQueued = true;
                Dispatcher.BeginInvoke(() =>
                {
                    _settingLayoutQueued = false;
                    if (_environmentLayoutQueued) return;
                    if (_isClosing || _isEnvironmentSuspended)
                        return;

                    UpdatePosition();
                }, DispatcherPriority.Input);
            }
        }

        if (_setupComplete && TaskbarHostMessagePolicy.IsEnvironmentChange(msg))
        {
            _foregroundSamplingSession.Invalidate(clearDecision: false);
            // Explorer 重排任务栏期间只使用保守区间，避免同步 UI Automation 探测与 Shell 互相等待。
            // Use the conservative range while Explorer rearranges the taskbar so synchronous
            // UI Automation probing cannot deadlock with the Shell during repeated display changes.
            _skipOccupiedAreaProbeUntilUtc = DateTime.UtcNow + EnvironmentChangeProbeCooldown;
            _occupiedAreaService.InvalidateCache();
            _lastStableSafeRange = null;
            _expansionProbe = null;
            InvalidateNativeTaskbarPlacement();
            ApplyCapsulePaintRegion(_windowHandle, default, 1.0);
            StopSizeAnimation();
            if (_lastDesiredSizeRequest is { } desiredSize)
                _pendingSizeRequest = desiredSize;
            if (!_environmentLayoutQueued)
            {
                _environmentLayoutQueued = true;
                Dispatcher.BeginInvoke(() =>
                {
                    _environmentLayoutQueued = false;
                    if (_isClosing || _isEnvironmentSuspended)
                        return;

                    InvalidateMeasure();
                    InvalidateArrange();
                    InvalidateVisual();
                    UpdateLayout();
                    UpdatePosition();
                }, DispatcherPriority.ContextIdle);
            }
        }

        // Some interface mods (e.g. Nilesoft Shell, Windhawk) collect information from all
        // windows associated with the taskbar, which can freeze the widget and the whole
        // taskbar. Prevent the propagation of these messages, and stop the widget from
        // blocking the taskbar's message processing.
        // Let WPF answer UIA and MSAA client-root requests for this HWND's controls.
        if (TaskbarHostMessagePolicy.ShouldSuppressPropagation(msg, lParam))
        {
            handled = true;
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    // A game on a different screen must not freeze a squeezed record forever.
    private bool WaitingForTaskbarSpace => _expansionProbe is not null || _sizeDeferredForSafeRange ||
        _lastDesiredSizeRequest is { } wanted && CurrentCapsuleLength < RequestedCapsuleLength(wanted, wanted.Orientation);

    private void PositionTimer_Tick(object? sender, EventArgs e)
    {
        if (_isClosing || _isEnvironmentSuspended || IsBackgroundPruned)
            return;

        ObserveTaskbarMotion();
        if (IsTaskbarPresentationSuspended)
            return;

        // Check the real region before the fullscreen shortcut. A safe slot can outlive
        // an empty or replaced clip, including on the monitor next to a fullscreen game.
        if (!_isDragging && _lastAppliedPaintRegion is { } cached && cached.WindowHandle == _windowHandle &&
            !MatchesNativePaintRegion(cached))
            InvalidateLostPaint();

        if (!_isDragging && _lastAppliedPaintRegion is { HasRect: true } && CanPresentCapsule)
        {
            ApplyMediaBarVisibility(verifyNative: true);
            // A style notification can precede the end of tray motion or an
            // icon measurement. The ordinary position tick can now retry it.
            if (!HoldingShell && _independentDock is { } active && HasTransparentInput(active.Child))
                QueueDockOrderRepair(active);
        }

        // A fullscreen application on the other monitor can regain focus
        // before this taskbar returns. Keep its ordinary recovery tick alive.
        if (_fullscreenGameFocused && _hasSafePlacement && _pendingSizeRequest is null &&
            (_fullscreenCoversTaskbar || !WaitingForTaskbarSpace) &&
            !HoldingShell && !_taskbarButtonsMoved && _nativePlacement.AwaitingOrder is null)
        {
            if (_independentDock is { } dock && IsVisible && !_isDragging)
                TaskbarDockService.AlignIndependent(dock, default, move: false);
            if (!_isDragging && CanPresentCapsule && _lastAppliedPaintRegion is not { HasRect: true })
                UpdatePosition();
            return;
        }

        if (!_isDragging &&
            RemainingProbeCooldown <= TimeSpan.Zero &&
            _pendingSizeRequest is { } request &&
            _appliedOrientation is { } orientation)
        {
            _pendingSizeRequest = null;
            ApplyDesiredSizeRequest(request, orientation);
        }

        UpdatePosition();
        // 周期背景采样按性能档位预算节流（High ~4.5s / Balanced ~6s / Efficiency ~10s）；窗口加载、移动或主题切换仍立即采样。
        // Throttle periodic backdrop re-sampling to the active tier budget; load, resize, and theme changes still sample immediately.
        double timerMs = Math.Max(500.0, _timer.Interval.TotalMilliseconds);
        int ticksPerBackgroundSample = Math.Max(1, (int)Math.Round(
            HardwarePerformanceTierPolicy.CurrentBudget.BackgroundSampleIntervalMs / timerMs));
        if (++_foregroundSampleTickCounter >= ticksPerBackgroundSample)
        {
            _foregroundSampleTickCounter = 0;
            _foregroundSamplingSession.RequestRefresh();
        }
    }

    private void OccupiedAreaService_SafeRangesUpdated(object? sender, TaskbarSafeRangesUpdatedEventArgs e)
    {
        if (_isClosing || IsBackgroundPruned || e.TaskbarHandle != _lastTaskbarHandle)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosing && !_isEnvironmentSuspended && e.TaskbarHandle == _lastTaskbarHandle)
                UpdatePosition();
        }, DispatcherPriority.Input);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= Window_Loaded;
        SetupWindow();
        _setupComplete = true;
        if (!_capsuleDisabled)
            Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
    }

    #region TaskBar Layout&Position

    private void SetupWindow()
    {
        try
        {
            _lastTaskbarHandle = _taskBarService.GetSelectedTaskbarHandle(_targetMonitorDeviceId, out _);
            ApplyLayoutSettings(SettingsManager.Current.WindowMode, SettingsManager.Current.LayoutOrientationMode, _lastTaskbarHandle);
            SyncCapsuleVisibility();
            if (_capsuleDisabled)
                return;

            // Show() creates the HWND before Loaded. It must not act as an anchor or
            // remain visible on the desktop while Explorer is absent or busy.
            ApplyMediaBarVisibility();
            RegisterTaskbarLocationHook(_lastTaskbarHandle);
            RequestDock(_lastTaskbarHandle);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    // Startup, delayed Explorer creation and re-enabling a parked host share one pending request.
    // The normal position timer retries a timeout. Media/size notifications must not flood a busy tray.
    private void RequestDock(IntPtr tray)
    {
        if (_pendingDock != null || HostUnavailable || _capsuleDisabled || tray == IntPtr.Zero ||
            Environment.TickCount64 < _retryDockAfter)
            return;

        InvalidateNativeTaskbarPlacement();
        _lastAppliedPaintRegion = null;
        SetSafePlacement(false);
        _pendingDock = new object();
        _ = CompleteDockAsync(_windowHandle, tray, _pendingDock);
    }

    private async Task CompleteDockAsync(IntPtr child, IntPtr tray, object request)
    {
        bool Current() => _pendingDock == request && !HostUnavailable && !_capsuleDisabled &&
            SettingsManager.Current.TaskbarBarEnabled && _windowHandle == child && _lastTaskbarHandle == tray;

        try
        {
            var target = TaskbarDockService.DockBinding.Capture(child, tray);
            bool attached = await _taskBarService.DockWindowAsync(child, tray, Current);
            if (!Current() || (attached && !target.IsCurrent))
                return;

            if (!attached)
            {
                _retryDockAfter = Environment.TickCount64 + TaskbarRecoveryPolicy.RetryDelayMilliseconds;
                ApplyMediaBarVisibility();
                return;
            }

            // An app can already be fullscreen when Melos starts or Explorer rebinds.
            if (!IsBackgroundPruned) ProbeFullscreenForeground();
            _independentDock = target;
            AppLogService.Current?.Info("Taskbar", "Independent input host ready.");
            ApplyCapsuleAlphaSurface();
            ObserveTaskbarMotion();
            if (!IsTaskbarPresentationSuspended && !_hostActions.IsEnvironmentRecovering)
                CalculateAndSetPosition(tray, child);
        }
        catch (Exception ex)
        {
            if (Current())
            {
                _retryDockAfter = Environment.TickCount64 + TaskbarRecoveryPolicy.RetryDelayMilliseconds;
                AppLogService.Current?.Warn("Taskbar", $"Docking failed: {ex.Message}");
            }
        }
        finally
        {
            if (_pendingDock == request)
                _pendingDock = null;
        }
    }

    private void UpdatePosition()
    {
        if (!_setupComplete || HostUnavailable || IsBackgroundPruned || _isDragging || IsTaskbarPresentationSuspended || _hostActions.IsEnvironmentRecovering)
        {
            // Explorer 正在恢复时不更新旧宿主位置。
            // Do not reposition the old host while Explorer is recovering.
            return;
        }

        if (!SettingsManager.Current.TaskbarBarEnabled)
            return;

        try
        {
            var interop = new WindowInteropHelper(this);
            IntPtr taskbarHandle = _taskBarService.GetSelectedTaskbarHandle(
                _targetMonitorDeviceId, out _);
            if (taskbarHandle != _lastTaskbarHandle)
            {
                _pendingDock = null;
                _retryDockAfter = 0;
                _taskbarMotionState = default;
                InvalidateNativeTaskbarPlacement();
                SetSafePlacement(false);
                if (_independentDock.HasValue)
                {
                    ApplyMediaBarVisibility();
                    _independentDock = null;
                }
                RegisterTaskbarLocationHook(taskbarHandle);
            }
            _lastTaskbarHandle = taskbarHandle;

            ApplyLayoutSettings(SettingsManager.Current.WindowMode, SettingsManager.Current.LayoutOrientationMode, taskbarHandle);

            if (interop.Handle == IntPtr.Zero)
            {
                // Our local HWND has been retired; let MainWindow recreate the window.
                if (_hostActions.IsEnvironmentRecovering)
                    return;

                _timer.Stop();

                Dispatcher.BeginInvoke(_hostActions.RecreateTaskbarWindow, DispatcherPriority.Background);

                return;
            }

            if (_pendingDock != null || taskbarHandle == IntPtr.Zero)
                return;
            if (_independentDock is not { } dock)
            {
                RequestDock(taskbarHandle);
                return;
            }
            if (!dock.IsCurrent || dock.Tray != taskbarHandle)
            {
                Dispatcher.BeginInvoke(_hostActions.RequestTaskbarHostReload, DispatcherPriority.Background);
                return;
            }

            if (taskbarHandle != IntPtr.Zero && interop.Handle != IntPtr.Zero)
            {
                var child = interop.Handle;
                int revision = _nativePlacement.Revision;
                Dispatcher.BeginInvoke(() =>
                {
                    if (revision == _nativePlacement.Revision)
                        CalculateAndSetPosition(taskbarHandle, child);
                }, _nativePlacement.AwaitingOrder == dock || _blockedDock == dock || HoldingShell ||
                    _verifyShellDock == dock || _taskbarButtonsMoved
                    ? DispatcherPriority.Input : DispatcherPriority.Background);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private void CalculateAndSetPosition(IntPtr taskbarHandle, IntPtr taskbarWindowHandle)
    {
        // A queued UpdatePosition may outlive its host or its tray. Reject it before any native work.
        if (HostUnavailable || IsBackgroundPruned || IsTaskbarPresentationSuspended ||
            taskbarHandle == IntPtr.Zero || taskbarWindowHandle == IntPtr.Zero ||
            taskbarHandle != _lastTaskbarHandle || taskbarWindowHandle != _windowHandle ||
            _independentDock is not { } dock || dock.Tray != taskbarHandle || !dock.IsCurrent)
            return;
        // Prevent overlapping updates - if a previous update is still running, skip this tick.
        if (_positionUpdateInProgress)
            return;
        _positionUpdateInProgress = true;

        try
        {
            // get DPI scaling
            double dpiScale = _taskBarService.GetTaskbarDpiScale(taskbarHandle);

            // Guard against invalid DPI (e.g. stale handle during explorer restart)
            if (!double.IsFinite(dpiScale) || dpiScale <= 0)
            {
                RetryUnconfirmedTaskbarPlacement();
                return;
            }

            if (!_taskBarService.TryGetTaskbarRect(taskbarHandle, out RECT taskbarRect))
            {
                RetryUnconfirmedTaskbarPlacement();
                return;
            }

            // The delayed first attach can bypass SetupWindow, and a queued placement can
            // beat the next shell location event. Check this same sample before resizing.
            if (!_taskbarMotionState.HasObservation || !_taskbarMotionState.LastRect.Equals(taskbarRect))
                ObserveTaskbarMotion(taskbarRect, fromSettleTimer: false);
            if (HostUnavailable || IsTaskbarPresentationSuspended)
                return;
            if (HoldForSystemMenu(dock))
            {
                // A Shell overlay alone must not revoke a warm hit region. A real
                // geometry/DPI change still invalidates the old coordinates.
                if (_confirmedTaskbarViewport is { } prior &&
                    (!TryReadTaskbarPlacement(_taskBarService, dock, taskbarRect, out var current, out var child) ||
                     prior.DpiScale != dpiScale || !prior.ClientOnScreen.Equals(current) ||
                     !IsChildRectAlignedWithTaskbar(child, current)))
                    RetryUnconfirmedTaskbarPlacement();
                return;
            }
            bool retrying = _nativePlacement.AwaitingOrder == dock;
            var before = _confirmedTaskbarViewport;
            int revision = _nativePlacement.Revision;
            if (!_taskbarMotionState.HasObservation || !_taskbarMotionState.LastRect.Equals(taskbarRect) ||
                !ConfirmNativeTaskbarPlacement(taskbarHandle, taskbarWindowHandle, taskbarRect, dpiScale))
            {
                // Start may have opened inside the native reposition itself.
                // A retained clip is never permission to reveal a hidden HWND.
                if (_independentDock == dock && IsVisible && IsWindowVisible(dock.Child) && _hasSafePlacement &&
                    before is { } proof && _lastAppliedPaintRegion is { HasRect: true } clipped &&
                    clipped.WindowHandle == dock.Child && HoldForSystemMenu(dock) &&
                    TryReadTaskbarPlacement(_taskBarService, dock, taskbarRect, out var current, out var child) &&
                    proof == new TaskbarClientViewport(dock.Child, dock.Tray, current, dpiScale) &&
                    IsChildRectAlignedWithTaskbar(child, current) && MatchesNativePaintRegion(clipped) &&
                    revision == _nativePlacement.Revision)
                {
                    _confirmedTaskbarViewport = proof;
                    return;
                }
                if (revision == _nativePlacement.Revision && _independentDock == dock && dock.IsCurrent &&
                    IsWindowVisible(dock.Tray) && !HoldingShell &&
                    !TaskbarDockService.IsTrayElevatedBand(dock.Tray, dock.Child) && !TaskbarDockService.HasConfirmedOrder(dock))
                    ReportDockOrderBlock(dock);
                RetryUnconfirmedTaskbarPlacement();
                return;
            }

            if (_dockOrderDeferred)
            {
                if (HoldForSystemMenu(dock)) return;
                ReportDockOrderBlock(dock);
            }
            else if (_blockedDock == dock)
            {
                // Works for visible, collapsed and timer-driven recovery alike.
                // No cached clip is restored. PositionBar rechecks the live Start
                // boundary and the usual stale-range deadline still applies.
                _blockedDock = null;
                _occupiedAreaService.WakeAfterShellChange(dock.Tray, _shellProbeCheck);
                ScheduleShellExitCheck(dock, restored: true);
            }

            // Place the bar on the canvas and clip the window to it
            bool hadSurface = IsVisible && CanPresentCapsule;
            RECT barRect = PositionBar();
            ApplyCapsulePaintRegion(taskbarWindowHandle, barRect, dpiScale);
            UpdateRegionRecovery(dock, hadSurface, retrying);
            // 首次占用区探测完成前宿主保持隐藏；发布事件会立即重跑定位并在安全几何落地后显示。
            // Keep the host hidden until its first occupancy probe completes; publication immediately repositions and reveals it after safe geometry lands.
            ApplyMediaBarVisibility();
            ReserveMenuFrame(dock);
            ReportDockRecovery(dock);
        }
        finally
        {
            _positionUpdateInProgress = false;
        }
    }

    private void UpdateRegionRecovery(TaskbarDockService.DockBinding dock, bool hadSurface, bool retrying)
    {
        if (_independentDock != dock) return;
        if ((hadSurface || retrying) && _lastAppliedPaintRegion is not { HasRect: true } &&
            CanRemeasureAfterShell && !IsTaskbarPresentationSuspended && !_fullscreenCoversTaskbar)
        {
            _nativePlacement.AwaitRegionRecovery(dock);
            // Only losing a visible surface starts a burst. Repeated misses
            // wait for the next publication, ordinary timer or shell event.
            if (hadSurface && _pressedDock != dock) BeginDockOrderChecks(dock);
        }
        else
        {
            if ((retrying || hadSurface) && CanPresentCapsule && _lastAppliedPaintRegion is { HasRect: true } &&
                (!IsVisible || !IsWindowVisible(dock.Child)))
                _nativePlacement.AwaitRegionRecovery(dock);
            else
                _nativePlacement.EndRegionRecovery();
        }
    }

    internal static bool MatchesNativePaintRegion(
        (IntPtr WindowHandle, bool HasRect, int Left, int Top, int Right, int Bottom) cached)
    {
        int shape = NativeMethods.ReadCapsuleRegion(cached.WindowHandle, out var bounds);
        const int empty = 1, rectangle = 2;
        return !cached.HasRect ? shape == empty :
            shape == rectangle && bounds.Left == cached.Left && bounds.Top == cached.Top &&
            bounds.Right == cached.Right && bounds.Bottom == cached.Bottom;
    }

    // The layout engine sizes MainBorder in monitor DIPs. Scaling just the host width
    // clips that fixed-width child when Explorer and WPF have different DPI contexts.
    // The compositor can have a correct HWND while the root visual still has its
    // compact startup constraint. Reconcile in WPF's actual DPI, not the tray DPI.
    internal static void ReconcileCanvasHostSize(FrameworkElement root, int width, int height, double sx, double sy)
    {
        if (width <= 0 || height <= 0 || !(sx > 0 && sy > 0)) return;
        if (Math.Abs(root.Width * sx - width) > .5)
            root.SetCurrentValue(WidthProperty, width / sx);
        if (Math.Abs(root.Height * sy - height) > .5)
            root.SetCurrentValue(HeightProperty, height / sy);
    }

    internal static void ApplyCapsuleDpi(FrameworkElement control, int width, int height,
        double monitor, double canvasX, double canvasY)
    {
        double sx = monitor / canvasX, sy = monitor / canvasY;
        var current = control.LayoutTransform.Value;
        if (Math.Abs(current.M11 - sx) > .00001 || Math.Abs(current.M22 - sy) > .00001)
        {
            if (sx == 1 && sy == 1) control.ClearValue(LayoutTransformProperty);
            else
            {
                var scale = new ScaleTransform(sx, sy);
                scale.Freeze();
                control.LayoutTransform = scale;
            }
        }
        double targetWidth = width / monitor, targetHeight = height / monitor;
        bool widthChanged = !double.IsFinite(control.Width) || Math.Abs(control.Width - targetWidth) > .001;
        bool heightChanged = !double.IsFinite(control.Height) || Math.Abs(control.Height - targetHeight) > .001;
        if (widthChanged) control.Width = targetWidth;
        if (heightChanged) control.Height = targetHeight;
        // An arrange-only pass uses the previous DesiredSize as its clipping slot.
        // Remeasure just the owning canvas; let WPF batch the layout for this frame.
        if ((widthChanged || heightChanged) && VisualTreeHelper.GetParent(control) is Canvas host)
            host.InvalidateMeasure();
    }

    private RECT PositionBar(bool animationFrame = false)
    {
        // Resize/replay frames cannot mark a safe layout or reveal stale geometry on their own.
        // The canvas and occupancy budget share the verified taskbar client origin, dimensions and DPI.
        if (!TryGetConfirmedTaskbarViewport(out var viewport))
        {
            SetSafePlacement(false);
            return default;
        }

        var taskbarRect = viewport.ClientOnScreen;
        double dpiScale = viewport.DpiScale;
        int taskbarWidth = taskbarRect.Right - taskbarRect.Left;
        int taskbarHeight = taskbarRect.Bottom - taskbarRect.Top;

        var canvas = MediaControl.CurrentLayout?.Canvas;
        double barWidth = canvas?.Width ?? 300;
        var orientation = _appliedOrientation ?? LayoutOrientation.Horizontal;
        double barHeight = canvas?.Height ?? (orientation == LayoutOrientation.Horizontal ? TaskbarHorizontalLayout.HeightDip : 44);
        var preferredRange = GetPreferredSafeRange(viewport, orientation, out var safePlacementResolved, animationFrame);
        // A complete cover must fit on both axes. A narrow auto-hide sliver is not a usable sidebar.
        if (orientation == LayoutOrientation.Vertical && taskbarWidth / dpiScale < TaskbarVerticalLayout.MinimumCoverHeightDip)
            preferredRange = default;
        if (!animationFrame && orientation == LayoutOrientation.Vertical)
        {
            _lengthConstraints.ClearLength(this);
            if (safePlacementResolved || preferredRange.Length == 0)
                ReportTaskbarLayout(preferredRange.Length / dpiScale);
        }
        if (!safePlacementResolved || preferredRange.Length == 0)
        {
            // A confirmed empty slot hides the capsule. A probe still in flight returns
            // a non-empty fallback, so it must not overwrite the last measured budget.
            if (orientation == LayoutOrientation.Horizontal && preferredRange.Length == 0)
                _lengthConstraints.Update(this, MediaControl.MinimumPrimaryLength, 0);
            SetSafePlacement(false);
            _sizeDeferredForSafeRange = true;
            if (_sizeAnimationFrameCallbackActive || _capsuleResizeDelayTimer.IsEnabled)
                StopSizeAnimation();
            return default;
        }
        preferredRange = ResolveCornerRange(preferredRange, dpiScale, CornerMinimumWidth(viewport), out bool corner);
        if (MediaControl.IsTaskbarCorner != corner)
        {
            MediaControl.SetTaskbarCorner(corner);
            ReportTaskbarLayout();
            // Refit thickness once, outside the placement pass. Do not change the stored scale.
            Dispatcher.BeginInvoke(UpdatePosition, DispatcherPriority.Background);
        }
        var maximumPrimary = preferredRange.Length / dpiScale;
        if (orientation == LayoutOrientation.Vertical)
            maximumPrimary = MediaControl.FitVerticalSlot(barWidth, maximumPrimary);
        if (orientation == LayoutOrientation.Horizontal)
            _lengthConstraints.Update(this, MediaControl.MinimumPrimaryLength, maximumPrimary);
        double currentPrimary = orientation == LayoutOrientation.Horizontal ? barWidth : barHeight;
        double fittedPrimary = Math.Min(currentPrimary, maximumPrimary);
        bool probeSettled = !AvoidTaskbarIcons || RemainingProbeCooldown <= TimeSpan.Zero;
        if (!animationFrame && !_isDragging && probeSettled &&
            _lastDesiredSizeRequest is { } request && request.Orientation == orientation &&
            (_sizeDeferredForSafeRange ||
             Math.Min(maximumPrimary, RequestedCapsuleLength(request, orientation)) > _capsuleResize.RequestedLength + 0.01))
        {
            // The coordinator caps its pending target when icons consume space. Replay the
            // original content or fixed-size target when space returns without a media event.
            SetCapsuleSizeTarget(request with { IsForcedRefresh = false }, orientation, maximumPrimary);
            fittedPrimary = _capsuleResize.Value;
            ScheduleCapsuleMotion();
        }
        else
            _capsuleResize.RestrictMaximum(maximumPrimary);

        if (Math.Abs(currentPrimary - fittedPrimary) > 0.01)
        {
            ApplyPrimaryLength(fittedPrimary);
            canvas = MediaControl.CurrentLayout?.Canvas;
            barWidth = canvas?.Width ?? barWidth;
            barHeight = canvas?.Height ?? barHeight;
        }
        bool isVertical = _appliedOrientation == LayoutOrientation.Vertical;
        if (!isVertical) barHeight = TaskbarRestMetrics.FittedHeight(barWidth, barHeight);
        int physicalWidth = FitPhysicalPixels(barWidth, dpiScale, isVertical ? taskbarWidth : preferredRange.Length);
        int physicalHeight = FitPhysicalPixels(barHeight, dpiScale, isVertical ? preferredRange.Length : taskbarHeight);
        bool fillCorner = corner && SettingsManager.Current.TaskbarExperience.FillCornerHeight;
        if (fillCorner) physicalHeight = taskbarHeight;

        int primaryLength = isVertical ? taskbarHeight : taskbarWidth;
        int primarySize = isVertical ? physicalHeight : physicalWidth;
        int crossLength = isVertical ? taskbarWidth : taskbarHeight;
        int crossSize = isVertical ? physicalWidth : physicalHeight;

        var edgePadding = ResolveEdgePaddingPixels(dpiScale);
        var storedDock = SettingsManager.Current.DockFor(_targetMonitorDeviceId, dpiScale);
        var placementOffset = _isDragging && _dragPreview is { } drag
            ? drag.ManualPadding
            : ResolvePlacementOffset(storedDock.Position, _resolvedPosition,
                storedDock.ManualPadding, preferredRange, primaryLength, dpiScale, corner);
        var placement = TaskbarBarPlacementCalculator.Calculate(
            primaryLength,
            primarySize,
            crossLength,
            crossSize,
            preferredRange,
            _resolvedPosition,
            placementOffset,
            SettingsManager.Current.TaskbarBarCrossAxisOffsetDip,
            dpiScale,
            edgePadding);
        var primaryPos = corner ? 0 : placement.Primary;
        var crossPos = corner ? Math.Max(0, (crossLength - crossSize + 1) / 2) : placement.Cross;

        // Canvas coordinates and control size use WPF's actual HwndSource DPI so physical pixel placement
        // from TaskbarBarPlacementCalculator lands 1:1 even on mixed-DPI secondary taskbars.
        var (canvasDpiX, canvasDpiY) = ResolveCanvasDpiScale(dpiScale);
        if (!_isDragging && IsLoaded && _confirmedTaskbarViewport == viewport)
            ReconcileCanvasHostSize(this, taskbarWidth, taskbarHeight, canvasDpiX, canvasDpiY);
        var controlLeftPx = isVertical ? crossPos : primaryPos;
        var controlTopPx = isVertical ? primaryPos : crossPos;
        MediaControl.SetScreenEdges(new CapsuleOutline(
            controlLeftPx == 0 && CurrentTaskbarEdge != TaskbarEdge.Right,
            controlTopPx == 0 && CurrentTaskbarEdge != TaskbarEdge.Bottom,
            controlLeftPx + physicalWidth >= taskbarWidth && CurrentTaskbarEdge != TaskbarEdge.Left,
            controlTopPx + physicalHeight >= taskbarHeight && CurrentTaskbarEdge != TaskbarEdge.Top));
        double targetLeft = controlLeftPx / canvasDpiX;
        double targetTop = controlTopPx / canvasDpiY;
        ApplyCapsuleDpi(MediaControl, physicalWidth, physicalHeight, dpiScale, canvasDpiX, canvasDpiY);
        if (!double.IsFinite(Canvas.GetLeft(MediaControl)) || Math.Abs(Canvas.GetLeft(MediaControl) - targetLeft) > 0.001)
            Canvas.SetLeft(MediaControl, targetLeft);
        if (!double.IsFinite(Canvas.GetTop(MediaControl)) || Math.Abs(Canvas.GetTop(MediaControl) - targetTop) > 0.001)
            Canvas.SetTop(MediaControl, targetTop);
        bool cornerButton = fillCorner && SettingsManager.Current.TaskbarExperience.FullLayerEnabled;
        CornerTarget.Visibility = cornerButton ? Visibility.Visible : Visibility.Collapsed;
        MediaControl.HasCornerTarget = cornerButton;
        if (cornerButton)
        {
            // Use the verified client bottom, not the work area or the rounded capsule edge.
            CornerTarget.Width = 12 * dpiScale / canvasDpiX;
            CornerTarget.Height = 12 * dpiScale / canvasDpiY;
            Canvas.SetTop(CornerTarget, taskbarHeight / canvasDpiY - CornerTarget.Height);
            Canvas.SetLeft(CornerTarget, 0);
        }
        // BUG-1425: only the current painted capsule is available for light.
        // Neither the rest of the taskbar nor the resize envelope is free space.
        var targetExteriorBounds = new Rect(0, 0, physicalWidth / dpiScale, physicalHeight / dpiScale);
        if (_lastExteriorPaintBounds != targetExteriorBounds)
        {
            _lastExteriorPaintBounds = targetExteriorBounds;
            MediaControl.SetExteriorPaintBounds(targetExteriorBounds);
        }
        // 只有实际画布坐标与尺寸都写入后，安全区间才算真正落地；单纯查询最大长度不能提前放行窗口显示。
        // A safe range counts as applied only after the actual canvas coordinates and size have landed; a maximum-length query must not reveal the window early.
        SetSafePlacement(true);

        // Only the native clip uses the larger size. Canvas geometry and WM_NCHITTEST stay exact.
        if (_capsuleResize.IsAnimating && !_isDragging)
        {
            int extent = Math.Min(preferredRange.Length, (int)Math.Round(_capsuleResize.PaintLength * dpiScale));
            if (extent > primarySize)
            {
                primaryPos = TaskbarBarPlacementCalculator.Calculate(
                    primaryLength, extent, crossLength, crossSize, preferredRange, _resolvedPosition,
                    placementOffset, SettingsManager.Current.TaskbarBarCrossAxisOffsetDip, dpiScale, edgePadding).Primary;
                if (isVertical) physicalHeight = extent;
                else physicalWidth = extent;
            }
        }
        if (corner)
            return new RECT { Left = 0, Top = crossPos, Right = physicalWidth, Bottom = crossPos + physicalHeight };
        return new RECT
        {
            Left = isVertical ? crossPos : primaryPos,
            Top = isVertical ? primaryPos : crossPos,
            Right = (isVertical ? crossPos : primaryPos) + physicalWidth,
            Bottom = (isVertical ? primaryPos : crossPos) + physicalHeight
        };
    }

    #endregion

    #region SMTC

    /// <summary>
    /// 在任务栏宿主上应用媒体快照并安排位置刷新。
    /// Applies a media snapshot to the taskbar host and schedules repositioning.
    /// </summary>
    /// <param name="snapshot">不可变媒体快照 / Immutable media snapshot.</param>
    public void ApplySnapshot(MediaSnapshot snapshot) => ApplySnapshotCore(snapshot, fromMediaSession: false);

    internal void ApplyMediaSessionSnapshot(MediaSnapshot snapshot) => ApplySnapshotCore(snapshot, fromMediaSession: true);

    private void ApplySnapshotCore(MediaSnapshot snapshot, bool fromMediaSession)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplySnapshotCore(snapshot, fromMediaSession), DispatcherPriority.Background);
            return;
        }

        if (_isClosing || _isEnvironmentSuspended)
            return;

        // A worker's queued empty sample may be overtaken by a replacement
        // already published on the UI thread. Do not retire that new owner.
        if (fromMediaSession && _mediaSessions.CurrentSnapshot is { } published && !ReferenceEquals(snapshot, published))
            return;

        var wasConnected = _lastSnapshot.IsConnected;
        bool trackChanged = _lastSnapshot.Title != snapshot.Title || _lastSnapshot.Artist != snapshot.Artist;
        bool sourceChanged = !string.Equals(_lastSnapshot.SourceId, snapshot.SourceId, StringComparison.OrdinalIgnoreCase) ||
                             !string.Equals(_lastSnapshot.SourceName, snapshot.SourceName, StringComparison.OrdinalIgnoreCase);
        bool appearanceChanged = wasConnected != snapshot.IsConnected || sourceChanged ||
                                 !ReferenceEquals(_lastSnapshot.Artwork, snapshot.Artwork);
        bool startedPlaying = snapshot.IsConnected && snapshot.IsPlaying && (!wasConnected || !_lastSnapshot.IsPlaying);
        bool spectrumSourceChanged = sourceChanged || wasConnected != snapshot.IsConnected ||
                                     _lastSnapshot.IsPlaying != snapshot.IsPlaying;
        bool menuChange = appearanceChanged || trackChanged || spectrumSourceChanged ||
            (!_lastSnapshot.IsPlaying && snapshot.Position != _lastSnapshot.Position);
        _lastSnapshot = snapshot;
        if (menuChange) ScheduleMenuPlayback(settle: true);
        if (spectrumSourceChanged)
        {
            // All taskbars read the same selected player. Never let a retained
            // track-gap frame or a preview keep an old set of bars moving.
            _audioMonitorService.SelectTaskbarPlayer(_mediaSessions.CurrentSnapshot);
            if (MediaControl.IsSpectrumPresented)
            {
                MediaControl.ResetSpectrumPresentation();
                _nextSpectrumSample = 0;
                UpdateAudioSampling();
            }
        }
        var overlay = SettingsManager.Current.TaskbarExperience;
        bool noticeChanged = overlay.TrackNoticeOnly && snapshot.IsPlaying && (trackChanged || sourceChanged);
        if ((startedPlaying || noticeChanged) && _fullscreenGameFocused && _gameCapsule == null &&
            (_floating == null || overlay.GameModeEnabled) && overlay.OverlayEnabled &&
            _fullscreenProbeTimer.IsEnabled && _fullscreenProbeTimer.Interval == FullscreenPollInterval)
        {
            // Recheck foreground and monitor ownership before showing anything on resume.
            _fullscreenProbeTimer.Interval = FullscreenChangeDelay;
        }
        if (!snapshot.IsConnected)
        {
            _gameCapsule?.DeferDisconnect();
            _floating?.DeferManualDisconnect();
        }
        else
        {
            _gameCapsule?.Update(snapshot, !fromMediaSession);
            _floating?.Update(snapshot, !fromMediaSession);
            _pulling?.Update(snapshot, !fromMediaSession);
        }
        if (_peekWindow is not null && (appearanceChanged || trackChanged))
            RefreshCardPeek();
        if (wasConnected != snapshot.IsConnected || sourceChanged)
        {
            _volume.Reset();
            ClearTaskbarVolumeFeedback();
        }
        if (snapshot.IsConnected && !wasConnected)
        {
            _quickLaunchApplyTimer.Stop();
            _pendingQuickLaunch = null;
            _compactFlyout?.Dismiss();
        }

        // The tray's compact menu still needs the current source and volume generation while hidden.
        if (_capsuleDisabled || !SettingsManager.Current.TaskbarBarEnabled)
        {
            MediaControl.EndTrackGap();
            return;
        }

        if (snapshot.IsConnected && (!wasConnected || sourceChanged))
        {
            RefreshSlotForMediaStart(snapshot);
            PrefetchCurrentMediaVolumeAsync(_wheelVolumeGeneration);
        }
        if (!_timer.IsEnabled && !IsBackgroundPruned && !IsTaskbarPresentationSuspended)
            _timer.Start();

        // Only defer the taskbar's empty frame. The real owner, volume,
        // game and floating UI have already updated.
        if (fromMediaSession && (!snapshot.IsConnected || string.IsNullOrWhiteSpace(snapshot.Title)) &&
            IsVisible && !_fullscreenCoversTaskbar && !IsTaskbarPresentationSuspended && !_isDragging && !_isDragPending &&
            MediaControl.TryHoldTrackGap(snapshot, _mediaSessions.HasManualSelection, CommitTaskbarTrackGap,
                _mediaSessions.BrowserRecheckDelay))
            return;

        ApplyTaskbarMediaFrame(snapshot, fromMediaSession, wasConnected, appearanceChanged, trackChanged);
    }

    private void RefreshSlotForMediaStart(MediaSnapshot snapshot)
    {
        // Starting a player can move Start/Search even if the tray rectangle
        // stayed put. A gap in the same player's data is not a button move.
        if (MediaControl.IsRestoringTrackGap(snapshot) || !AvoidTaskbarIcons || _lastTaskbarHandle == IntPtr.Zero)
            return;
        _taskbarButtonsMoved = true;
        _expansionProbe = null;
        _occupiedAreaService.InvalidateCache(_lastTaskbarHandle);
    }

    private void CommitTaskbarTrackGap()
    {
        if (HostUnavailable || _capsuleDisabled || !SettingsManager.Current.TaskbarBarEnabled)
        {
            MediaControl.EndTrackGap();
            return;
        }
        var frame = MediaControl.MayHoldTrackGap(_mediaSessions.HasManualSelection)
            ? _lastSnapshot : MediaSnapshot.Disconnected;
        if (IsBackgroundPruned || IsTaskbarPresentationSuspended || _fullscreenCoversTaskbar)
        {
            // Settle the idle policy without queuing a placement or a reveal
            // on a suspended display. A hidden-at-idle window must lose its hit area.
            MediaControl.UpdateSongInfo(frame);
            if (MediaControl.ShouldHideTaskbarWindow) ApplyMediaBarVisibility();
            return;
        }
        ApplyTaskbarMediaFrame(frame, fromMediaSession: false, wasConnected: true,
            appearanceChanged: true, trackChanged: true);
    }

    private void ApplyTaskbarMediaFrame(MediaSnapshot snapshot, bool fromMediaSession, bool wasConnected,
        bool appearanceChanged, bool trackChanged)
    {
        bool hidBar = MediaControl.ShouldHideTaskbarWindow;
        bool showedMetrics = MediaControl.IsPerformanceComponentVisible;
        bool neededRimRegion = MediaControl.NeedsExteriorRimLightRegion;
        // Delegate UI update to the original media control and its taskbar-only overlay.
        if (!fromMediaSession || !MediaControl.TryApplyTimelineSnapshot(snapshot))
            MediaControl.UpdateSongInfo(snapshot);
        // A timeline tick must not snap an in-flight hover fade or recreate the artwork shadow.
        if (appearanceChanged)
            MediaControl.ApplyAppearanceSettings();
        // 新宿主构造时仍是断开快照；若性能组件没有配置为“无媒体时保留”，构造阶段不会取得指标租约。
        // 重放当前媒体快照会改变控件算出的组件显隐，因此必须在显隐落地后同步一次租约。这里不强制续租，
        // 否则约 240 ms 一次的媒体快照会不断重置性能指标轮换与刷新间隔。
        // A new host is still disconnected while constructed; unless performance is kept without media, it acquires no metric lease then.
        // Replaying the current media snapshot changes the control-owned visibility decision, so synchronize the lease after that decision lands.
        // This path must not force renewal, or media snapshots arriving about every 240 ms would continually reset metric rotation and cadence.
        if (wasConnected != snapshot.IsConnected || showedMetrics != MediaControl.IsPerformanceComponentVisible)
            SynchronizeMetricsSubscription(SettingsManager.Current.PerformanceComponent.Normalize());

        // Size requests already follow changing lyric widths. Timeline-only samples
        // do not move the taskbar and need no additional Explorer/UIA placement pass.
        if (appearanceChanged || trackChanged || hidBar != MediaControl.ShouldHideTaskbarWindow ||
            neededRimRegion != MediaControl.NeedsExteriorRimLightRegion)
            Dispatcher.BeginInvoke(UpdatePosition, DispatcherPriority.Background);

        // 修改 Visibility 前在 UI 线程再次检查；Explorer 可能在媒体回调与显示步骤之间销毁子 HWND。
        // The tray may have been replaced since the media callback. Check the binding again before showing.
        // "无媒体时完全隐藏"由控件判定（它知道静置层最后是否一个组件都没排），宿主只把结论落到窗口上：
        // 隐藏整条媒体栏 MUST 隐藏窗口本身，控件里做可见性只会留下一个仍然吃掉点击的透明窗口。
        // "Hide completely without media" is decided by the control (it knows whether the rest layer ended up with no component at all)
        // and the host merely applies that verdict to the window: hiding the whole bar MUST hide the window itself, because a
        // control-level visibility change would leave a transparent window that still swallows clicks.
        ApplyMediaBarVisibility();
    }

    #endregion

    /// <summary>
    /// 应用布局设置：根据窗口模式和布局方向更新媒体控件的布局。
    /// Apply layout settings: update media control layout based on window mode and orientation mode.
    /// </summary>
    /// <param name="windowMode">窗口模式 / Window mode</param>
    /// <param name="orientationMode">布局方向模式 / Layout orientation mode</param>
    public void ApplyLayoutSettings(WindowMode windowMode, LayoutOrientationMode orientationMode)
    {
        var taskbarHandle = _lastTaskbarHandle;
        if (taskbarHandle == IntPtr.Zero)
        {
            taskbarHandle = _taskBarService.GetSelectedTaskbarHandle(
                _targetMonitorDeviceId, out _);
        }

        ApplyLayoutSettings(windowMode, orientationMode, taskbarHandle);
        if (_setupComplete)
            SyncCapsuleVisibility();
        if (!_capsuleDisabled)
            Dispatcher.BeginInvoke(UpdatePosition, DispatcherPriority.Background);
    }

    // Keep the host for tray volume/device menus, but run no capsule samplers while hidden.
    private void SyncCapsuleVisibility(bool afterRecovery = false)
    {
        bool disabled = !SettingsManager.Current.TaskbarBarEnabled;
        if ((!afterRecovery && _capsuleDisabled == disabled) || HostUnavailable)
            return;

        _pendingDock = null;
        _retryDockAfter = 0;
        _capsuleDisabled = disabled;
        _taskbarMotionState = default;
        if (disabled)
        {
            MediaControl.EndTrackGap();
            UnregisterTaskbarLocationHook();
            _taskbarMotionSettleTimer.Stop();
            _timer.Stop();
            if (_floating == null) _fullscreenProbeTimer.Stop();
            DismissGameCapsule();
            StopPullFrames();
            _pulling?.Close();
            _pulling = null;
            // Hiding and releasing the native hit region are entirely local.
            _independentDock = null;
            ApplyTaskbarPresentationState(default);
            return;
        }

        ApplyCapsuleAlphaSurface();
        MediaControl.UpdateSongInfo(_lastSnapshot);
        if (_lastSnapshot.IsConnected)
            PrefetchCurrentMediaVolumeAsync(_wheelVolumeGeneration);
        RegisterTaskbarLocationHook(_lastTaskbarHandle);
        if (!IsBackgroundPruned)
        {
            _fullscreenProbeTimer.Start();
            ProbeFullscreenForeground();
        }
        ObserveTaskbarMotion();
        ResumeOperationalTimers();
    }

    private void ApplyLayoutSettings(WindowMode windowMode, LayoutOrientationMode orientationMode, IntPtr taskbarHandle)
    {
        if (_isClosing)
            return;

        // 解析当前任务栏边缘，驱动自动横竖方向、气泡方向以及完整面板展开方向。
        // Resolve the active taskbar edge to drive automatic orientation, tooltip direction, and full-panel placement.
        var taskbarEdge = _taskBarService.GetTaskbarEdge(taskbarHandle);
        bool edgeChanged = _appliedTaskbarEdge != taskbarEdge;
        if (edgeChanged)
        {
            _appliedTaskbarEdge = taskbarEdge;
            CurrentTaskbarEdge = taskbarEdge;
            MediaControl.ApplyTaskbarEdge(taskbarEdge);
            _compactFlyout?.SetTaskbarEdge(taskbarEdge);
        }

        // The dock and its exclusion ranges share the physical tray axis. A perpendicular
        // preference remains available to independent surfaces, never to the UIA probe.
        var orientation = taskbarEdge is TaskbarEdge.Left or TaskbarEdge.Right
            ? LayoutOrientation.Vertical
            : LayoutOrientation.Horizontal;

        // 应用布局到媒体控件
        // Apply layout to media control
        var orientationChanged = _appliedOrientation != orientation;
        var lengthScalePercent = SettingsManager.Current.LayoutLengthScalePercent;
        var thicknessScalePercent = ResolveTaskbarThicknessScalePercent(
            taskbarHandle,
            orientation,
            MediaControl.IsTaskbarCorner && SettingsManager.Current.TaskbarExperience.FillCornerHeight && taskbarEdge == TaskbarEdge.Bottom && orientation == LayoutOrientation.Horizontal
                ? 125 : SettingsManager.Current.LayoutThicknessScalePercent);
        var mediaFontSizePercent = SettingsManager.Current.TaskbarExperience.Normalize().MediaFontSizePercent;
        var layoutChanged = _appliedWindowMode != windowMode ||
                            orientationChanged ||
                            !lengthScalePercent.Equals(_appliedLengthScalePercent) ||
                            !thicknessScalePercent.Equals(_appliedThicknessScalePercent) ||
                            mediaFontSizePercent != _appliedMediaFontSizePercent;
        if (layoutChanged)
        {
            MediaControl.ApplyLayout(windowMode, orientation, lengthScalePercent, thicknessScalePercent);
            MediaControl.ApplyAppearanceSettings();
            MediaControl.ApplyTaskbarExperienceSettings();
            _floating?.Controls.ApplyTaskbarExperienceSettings();
            _gameCapsule?.Controls.ApplyTaskbarExperienceSettings();
            _appliedWindowMode = windowMode;
            _appliedOrientation = orientation;
            if (orientationChanged) UpdateAudioSampling();
            _appliedLengthScalePercent = lengthScalePercent;
            _appliedThicknessScalePercent = thicknessScalePercent;
            _appliedMediaFontSizePercent = mediaFontSizePercent;
            MediaControl.RefreshDesiredSize();
            // 横/竖布局会改变静置层性能组件是否存在；没有新媒体快照时也必须同步租约。
            // Horizontal/vertical layout changes can add or remove the rest-layer performance component, even when no new media snapshot follows.
            SynchronizeMetricsSubscription(SettingsManager.Current.PerformanceComponent.Normalize());
        }

        if (_floating is { } floating && (layoutChanged || floating.Controls.MatchesCornerInsets != MediaControl.CornerHidesBackground))
            floating.RefreshFloatingLayout(MediaControl);

        if (edgeChanged || layoutChanged)
            ReportTaskbarLayout();

        if (orientationChanged && IsLoaded)
        {
            Dispatcher.BeginInvoke(UpdatePosition, DispatcherPriority.Loaded);
        }

        // 窗口模式切换由 MainWindow 负责重新创建任务栏或灵动岛宿主。
        // MainWindow recreates the taskbar or dynamic-island host when the window mode changes.
    }

    private double ResolveTaskbarThicknessScalePercent(
        IntPtr taskbarHandle,
        LayoutOrientation orientation,
        double requestedPercent)
    {
        requestedPercent = Math.Clamp(requestedPercent, 70, 125);
        var dpiScale = _taskBarService.GetTaskbarDpiScale(taskbarHandle);
        if (dpiScale <= 0 || !_taskBarService.TryGetTaskbarRect(taskbarHandle, out var taskbarRect))
            return requestedPercent;

        var preset = LayoutPresets.GetLayout(WindowMode.Taskbar, orientation);
        var baseCrossSize = orientation == LayoutOrientation.Vertical
            ? preset.Canvas.Width
            : preset.Canvas.Height;
        var physicalCrossSize = orientation == LayoutOrientation.Vertical
            ? taskbarRect.Right - taskbarRect.Left
            : taskbarRect.Bottom - taskbarRect.Top;
        var availableCrossSizeDip = physicalCrossSize / dpiScale;
        if (orientation == LayoutOrientation.Vertical)
            return TaskbarVerticalLayout.ResolveThicknessScalePercent(availableCrossSizeDip, requestedPercent);

        // 任务栏宿主会裁剪超出横轴的内容，因此仅限制实际渲染值，保留用户设置值。
        // The taskbar host clips cross-axis overflow, so cap only the rendered value and preserve the user's setting.
        var maximumPercent = Math.Max(70, availableCrossSizeDip / baseCrossSize * 100);
        return Math.Min(requestedPercent, maximumPercent);
    }

    /// <summary>
    /// 用最新会话列表与未连接播放器诊断重建右键菜单的"切换媒体源"子菜单；点击通过命令执行。
    /// 非 UI 线程调用始终以非阻塞方式派发到后台优先级，避免同步 <c>Dispatcher.Invoke</c> 与 Explorer 关联 UI 线程互等死锁。
    /// Rebuilds the "switch media source" submenu from the latest session list and unconnected-player diagnostics; clicks run through commands.
    /// Off-UI callers always dispatch asynchronously at Background priority so synchronous <c>Dispatcher.Invoke</c> can never deadlock against the Explorer-coupled UI thread.
    /// </summary>
    public void ApplySessions(
        IReadOnlyList<MediaSessionOption> options,
        IReadOnlyList<UnconnectedPlayerDiagnostic>? diagnostics = null)
    {
        if (_isClosing || _isEnvironmentSuspended)
            return;

        if (!Dispatcher.CheckAccess())
        {
            var optionSnapshot = options.ToArray();
            var diagnosticSnapshot = diagnostics?.ToArray();
            Dispatcher.BeginInvoke(() => ApplySessions(optionSnapshot, diagnosticSnapshot), DispatcherPriority.Background);
            return;
        }

        if (_isClosing || _isEnvironmentSuspended)
            return;

        MediaSourceMenu.Populate(SessionsMenuItem, options, diagnostics,
            _viewModel.SelectMediaSessionCommand, _viewModel.ReconnectMediaSessionCommand,
            playerId => ConnectionGuideRequested?.Invoke(this, playerId));
    }

    /// <summary>立即应用播放器与右键菜单外观。 / Immediately applies player and context-menu appearance.</summary>
    public void ApplyAppearanceSettings()
    {
        // A new album accent only changes brushes. Re-dock and DWM messages still force a native refresh.
        bool dark = Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme() == Wpf.Ui.Appearance.ApplicationTheme.Dark;
        if (_alphaSurfaceDark != dark)
            ApplyCapsuleAlphaSurface();
        MediaControl.ApplyAppearanceSettings();
        _floating?.RefreshPlayerAppearance();
        _gameCapsule?.RefreshPlayerAppearance();
        if (MediaControl.EffectiveInkMode == PlayerForegroundMode.Automatic)
            Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
        else
            _foregroundSamplingSession.Invalidate(clearDecision: true);
    }

    internal void RefreshTaskbarTheme()
    {
        if (_isClosing) return;
        MediaControl.DockedSystemStyle = App.CurrentTaskbarStyle;
        _foregroundSamplingSession.ResetForThemeChange(MediaControl.ApplyAppearanceSettings);
        _floating?.RefreshPlayerAppearance();
        _gameCapsule?.RefreshPlayerAppearance();
    }

    private AdaptiveForegroundSamplingSession.Region? GetAdaptiveForegroundSampleBounds()
    {
        if (_isClosing || IsBackgroundPruned || _isEnvironmentSuspended || Visibility != Visibility.Visible ||
            MediaControl.ActiveSystemStyle is not null ||
            MediaControl.EffectiveInkMode != PlayerForegroundMode.Automatic)
        {
            return null;
        }

        if (!MediaControl.TryGetForegroundSampleBounds(out var bounds))
            return null;
        var region = new AdaptiveForegroundSamplingSession.Region(
            bounds, Taskbar: new ScreenBackgroundSampler.TaskbarSurface(_windowHandle, _lastTaskbarHandle));
        if (!_lastSnapshot.IsConnected || !_taskBarService.TryGetTaskbarRect(_lastTaskbarHandle, out var tray))
            return null;

        // Sample the exposed taskbar beside the lettering when there is room.
        // Sampling through a tinted shell can otherwise perpetuate its previous polarity.
        var capsule = GetMediaBarScreenPhysicalBounds();
        if (capsule == default) return null;
        bool vertical = _appliedOrientation == LayoutOrientation.Vertical;
        int near = vertical ? tray.Left : tray.Top;
        int far = vertical ? tray.Right : tray.Bottom;
        int leadingGap = (vertical ? capsule.Left : capsule.Top) - near;
        int trailingGap = far - (vertical ? capsule.Right : capsule.Bottom);
        int gap = Math.Max(leadingGap, trailingGap);
        if (gap < 6)
        {
            int before = vertical ? capsule.Top - tray.Top : capsule.Left - tray.Left;
            int after = vertical ? tray.Bottom - capsule.Bottom : tray.Right - capsule.Right;
            if (Math.Max(before, after) < 8) return null;
            int startAlong = vertical ? (before >= after ? capsule.Top - 7 : capsule.Bottom + 2)
                : (before >= after ? capsule.Left - 7 : capsule.Right + 2);
            var side = vertical ? new Int32Rect(bounds.X, startAlong, bounds.Width, 5)
                : new Int32Rect(startAlong, bounds.Y, 5, bounds.Height);
            return region with { Bounds = side, Exposed = true };
        }
        int start = leadingGap >= trailingGap ? near + 2 : far - gap + 2;
        var exposed = vertical ? new Int32Rect(start, bounds.Y, gap - 4, bounds.Height)
                         : new Int32Rect(bounds.X, start, bounds.Width, gap - 4);
        return region with { Bounds = exposed, Exposed = true };
    }

    /// <summary>在全局左键点击位于菜单外时关闭右键菜单。 / Closes the context menu after a global left click outside it.</summary>
    public void CloseContextMenuIfOutside(int screenX, int screenY) =>
        ContextMenuHelper.CloseIfOutside(PlayerMenu, screenX, screenY);

    /// <summary>关闭任务栏媒体菜单。/ Closes the taskbar media menu.</summary>
    internal void ClosePlayerMenu() => PlayerMenu.IsOpen = false;

    // Explorer can dock a capsule on the primary taskbar when the selected screen has no taskbar.
    // The reconciler resolves the actual owner before creating a host. MonitorFromWindow
    // would change this key while an auto-hidden tray extends into the adjacent screen.
    internal string HostMonitorDeviceId => _targetMonitorDeviceId;

    /// <summary>当前任务栏停靠的屏幕边缘。/ Screen edge to which the active taskbar is currently docked.</summary>
    internal TaskbarEdge CurrentTaskbarEdge { get; private set; } = TaskbarEdge.Bottom;

    /// <summary>返回当前媒体栏的屏幕 DIP 边界，供完整面板定位。 / Returns the current media-bar screen DIP bounds for full-panel placement.</summary>
    public Rect GetMediaBarScreenBounds()
    {
        var active = GetActiveControl();
        var bounds = TaskBarMediaControl.GetScreenBounds(active);
        if (bounds == default) return Rect.Empty;
        var dpi = VisualTreeHelper.GetDpi(active);
        return new Rect(bounds.Left / dpi.DpiScaleX, bounds.Top / dpi.DpiScaleY,
            (bounds.Right - bounds.Left) / dpi.DpiScaleX, (bounds.Bottom - bounds.Top) / dpi.DpiScaleY);
    }

    internal static TaskbarClickReport CheckPointerAccess()
    {
        if (Application.Current is not { } app || !app.Dispatcher.CheckAccess())
            return new(TaskbarClickState.Inconclusive);

        var result = new TaskbarClickReport(TaskbarClickState.NotVisible);
        foreach (var window in app.Windows.OfType<TaskbarWindow>())
        {
            if (!window.IsVisible || window.HostUnavailable || window._capsuleDisabled || window._taskbarMotionState.IsHidden)
                continue;
            if (window._isDragging || window._taskbarMotionState.IsMoving)
            {
                result = result.Combine(new(TaskbarClickState.Inconclusive));
                continue;
            }
            if (!window.CanPresentCapsule || window._lastAppliedPaintRegion is not { HasRect: true } ||
                PresentationSource.FromVisual(window.MediaControl) is null ||
                window.MediaControl.ActualWidth <= 0 || window.MediaControl.ActualHeight <= 0)
                continue;

            try
            {
                result = result.Combine(TaskbarClickDiagnostic.Check(
                    window.GetMediaBarScreenPhysicalBounds(), window._windowHandle, window._lastTaskbarHandle));
            }
            catch (InvalidOperationException)
            {
                // The visual can detach during a shell or monitor change.
                result = result.Combine(new(TaskbarClickState.Inconclusive));
            }
            if (result.State == TaskbarClickState.Covered)
                break;
        }
        return result;
    }

    /// <summary>返回音频弹窗所需的媒体栏物理像素边界。 / Returns media-bar physical-pixel bounds for the audio flyout.</summary>
    public TrayIconBounds GetMediaBarScreenPhysicalBounds()
    {
        return TaskBarMediaControl.GetScreenBounds(GetActiveControl());
    }

    internal Rect? GetNotificationAnchor(DisplayMonitorInfo monitor)
    {
        if (_floating is { IsVisible: true, Opacity: > 0 } floating)
        {
            var rect = TaskBarMediaControl.GetScreenBounds(floating.Controls).ToRect();
            if (rect.Width > 0 && monitor.MonitorArea.Contains(new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2))) return rect;
        }
        if (!IsVisible || !CanPresentCapsule || _lastAppliedPaintRegion is not { HasRect: true } ||
            PresentationSource.FromVisual(MediaControl) is null) return null;
        try
        {
            var bounds = GetMediaBarScreenPhysicalBounds().ToRect();
            var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            return bounds.Width > 0 && bounds.Height > 0 && monitor.MonitorArea.Contains(center) ? bounds : null;
        }
        catch (InvalidOperationException)
        {
            // The shell can detach the visual during a display change.
            return null;
        }
    }

    public void ApplyExperienceSettings()
    {
        if (!SettingsManager.Current.TaskbarExperience.TrackNoticeOnly) _gameNotice.Reset();
        if (!SettingsManager.Current.TaskbarExperience.FloatingCapsuleEnabled)
            _floating?.DockIfResting();
        _floating?.RefreshFloatingAppearance();
        _floating?.Controls.ApplyTaskbarExperienceSettings();
        _gameCapsule?.Controls.ApplyTaskbarExperienceSettings();
        _floating?.SyncFocus();
        _floating?.RefreshPresentation();
        _gameCapsule?.RefreshPresentation();
        if (!CapsulePreviewEnabled && _cardPhase is CardPhase.HoverDelay or CardPhase.Peeking)
            CancelCardGesture();
        if (PlayerMenu.IsOpen) RefreshCapsuleChoices();
        // 静置层设置里包含媒体文字字号，必须重新应用布局才能把新字号写进文本块；
        // 布局状态未变化时 ApplyLayoutSettings 不会做任何工作。
        // Rest-layer settings include the media font size, so the layout has to be re-applied before the text update;
        // ApplyLayoutSettings does nothing when the layout state is unchanged.
        ApplyLayoutSettings(SettingsManager.Current.WindowMode, SettingsManager.Current.LayoutOrientationMode);
        ApplyExtraFeaturesSettings();
        if (MediaControl.EffectiveInkMode == PlayerForegroundMode.Automatic)
            _foregroundSamplingSession.RequestRefresh();
        else
            _foregroundSamplingSession.Invalidate(clearDecision: true);
        MediaControl.UpdateSongInfo(_lastSnapshot);
        UpdateAudioSampling();
        // 改设置就可能改变静置层还剩几个组件，因此"完全隐藏"的结论必须跟着重算一次：
        // 只在快照变化时同步会让"把无媒体保留组件全部取消"这一步要等下一首歌才生效。
        // A settings change can change how many components the rest layer keeps, so the "hide completely" verdict has to be recomputed
        // here: synchronizing it on snapshot changes alone would delay "keep nothing while idle" until the next track.
        ApplyMediaBarVisibility();
        Dispatcher.BeginInvoke(UpdatePosition, DispatcherPriority.Background);
    }

    private TaskbarRecoveryPolicy.VisibilityProbe _visibilityProbe;

    private readonly DispatcherTimer _visibilityRetryTimer = new(DispatcherPriority.Input)
        { Interval = TimeSpan.FromMilliseconds(TaskbarRecoveryPolicy.RetryDelayMilliseconds + 10) };

    private async Task ProbeVisibilityAsync(TaskbarDockService.DockBinding binding)
    {
        // Read the requested visibility again on delivery, never apply a queued show/hide.
        var response = await binding.GetResponseTickAsync(CancellationToken.None).ConfigureAwait(false);
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            _visibilityProbe.Complete(response, Environment.TickCount64);
            if (!HostUnavailable && _independentDock == binding && binding.IsCurrent && !IsBackgroundPruned && CanPresentCapsule)
            {
                if (TaskbarRecoveryPolicy.FreshReply(response, Environment.TickCount64))
                    ApplyMediaBarVisibility(verified: binding, verifyNative: true);
                else if (!_visibilityRetryTimer.IsEnabled)
                    _visibilityRetryTimer.Start();
            }
        }, DispatcherPriority.Normal);
    }

    /// <summary>
    /// 把控件算出的"整条媒体栏是否应当隐藏"与任务栏运动状态一起落到窗口上，并只在稳定可见后补一次背景采样。
    /// 判据只有一处（<see cref="TaskbarHostVisibilityPolicy"/>）：收起、展开和稳定隐藏期间都隐藏宿主，可见矩形稳定后才恢复。
    /// Applies the control's whole-bar visibility verdict together with taskbar motion state, refreshing background sampling only after the host is
    /// stably visible. <see cref="TaskbarHostVisibilityPolicy"/> is the sole authority: the host remains hidden while the taskbar hides, reveals, or
    /// stays auto-hidden, and returns only after the visible rectangle settles.
    /// </summary>
    private void ApplyMediaBarVisibility(TaskbarDockService.DockBinding? verified = null, bool verifyNative = false)
    {
        if (_isClosing || _isEnvironmentSuspended)
            return;

        var target = _independentDock.HasValue && CanPresentCapsule && _lastAppliedPaintRegion is { HasRect: true }
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (target != Visibility.Visible) DismissMenuFrame();
        var hwnd = _windowHandle;
        bool repair = Visibility == target && target == Visibility.Visible && verifyNative &&
            !IsWindowVisible(hwnd);
        if (target == Visibility.Collapsed && CanFinishHiddenPull && _cardPhase == CardPhase.Held && MediaControl.IsMouseCaptured) return;
        if (Visibility == target && !repair)
            return;

        var wasHidden = Visibility != Visibility.Visible;
        // Never wait for Explorer to hide a local popup. Only showing it requires a fresh probe.
        if (target == Visibility.Visible)
        {
            if (HoldingShell) return;
            if (_independentDock is not { } popup || popup.Child != hwnd || popup.Tray != _lastTaskbarHandle ||
                !popup.IsCurrent || !IsWindowVisible(popup.Tray))
                return;
            if (verified != popup)
            {
                if (_visibilityProbe.TryStart(popup, Environment.TickCount64))
                {
                    _ = ProbeVisibilityAsync(popup);
                }
                return;
            }
        }
        if (repair)
        {
            if (verified is { } tray && tray.Tray == _lastTaskbarHandle &&
                _lastAppliedPaintRegion is { HasRect: true } region && MatchesNativePaintRegion(region))
                RevealDockedPopup(tray);
            return;
        }
        if (target == Visibility.Collapsed && hwnd != IntPtr.Zero)
        {
            if (_independentDock is { } dock && _seekWatch.Matches(dock, Environment.TickCount64) &&
                !_fullscreenCoversTaskbar && !IsTaskbarPresentationSuspended && !HiddenByFloatingCapsule)
            {
                LogSeekAnomaly($"withheld layout={_hasSafePlacement} viewport={TryGetConfirmedTaskbarViewport(out _)} " +
                    $"idle={MediaControl.ShouldHideTaskbarWindow} region={_lastAppliedPaintRegion is { HasRect: true }}");
            }
            ApplyCapsulePaintRegion(hwnd, default, 1.0);
        }
        Visibility = target;
        if (target == Visibility.Visible && _independentDock is { } shown)
        {
            if (TaskbarDockService.AlignIndependent(shown, default, move: false))
            {
                if (IsVisible && IsWindowVisible(shown.Child) &&
                    _lastAppliedPaintRegion is { HasRect: true } visibleClip && MatchesNativePaintRegion(visibleClip))
                    _nativePlacement.EndRegionRecovery();
                ReserveMenuFrame(shown);
                ReportDockRecovery(shown);
            }
            else if (!HoldForSystemMenu(shown))
            {
                ReportDockOrderBlock(shown);
                if (_pressedDock != shown) BeginDockOrderChecks(shown);
            }
            if (_recheckAfterFullscreen == shown)
            {
                _recheckAfterFullscreen = null;
                BeginDockOrderChecks(shown);
            }
        }
        // Sample only after the tray has settled.
        if (wasHidden && target == Visibility.Visible && !_taskbarMotionState.IsMoving)
        {
            Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
        }
    }

    internal static bool RevealDockedPopup(TaskbarDockService.DockBinding binding) =>
        binding.IsCurrent && IsWindowVisible(binding.Tray) && !IsWindowVisible(binding.Child) &&
        TaskbarDockService.AlignIndependent(binding, default, move: false) &&
        NativeMethods.SetWindowPos(binding.Child, 0, 0, 0, 0, 0,
            SWP_SHOWWINDOW | SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOMOVE | SWP_NOSIZE | SWP_ASYNCWINDOWPOS);

    /// <summary>关闭时停止任务栏宿主，避免等待 Explorer。/ Stops the host without waiting on Explorer during close.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
            return;

        _isClosing = true;
        SuspendForEnvironmentRecovery();
    }

    /// <summary>
    /// 停止旧任务栏宿主的布局、动画和菜单更新，等待环境恢复时重建窗口。
    /// Stops layout, animation, and menu updates on an old taskbar host until it is recreated.
    /// </summary>
    internal void SuspendForEnvironmentRecovery()
    {
        if (_isEnvironmentSuspended)
            return;

        _isEnvironmentSuspended = true;
        MediaControl.EndTrackGap();
        _pendingDock = null;
        _independentDock = null;
        _lastTaskbarHandle = IntPtr.Zero;
        SuspendTaskbarInput();
        UnregisterTaskbarLocationHook();
        _fullscreenProbeTimer.Stop();
        DismissGameCapsule();
        CloseFloatingCapsule();
        _timer.Stop();
        StopSizeAnimation();
        _spectrumTimer.Stop();
        _taskbarMotionSettleTimer.Stop();
        _taskbarPostRevealVerifyTimer.Stop();
        _taskbarHiddenTrimTimer.Stop();
        DisposeMetricsSubscription();
        _outputDeviceApplyTimer.Stop();
        _quickLaunchApplyTimer.Stop();
        _volumeApplyTimer.Stop();
        _pendingOutputDevice = null;
        _outputSelectionVersion++;
        _pendingQuickLaunch = null;
        _pendingVolumeRead = null;
        _volume.Reset();
        _foregroundSamplingSession.Invalidate(clearDecision: false);
        _pendingSizeRequest = null;
        PlayerMenu.IsOpen = false;
        _compactFlyout?.Dismiss();
    }

    private void SuspendTaskbarInput()
    {
        _hasSafePlacement = false;
        InvalidateNativeTaskbarPlacement();
        // Clear the preview before releasing capture. LostMouseCapture must not commit a stale placement.
        EndTaskbarDrag(releaseCapture: false, commitPreview: false, triggerPositionUpdate: false);
        ReleaseAllTaskbarPointerCaptures();
        MediaControl.ApplyHostVisibilitySuspension(true);
        MediaControl.IsHitTestVisible = false;
        WindowHelper.SetInputTransparent(this, true);
        if (_windowHandle != IntPtr.Zero)
            ApplyCapsulePaintRegion(_windowHandle, default, 1.0);
    }

    // Setup may have run with occupancy probes deliberately blocked. Request placement now,
    // rather than waiting for the slow power-saving timer when the shell becomes usable.
    internal void RefreshPlacementAfterRecovery()
    {
        if (HostUnavailable) return;
        if (_setupComplete)
            UpdatePosition();
        else
            Dispatcher.BeginInvoke(UpdatePosition, DispatcherPriority.ContextIdle);
    }

    internal void ResumeAfterEnvironmentRecovery()
    {
        if (_isClosing || !_isEnvironmentSuspended)
            return;

        _isEnvironmentSuspended = false;
        SyncCapsuleVisibility(afterRecovery: true);
        RestoreDesktopCapsule();
    }

    /// <summary>
    /// 是否因为后台剪枝而停掉了本宿主自己的计时器与指标订阅。
    /// Whether this host stopped its own timers and metrics subscription because of background pruning.
    /// </summary>
    private bool IsBackgroundPruned => _backgroundPruneLevel >= MemoryPruneLevel.DisplayOff;

    /// <summary>
    /// 挡板：把协调器的档位变化转成宿主自己的动作，并跳过没有实际变化的通知。
    /// The adapter that turns a coordinator level change into this host's own actions, skipping notifications without an actual change.
    /// </summary>
    private void MemoryPruneCoordinator_LevelChanged(object? sender, MemoryPruneLevelChangedEventArgs e)
    {
        if (_isClosing || _backgroundPruneLevel == e.Level)
            return;

        ApplyBackgroundPruneLevel(e.Level);
    }

    /// <summary>
    /// 按剪枝档位停掉或恢复任务栏宿主自己的计时器、指标订阅与频谱采集。
    /// Stops or restores this taskbar host's own timers, metrics subscription, and spectrum capture for the prune level.
    ///
    /// 屏幕熄灭或系统睡眠时，这一整套（1.5 s 定位、50 ms 频谱、性能指标订阅）都在为一个没人看得见的窗口工作，因此全部停掉；
    /// 恢复由档位变化触发，而档位变化又由显示器打开或唤醒的广播驱动，所以恢复是立刻的，不需要等任何轮询。
    /// While the display is dark or the system is suspending, this whole set — the 1.5 s repositioning, the 50 ms spectrum, the performance metrics
    /// subscription — works for a window nobody can see, so all of it stops. The restore comes from the level change, which the display-on or resume
    /// broadcast drives, so it is immediate and waits for no poll.
    /// </summary>
    /// <param name="level">剪枝档位。/ The prune level.</param>
    internal void ApplyBackgroundPruneLevel(MemoryPruneLevel level)
    {
        bool wasSuspended = IsBackgroundPruned;
        _backgroundPruneLevel = level;

        // 控件自己那几只计时器由宿主转达；控件不查询电源状态（所有权与依赖方向见 IMPLEMENTATION_CONSTRAINTS）。
        // The control's own timers are passed down by the host; the control never queries the power state, which keeps ownership and dependency
        // direction as IMPLEMENTATION_CONSTRAINTS requires.
        MediaControl.ApplyBackgroundPruneLevel(level);
        if (IsBackgroundPruned && MediaControl.IsHoldingTrackGap)
            CommitTaskbarTrackGap();
        _floating?.ApplyBackgroundPruneLevel(level);
        _gameCapsule?.ApplyBackgroundPruneLevel(level);

        // L1 only throttles the controls. Repositioning every host here can
        // re-enter Explorer during the first click, before its liveness check.
        if (!wasSuspended && !IsBackgroundPruned)
            return;

        if (!IsBackgroundPruned)
        {
            RestoreDesktopCapsule();
            if (!HostUnavailable && (!_capsuleDisabled || _floating != null))
            {
                if (!_capsuleDisabled)
                {
                    RegisterTaskbarLocationHook(_lastTaskbarHandle);
                    ObserveTaskbarMotion();
                }
                _fullscreenProbeTimer.Start();
                ProbeFullscreenForeground();
            }
            ResumeOperationalTimers();
            return;
        }

        _fullscreenProbeTimer.Stop();
        UnregisterTaskbarLocationHook();
        DismissCapsuleGuide();
        CancelCardGesture();
        _taskbarHiddenTrimTimer.Stop();
        DismissGameCapsule();
        StopSizeAnimation();
        _foregroundSamplingSession.Invalidate(clearDecision: false);
        _timer.Stop();
        _spectrumTimer.Stop();
        _coldProbeCheck.Cancel();
        _shellProbeCheck.Cancel();
        PauseMotionSamples(ref _taskbarMotionState, _taskbarMotionSettleTimer);
        _taskbarPostRevealVerifyTimer.Stop();
        DisposeMetricsSubscription();
    }

    /// <summary>
    /// 恢复本宿主的常规节奏：定位、频谱、指标订阅与自适应前景采样。挡板状态（关闭中、环境恢复中、后台剪枝中）任一成立时什么都不做。
    /// Restores this host's ordinary cadence: repositioning, spectrum, metrics subscription, and adaptive foreground sampling. It does nothing while any
    /// blocker holds: closing, recovering the environment, or background pruning.
    /// </summary>
    private void ResumeOperationalTimers()
    {
        if (HostUnavailable || IsBackgroundPruned || _capsuleDisabled || !SettingsManager.Current.TaskbarBarEnabled)
            return;

        // 保留低频位置检查，防止漏掉展开事件。任务栏稳定显示后再恢复输入和采样。
        // Keep the slow position check in case a reveal event is lost. Wait for a stable bar before resuming input and sampling.
        if (!_timer.IsEnabled)
            _timer.Start();
        if (_taskbarMotionState.IsMoving || _taskbarMotionState.IsHidden)
            return;

        RestoreTaskbarInput();
        UpdateAudioSampling();
        ApplyExtraFeaturesSettings();
        UpdatePosition();
        Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
    }

    private void RestoreTaskbarInput()
    {
        MediaControl.ApplyHostVisibilitySuspension(false);
        MediaControl.IsHitTestVisible = true;
        WindowHelper.SetInputTransparent(this, false);
    }

    private void MediaControl_SkipPreviousRequested(object? sender, EventArgs e) =>
        Execute(_viewModel.SkipPreviousCommand);

    private void MediaControl_SkipNextRequested(object? sender, EventArgs e) =>
        Execute(_viewModel.SkipNextCommand);

    private void MediaControl_ActivateSourceRequested(object? sender, EventArgs e) =>
        Execute(_viewModel.ActivateMediaSourceCommand);

    private int _coverActivation;

    private void MediaControl_CoverPlayerRequested(object? sender, string source)
    {
        int request = ++_coverActivation;
        int version = _mediaSessions.TransportSourceVersion;
        _ = MediaSourceActivationService.ActivateCoverPlayerAsync(source, () =>
            request == _coverActivation && !_isClosing && !_isEnvironmentSuspended && CanAnchorPanel &&
            SettingsManager.Current.Interaction.OpenPlayerOnCoverClick && !MediaControl.IsHoldingTrackGap &&
            MediaSourceActivationService.IsCoverSelectionCurrent(source, version, _mediaSessions.TransportSourceVersion,
                _mediaSessions.SelectedSourceId, _mediaSessions.CurrentSnapshot));
    }

    private static void Execute(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
            command.Execute(null);
    }

    private void MediaControl_OpenFullPanelRequested(object? sender, EventArgs e) =>
        ScheduleOpenFullPanelRequested(_mediaBarLeftReleaseId);

    private long _panelRequestVersion;

    private void ScheduleOpenFullPanelRequested(long releaseId)
    {
        if (_isClosing || _isEnvironmentSuspended)
            return;

        // Return from the mouse message before probing the tray and opening the panel.
        long version = ++_panelRequestVersion;
        // A single user action should not queue behind continuous render/input work.
        // BeginInvoke still returns the native mouse message before probing Explorer.
        long queuedAt = Environment.TickCount64;
        UiFreezeWatchdog.MarkPanel("ClickQueued");
        Dispatcher.BeginInvoke(async () =>
        {
            if (version != _panelRequestVersion || _isClosing || _isEnvironmentSuspended)
                return;
            if (IsBackgroundPruned) _memoryPruneCoordinator.RecoverMissedDisplayOn();
            if (!CanAnchorPanel)
                return;

            UiFreezeWatchdog.MarkPanel("ResumeFromIdle");
            _memoryPruneCoordinator.ResumeOnPanelInput();
            UiFreezeWatchdog.MarkPanel("CheckClickHost");
            if (_independentDock is not { } binding) return;
            bool Current() => version == _panelRequestVersion && CanAnchorPanel &&
                _independentDock == binding && binding.Child == _windowHandle && binding.Tray == _lastTaskbarHandle;
            if (await CanDispatchPanelAsync(binding, Current))
            {
                long waited = Environment.TickCount64 - queuedAt;
                OpenFullPanelRequested?.Invoke(this, releaseId);
                if (waited >= 250)
                    AppLogService.Current?.Info("PanelOpen", $"slow waitMs={waited}");
            }
            else if (version == _panelRequestVersion)
            {
                UiFreezeWatchdog.MarkPanel("ClickHostRejected");
                AppLogService.Current?.Info("PanelOpen", $"blocked waitMs={Environment.TickCount64 - queuedAt}");
            }
        }, DispatcherPriority.Normal);
    }

    // Constructing a first panel can outlast the 120 ms Explorer reply.
    // Check the tray again at the native Show boundary.
    internal Task<bool> CheckPanelHostAsync()
    {
        if (!CanAnchorPanel) return Task.FromResult(false);
        long version = _panelRequestVersion;
        if (_independentDock is not { } binding) return Task.FromResult(false);
        return CanDispatchPanelAsync(binding, () => version == _panelRequestVersion && CanAnchorPanel &&
            _independentDock == binding && binding.Child == _windowHandle && binding.Tray == _lastTaskbarHandle);
    }

    internal static Task<bool> CanDispatchPanelAsync(TaskbarDockService.DockBinding binding, Func<bool> current)
    {
        // Reuse the activation guard's single bounded retry, and reject a reply that
        // sat in the dispatcher queue too long even if the original click is still current.
        long? reply = null;
        bool Responsive()
        {
            if (!binding.IsCurrent || !TaskbarDockService.IsTargetWindowResponsive(binding.Tray))
                return false;
            reply = Environment.TickCount64;
            return true;
        }

        bool Fresh() => TaskbarRecoveryPolicy.FreshReply(reply, Environment.TickCount64);
        // Revalidate the host before the final freshness check, inside the
        // bounded retry. Do not add another dispatcher hop after that decision.
        return SettingsActivationGuard.CanActivateAsync(() => current() && binding.IsCurrent, Responsive, Fresh);
    }

    private void MediaControl_ProgressSeekPrewarmRequested(object? sender, EventArgs e)
    {
        if (_isClosing || _isEnvironmentSuspended)
            return;
        if (ReferenceEquals(sender, MediaControl))
            BeginSeekRecovery(Environment.TickCount64, preview: true);
        _mediaSessions.PrewarmSeekTarget();
    }

    private async void MediaControl_ProgressSeekRequested(object? sender, double targetSeconds)
    {
        if (sender is not TaskBarMediaControl control) return;
        bool Active() => !_isClosing && !_isEnvironmentSuspended &&
            (ReferenceEquals(control, MediaControl) || ReferenceEquals(control, _floating?.Controls));
        if (!Active() || !control.CanCommitProgressSeek(_mediaSessions.CurrentSnapshot))
        {
            control.CompleteProgressSeek(0, SeekDispatchResult.Failed);
            return;
        }

        // Share the same latest-request-wins order as both cards; an executing command
        // must not swallow a second click or let its stale reply move the new preview.
        var intent = _mediaSessions.BeginSeekRequest();
        var request = control.BeginProgressSeek(targetSeconds, intent, DateTimeOffset.UtcNow);
        if (request == 0) return;
        var result = SeekDispatchResult.Failed;
        try
        {
            using var timeout = new CancellationTokenSource(PanelSeekConfirmation.ConfirmationTimeout);
            result = await _mediaSessions.SeekWithReadbackAsync(targetSeconds, Active, intent, timeout.Token)
                .WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogService.Current?.Warn("Transport", $"Capsule seek failed: {ex.GetType().Name}");
        }
        finally
        {
            if (Active())
            {
                control.CompleteProgressSeek(request, result,
                    result == SeekDispatchResult.Verified ? _mediaSessions.CurrentSnapshot : null);
            }
        }
    }

    private int _wheelFeedbackVersion;

    private async void MediaControl_WheelRequested(object? sender, PlayerSurfaceWheelEventArgs e)
    {
        var interaction = SettingsManager.Current.Interaction.Normalize();
        var resolvedAction = GlobalWheelGesturePolicy.Resolve(interaction, e.IsShiftDown, e.IsLeftButtonDown, e.IsRightButtonDown);
        if (e.Delta == 0 || resolvedAction == WheelAction.Disabled) return;
        if (e.IsLeftButtonDown)
        {
            CancelCardGesture();
            EndTaskbarDrag();
            if (interaction.Modifier == InteractionModifier.LeftMouseButton)
                _leftWheelPress = _mediaBarLeftPressId;
        }
        if (e.IsRightButtonDown && interaction.Modifier == InteractionModifier.RightMouseButton)
        {
            _rightWheelPress = _mouseInputMonitor.LastRightButtonPressId;
            PlayerMenu.IsOpen = false;
        }

        bool isVolumeWheel = resolvedAction == WheelAction.CurrentApplicationVolume;
        int generation = isVolumeWheel ? ++_wheelVolumeGeneration : _wheelVolumeGeneration;
        if (isVolumeWheel) _volume.CancelPending();
        int volumeEdit = _volume.EditVersion;
        bool optimisticStarted = false;

        if (isVolumeWheel)
        {
            int signedSteps = WheelInput.GetStepCount(e.Delta) * (e.Delta > 0 ? 1 : -1);
            int? cachedPercent = _lastWheelVolumePercent.HasValue && Environment.TickCount64 - _lastWheelVolumeTick < 12000
                ? _lastWheelVolumePercent.Value
                : _volume.Current?.VolumePercent;
            if (cachedPercent is int known)
            {
                int predicted = Math.Clamp(known + signedSteps * 2, 0, 100);
                _lastWheelVolumePercent = predicted;
                _lastWheelVolumeTick = Environment.TickCount64;
                MediaControl.ShowVolumeWaterFeedback(predicted, signedSteps, previousPercent: known);
                optimisticStarted = true;
            }
        }

        // 滚轮提示要回答"刚才发生了什么"：动作执行完立刻把结果写给媒体栏，用户不需要去别处确认。
        // The wheel tooltip answers "what just happened": the result is handed to the bar as soon as the action completes, so the
        // user needs no second place to check.
        var feedback = ++_wheelFeedbackVersion;
        var result = await _interactionRouter.ExecuteWheelAsync(e.Delta, e.IsShiftDown, e.IsLeftButtonDown, e.IsRightButtonDown,
            preview => { if (!_isClosing && feedback == _wheelFeedbackVersion) MediaControl.SetWheelResult(preview); });
        if (_isClosing || (!isVolumeWheel && feedback != _wheelFeedbackVersion) || result is not { } wheelResult)
            return;

        if (wheelResult.VolumePercent is int confirmedVolume)
        {
            if (generation == _wheelVolumeGeneration)
            {
                _lastWheelVolumePercent = confirmedVolume;
                _lastWheelVolumeTick = Environment.TickCount64;
                _volume.ConfirmPercent(confirmedVolume);

                if (optimisticStarted)
                    MediaControl.SyncVolumeWaterConfirmed(confirmedVolume);
                else
                    MediaControl.ShowVolumeWaterFeedback(confirmedVolume, wheelResult.VolumeDeltaSteps, wheelResult.PreviousVolumePercent);
            }
        }

        if (isVolumeWheel && generation == _wheelVolumeGeneration && wheelResult.VolumePercent is null)
        {
            _lastWheelVolumePercent = null;
            _volume.AcceptRefresh(_volume.SourceVersion, volumeEdit, null);
            MediaControl.DismissVolumeWater(immediate: true);
        }
        if (!isVolumeWheel || generation == _wheelVolumeGeneration)
            MediaControl.SetWheelResult(wheelResult);
    }

    /// <summary>
    /// 在媒体会话连接或切换音源时后台轻量化预热当前应用音量缓存，确保首次滚轮也能以 0ms 零延迟衔接水流动画。
    /// Lazily warms the current media volume cache on source connection/switch so even the very first wheel scroll starts with 0ms latency.
    /// </summary>
    private async void PrefetchCurrentMediaVolumeAsync(int generation)
    {
        if (_isClosing || IsBackgroundPruned) return;
        var version = _volume.SourceVersion;
        var edit = _volume.EditVersion;
        var volume = await ReadTaskbarVolumeAsync(_lastSnapshot);
        if (_isClosing || generation != _wheelVolumeGeneration || !_volume.AcceptRefresh(version, edit, volume)) return;
        _lastWheelVolumePercent = _volume.DisplayedPercent;
        _lastWheelVolumeTick = Environment.TickCount64;
    }

    private void OnDefaultOutputChanged()
    {
        if (Dispatcher.HasShutdownStarted) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(OnDefaultOutputChanged));
            return;
        }
        if (_isClosing || !_volume.ResetForOutput(_audioMonitorService.DefaultOutputVersion)) return;
        var output = _audioMonitorService.DefaultOutput;
        if (_outputDevicesVersion != output.Version)
        {
            var current = _outputDevices.FirstOrDefault(d => string.Equals(d.Id, output.Id, StringComparison.OrdinalIgnoreCase));
            var hadList = _outputDevices.Count != 0;
            _outputDevices = [];
            _outputDeviceApplyTimer.Stop();
            _pendingOutputDevice = null;
            if (current is not null) MediaControl.SetOutputDevicePreview(current);
            else if (hadList) MediaControl.SetOutputDeviceUnavailable();
            if (_compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.OutputDevice) == true)
                _compactFlyout.Dismiss();
        }
        ClearTaskbarVolumeFeedback();
        MediaControl.DismissVolumeWater(immediate: true);
    }

    private void ClearTaskbarVolumeFeedback()
    {
        _gameCapsule?.HideVolumeReadout();
        _floating?.HideVolumeReadout();
        _lastWheelVolumePercent = null;
        _wheelVolumeGeneration++;
        _volumeApplyTimer.Stop();
        _pendingVolumeRead = null;
        if (_compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.Volume) == true)
            _compactFlyout.Dismiss();
        MediaControl.SetVolumeUnavailable();
    }

    private Task<ApplicationVolumeSnapshot?> ReadTaskbarVolumeAsync(MediaSnapshot source)
    {
        // 同一来源首次滚动、悬停与菜单共用一次读回，切换来源或输出时解除复用。
        // Share an in-flight cold read, never a result from the previous player or endpoint.
        if (_volume.Current is not null) return ReadTaskbarVolumeCoreAsync(source);
        if (_pendingVolumeRead is { IsCompleted: false } pending) return pending;
        return _pendingVolumeRead = ReadTaskbarVolumeCoreAsync(source);
    }

    private async Task<ApplicationVolumeSnapshot?> ReadTaskbarVolumeCoreAsync(MediaSnapshot source)
    {
        if (!source.IsConnected) return null;
        try
        {
            return await Task.Run(() => _audioInteractionService.GetMediaVolume(source.SourceId, source.SourceName))
                .WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[TaskbarWindow] Volume read failed: {exception}");
            return null;
        }
    }

    private TaskbarCompactFlyoutWindow GetCompactFlyout()
    {
        if (_compactFlyout is not null) return _compactFlyout;
        var flyout = new TaskbarCompactFlyoutWindow(_appearanceService, _mouseInputMonitor);
        flyout.SetTaskbarEdge(CurrentTaskbarEdge);
        flyout.IsVisibleChanged += CapsuleInteractionPropertyChanged;
        flyout.IsVisibleChanged += CompactFlyout_IsVisibleChanged;
        flyout.QuickLaunchSelected += MediaControl_QuickLaunchRequested;
        flyout.OutputDeviceSelected += MediaControl_OutputDeviceSelected;
        flyout.OutputDeviceWheelRequested += CompactFlyout_OutputDeviceWheelRequested;
        flyout.VolumeWheelRequested += CompactFlyout_VolumeWheelRequested;
        flyout.VolumeValueRequested += MediaControl_VolumeValueRequested;
        _compactFlyout = flyout;
        return flyout;
    }

    private void CompactFlyout_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        CompactFlyoutVisibilityChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>在紧凑浮窗处于隐藏态时彻底销毁其分层 HWND 并清空缓存引用，下次交互时按需重新创建。 / Disposes and clears the cached compact flyout HWND while hidden so idle reclamation frees its layered surface.</summary>
    internal bool ReleaseHiddenCompactFlyout()
    {
        if (_compactFlyout is not { IsVisible: false } flyout)
            return false;

        _compactFlyout = null;
        flyout.IsVisibleChanged -= CompactFlyout_IsVisibleChanged;
        flyout.IsVisibleChanged -= CapsuleInteractionPropertyChanged;
        flyout.Dispose();
        return true;
    }

    private void MediaControl_OutputDeviceMenuRequested(object? sender, EventArgs e)
    {
        long press = InputManager.Current.MostRecentInputDevice is MouseDevice
            ? _mouseInputMonitor.LastLeftButtonPressId : 0;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosing && !_isEnvironmentSuspended)
                _ = ShowCompactMenuAsync(TaskbarCompactFlyoutMode.OutputDevice, null, press);
        }, DispatcherPriority.Background);
    }

    private async void MediaControl_OutputDeviceWheelRequested(object? sender, PlayerSurfaceWheelEventArgs e)
    {
        ConsumeDedicatedWheelPress(e);
        await PreviewOutputDeviceAsync(e.Delta, updateFlyout: _compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.OutputDevice) == true);
    }

    /// <summary>
    /// 指针进入输出设备按钮时刷新提示；滚轮预览尚未落地时显示待应用候选，避免提示回退到旧设备。
    /// Refreshes the tooltip when the pointer enters the output-device button; while a wheel preview is still pending it
    /// shows that candidate so the tooltip cannot fall back to the previously applied device.
    /// </summary>
    private async void MediaControl_OutputDeviceInfoRequested(object? sender, EventArgs e)
    {
        var output = _audioMonitorService.DefaultOutputVersion;
        var selection = _outputSelectionVersion;
        if (_pendingOutputDevice is { } pending && pending.Output == output && IsOutputMenuCurrent(pending.Menu))
        {
            MediaControl.SetOutputDevicePreview(pending.Device);
            return;
        }

        if (_isClosing) return;
        // 每次悬停都重新枚举，避免显示已被系统切换过的旧默认设备。
        // Re-enumerate on every hover so a default device changed elsewhere is not reported stale.
        var devices = await ReadTaskbarDevicesAsync() ?? [];
        if (_isClosing || _isEnvironmentSuspended || output != _audioMonitorService.DefaultOutputVersion ||
            selection != _outputSelectionVersion || _pendingOutputDevice is not null) return;
        _outputDevices = devices;
        _outputDevicesVersion = output;
        var current = _outputDevices.FirstOrDefault(device => device.IsDefault) ?? _outputDevices.FirstOrDefault();
        if (current is null)
            MediaControl.SetOutputDeviceUnavailable();
        else
            MediaControl.SetOutputDevicePreview(current);
    }

    private async void CompactFlyout_OutputDeviceWheelRequested(int delta)
        => await PreviewOutputDeviceAsync(delta, updateFlyout: true);

    private async Task PreviewOutputDeviceAsync(int delta, bool updateFlyout)
    {
        var presentation = updateFlyout ? _compactFlyout?.PresentationVersion : null;
        var output = _audioMonitorService.DefaultOutputVersion;
        var selection = _outputSelectionVersion;
        var devices = _outputDevicesVersion == output && _outputDevices.Count > 0
            ? _outputDevices : await ReadTaskbarDevicesAsync() ?? [];
        if (_isClosing || _isEnvironmentSuspended || selection != _outputSelectionVersion ||
            output != _audioMonitorService.DefaultOutputVersion ||
            (updateFlyout && (!presentation.HasValue || !IsOutputMenuCurrent(presentation)))) return;
        if (devices.Count == 0) { MediaControl.SetOutputDeviceUnavailable(); return; }
        _outputDevices = devices;
        _outputDevicesVersion = output;
        var current = AudioApplyPolicy.OutputIndex(devices, output,
            _pendingOutputDevice is { } pending && IsOutputMenuCurrent(pending.Menu) ? (pending.Output, pending.Device.Id) : null);
        var index = DeferredCircularSelection.Move(current, delta, devices.Count);
        if (index < 0) return;
        var target = devices[index];
        _pendingOutputDevice = (target, output, devices.FirstOrDefault(d => d.IsDefault)?.Id, presentation);
        MediaControl.SetOutputDevicePreview(target);
        if (updateFlyout) _compactFlyout?.SetOutputDevicePreview(target);
        _outputDeviceApplyTimer.Stop();
        _outputDeviceApplyTimer.Start();
    }

    private async Task<IReadOnlyList<AudioDeviceOption>?> ReadTaskbarDevicesAsync()
    {
        try { return await _audioInteractionService.GetOutputDevicesAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (Exception exception)
        {
            Debug.WriteLine($"[TaskbarWindow] Device list unavailable: {exception}");
            return null;
        }
    }

    private async void MediaControl_OutputDeviceSelected(AudioDeviceOption device)
    {
        _outputDeviceApplyTimer.Stop();
        _pendingOutputDevice = null;
        MediaControl.SetOutputDevicePreview(device);
        await ApplyTaskbarOutputDeviceAsync(device, _audioMonitorService.DefaultOutputVersion);
    }

    private bool IsOutputMenuCurrent(FlyoutPresentation? menu) => menu is null ||
        (_compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.OutputDevice) == true && _compactFlyout.PresentationVersion == menu);

    private async Task ApplyTaskbarOutputDeviceAsync(AudioDeviceOption device, int output,
        string? initialId = null, FlyoutPresentation? menu = null)
    {
        var selection = ++_outputSelectionVersion;
        bool Current() => !_isClosing && !_isEnvironmentSuspended && selection == _outputSelectionVersion &&
            _pendingOutputDevice is null && IsOutputMenuCurrent(menu);
        try
        {
            if (!Current() || output != _audioMonitorService.DefaultOutputVersion) return;
            var result = await _audioInteractionService.SwitchOutputIfNeededAsync(device, output, initialId, Current);
            if (!Current() || result is null) return;
            _outputDevices = [];
            if (menu.HasValue) _compactFlyout?.Dismiss();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[TaskbarWindow] Device switch failed: {exception}");
            if (!Current() || output != _audioMonitorService.DefaultOutputVersion) return;
            _outputDevices = [];
            MediaControl.SetOutputDeviceUnavailable();
            MediaControl.SetWheelResult(new WheelTooltipResult(Translations.Get("Common.OutputDevice"),
                Translations.Get("Panel.Feedback.DeviceFailed")));
        }
        finally
        {
            if (!_isClosing && !_isEnvironmentSuspended && selection == _outputSelectionVersion &&
                _pendingOutputDevice is null && !IsOutputMenuCurrent(menu) && output == _audioMonitorService.DefaultOutputVersion &&
                _outputDevices.FirstOrDefault(d => d.IsDefault) is { } current)
                MediaControl.SetOutputDevicePreview(current);
        }
    }

    private void MediaControl_VolumeMenuRequested(object? sender, EventArgs e)
    {
        long press = InputManager.Current.MostRecentInputDevice is MouseDevice
            ? _mouseInputMonitor.LastLeftButtonPressId : 0;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosing && !_isEnvironmentSuspended)
                _ = ShowCompactMenuAsync(TaskbarCompactFlyoutMode.Volume, null, press);
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// 在指定屏幕锚点处打开紧凑菜单（输出设备或当前应用音量）。托盘图标点击走这条入口：菜单内容与按钮点开时完全一致，
    /// 只有锚点不同，因此不会出现两份会各自漂移的实现。
    /// Opens a compact menu (output device or current application volume) at the given screen anchor. The tray icon's click uses
    /// this entry: the menu content is identical to the button-opened one and only the anchor differs, so there is no second
    /// implementation to drift.
    /// </summary>
    /// <param name="mode">要打开的面板：输出设备或当前应用音量。/ Panel to open: output device or current application volume.</param>
    /// <param name="anchor">菜单锚点；为空时退回媒体栏上的对应按钮。/ Menu anchor, falling back to the matching media-bar button when null.</param>
    public async Task ShowCompactMenuAsync(TaskbarCompactFlyoutMode mode, TrayIconBounds? anchor, long? trayPress = null)
    {
        if (_isClosing || mode is not (TaskbarCompactFlyoutMode.OutputDevice or TaskbarCompactFlyoutMode.Volume))
            return;

        var flyout = GetCompactFlyout();
        DismissCapsuleGuide();
        if (trayPress.HasValue && anchor is null && NativeMethods.GetCursorPos(out var cursor))
            anchor = new TrayIconBounds(cursor.X, cursor.Y, cursor.X + 1, cursor.Y + 1);
        flyout.SetTaskbarEdge(anchor.HasValue ? null : CurrentTaskbarEdge);
        var press = trayPress ?? (InputManager.Current.MostRecentInputDevice is MouseDevice
            ? _mouseInputMonitor.LastLeftButtonPressId : 0);
        if (flyout.ConsumeDismissalPress(mode, press)) return;
        if (flyout.IsShowing(mode))
        {
            flyout.Dismiss();
            return;
        }

        if (mode == TaskbarCompactFlyoutMode.OutputDevice)
        {
            var placement = anchor ?? MediaControl.GetOutputDeviceAnchor();
            if (placement == default) return;
            flyout.ShowOutputDevices([], null, placement, loading: true);
            var version = flyout.PresentationVersion;
            var output = _audioMonitorService.DefaultOutputVersion;
            var devices = await ReadTaskbarDevicesAsync();
            if (_isClosing || version != flyout.PresentationVersion || !flyout.IsShowing(mode)) return;
            if (output != _audioMonitorService.DefaultOutputVersion)
            {
                flyout.Dismiss();
                return;
            }
            if (devices is null)
            {
                flyout.ShowDeviceReadFailure();
                return;
            }
            _outputDevices = devices;
            _outputDevicesVersion = output;
            var selected = AudioApplyPolicy.OutputIndex(devices, output,
                _pendingOutputDevice is { } pending && IsOutputMenuCurrent(pending.Menu) ? (pending.Output, pending.Device.Id) : null);
            flyout.ShowOutputDevices(devices, devices.ElementAtOrDefault(selected), placement);
            return;
        }

        var volumeAnchor = anchor ?? MediaControl.GetVolumeAnchor();
        if (volumeAnchor == default) return;
        var source = _lastSnapshot;
        var sourceVersion = _volume.SourceVersion;
        var editVersion = _volume.EditVersion;
        flyout.ShowVolume(source.SourceName, null, volumeAnchor, loading: true);
        var volumeVersion = flyout.PresentationVersion;
        var volume = await ReadTaskbarVolumeAsync(source);
        if (_isClosing || volumeVersion != flyout.PresentationVersion || !flyout.IsShowing(mode) ||
            !_volume.AcceptRefresh(sourceVersion, editVersion, volume)) return;
        flyout.ShowVolume(source.SourceName, _volume.DisplayedPercent, volumeAnchor);
    }

    private async void MediaControl_VolumeWheelRequested(object? sender, PlayerSurfaceWheelEventArgs e)
    {
        ConsumeDedicatedWheelPress(e);
        await PreviewVolumeAsync(e.Delta, updateFlyout: _compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.Volume) == true);
    }

    private void ConsumeDedicatedWheelPress(PlayerSurfaceWheelEventArgs e)
    {
        if (e.IsLeftButtonDown)
        {
            _leftWheelPress = _mediaBarLeftPressId;
            CancelCardGesture();
            EndTaskbarDrag();
        }
        if (e.IsRightButtonDown)
        {
            _rightWheelPress = _mouseInputMonitor.LastRightButtonPressId;
            PlayerMenu.IsOpen = false;
        }
    }

    /// <summary>
    /// 指针进入音量按钮时刷新提示；已有延迟应用候选时显示该候选，避免提示回退到已应用值。
    /// Refreshes the tooltip when the pointer enters the volume button; a pending deferred candidate is shown instead so the
    /// tooltip cannot fall back to the applied value.
    /// </summary>
    private async void MediaControl_VolumeInfoRequested(object? sender, EventArgs e)
    {
        if (_volume.Pending is { } pending)
        {
            MediaControl.SetVolumePreview(pending.Percent);
            return;
        }

        if (_isClosing) return;
        var version = _volume.SourceVersion;
        var edit = _volume.EditVersion;
        var volume = await ReadTaskbarVolumeAsync(_lastSnapshot);
        if (_isClosing || !_volume.AcceptRefresh(version, edit, volume)) return;
        if (_volume.DisplayedPercent is int value) MediaControl.SetVolumePreview(value);
        else MediaControl.SetVolumeUnavailable();
    }

    private async void CompactFlyout_VolumeWheelRequested(int delta)
        => await PreviewVolumeAsync(delta, updateFlyout: true);

    private async Task PreviewVolumeAsync(int delta, bool updateFlyout)
    {
        if (delta == 0 || _isClosing) return;
        var presentation = _compactFlyout?.PresentationVersion;
        if (_volume.Current is null)
        {
            var version = _volume.SourceVersion;
            var edit = _volume.EditVersion;
            var read = await ReadTaskbarVolumeAsync(_lastSnapshot);
            if (_isClosing || !_volume.AcceptRefresh(version, edit, read)) return;
        }
        if (_volume.Current is not { } volume) { MediaControl.SetVolumeUnavailable(); return; }
        var steps = Math.Max(1, Math.Abs(delta) / Mouse.MouseWheelDeltaForOneLine) * (delta > 0 ? 1 : -1);
        var previous = _volume.DisplayedPercent ?? volume.VolumePercent;
        var value = Math.Clamp(previous + steps * 2, 0, 100);
        QueueVolume(value);
        MediaControl.SetVolumePreview(value);
        MediaControl.ShowVolumeWaterFeedback(value, steps, previousPercent: previous);
        if (updateFlyout && _compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.Volume) == true &&
            presentation == _compactFlyout.PresentationVersion) _compactFlyout.SetVolumePreview(value);
    }

    private void MediaControl_VolumeValueRequested(int value)
    {
        if (_compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.Volume) != true || _volume.Current is null) return;
        // 菜单内拖动滑杆同样要刷新按钮提示，与滚轮预览保持一致。
        // Dragging the slider inside the menu refreshes the button tooltip too, matching the wheel preview.
        MediaControl.SetVolumePreview(value);
        QueueVolume(value);
    }

    private void QueueVolume(int value)
    {
        _lastWheelVolumePercent = value;
        _lastWheelVolumeTick = Environment.TickCount64;
        _wheelVolumeGeneration++;
        _volume.Queue(value, _audioInteractionService.BeginMediaEdit());
        _volumeApplyTimer.Stop();
        _volumeApplyTimer.Start();
    }

    private async Task ApplyTaskbarVolumeAsync(TaskbarVolumeSession.Write write)
    {
        bool success;
        var presentation = _compactFlyout?.PresentationVersion;
        try
        {
            success = await _volumeWrites.RunAsync(() => Task.Run(() =>
                _audioInteractionService.ApplyVolumeChange(write.Volume, write.Percent, false, write.MediaEdit,
                    () => !_isClosing && _volume.IsCurrent(write))),
                () => !_isClosing && _volume.IsCurrent(write), CancellationToken.None);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[TaskbarWindow] Volume update failed: {exception}");
            success = false;
        }
        if (_isClosing || !_volume.IsCurrent(write)) return;
        if (success)
        {
            _volume.ConfirmPercent(write.Percent);
            _volume.FinishWrite();
            return;
        }

        var actual = await ReadTaskbarVolumeAsync(_lastSnapshot);
        if (_isClosing || !_volume.IsCurrent(write) || !_volume.AcceptRead(write.SourceVersion, actual)) return;
        _volume.FinishWrite();
        _lastWheelVolumePercent = actual?.VolumePercent;
        if (actual is null) MediaControl.SetVolumeUnavailable();
        else
        {
            MediaControl.SetVolumePreview(actual.VolumePercent);
            MediaControl.SyncVolumeWaterConfirmed(actual.VolumePercent);
        }
        if (_compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.Volume) == true &&
            presentation == _compactFlyout.PresentationVersion)
        {
            if (!_audioInteractionService.IsLatestEdit(write.MediaEdit) && actual is not null)
                _compactFlyout.SetVolumePreview(actual.VolumePercent);
            else
                _compactFlyout.ShowVolumeWriteFailure(actual?.VolumePercent);
        }
    }

    private async void MediaControl_QuickLaunchRequested(QuickLaunchEntry entry)
    {
        _quickLaunchApplyTimer.Stop();
        _pendingQuickLaunch = null;
        await LaunchPlayerAsync(entry);
    }

    private async Task LaunchPlayerAsync(QuickLaunchEntry entry)
    {
        QuickLaunchResult result;
        try
        {
            result = await _sourceActivationService.LaunchAsync(entry);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[TaskbarWindow] Quick launch failed: {exception}");
            result = QuickLaunchResult.Failed;
        }
        if (_isClosing || result == QuickLaunchResult.Success) return;
        ShowQuickLaunchMenu();
        _compactFlyout?.ShowQuickLaunchStatus(QuickOpenMenuPolicy.DescribeFailure(result));
    }

    private void MediaControl_QuickLaunchMenuRequested(object? sender, EventArgs e)
    {
        long press = InputManager.Current.MostRecentInputDevice is MouseDevice
            ? _mouseInputMonitor.LastLeftButtonPressId : 0;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing || _isEnvironmentSuspended)
                return;
            if (press != 0 &&
                _compactFlyout?.ConsumeDismissalPress(TaskbarCompactFlyoutMode.QuickLaunch, press) == true)
                return;
            if (_compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.QuickLaunch) == true)
            {
                _compactFlyout?.Dismiss();
                return;
            }
            ShowQuickLaunchMenu();
        }, DispatcherPriority.Background);
    }

    private void ShowQuickLaunchMenu()
    {
        DismissCapsuleGuide();
        var flyout = GetCompactFlyout();
        flyout.SetTaskbarEdge(CurrentTaskbarEdge);
        var anchor = MediaControl.GetQuickLaunchAnchor();
        if (anchor == default && _floating is { IsVisible: true } floating)
            anchor = TaskBarMediaControl.GetScreenBounds(floating.Controls);
        if (anchor == default && IsVisible && CanPresentCapsule) anchor = GetMediaBarScreenPhysicalBounds();
        if (anchor == default && NativeMethods.GetCursorPos(out var cursor))
            anchor = new TrayIconBounds(cursor.X, cursor.Y, cursor.X + 1, cursor.Y + 1);
        if (anchor != default) flyout.ShowQuickLaunch(SettingsManager.Current.QuickLaunch.Entries ?? [], anchor);
    }

    private void MediaControl_QuickLaunchWheelRequested(object? sender, PlayerSurfaceWheelEventArgs e)
    {
        ConsumeDedicatedWheelPress(e);
        var entries = SettingsManager.Current.QuickLaunch.Entries ?? [];
        if (entries.Count == 0) return;
        var current = _pendingQuickLaunch is null ? 0 : entries.ToList().FindIndex(entry => entry.Id == _pendingQuickLaunch.Id);
        var index = DeferredCircularSelection.Move(current, e.Delta, entries.Count);
        if (index < 0) return;
        _pendingQuickLaunch = entries[index];
        MediaControl.SetQuickLaunchPreview(_pendingQuickLaunch);
        _quickLaunchApplyTimer.Stop();
        _quickLaunchApplyTimer.Start();
    }

    private void MediaControl_OpenTaskManagerRequested(object? sender, EventArgs e)
    {
        try { using var launched = Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); }
        catch (Exception ex) { Debug.WriteLine($"[TaskbarWindow] Could not open Task Manager: {ex}"); }
    }

    private void SettingsManager_ExtraFeaturesSettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(ApplyExtraFeaturesSettings);

    /// <summary>按硬件性能档位解析任务栏稳态定位轮询周期；事件钩子（WinEvent/WM_SETTINGCHANGE/WM_DISPLAYCHANGE）仍即时触发。 / Resolves steady-state taskbar position timer interval for the active hardware tier.</summary>
    internal static TimeSpan ResolvePositionTimerInterval(HardwarePerformanceTier tier) => tier switch
    {
        HardwarePerformanceTier.Minimal => TimeSpan.FromMilliseconds(3000),
        HardwarePerformanceTier.Efficiency => TimeSpan.FromMilliseconds(2500),
        _ => TimeSpan.FromMilliseconds(1500)
    };

    /// <summary>按硬件性能档位解析任务栏稳态占用区探测缓存时长；任务栏图标移动或设置变更仍通过 InvalidateCache 即刻重探。 / Resolves steady-state occupied-area probe cache TTL while WinEvent/setting changes still invalidate immediately.</summary>
    internal static TimeSpan ResolveSteadyOccupiedProbeCacheDuration(HardwarePerformanceTier tier) => tier switch
    {
        HardwarePerformanceTier.Minimal => TimeSpan.FromSeconds(8),
        HardwarePerformanceTier.Efficiency => TimeSpan.FromSeconds(6),
        HardwarePerformanceTier.Balanced => TimeSpan.FromSeconds(4),
        _ => TimeSpan.FromSeconds(3)
    };

    /// <summary>系统持续静音且仅显示柱状频谱时的退避采样周期，有声音到来立即恢复正常频谱帧率。 / Backoff audio polling interval during sustained system silence when only bars are active.</summary>
    internal static TimeSpan ResolveAudioSilenceBackoffInterval(HardwarePerformanceTier tier) =>
        TimeSpan.FromMilliseconds(tier == HardwarePerformanceTier.Minimal ? 300 : 250);

    private void HardwarePerformanceTierPolicy_TierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            var desiredPositionInterval = ResolvePositionTimerInterval(HardwarePerformanceTierPolicy.CurrentTier);
            if (_timer.Interval != desiredPositionInterval)
                _timer.Interval = desiredPositionInterval;
            ApplyExtraFeaturesSettings();
            MediaControl.ApplyAppearanceSettings();
            MediaControl.ApplyPerformanceTierSettings();
            _floating?.Controls.ApplyAppearanceSettings();
            _gameCapsule?.Controls.ApplyAppearanceSettings();
            _floating?.Controls.ApplyPerformanceTierSettings();
            _gameCapsule?.Controls.ApplyPerformanceTierSettings();
            UpdateAudioSampling();
        }, DispatcherPriority.Background);
    }

    private void OnAudioPresentationChanged(object? sender, EventArgs e) => UpdateAudioSampling();

    private void OnAudioHostVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible) DismissMenuFrame();
        UpdateAudioSampling();
    }

    private static int ResolveEffectiveSpectrumHz()
    {
        var spectrum = SettingsManager.Current.SpectrumComponent.Normalize();
        int capHz = Math.Max(1, HardwarePerformanceTierPolicy.CurrentBudget.SpectrumMaxHz);
        return Math.Clamp(spectrum.RefreshRateHz, 1, capHz);
    }

    private static int ResolveEffectiveMusicLightHz()
    {
        int capHz = Math.Max(1, HardwarePerformanceTierPolicy.CurrentBudget.SpectrumMaxHz);
        return Math.Clamp(30, 1, capHz);
    }

    private TaskBarMediaControl? FloatingAudioTarget =>
        _floating is { CanSampleAudio: true } live ? live.Controls :
        _gameCapsule is { CanSampleAudio: true } game ? game.Controls : null;

    private bool DockAudioVisible => IsVisible && !HiddenByFloatingCapsule && !IsTaskbarPresentationSuspended && !_fullscreenGameFocused;

    private bool DockSpectrumActive => DockAudioVisible && _appliedOrientation == LayoutOrientation.Horizontal &&
        MediaControl.IsSpectrumPresented && _audioMonitorService.SelectTaskbarPlayer(_mediaSessions.CurrentSnapshot);

    private TimeSpan AudioTimerInterval(bool light, bool spectrum) =>
        spectrum && !light && !DockSpectrumActive && _audioMonitorService.IsStreamSilent
            ? ResolveAudioSilenceBackoffInterval(HardwarePerformanceTierPolicy.CurrentTier)
            : ResolveSteadyAudioTimerInterval(light, spectrum);

    private static bool ShouldSampleMusicLight(TaskBarMediaControl target) =>
        target.NeedsMusicLightSamples &&
        (HardwarePerformanceTierPolicy.CurrentBudget.KeepLoopbackForAmbientGlow || target.NeedsKineticStageSamples);

    private (bool Light, bool Spectrum) SamplingNeeds(TaskBarMediaControl? floating) =>
        (DockAudioVisible && ShouldSampleMusicLight(MediaControl) || floating != null && ShouldSampleMusicLight(floating),
        DockSpectrumActive ||
        DockAudioVisible && _appliedOrientation == LayoutOrientation.Horizontal && MediaControl.NeedsVoiceprintSamples ||
         floating?.IsSpectrumPresented == true || floating?.NeedsVoiceprintSamples == true);

    private static TimeSpan ResolveSteadyAudioTimerInterval(bool presentLight, bool presentSpectrum)
    {
        int hz = presentLight && presentSpectrum
            ? Math.Max(ResolveEffectiveMusicLightHz(), ResolveEffectiveSpectrumHz())
            : presentLight
                ? ResolveEffectiveMusicLightHz()
                : ResolveEffectiveSpectrumHz();
        return TimeSpan.FromMilliseconds(Math.Max(16, (int)Math.Round(1000d / hz)));
    }

    private void UpdateAudioSampling()
    {
        var floating = FloatingAudioTarget;
        var (presentLight, presentSpectrum) = SamplingNeeds(floating);
        bool dockNeedsSamples = IsVisible && !HiddenByFloatingCapsule &&
            !IsTaskbarPresentationSuspended && !_fullscreenGameFocused && (presentLight || presentSpectrum);
        bool needsSamples = !HostUnavailable && !IsBackgroundPruned &&
            (dockNeedsSamples || floating != null && (presentLight || presentSpectrum));
        if (!needsSamples)
        {
            _spectrumTimer.Stop();
            _nextMusicLightSample = _nextSpectrumSample = 0;
            return;
        }

        // 使用稳态周期并在实际变化时才改写 Interval，避免每次 Tick 销毁/重建 Win32 计时器。
        // Keep a steady timer interval and only mutate Interval when the target period actually changes.
        var desired = AudioTimerInterval(presentLight, presentSpectrum);
        if (_spectrumTimer.Interval != desired)
            _spectrumTimer.Interval = desired;

        if (!_spectrumTimer.IsEnabled)
        {
            _spectrumTimer.Start();
            // A newly visible band or light still gets its first sample promptly without setting a 1 ms timer interval.
            Dispatcher.BeginInvoke(() => SampleTaskbarAudio(null, EventArgs.Empty), DispatcherPriority.Background);
        }
    }

    private void SampleTaskbarAudio(object? sender, EventArgs e)
    {
        if (HostUnavailable || IsBackgroundPruned) return;
        long now = Stopwatch.GetTimestamp();
        var floating = FloatingAudioTarget;
        var (presentLight, presentSpectrum) = SamplingNeeds(floating);
        long lightPeriod = Stopwatch.Frequency / ResolveEffectiveMusicLightHz();
        if (!presentLight)
            _nextMusicLightSample = 0;
        else if (TakeAudioSampleSlot(now, lightPeriod, ref _nextMusicLightSample))
        {
            bool available = _audioMonitorService.GetMusicBands(out var bands);
            if ((DockAudioVisible && MediaControl.NeedsKineticStageSamples || floating?.NeedsKineticStageSamples == true) &&
                (!available || !_audioMonitorService.GetKineticWaveBands(_kineticWaveBands)))
                Array.Clear(_kineticWaveBands);
            void ApplyLight(TaskBarMediaControl target)
            {
                if (target.NeedsKineticStageSamples)
                    target.ApplyKineticStageSample(available, bands, _kineticWaveBands);
                target.ApplyMusicLightBandSample(available, bands);
            }
            if (DockAudioVisible && ShouldSampleMusicLight(MediaControl)) ApplyLight(MediaControl);
            if (floating != null && ShouldSampleMusicLight(floating)) ApplyLight(floating);
        }

        if (!presentSpectrum)
            _nextSpectrumSample = 0;
        else if (TakeAudioSampleSlot(now, _spectrumSamplePeriod, ref _nextSpectrumSample))
        {
            if (DockSpectrumActive)
            {
                var dockBands = _spectrumBands.AsSpan(0, MediaControl.EffectiveSpectrumBandCount);
                _audioMonitorService.GetTaskbarSpectrum(_mediaSessions.CurrentSnapshot, dockBands);
                MediaControl.ApplySpectrum(dockBands);
            }
            if (floating?.IsSpectrumPresented == true)
            {
                int count = floating.EffectiveSpectrumBandCount;
                _audioMonitorService.GetSpectrum(_spectrumBands, count);
                floating.ApplySpectrum(_spectrumBands.AsSpan(0, count));
            }

            bool dockWave = DockAudioVisible && MediaControl.NeedsVoiceprintSamples;
            bool floatingWave = floating?.NeedsVoiceprintSamples == true;
            if (dockWave || floatingWave)
            {
                // Read the panel's cached FFT once even when both capsules are visible.
                ReadOnlySpan<float> sample = _audioMonitorService.GetMelodyBands(_voiceprintBands) ? _voiceprintBands : [];
                if (dockWave) MediaControl.ApplyVoiceprintSample(sample, now);
                if (floatingWave) floating!.ApplyVoiceprintSample(sample, now);
            }
        }

        if (!presentLight && !presentSpectrum)
        {
            UpdateAudioSampling();
            return;
        }

        var desired = AudioTimerInterval(presentLight, presentSpectrum);
        if (_spectrumTimer.Interval != desired)
            _spectrumTimer.Interval = desired;
    }

    private static bool TakeAudioSampleSlot(long now, long period, ref long next)
    {
        if (now < next)
            return false;

        // Preserve the cadence and skip elapsed slots when the dispatcher was busy.
        next = next == 0 ? now + period : now + period - (now - next) % period;
        return true;
    }

    private void ApplyExtraFeaturesSettings()
    {
        if (MediaControl.IsHoldingTrackGap && !MediaControl.MayHoldTrackGap(_mediaSessions.HasManualSelection))
            CommitTaskbarTrackGap();
        int effectiveSpectrumHz = ResolveEffectiveSpectrumHz();
        long period = Stopwatch.Frequency / effectiveSpectrumHz;
        if (_spectrumSamplePeriod != period)
        {
            _spectrumSamplePeriod = period;
            _nextSpectrumSample = 0;
            if (_spectrumTimer.IsEnabled)
            {
                var (presentLight, presentSpectrum) = SamplingNeeds(FloatingAudioTarget);
                if (presentLight || presentSpectrum)
                {
                    var desired = ResolveSteadyAudioTimerInterval(presentLight, presentSpectrum);
                    if (_spectrumTimer.Interval != desired)
                        _spectrumTimer.Interval = desired;
                }
            }
        }
        var performance = SettingsManager.Current.PerformanceComponent.Normalize();
        MediaControl.ApplyQuickLaunchEntries(SettingsManager.Current.QuickLaunch.Entries ?? []);
        _floating?.Controls.ApplyQuickLaunchEntries(SettingsManager.Current.QuickLaunch.Entries ?? []);
        _floating?.Controls.ApplyTaskbarExperienceSettings();
        _gameCapsule?.Controls.ApplyTaskbarExperienceSettings();
        _floating?.Controls.NotifyAudioPresentationChanged();
        _gameCapsule?.Controls.ApplyQuickLaunchEntries(SettingsManager.Current.QuickLaunch.Entries ?? []);
        MediaControl.ApplyTaskbarExperienceSettings();
        // 是否订阅指标采样按控件算出的性能组件显隐决定：静置层显隐的唯一判据在 TaskbarRestLayoutPolicy 里，
        // 宿主自行读一遍 PerformanceVisible 会在"无媒体时不保留性能组件"的状态下继续空转采样。
        // Whether to subscribe for metric sampling follows the performance component's visibility as the control computed it: the only authority on
        // rest-layer visibility is TaskbarRestLayoutPolicy, and reading PerformanceVisible here instead would keep sampling for nothing while the
        // performance component is not kept without media.
        SynchronizeMetricsSubscription(performance);
    }

    private void SynchronizeMetricsSubscription(PerformanceComponentSettings performance)
    {
        var metrics = (performance.Metrics ?? [MetricKind.SystemMemory]).Distinct().ToArray();
        var interval = TimeSpan.FromMilliseconds(performance.RefreshIntervalMilliseconds);
        var shouldSubscribe = _hasSafePlacement && !HiddenByFloatingCapsule && !_isClosing && !_isEnvironmentSuspended && !IsBackgroundPruned &&
                              !IsTaskbarPresentationSuspended && !_fullscreenGameFocused && MediaControl.IsPerformanceComponentVisible;
        var configurationChanged = _metricsSubscription is not null &&
                                   (!_subscribedMetricKinds.SequenceEqual(metrics) || _subscribedMetricInterval != interval);
        var transition = MetricPresentationPolicy.ResolveSubscriptionTransition(
            shouldSubscribe,
            _metricsSubscription is not null,
            configurationChanged);
        if (transition == MetricSubscriptionTransition.None)
            return;

        if (transition == MetricSubscriptionTransition.Unsubscribe)
        {
            DisposeMetricsSubscription();
            return;
        }

        if (transition == MetricSubscriptionTransition.Renew)
            DisposeMetricsSubscription();
        _metricCycleIndex = 0;
        _metricSampleCount = 0;
        var generation = _metricsSubscriptionGeneration;
        _metricsSubscription = _metricsMonitor.Subscribe(
            metrics,
            interval,
            snapshot => ApplyMetricsSnapshot(generation, snapshot));
        _subscribedMetricKinds = metrics;
        _subscribedMetricInterval = interval;
    }

    private void ApplyMetricsSnapshot(int generation, SystemMetricsSnapshot snapshot)
    {
        if (generation != _metricsSubscriptionGeneration || _isClosing || _isEnvironmentSuspended || IsTaskbarPresentationSuspended)
            return;
        var settings = SettingsManager.Current.PerformanceComponent.Normalize();
        var metrics = settings.Metrics ?? [MetricKind.SystemMemory];
        if (metrics.Count == 0)
            return;
        _metricCycleIndex = Math.Clamp(_metricCycleIndex, 0, metrics.Count - 1);
        _metricSampleCount++;
        _metricCycleIndex = MetricPresentationPolicy.Advance(_metricCycleIndex, _metricSampleCount, metrics.Count);
        MediaControl.ApplyPerformanceText(MetricPresentationPolicy.Format(metrics[_metricCycleIndex], snapshot), settings.OpenTaskManagerOnClick);
        _foregroundSamplingSession.RequestRefresh();
    }

    private void DisposeMetricsSubscription()
    {
        _metricsSubscriptionGeneration++;
        _metricsSubscription?.Dispose();
        _metricsSubscription = null;
        _subscribedMetricKinds = [];
        _subscribedMetricInterval = null;
    }

    private void MediaControl_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (MediaControl.IsHoldingTrackGap) return;
        if (e.ChangedButton == MouseButton.Left)
        {
            _mediaBarLeftPressId = _mouseInputMonitor.LastLeftButtonPressId;
            _lastWpfPress = _mediaBarLeftPressId;
        }

        var nonDraggableHit = e.OriginalSource is DependencyObject source && MediaControl.IsNonDraggableControl(source);
        BeginCardHold(e.OriginalSource as DependencyObject);

        // 临时诊断线：预览阶段看到什么命中、不可拖动控件判定结果、拖动是否开启。定位后撤掉。
        // Temporary diagnostic: what the tunnel phase hit, the non-draggable verdict, and whether a drag starts.
        AppLogService.Current?.Info("Transport",
            $"preview down src={e.OriginalSource?.GetType().Name} nonDraggable={nonDraggableHit} " +
            $"suspended={IsTaskbarPresentationSuspended} hitVisible={MediaControl.IsHitTestVisible}");

        if (e.ChangedButton != MouseButton.Left ||
            SettingsManager.Current.TaskbarBarPositionLocked || MediaControl.IsTaskbarCorner ||
            nonDraggableHit)
        {
            return;
        }

        // 性能组件是可点击控件而不是可拖动的空白：命中它时不开拖动，否则这次点击的抬起事件会被拖动路径标记为已处理，
        // 组件上声明的 MouseLeftButtonUp 永远不会执行，点击打开任务管理器就永远不生效。
        // The performance component is a clickable control rather than draggable background: a hit on it must not start a
        // drag, because the drag path marks the matching mouse-up as handled and the component's own MouseLeftButtonUp then
        // never runs, which is what kept "open Task Manager on click" from ever working.
        if (e.OriginalSource is DependencyObject performanceSource &&
            SettingsManager.Current.PerformanceComponent.OpenTaskManagerOnClick &&
            MediaControl.IsPerformanceComponentClick(performanceSource))
        {
            _isTaskManagerClickPending = true;
            return;
        }

        if (!TryGetConfirmedTaskbarViewport(out var viewport) || !GetCursorPos(out var cursor))
            return;

        var taskbarRect = viewport.ClientOnScreen;
        var dpiScale = viewport.DpiScale;
        var isVertical = _appliedOrientation == LayoutOrientation.Vertical;
        var primaryLength = isVertical
            ? taskbarRect.Bottom - taskbarRect.Top
            : taskbarRect.Right - taskbarRect.Left;
        var canvas = MediaControl.CurrentLayout?.Canvas;
        var primarySizeDip = isVertical ? canvas?.Height ?? 168 : canvas?.Width ?? 300;
        var primarySize = (int)Math.Round(primarySizeDip * dpiScale);

        // Invert PositionBar's canvas transform even while the host and WPF disagree on DPI.
        if (!TryGetDragOrigin(GetActiveControl(), isVertical, ResolveCanvasDpiScale(dpiScale), out _dragStartBarPrimary))
            return;
        _dragStartCursorPrimary = isVertical ? cursor.Y : cursor.X;
        _dragPrimaryLimit = Math.Max(0, primaryLength - primarySize);
        // 延迟捕获鼠标直到超过拖动阈值：小于 4 DIP 的短按保持原生点击语义（打开完整层/切换播放/待机卡片），
        // 按住拖动超过阈值后才接管鼠标并抑制松手后的点击。
        // Defer mouse capture until the drag threshold is crossed so clicks under 4 DIP preserve normal click actions
        // (open full panel / toggle playback / idle card) while sustained drags seamlessly reposition the capsule.
        _isDragPending = true;
    }

    internal static bool TryGetDragOrigin(FrameworkElement control, bool vertical,
        (double X, double Y) canvasDpi, out int origin)
    {
        double pixels = vertical ? Canvas.GetTop(control) * canvasDpi.Y : Canvas.GetLeft(control) * canvasDpi.X;
        origin = 0;
        if (!double.IsFinite(pixels) || pixels < int.MinValue || pixels > int.MaxValue)
            return false;
        origin = (int)Math.Round(pixels);
        return true;
    }

    private void MediaControl_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (TrackCardGesture(e)) return;
        if (_isTaskManagerClickPending && e.LeftButton != MouseButtonState.Pressed)
            _isTaskManagerClickPending = false;

        if (!_isDragging && !_isDragPending)
            return;

        if (e.LeftButton != MouseButtonState.Pressed || SettingsManager.Current.TaskbarBarPositionLocked)
        {
            EndTaskbarDrag();
            return;
        }

        if (!GetCursorPos(out var cursor))
            return;

        var cursorPrimary = _appliedOrientation == LayoutOrientation.Vertical ? cursor.Y : cursor.X;
        if (_isDragPending)
        {
            var dpiScale = _taskBarService.GetTaskbarDpiScale(_lastTaskbarHandle);
            if (Math.Abs(cursorPrimary - _dragStartCursorPrimary) < 4 * Math.Max(1, dpiScale))
                return;
            _isDragPending = false;
            if (!Mouse.Capture(GetActiveControl(), CaptureMode.SubTree))
            {
                EndTaskbarDrag(releaseCapture: false, commitPreview: false);
                return;
            }
            _coldProbeCheck.Cancel();
            _shellProbeCheck.Cancel();
            _isDragging = true;
            _lastDragLayoutTicks = 0;
            _lastAppliedDragCursorPrimary = _dragStartCursorPrimary;
            _hasPendingDragCursor = false;
            _dragPreview = null;
            MediaControl.SuppressNextSurfaceClick();
        }

        TrackDragCursor(cursorPrimary);
        e.Handled = true;
    }

    private void TrackDragCursor(int cursorPrimary)
    {
        _pendingDragCursorPrimary = cursorPrimary;
        _hasPendingDragCursor = true;
        long nowTicks = Stopwatch.GetTimestamp();
        long interval = DragIntervalTicks(DisplayRefreshRatePolicy.CurrentDesiredFrameRate);
        if (ShouldApplyDragFrame(_lastDragLayoutTicks, nowTicks, interval,
                _lastAppliedDragCursorPrimary, cursorPrimary, DragImmediateStepPixels))
        {
            _dragTail.Stop();
            ApplyDragCursorPrimary(cursorPrimary, nowTicks);
        }
        else if (cursorPrimary == _lastAppliedDragCursorPrimary)
        {
            _hasPendingDragCursor = false;
            _dragTail.Stop();
        }
        else if (!_dragTail.IsEnabled)
        {
            // Do not require a second mouse move or a button-up to paint the final sample.
            _dragTail.Interval = Stopwatch.GetElapsedTime(nowTicks, _lastDragLayoutTicks + interval);
            _dragTail.Start();
        }
    }

    private void FlushDragTail(object? sender, EventArgs e)
    {
        _dragTail.Stop();
        if (_isDragging && _hasPendingDragCursor && !HostUnavailable && !IsTaskbarPresentationSuspended &&
            !SettingsManager.Current.TaskbarBarPositionLocked)
            ApplyDragCursorPrimary(_pendingDragCursorPrimary, Stopwatch.GetTimestamp());
    }

    private void ApplyDragCursorPrimary(int cursorPrimary, long timestampTicks)
    {
        var targetPrimary = Math.Clamp(
            _dragStartBarPrimary + cursorPrimary - _dragStartCursorPrimary,
            0,
            _dragPrimaryLimit);

        if (!TryGetConfirmedTaskbarViewport(out var viewport))
            return;

        var dragTaskbarRect = viewport.ClientOnScreen;
        var dragDpiScale = viewport.DpiScale;
        var dragOrientation = _appliedOrientation ?? LayoutOrientation.Horizontal;
        var dragIsVertical = dragOrientation == LayoutOrientation.Vertical;
        var dragPrimaryLength = dragIsVertical
            ? dragTaskbarRect.Bottom - dragTaskbarRect.Top
            : dragTaskbarRect.Right - dragTaskbarRect.Left;
        var dragCanvas = MediaControl.CurrentLayout?.Canvas;
        var dragPrimarySize = (int)Math.Round(
            (dragIsVertical ? dragCanvas?.Height ?? 168 : dragCanvas?.Width ?? 300) * dragDpiScale);
        var safeRanges = GetAvailableSafeRangesForDrag(viewport, dragOrientation);
        if (safeRanges.Count == 0) return;
        var dragEdgePadding = ResolveEdgePaddingPixels(dragDpiScale);
        var dragPlacement = TaskbarBarPlacementCalculator.ResolveDragPlacement(
            targetPrimary,
            safeRanges,
            dragPrimarySize,
            dragPrimaryLength,
            dragEdgePadding);

        // 拖动期间仅在本地保存预览位置，松手时一次性写回 SettingsManager，避免每次 MouseMove 触发全局布局事件风暴。
        // Keep drag placement in local preview state and commit once to SettingsManager on drag end, avoiding global layout event storms per MouseMove.
        _dragPreview = dragPlacement;
        _lastDragLayoutTicks = timestampTicks;
        _lastAppliedDragCursorPrimary = cursorPrimary;
        _hasPendingDragCursor = false;
        _expansionProbe = null;
        if (AvoidTaskbarIcons && dragPlacement.SelectedRange.Length > 0)
        {
            _lastStableSafeRange = new TaskbarSafeRangeSnapshot(
                _lastTaskbarHandle,
                dragPrimaryLength,
                dragOrientation,
                dragDpiScale,
                dragPlacement.Position,
                dragPlacement.Position,
                dragPlacement.SlotCenter,
                ResolveUsableRange(dragPlacement.SelectedRange, dragOrientation, dragDpiScale));
            _resolvedPosition = dragPlacement.Position;
        }

        var windowHandle = _windowHandle != IntPtr.Zero ? _windowHandle : new WindowInteropHelper(this).Handle;
        if (_lastTaskbarHandle != IntPtr.Zero && windowHandle != IntPtr.Zero)
            CalculateAndSetPosition(_lastTaskbarHandle, windowHandle);
    }

    internal static bool ShouldApplyDragFrame(
        long lastAppliedTicks,
        long nowTicks,
        long minIntervalTicks,
        int lastAppliedCursorPrimary,
        int currentCursorPrimary,
        int immediateStepPixels)
    {
        if (lastAppliedTicks != 0 && currentCursorPrimary == lastAppliedCursorPrimary)
            return false;

        if (lastAppliedTicks == 0 || nowTicks - lastAppliedTicks >= minIntervalTicks)
            return true;

        return Math.Abs(currentCursorPrimary - lastAppliedCursorPrimary) >= immediateStepPixels;
    }

    internal static bool IsChildRectAlignedWithTaskbar(RECT childRect, RECT taskbarRect)
    {
        int childWidth = childRect.Right - childRect.Left;
        int childHeight = childRect.Bottom - childRect.Top;
        int taskbarWidth = taskbarRect.Right - taskbarRect.Left;
        int taskbarHeight = taskbarRect.Bottom - taskbarRect.Top;
        if (childWidth <= 0 || childHeight <= 0 || taskbarWidth <= 0 || taskbarHeight <= 0)
            return false;

        return childRect.Left == taskbarRect.Left && childRect.Top == taskbarRect.Top &&
               childRect.Right == taskbarRect.Right && childRect.Bottom == taskbarRect.Bottom;
    }

    private void MediaControl_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        if (ReleaseCardHold())
        {
            _mediaBarLeftPressId = 0;
            e.Handled = true;
            return;
        }

        _mediaBarLeftReleaseId = _mediaBarLeftPressId;
        _mediaBarLeftPressId = 0;
        if (_mediaBarLeftReleaseId != 0)
        {
            // Both the backing mouse handler and Button.Click route synchronously from this release.
            // Clear the id before another input is dispatched so keyboard and automation have no mouse id.
            Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => _mediaBarLeftReleaseId = 0));
        }

        if (_isTaskManagerClickPending)
        {
            _isTaskManagerClickPending = false;
            // 指针可能已经移到别的元素上，因此抬起时重新判定命中，而不是相信按下时的结论。
            // The pointer may have moved onto another element, so the hit is re-evaluated on release instead of trusting the
            // verdict from the press.
            if (e.OriginalSource is DependencyObject source && MediaControl.IsPerformanceComponentClick(source))
            {
                MediaControl.RequestOpenTaskManager();
                e.Handled = true;
            }

            return;
        }

        if (_isDragPending && !_isDragging)
        {
            _isDragPending = false;
            return;
        }

        if (!_isDragging)
            return;

        MediaControl.SuppressNextSurfaceClick();
        EndTaskbarDrag();
        e.Handled = true;
    }

    private void FullscreenLyricsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        PlayerMenu.IsOpen = false;
        MediaControl.RequestFullscreenLyrics();
    }

    private async void IdentifySongMenuItem_Click(object sender, RoutedEventArgs e)
    {
        PlayerMenu.IsOpen = false;
        // Open only the service home page. The user starts recognition and controls permission there.
        if (!await Task.Run(() => ExternalLinkLauncher.TryOpen("https://www.shazam.com/zh")) && !_isClosing)
            MediaControl.SetWheelResult(new WheelTooltipResult(Translations.Get("Quick.IdentifySong"),
                Translations.Get("Update.Reason.DownloadPageOpenFailed")));
    }

    private void OpenFullPanelMenuItem_Click(object sender, RoutedEventArgs e)
    {
        PlayerMenu.IsOpen = false;
        ScheduleOpenFullPanelRequested(0);
    }

    private IReadOnlyList<TaskbarPrimaryRange> GetAvailableSafeRangesForDrag(
        TaskbarClientViewport viewport,
        LayoutOrientation orientation)
    {
        var taskbarRect = viewport.ClientOnScreen;
        double dpiScale = viewport.DpiScale;
        var primaryLength = orientation == LayoutOrientation.Horizontal
            ? taskbarRect.Right - taskbarRect.Left
            : taskbarRect.Bottom - taskbarRect.Top;
        var edgePadding = ResolveEdgePaddingPixels(dpiScale);
        var fallback = ResolveFullUsableRange(primaryLength, dpiScale);
        if (!AvoidTaskbarIcons)
            return [fallback];
        if (_lastTaskbarHandle == IntPtr.Zero) return [];

        var live = orientation == LayoutOrientation.Horizontal
            ? TaskbarOccupiedAreaProbe.ReadLiveButtons(_lastTaskbarHandle, taskbarRect, dpiScale, _isSystemTaskbarCentered)
            : default;
        if (TryReadOccupiedArea(taskbarRect, orientation, dpiScale, edgePadding, out var ranges))
        {
            if (orientation != LayoutOrientation.Horizontal) return ranges;
            var margins = new TaskbarFreeRangeCalculator.DockMargins(primaryLength, edgePadding, dpiScale, live);
            return margins.ForDisplay(live.LimitSlots(ranges));
        }

        if (_lastStableSafeRange is { } snapshot &&
            snapshot.TaskbarHandle == _lastTaskbarHandle &&
            snapshot.PrimaryLength == primaryLength &&
            snapshot.Orientation == orientation &&
            snapshot.DpiScale.Equals(dpiScale) &&
            snapshot.Range.Length > 0)
        {
            var clipped = live.Limit(snapshot.Range);
            if (orientation == LayoutOrientation.Horizontal && clipped.Length / dpiScale < TaskbarRestMetrics.MinimumRecordSlotDip)
                return [];
            return [clipped];
        }

        return [];
    }

    private void MediaControl_DesiredSizeChanged(object? sender, MediaBarSizeRequestEventArgs eventArgs)
    {
        var request = eventArgs.Request;
        if (_isClosing || _appliedOrientation is not { } orientation)
            return;

        _lastDesiredSizeRequest = request;
        if (_isDragging || HoldingShell || IsTaskbarPresentationSuspended || RemainingProbeCooldown > TimeSpan.Zero)
        {
            _pendingSizeRequest = request;
            return;
        }

        _pendingSizeRequest = null;
        ApplyDesiredSizeRequest(request, orientation);
    }

    private void ReloadTaskbarHostMenuItem_Click(object sender, RoutedEventArgs e)
    {
        PlayerMenu.IsOpen = false;
        _hostActions.RequestTaskbarHostReload();
    }

    // 只发布确认的安全空间，不把动画途中或待机时的封面高度当作可用长度。
    // Report the confirmed slot, never the height of an idle cover or an in-flight resize.
    private void ReportTaskbarLayout(double? availableHeightDip = null)
    {
        double? width = _appliedOrientation == LayoutOrientation.Vertical ? MediaControl.CurrentLayout?.Canvas.Width : null;
        if (width.HasValue && !availableHeightDip.HasValue &&
            _lastStableSafeRange is { Orientation: LayoutOrientation.Vertical } prior &&
            prior.TaskbarHandle == _lastTaskbarHandle && AvoidTaskbarIcons)
            availableHeightDip = prior.Range.Length / prior.DpiScale;
        bool progress = SettingsManager.Current.TaskbarExperience.RestProgressVisible &&
            (!_lastSnapshot.IsConnected || _lastSnapshot.Duration > 0);
        _lengthConstraints.ReportLayout(this, _targetMonitorDeviceId, CurrentTaskbarEdge, width,
            availableHeightDip ?? double.PositiveInfinity, progress,
            MediaControl.VerticalPrimaryTextHeightDip, MediaControl.VerticalFullTextHeightDip,
            corner: MediaControl.IsTaskbarCorner && WantsCorner);
    }

    private double GetAvailablePrimaryLengthDip(LayoutOrientation orientation)
    {
        if (!TryGetConfirmedTaskbarViewport(out var viewport))
            return 0;

        // BUG-1405: measuring a lyric is not a taskbar measurement. Only a
        // real placement pass owns the cache, deadlines and expansion evidence.
        var bounds = viewport.ClientOnScreen;
        int length = orientation == LayoutOrientation.Horizontal
            ? bounds.Right - bounds.Left : bounds.Bottom - bounds.Top;
        TaskbarPrimaryRange range;
        if (!AvoidTaskbarIcons)
            range = ResolveFullUsableRange(length, viewport.DpiScale);
        else
        {
            var saved = SettingsManager.Current.DockFor(_targetMonitorDeviceId, viewport.DpiScale);
            if (!TryReuseStableSafeRange(length, orientation, viewport.DpiScale, saved.Position, saved.SlotCenter,
                out range, out _)) return 0;
            if (orientation == LayoutOrientation.Horizontal)
                range = TaskbarOccupiedAreaProbe.ReadLiveButtons(viewport.Parent, bounds, viewport.DpiScale,
                    _isSystemTaskbarCentered).Limit(range);
            if (_taskbarButtonsMoved)
                range = PendingButtonSlot(range, orientation, viewport);
        }
        if (range.Length <= 0) return 0;
        range = ResolveCornerRange(range, viewport.DpiScale, CornerMinimumWidth(viewport), out _);
        double maximum = range.Length / viewport.DpiScale;
        return orientation == LayoutOrientation.Vertical && MediaControl.CurrentLayout?.Canvas is { } canvas
            ? MediaControl.FitVerticalSlot(canvas.Width, maximum)
            : maximum;
    }

    internal static TaskbarPrimaryRange PendingButtonSlot(TaskbarPrimaryRange slot, LayoutOrientation orientation,
        nint window, (nint WindowHandle, bool HasRect, int Left, int Top, int Right, int Bottom)? region)
    {
        if (region is not { HasRect: true } clip || clip.WindowHandle != window) return default;
        return TaskbarFreeRangeCalculator.Intersect(slot, orientation == LayoutOrientation.Horizontal
            ? new(clip.Left, clip.Right) : new(clip.Top, clip.Bottom));
    }

    // The invalidated key can never authorize reuse, input or visibility.
    // Keep only its upper bound on width for the next paint of this same slot.
    internal readonly record struct LostPaintLimit(TaskbarClientViewport Viewport, LayoutOrientation Orientation,
        TaskbarPrimaryRange Painted)
    {
        internal TaskbarPrimaryRange Limit(TaskbarPrimaryRange slot, LayoutOrientation orientation, TaskbarClientViewport current) =>
            current == Viewport && Orientation == orientation
                ? TaskbarFreeRangeCalculator.Intersect(slot, Painted) : default;
    }

    private void InvalidateLostPaint()
    {
        if (_lastAppliedPaintRegion is { HasRect: true } clip && clip.WindowHandle == _windowHandle &&
            (_taskbarButtonsMoved || HoldingShell) && IsVisible && CanPresentCapsule && !_isDragging &&
            _lastStableSafeRange is { } stable && TryGetConfirmedTaskbarViewport(out var viewport))
        {
            var painted = PendingButtonSlot(stable.Range, stable.Orientation, viewport);
            _lostPaintLimit = new(viewport, stable.Orientation, painted);
        }
        _lastAppliedPaintRegion = null;
    }

    // BUG-1426. The worker measures from the normal inset. A verified corner
    // already paints from zero. Subtracting that inset from a single disc
    // again would eject it from the corner on every Explorer button change.
    internal static TaskbarPrimaryRange PendingPaintBudget(TaskbarPrimaryRange slot, LayoutOrientation orientation,
        double dpi, bool cornerActive, double? minimumWidth) =>
        cornerActive && orientation == LayoutOrientation.Horizontal
            ? ResolveCornerRange(slot, dpi, minimumWidth, out _)
            : slot;

    private TaskbarPrimaryRange PendingButtonSlot(TaskbarPrimaryRange slot, LayoutOrientation orientation,
        TaskbarClientViewport viewport)
    {
        // Limit to the intersection with actual paint, including after a region loss.
        slot = PendingPaintBudget(slot, orientation, viewport.DpiScale, MediaControl.IsTaskbarCorner,
            CornerMinimumWidth(viewport));
        return _lastAppliedPaintRegion is null && _lostPaintLimit is { } limit
            ? limit.Limit(slot, orientation, viewport)
            : PendingButtonSlot(slot, orientation, viewport.Child, _lastAppliedPaintRegion);
    }

    private TaskbarPrimaryRange GetPreferredSafeRange(
        TaskbarClientViewport viewport,
        LayoutOrientation orientation,
        out bool isSafePlacement,
        bool animationFrame = false)
    {
        isSafePlacement = false;
        var taskbarRect = viewport.ClientOnScreen;
        double dpiScale = viewport.DpiScale;
        var primaryLength = orientation == LayoutOrientation.Horizontal
            ? taskbarRect.Right - taskbarRect.Left
            : taskbarRect.Bottom - taskbarRect.Top;
        var edgePadding = ResolveEdgePaddingPixels(dpiScale);
        var fallback = ResolveFullUsableRange(primaryLength, dpiScale);
        var preview = _isDragging ? _dragPreview : null;
        var storedDock = SettingsManager.Current.DockFor(_targetMonitorDeviceId, dpiScale);
        var configuredPosition = preview?.Position ?? storedDock.Position;
        var slotCenter = preview.HasValue ? preview.Value.SlotCenter : storedDock.SlotCenter;

        if (!AvoidTaskbarIcons)
        {
            _coldProbeCheck.Cancel();
            _shellProbeCheck.Cancel();
            _lastStableSafeRange = null;
            _expansionProbe = null;
            _taskbarButtonsMoved = false;
            _resolvedPosition = TaskbarAutoPositionPolicy.Resolve(
                configuredPosition,
                CurrentTaskbarEdge,
                _isSystemTaskbarCentered,
                [fallback]);
            isSafePlacement = true;
            return fallback;
        }

        if (_lastTaskbarHandle == IntPtr.Zero)
        {
            _resolvedPosition = TaskbarAutoPositionPolicy.Resolve(
                configuredPosition,
                CurrentTaskbarEdge,
                _isSystemTaskbarCentered,
                []);
            return fallback;
        }

        // 自动隐藏后会短暂冻结占用区探测；这时不能把媒体栏退回整条任务栏的保守区间，否则 Start 定位会立即跳到左边缘，
        // 然后只能等下一次 1.5 s 定位轮询才回到原位。同一任务栏、主轴长度、DPI、方向和位置偏好下，上一个已发布的安全区间比保守回退更安全。
        // Auto-hide briefly freezes occupied-area probing. Falling back to the whole taskbar here would immediately move Start placement to the left edge
        // and leave it there until the next 1.5 s position tick. For the same taskbar, primary length, DPI, orientation, and position preference, the last
        // published safe range is safer than that fallback.
        bool hasPrevious = TryReuseStableSafeRange(primaryLength, orientation, dpiScale, configuredPosition, slotCenter,
            out var previousRange, out var previousResolvedPosition);
        var buttons = orientation == LayoutOrientation.Horizontal
            ? TaskbarOccupiedAreaProbe.ReadLiveButtons(_lastTaskbarHandle, taskbarRect, dpiScale, _isSystemTaskbarCentered)
            : default;
        // Animation frames use the last accepted geometry. Probe publications call PositionBar
        // independently and can still shrink or hide a capsule in mid-animation.
        TimeSpan? steadyCacheAge = _verifyShellDock is null && _expansionProbe is null && hasPrevious && !_taskbarButtonsMoved && previousRange.Length > 0
            ? ResolveSteadyOccupiedProbeCacheDuration(HardwarePerformanceTierPolicy.CurrentTier)
            : null;
        if (_hostActions.IsEnvironmentRecovering || IsTaskbarPresentationSuspended || animationFrame ||
            RemainingProbeCooldown > TimeSpan.Zero ||
            !TryReadOccupiedArea(taskbarRect, orientation, dpiScale, edgePadding, out var ranges, steadyCacheAge))
        {
            hasPrevious &= _lastStableSafeRange is not null;
            if (hasPrevious && _lastStableSafeRange is { } cached)
            {
                var restricted = cached.Restrict(buttons);
                _lastStableSafeRange = restricted;
                previousRange = restricted.Range;
                // While UIA catches up, even the first animation frame must not
                // reserve the entire old gap for a newly connected player.
                if (_taskbarButtonsMoved && !_isDragging)
                    previousRange = PendingButtonSlot(previousRange, orientation, viewport);
            }
            _resolvedPosition = hasPrevious
                ? previousResolvedPosition
                : TaskbarAutoPositionPolicy.Resolve(configuredPosition, CurrentTaskbarEdge, _isSystemTaskbarCentered, []);
            isSafePlacement = hasPrevious && previousRange.Length > 0;
            return hasPrevious ? previousRange : fallback;
        }

        double requested = _lastDesiredSizeRequest is { } request && request.Orientation == orientation
            ? RequestedCapsuleLength(request, orientation)
            : CurrentCapsuleLength;
        int requiredPixels = TaskbarAutoPositionPolicy.AnchorBudget(configuredPosition,
            IsContentSizedHorizontalCapsule && (_lastSnapshot.IsConnected || MediaControl.IsHoldingTrackGap) && !_isDragging,
            requested, MediaControl.MinimumPrimaryLength, TaskBarMediaControl.PreferredConnectedCapsuleLengthDip, dpiScale);
        // Both auto anchoring and corner mode must use the same slots as selection.
        ranges = buttons.LimitSlots(ranges);
        var margins = orientation == LayoutOrientation.Horizontal
            ? new TaskbarFreeRangeCalculator.DockMargins(primaryLength, edgePadding, dpiScale, buttons)
            : default;
        var displayRanges = margins.ForDisplay(ranges);
        var effectivePosition = TaskbarAutoPositionPolicy.Resolve(
            configuredPosition,
            CurrentTaskbarEdge,
            _isSystemTaskbarCentered && !TaskbarOccupiedAreaProbe.HasClassicTaskList(_lastTaskbarHandle),
            displayRanges,
            requiredPixels,
            primaryLength,
            dpiScale);
        if (displayRanges.Count > 0 && CornerMinimumWidth(viewport) is double minimum &&
            FreeCorner(displayRanges[0], dpiScale, minimum))
        {
            // Fit long lyrics into the left slot even when another slot would be wider.
            effectivePosition = TaskbarBarPosition.Start;
            requiredPixels = Math.Min(requiredPixels, displayRanges[0].Length);
        }
        // A button notification proves movement, not the extent of newly free space.
        var selected = TaskbarFreeRangeCalculator.SelectStable(ranges, effectivePosition, requiredPixels,
            hasPrevious && previousResolvedPosition == effectivePosition
                ? buttons.Limit(_lastStableSafeRange?.Measured ?? previousRange) : null,
            ref _expansionProbe, slotCenter * primaryLength, margins: margins);
        if (_expansionProbe is not null && !_expansionConfirmTimer.IsEnabled &&
            !_isDragging && !animationFrame && !IsBackgroundPruned && !IsTaskbarPresentationSuspended)
        {
            // One non-animated probe after the 350 ms fast cache expires; a matching
            // second observation must wake us even when the ranges are value-equal.
            _expansionConfirmTimer.Start();
        }
        var measured = selected;
        selected = ResolveUsableRange(margins.Fit(measured), orientation, dpiScale);
        _taskbarButtonsMoved = false;
        _resolvedPosition = effectivePosition;
        _lastStableSafeRange = new TaskbarSafeRangeSnapshot(
            _lastTaskbarHandle,
            primaryLength,
            orientation,
            dpiScale,
            configuredPosition,
            effectivePosition,
            slotCenter,
            selected,
            selected.Length > 0 ? measured : null);
        isSafePlacement = selected.Length > 0;
        return selected;
    }

    private bool TryReadOccupiedArea(RECT taskbarRect, LayoutOrientation orientation, double dpiScale,
        int edgePadding, out IReadOnlyList<TaskbarPrimaryRange> ranges, TimeSpan? maxAge = null)
    {
        bool confirmed = _occupiedAreaService.TryGetSafePrimaryRanges(
            _lastTaskbarHandle, taskbarRect, orientation, dpiScale, edgePadding, out ranges, out long completedId, maxAge, _coldProbeCheck,
            confirmExpansion: _expansionProbe is not null || _nativePlacement.AwaitingRegion.HasValue ||
                _verifyShellDock?.Tray == _lastTaskbarHandle || !IsVisible || !_hasSafePlacement ||
                _lastAppliedPaintRegion is not { HasRect: true });
        if (_pendingRangeProbe.ShouldRecheck(confirmed, _lastStableSafeRange != null && !_taskbarButtonsMoved) &&
            !_isDragging && !HostUnavailable && !IsTaskbarPresentationSuspended && !IsBackgroundPruned &&
            !_taskbarPostRevealVerifyTimer.IsEnabled)
        {
            _coldProbeCheck.Schedule();
            _taskbarPostRevealVerifyTimer.Interval = TaskbarPostRevealVerifyDelay;
            _taskbarPostRevealVerifyTimer.Start();
        }

        if (!_pendingRangeProbe.CanKeepPosition(confirmed, Environment.TickCount64, completedId))
        {
            _lastStableSafeRange = null;
            _expansionProbe = null;
        }
        return confirmed;
    }

    private bool TryReuseStableSafeRange(
        int primaryLength,
        LayoutOrientation orientation,
        double dpiScale,
        TaskbarBarPosition configuredPosition,
        double? slotCenter,
        out TaskbarPrimaryRange range,
        out TaskbarBarPosition resolvedPosition)
    {
        range = default;
        resolvedPosition = TaskbarBarPosition.Start;
        if (_lastStableSafeRange is not { } snapshot ||
            snapshot.TaskbarHandle != _lastTaskbarHandle ||
            snapshot.PrimaryLength != primaryLength ||
            snapshot.Orientation != orientation ||
            !snapshot.DpiScale.Equals(dpiScale) ||
            snapshot.ConfiguredPosition != configuredPosition ||
            snapshot.SlotCenter != slotCenter ||
            snapshot.Range.Start < 0 ||
            snapshot.Range.End > primaryLength)
        {
            return false;
        }

        range = snapshot.Range;
        resolvedPosition = snapshot.ResolvedPosition;
        return true;
    }

    private void MediaControl_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_cardPhase == CardPhase.Held && !MediaControl.IsMouseCaptured)
            CancelCardGesture();
        if (_isDragging || _isDragPending)
            EndTaskbarDrag(releaseCapture: false);
    }

    private void ReleaseAllTaskbarPointerCaptures()
    {
        CancelCardGesture();
        CancelTaskbarDragFromWindowMessage();
        MediaControl.CancelActivePointerCapture();
        if (Mouse.Captured is DependencyObject captured &&
            (ReferenceEquals(captured, this) || ReferenceEquals(captured, MediaControl) || IsMouseCaptureWithin))
        {
            Mouse.Capture(null);
        }
        if (_windowHandle != IntPtr.Zero && NativeMethods.GetCapture() == _windowHandle)
        {
            NativeMethods.ReleaseCapture();
        }
    }

    private void CommitDragPlacement(TaskbarDragPlacement? preview)
    {
        if (preview is not { } placement) return;
        if (TryGetConfirmedTaskbarViewport(out var viewport))
        {
            var settings = SettingsManager.Current;
            if (settings.TaskbarExperience.TaskbarCornerEnabled)
                settings.TaskbarExperience = settings.TaskbarExperience with { TaskbarCornerEnabled = false };
            settings.RememberDock(_targetMonitorDeviceId, viewport.DpiScale, placement.Position,
                placement.ManualPadding, placement.SlotCenter);
        }
    }

    private void CancelTaskbarDragFromWindowMessage()
    {
        if (!_isDragging && !_isDragPending && !_isTaskManagerClickPending)
            return;

        _dragTail.Stop();
        var preview = Mouse.RightButton == MouseButtonState.Pressed ? null : _dragPreview;
        _isDragging = false;
        _isDragPending = false;
        _isTaskManagerClickPending = false;
        _dragPreview = null;
        _hasPendingDragCursor = false;
        _lastDragLayoutTicks = 0;

        if (MediaControl.IsMouseCaptured || MediaControl.IsMouseCaptureWithin)
            Mouse.Capture(null);

        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing || _isEnvironmentSuspended)
                return;

            CommitDragPlacement(preview);

            if (_pendingSizeRequest is { } request && _appliedOrientation is { } orientation)
            {
                _pendingSizeRequest = null;
                MediaControl_DesiredSizeChanged(this, new MediaBarSizeRequestEventArgs(request));
            }
            UpdatePosition();
        }, DispatcherPriority.Background);
    }

    private void EndTaskbarDrag(bool releaseCapture = true, bool commitPreview = true, bool triggerPositionUpdate = true)
    {
        _dragTail.Stop();
        if (_isDragging && commitPreview && _hasPendingDragCursor && _pendingDragCursorPrimary != _lastAppliedDragCursorPrimary)
        {
            ApplyDragCursorPrimary(_pendingDragCursorPrimary, Stopwatch.GetTimestamp());
        }

        var preview = commitPreview ? _dragPreview : null;
        _isDragging = false;
        _isDragPending = false;
        _isTaskManagerClickPending = false;
        _dragPreview = null;
        _hasPendingDragCursor = false;
        _lastDragLayoutTicks = 0;

        if (releaseCapture && (MediaControl.IsMouseCaptured || MediaControl.IsMouseCaptureWithin))
            Mouse.Capture(null);

        CommitDragPlacement(preview);

        if (!triggerPositionUpdate)
            return;

        if (_pendingSizeRequest is { } request && _appliedOrientation is { } orientation)
        {
            _pendingSizeRequest = null;
            MediaControl_DesiredSizeChanged(this, new MediaBarSizeRequestEventArgs(request));
        }
        UpdatePosition();
    }

    private void Window_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        CancelCardGesture();
        if (_isDragging || _isDragPending)
        {
            e.Handled = true;
            EndTaskbarDrag(commitPreview: false);
            return;
        }
        // Keyboard context-menu requests have no cursor location.
        if (e.CursorLeft != -1 && _rightWheelPress != 0 && _rightWheelPress == _mouseInputMonitor.LastRightButtonPressId)
        {
            _rightWheelPress = 0;
            e.Handled = true;
            PlayerMenu.IsOpen = false;
            return;
        }

        // WPF's automatic menu can leave native keyboard focus on Explorer.
        // Take over this invocation only, preserving the right-wheel suppression above.
        e.Handled = true;
        if (HostUnavailable || !MediaControl.IsVisible || PresentationSource.FromVisual(MediaControl) == null) return;
        if (OpensSettingsDirectly(e.CursorLeft == -1, Keyboard.Modifiers,
            SettingsManager.Current.Interaction.UseMenuOnShiftRightClick))
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (!HostUnavailable && _viewModel.OpenSettingsCommand.CanExecute(null))
                    _viewModel.OpenSettingsCommand.Execute(null);
            }, DispatcherPriority.Background);
            return;
        }
        var request = TrayMenuRequest.Capture(e.CursorLeft == -1);
        var anchor = request.Pointer;
        if (request.FromKeyboard)
        {
            if (PresentationSource.FromVisual(MediaControl) is null) return;
            try { anchor = MediaControl.PointToScreen(new Point(MediaControl.ActualWidth / 2, MediaControl.ActualHeight / 2)); }
            catch (InvalidOperationException) { return; }
        }

        // 将进程/音频会话诊断延后到 ContextMenuOpening 返回之后，避免右键菜单阻塞 Explorer 关联 UI 线程。
        // Defer process/audio-session diagnostic refresh until after ContextMenuOpening returns so right-clicking never stalls the Explorer-coupled UI thread.
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosing && !_isEnvironmentSuspended)
                SessionsMenuRefreshing?.Invoke(this, EventArgs.Empty);
        }, DispatcherPriority.Background);
        RebuildQuickOpenMenuItems();
        RefreshCapsuleChoices();
        if (DesktopCardMenuItem is not null)
            DesktopCardMenuItem.IsChecked = SettingsManager.Current.DesktopCard.IsOpen;

        PlayerMenu.PlacementTarget = this;
        _ = MainWindow.OpenInputMenuAsync(PlayerMenu, request, anchor, _mouseInputMonitor,
            () => !HostUnavailable && MediaControl.IsVisible && CanPresentCapsule);
    }

    internal static bool OpensSettingsDirectly(bool keyboardMenu, ModifierKeys modifiers, bool useMenu = false) =>
        !useMenu && !keyboardMenu && modifiers == ModifierKeys.Shift;

    private void PlayerMenu_Opened(object sender, RoutedEventArgs e)
    {
        // Keep the native hit area stationary, including when opened from the keyboard.
        bool animate = MotionPolicy.ResolveCurrent().UseTransitions && !SystemParameters.HighContrast;
        GlassControlMotion.Animate(PlayerMenu, OpacityProperty, animate ? 0.78 : 1, TimeSpan.Zero, false);
        if (animate)
            GlassControlMotion.Animate(PlayerMenu, OpacityProperty, 1, TimeSpan.FromMilliseconds(105), true);
    }

    private void DesktopCardMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var current = SettingsManager.Current.DesktopCard;
        SettingsManager.SetDesktopCardSettings(current with { IsOpen = !current.IsOpen });
    }

    private void OnFavoriteStateChanged(object? sender, QQMusicFavoriteState state)
    {
        MediaControl.ApplyFavoriteState(state);
        _floating?.Controls.ApplyFavoriteState(state);
        _gameCapsule?.Controls.ApplyFavoriteState(state);
    }

    private void OnFavoriteHover(object sender, MouseEventArgs e) => _favorites.RefreshClientFavorite();

    private async void OnFavoriteRequested(object? sender, QQMusicFavoriteState displayed)
    {
        if (_isClosing || (ReferenceEquals(sender, MediaControl) && !_favoritePress.SameFavorite) || !_lastSnapshot.IsConnected ||
            _mediaSessions.CurrentSnapshot is not { IsConnected: true } current ||
            PlaybackIdentity.From(_lastSnapshot) != PlaybackIdentity.From(current))
            return;

        try
        {
            if (PlaybackFavoritePresentation.OpensSetup(displayed.Phase, current.SourceId))
            {
                if (_hostActions is MainWindow main)
                    main.OpenFavoriteSetupSettings();
                return;
            }
            await _favorites.InvokeFavoriteAsync(displayed);
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("QQMusicLike", $"胶囊红心点击异常 / capsule heart click error: {ex.Message}");
        }
    }

    private void CapsuleComponentMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var current = SettingsManager.Current.TaskbarExperience;
        var next = sender == CapsuleFavoriteMenuItem
            ? current with { FavoriteVisible = CapsuleFavoriteMenuItem.IsChecked }
            : current with { SpectrumVisible = CapsuleSpectrumMenuItem.IsChecked };
        SettingsManager.SetTaskbarExperienceSettings(next.Normalize());
        RefreshCapsuleChoices();
    }

    private void GameModeMenuItem_Click(object sender, RoutedEventArgs e) =>
        SettingsManager.SetGameMode(GameModeMenuItem.IsChecked);

    private void CapsuleStageMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var current = SettingsManager.Current.TaskbarExperience;
        var next = current.CapsuleMotionMode == CapsuleMotionMode.KineticStage
            ? CapsuleMotionMode.Quiet
            : CapsuleMotionMode.KineticStage;
        SettingsManager.SetTaskbarExperienceSettings((current with { CapsuleMotionMode = next }).Normalize());
    }

    private void RefreshCapsuleChoices()
    {
        var current = SettingsManager.Current.TaskbarExperience;
        LeaveCornerMenuItem.Visibility = current.TaskbarCornerEnabled && MediaControl.IsTaskbarCorner
            ? Visibility.Visible : Visibility.Collapsed;
        CornerBackgroundMenuItem.Visibility = LeaveCornerMenuItem.Visibility;
        CornerBackgroundMenuItem.IsChecked = current.ShowCornerBackground;
        GameModeMenuItem.IsChecked = current.GameModeEnabled;
        CapsuleSpectrumMenuItem.IsChecked = current.SpectrumVisible;
        CapsuleFavoriteMenuItem.IsChecked = current.FavoriteVisible;
        CapsuleFavoriteMenuItem.IsEnabled = SettingsManager.Current.QQMusicFavorite.Enabled;
        CapsuleFavoriteMenuItem.SetResourceReference(ToolTipProperty, CapsuleFavoriteMenuItem.IsEnabled
            ? "Loc.DisplayModes.Rest.Row.Favorite.Title" : "Loc.DisplayModes.Rest.Row.Favorite.Disabled");
        CapsuleStageMenuItem.IsEnabled = MediaControl.ActiveSystemStyle is null;
        CapsuleStageMenuItem.IsChecked = CapsuleStageMenuItem.IsEnabled && current.CapsuleMotionMode == CapsuleMotionMode.KineticStage;
        CapsuleStageMenuItem.SetResourceReference(ToolTipProperty, CapsuleStageMenuItem.IsEnabled
            ? "Loc.Common.CapsuleKineticStage" : "Loc.DisplayModes.CapsuleBackground.SystemEffects");
        foreach (var item in PlayerMenu.Items.OfType<Wpf.Ui.Controls.MenuItem>())
        {
            if (item.Tag is string mode && Enum.TryParse<CapsuleBackgroundMode>(mode, out var material))
                item.IsChecked = !current.UseSystemCapsuleStyle && current.CapsuleBackgroundMode == material;
        }
    }

    private void CornerBackgroundMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var current = SettingsManager.Current.TaskbarExperience;
        if (current.TaskbarCornerEnabled && MediaControl.IsTaskbarCorner)
            SettingsManager.SetTaskbarExperienceSettings(current with { ShowCornerBackground = CornerBackgroundMenuItem.IsChecked });
    }

    private void LeaveCornerMenuItem_Click(object sender, RoutedEventArgs e)
    {
        // Selecting a material never moves the capsule. Only this explicit
        // action releases the corner, preserving the saved finish and opacity.
        var current = SettingsManager.Current.TaskbarExperience;
        if (current.TaskbarCornerEnabled && MediaControl.IsTaskbarCorner)
            SettingsManager.SetTaskbarExperienceSettings(current with { TaskbarCornerEnabled = false });
    }

    private void CapsuleMaterial_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Wpf.Ui.Controls.MenuItem { Tag: string mode } ||
            !Enum.TryParse<CapsuleBackgroundMode>(mode, out var material))
            return;

        var current = SettingsManager.Current.TaskbarExperience;
        if (current.UseSystemCapsuleStyle || current.CapsuleBackgroundMode != material)
            SettingsManager.SetTaskbarExperienceSettings((current with { CapsuleBackgroundMode = material, UseSystemCapsuleStyle = false }).Normalize());

        // WPF flips a checkable item before Click, including a second click on the active material.
        RefreshCapsuleChoices();
    }

    /// <summary>
    /// 菜单每次打开时重建「快速打开」条目：条目在设置页随时增删，菜单本身长驻窗口，
    /// 只有按需重建才能反映最新列表。空列表整个隐藏——一个空菜单项比没有更让人困惑。
    /// Rebuilds the quick-open entries each time the menu opens: entries come and go in the settings page
    /// while the menu itself lives with the window, so only an on-demand rebuild reflects the latest list.
    /// An empty list hides the item entirely — an empty menu entry confuses more than an absent one.
    /// </summary>
    private void RebuildQuickOpenMenuItems()
    {
        QuickOpenMenuItem.Items.Clear();
        var entries = QuickOpenMenuPolicy.Select(SettingsManager.Current.QuickLaunch);
        foreach (var entry in entries.Take(QuickOpenMenuPolicy.MaximumItems))
        {
            var captured = entry;
            var item = new Wpf.Ui.Controls.MenuItem { Header = new System.Windows.Controls.TextBlock { Text = captured.DisplayName } };
            item.Click += (_, _) => MediaControl_QuickLaunchRequested(captured);
            QuickOpenMenuItem.Items.Add(item);
        }

        bool hasShortcuts = QuickOpenMenuItem.Items.Count != 0;
        QuickOpenMenuItem.Visibility = hasShortcuts ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(GameModeMenuItem, hasShortcuts ? 2 : 4);
    }

    /// <summary>
    /// 探测前台窗口是否为全屏游戏/无边框全屏，并把变化传达给控件。所有查询都是微秒级的
    /// user32/shell32 调用，2 秒一次的开销可以忽略；失败保持现状（误判挂起比误判恢复无害）。
    /// Probes whether the foreground window is a fullscreen/borderless game and forwards changes to the
    /// control. Every query is a microsecond-scale user32/shell32 call, negligible at 2 seconds; a failed
    /// probe keeps the previous state (a stale suspension is harmless, a stale resume would fight the game).
    /// </summary>
    private void ProbeFullscreenForeground()
    {
        if (HostUnavailable || (_capsuleDisabled && _floating == null) || IsBackgroundPruned)
            return;

        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            if (NativeMethods.DesktopUnavailable(hwnd)) return;
            if (!DisplayMonitorService.IsVisibleOnDesktop(hwnd) || IsIconic(hwnd))
            {
                WatchForegroundBounds(IntPtr.Zero, 0);
                SyncGameCapsule(0);
                SetFullscreenGameFocused(false);
                return;
            }

            uint foregroundThread = NativeMethods.GetWindowThreadProcessId(hwnd, out var processId);
            if (GameCapsuleWindow.IsSystemGameOverlay(hwnd)) return;
            var isOwnProcess = processId == Environment.ProcessId;
            var watch = isOwnProcess ? IntPtr.Zero : hwnd;
            var classNameBuilder = new System.Text.StringBuilder(256);
            _ = NativeMethods.GetClassName(hwnd, classNameBuilder, classNameBuilder.Capacity);
            var className = classNameBuilder.ToString();
            var style = NativeMethods.GetWindowLong(hwnd, -16);            // GWL_STYLE
            var exStyle = NativeMethods.GetWindowLong(hwnd, -20);          // GWL_EXSTYLE
            var isToolWindow = (exStyle & (0x0000_0080 | WS_EX_TRANSPARENT)) != 0;                // WS_EX_TOOLWINDOW

            var suspended = false;
            var gameOnOtherMonitor = false;
            string? processName = null;
            if (NativeMethods.GetWindowRect(hwnd, out var windowRect))
            {
                var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                var monitorInfo = new NativeMethods.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFOEX>() };
                if (monitor != IntPtr.Zero && NativeMethods.GetMonitorInfo(monitor, ref monitorInfo))
                {
                    var frame = PhysicalRect(windowRect);
                    var display = PhysicalRect(monitorInfo.rcMonitor);
                    var client = Rect.Empty;
                    bool covers = !isOwnProcess && !isToolWindow &&
                        (DisplayMonitorService.CoversDisplay(hwnd, style, windowRect, monitorInfo, out client) ||
                         IsExclusiveFullscreenReported());
                    bool checkOwner = !isOwnProcess && (style & WS_POPUP) != 0 && (exStyle & WS_EX_TRANSPARENT) == 0;
                    bool eligible = (covers || checkOwner) && !DisplayMonitorService.IsShellSurface(className, processId, out processName);
                    suspended = eligible && covers;
                    if (!suspended && eligible && checkOwner &&
                        DisplayMonitorService.TryGetFullscreenOwner(hwnd, processId, monitor, monitorInfo,
                            out var owner, out var ownerThread, out var ownerContent))
                    {
                        // Keep the ordinary bar hidden; a controller is not a new
                        // game and must not open the optional game capsule.
                        suspended = true;
                        watch = owner;
                        foregroundThread = ownerThread;
                        // BUG-1391: the owner may span more displays than the controller.
                        frame = ownerContent;
                        client = Rect.Empty;
                    }
                    if (suspended && _lastTaskbarHandle != IntPtr.Zero)
                    {
                        // Auto-hide can move the tray off its own display. Use the display
                        // instead of that moving rectangle. Include spanning games, not a
                        // neighbouring frame that extends a few pixels across the seam.
                        if (_taskBarService.TryGetTaskbarRect(_lastTaskbarHandle, out var tray))
                        {
                            var trayDisplay = _taskBarService.GetTaskbarMonitorBounds(_lastTaskbarHandle, tray);
                            gameOnOtherMonitor = trayDisplay != display && FullscreenSuspensionPolicy.IsUncoveredTaskbar(
                                FullscreenSuspensionPolicy.ContentBounds(frame, client), trayDisplay);
                        }
                    }
                }
            }

            WatchForegroundBounds(watch, foregroundThread);
            SetFullscreenGameFocused(suspended, gameOnOtherMonitor);
            // Video controls are separate popups. Keep a manual capsule behind
            // their full-screen owner without creating a game overlay for the popup.
            if (_floating != null && suspended && watch != hwnd) SyncGameCapsule(watch);
            else SyncGameCapsule(suspended && watch == hwnd && !isOwnProcess && !isToolWindow ? hwnd : 0,
                suspended && watch == hwnd && FullscreenSuspensionPolicy.IsGame(className, processName));
            if (suspended || _fullscreenProbeTimer.Interval == FullscreenPollInterval)
                CheckCapsuleGuide(suspended);
        }
        catch
        {
            DismissGameCapsule();
            // 探测失败保持现状：挂起态多留 2 秒无害，恢复态少探测一拍也无害。
            // A failed probe keeps the previous state: a 2-second-stale suspension is harmless, so is a
            // skipped detection beat.
        }
    }

    private static Rect PhysicalRect(RECT bounds) =>
        bounds.Right > bounds.Left && bounds.Bottom > bounds.Top
            ? new Rect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top)
            : Rect.Empty;

    /// <summary>shell 是否宣告 D3D 独占全屏（QUNS_RUNNING_D3D_FULL_SCREEN）。/ Whether the shell reports D3D exclusive fullscreen (QUNS_RUNNING_D3D_FULL_SCREEN).</summary>
    internal static bool IsExclusiveFullscreenReported()
    {
        try
        {
            return NativeMethods.SHQueryUserNotificationState(out var state) == 0
                   && state == NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>只在状态变化时传达，控件侧同样有去重；两侧去重保证多任务栏窗口互不干扰。
    /// Forwards only on change; the control deduplicates too, so multiple taskbar windows never fight.</summary>
    private void SetFullscreenGameFocused(bool focused, bool gameOnOtherMonitor = false)
    {
        MediaControl.SetFullscreenGameSuspension(focused, gameOnOtherMonitor);
        // BUG-695: this host no longer inherits Explorer's visibility. Moving a
        // fullscreen app between screens changes coverage without changing focus.
        bool covered = focused && !gameOnOtherMonitor;
        bool coverageChanged = _fullscreenCoversTaskbar != covered;
        if (_fullscreenGameFocused == focused && !coverageChanged)
            return;

        _fullscreenGameFocused = focused;
        _fullscreenCoversTaskbar = covered;
        if (coverageChanged)
        {
            // BUG-1386: Start can take focus while the popup is still hidden.
            // Defer that foreground check until this same dock is visible again.
            _recheckAfterFullscreen = covered ? null : _independentDock;
            if (covered)
            {
                if (MediaControl.IsHoldingTrackGap) CommitTaskbarTrackGap();
                ResetShellWatch();
                _expansionConfirmTimer.Stop();
                ApplyMediaBarVisibility(); // collapse and release the native hit region
            }
            else
                UpdatePosition(); // rebuild the region and recheck every visibility gate
        }
        else if (_independentDock is { } dock && IsVisible && !_isDragging)
            TaskbarDockService.AlignIndependent(dock, default, move: false);
        UpdateAudioSampling();
        SynchronizeMetricsSubscription(SettingsManager.Current.PerformanceComponent.Normalize());
        if (focused && (_readingExpanded || _readingOpensAt.HasValue || _capsuleResize.IsAnimating || _capsuleResize.HasPending))
            MediaControl.RefreshDesiredSize();
        if (!covered && _deferredTaskbarButtonsRefresh)
            RefreshTaskbarButtons(_lastTaskbarHandle);
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        MediaControl.EndTrackGap();
        _dragTail.Stop();
        _dragTail.Tick -= FlushDragTail;
        DismissCapsuleGuide();
        CancelCardGesture();
        _windowSource?.RemoveHook(WindowProc);
        _windowSource = null;
        _mediaSessions.SeekDispatchChanged -= OnSeekDispatchChanged;
        _audioMonitorService.DefaultOutputChanged -= OnDefaultOutputChanged;
        _memoryPruneCoordinator.LevelChanged -= MemoryPruneCoordinator_LevelChanged;
        _timer.Stop();
        _fullscreenProbeTimer.Stop();
        DismissGameCapsule();
        CloseFloatingCapsule();
        DisposeCapsuleMotion();
        MediaControl.ReleaseCapsuleResources();
        MediaControl.AudioPresentationChanged -= OnAudioPresentationChanged;
        IsVisibleChanged -= OnAudioHostVisibilityChanged;
        HardwarePerformanceTierPolicy.TierChanged -= HardwarePerformanceTierPolicy_TierChanged;
        _spectrumTimer.Stop();
        _taskbarMotionSettleTimer.Stop();
        _taskbarPostRevealVerifyTimer.Stop();
        _taskbarHiddenTrimTimer.Stop();
        UnregisterTaskbarLocationHook();
        _lengthConstraints.Remove(this);
        DisposeMetricsSubscription();
        _outputDeviceApplyTimer.Stop();
        _quickLaunchApplyTimer.Stop();
        _volumeApplyTimer.Stop();
        SettingsManager.ExtraFeaturesSettingsChanged -= SettingsManager_ExtraFeaturesSettingsChanged;
        _occupiedAreaService.SafeRangesUpdated -= OccupiedAreaService_SafeRangesUpdated;
        _foregroundSamplingSession.Dispose();
        _favorites.StateChanged -= OnFavoriteStateChanged;
        MediaControl.FavoriteRequested -= OnFavoriteRequested;
        MediaControl.TaskbarFavoriteHoverSurface.MouseEnter -= OnFavoriteHover;
        MediaControl.RequestPlaybackAsync = null;
        MediaControl.SkipPreviousRequested -= MediaControl_SkipPreviousRequested;
        MediaControl.SkipNextRequested -= MediaControl_SkipNextRequested;
        MediaControl.ActivateSourceRequested -= MediaControl_ActivateSourceRequested;
        MediaControl.CoverPlayerRequested -= MediaControl_CoverPlayerRequested;
        MediaControl.OpenFullPanelRequested -= MediaControl_OpenFullPanelRequested;
        MediaControl.OutputDeviceMenuRequested -= MediaControl_OutputDeviceMenuRequested;
        MediaControl.OutputDeviceWheelRequested -= MediaControl_OutputDeviceWheelRequested;
        MediaControl.VolumeMenuRequested -= MediaControl_VolumeMenuRequested;
        MediaControl.VolumeWheelRequested -= MediaControl_VolumeWheelRequested;
        MediaControl.QuickLaunchMenuRequested -= MediaControl_QuickLaunchMenuRequested;
        MediaControl.QuickLaunchWheelRequested -= MediaControl_QuickLaunchWheelRequested;
        MediaControl.OpenTaskManagerRequested -= MediaControl_OpenTaskManagerRequested;
        MediaControl.WheelRequested -= MediaControl_WheelRequested;
        MediaControl.DesiredSizeChanged -= MediaControl_DesiredSizeChanged;
        MediaControl.OutputDeviceInfoRequested -= MediaControl_OutputDeviceInfoRequested;
        MediaControl.VolumeInfoRequested -= MediaControl_VolumeInfoRequested;
        MediaControl.ProgressSeekPrewarmRequested -= MediaControl_ProgressSeekPrewarmRequested;
        MediaControl.ProgressSeekRequested -= MediaControl_ProgressSeekRequested;
        MediaControl.UpdateOverlayRestoreRequested -= MediaControl_UpdateOverlayRestoreRequested;
        if (_compactFlyout is { } compactFlyout)
        {
            _compactFlyout = null;
            compactFlyout.IsVisibleChanged -= CompactFlyout_IsVisibleChanged;
            compactFlyout.IsVisibleChanged -= CapsuleInteractionPropertyChanged;
            compactFlyout.Dispose();
        }
        base.OnClosed(e);
    }

    /// <summary>用户点击任务栏胶囊内的更新进度条时触发，请求还原完整更新窗口。 / Raised when clicking the capsule update progress overlay to restore the full update card.</summary>
    public event EventHandler? UpdateOverlayRestoreRequested;

    /// <summary>同步最小化后的软件更新胶囊进度状态到任务栏胶囊。 / Applies minimized software-update progress state onto the taskbar capsule.</summary>
    private CapsuleUpdateBannerState _banner = CapsuleUpdateBannerState.Inactive;

    public void ApplyUpdateOverlay(CapsuleUpdateBannerState state)
    {
        _banner = state;
        MediaControl.ApplyUpdateOverlay(state);
        _floating?.Controls.ApplyUpdateOverlay(state);
        _gameCapsule?.Controls.ApplyUpdateOverlay(state);
        _pulling?.Controls.ApplyUpdateOverlay(state);
    }

    private void MediaControl_UpdateOverlayRestoreRequested(object? sender, EventArgs e) =>
        UpdateOverlayRestoreRequested?.Invoke(this, EventArgs.Empty);

    private FrameworkElement GetActiveControl() => MediaControl;

    private void SetSafePlacement(bool hasPlacement)
    {
        if (!hasPlacement) DismissMenuFrame();
        if (_hasSafePlacement == hasPlacement) return;
        _hasSafePlacement = hasPlacement;
        SynchronizeMetricsSubscription(SettingsManager.Current.PerformanceComponent.Normalize());
    }

    private void ApplyPrimaryLength(double primaryLength)
    {
        bool wasPerformanceVisible = MediaControl.IsPerformanceComponentVisible;
        MediaControl.ApplyPrimaryLength(primaryLength);
        if (wasPerformanceVisible != MediaControl.IsPerformanceComponentVisible)
            SynchronizeMetricsSubscription(SettingsManager.Current.PerformanceComponent.Normalize());
    }

    private readonly record struct TaskbarSafeRangeSnapshot(
        IntPtr TaskbarHandle,
        int PrimaryLength,
        LayoutOrientation Orientation,
        double DpiScale,
        TaskbarBarPosition ConfiguredPosition,
        TaskbarBarPosition ResolvedPosition,
        double? SlotCenter,
        TaskbarPrimaryRange Range,
        TaskbarPrimaryRange? Measured = null)
    {
        // Live buttons can take pixels away before the next worker result.
        // Preserve the difference between proof of clearance and visual padding.
        internal TaskbarSafeRangeSnapshot Restrict(TaskbarFreeRangeCalculator.LiveButtons buttons) =>
            this with
            {
                Range = buttons.Limit(Range),
                Measured = Measured is { } clear ? buttons.Limit(clear) : null
            };
    }
}
