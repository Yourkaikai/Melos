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
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Utils;
using AFMediaBar.ViewModels.Windows;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using MenuItem = Wpf.Ui.Controls.MenuItem;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Views.Windows;

/// <summary>
/// 透明子窗口覆盖整个任务栏，媒体栏通过 Canvas 放置并用 SetWindowRgn 裁剪。
/// A transparent child window spans the whole taskbar; the media bar is placed on a canvas
/// and clipped with SetWindowRgn so the rest of the taskbar remains visible and click-through.
/// </summary>
public partial class TaskbarWindow : Window
{
    // Crisp collision-safe edge breathing margin (6 DIP, scaled by taskbar DPI)
    internal const double EdgePaddingDip = 6.0;

    internal static int ResolveEdgePaddingPixels(double dpiScale) =>
        Math.Max(6, (int)Math.Round(EdgePaddingDip * Math.Max(1.0, double.IsFinite(dpiScale) ? dpiScale : 1.0)));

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
    private static readonly TimeSpan EnvironmentChangeProbeCooldown = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TaskbarMotionProbeCooldown = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan TaskbarMotionSampleInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan TaskbarPostRevealVerifyDelay = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan TaskbarHiddenTrimDelay = TimeSpan.FromSeconds(30);
    private static readonly long DragUpdateMinIntervalTicks = Math.Max(1L, Stopwatch.Frequency * 14 / 1000);
    private const int DragImmediateStepPixels = 48;

    private readonly ITaskbarDockService _taskBarService;
    private readonly WindowAppearanceService _appearanceService;
    private readonly string _targetMonitorDeviceId;
    private readonly TaskbarOccupiedAreaService _occupiedAreaService;
    private readonly TaskbarLengthConstraintsService _lengthConstraints;
    private readonly MainWindowViewModel _viewModel;
    private readonly ITaskbarWindowHostActions _hostActions;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _spectrumTimer;
    private readonly DispatcherTimer _outputDeviceApplyTimer;
    private readonly DispatcherTimer _quickLaunchApplyTimer;
    private readonly DispatcherTimer _volumeApplyTimer;
    private readonly DispatcherTimer _taskbarMotionSettleTimer;
    private readonly DispatcherTimer _taskbarPostRevealVerifyTimer;
    private readonly DispatcherTimer _taskbarButtonsSettleTimer = new() { Interval = TaskbarMotionProbeCooldown };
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
    private DispatcherTimer _fullscreenProbeTimer = null!;

    private IntPtr _lastTaskbarHandle;
    private IntPtr _windowHandle;
    private HwndSource? _windowSource;
    private bool _positionUpdateInProgress;
    private int _taskbarMotionEventQueued;
    private int _taskbarChildEventQueued;
    private int _foregroundSampleTickCounter;
    private (IntPtr WindowHandle, IntPtr TaskbarHandle, int Left, int Top, int Right, int Bottom, int Width, int Height)? _lastAppliedHostPosition;
    private readonly TaskbarPaintRegionRetry _taskbarPaintRegion;

    private bool _isClosing;
    private bool _isEnvironmentSuspended;
    private bool _isDetachedFromTaskbar;
    private bool _setupComplete;
    private TaskbarMotionState _taskbarMotionState;
    private IntPtr _taskbarLocationHook;
    private IntPtr _hookedTaskbarHandle;
    private WinEventProc? _taskbarLocationCallback;
    private bool _environmentLayoutQueued;
    private bool _isDragging;
    private bool _isDragPending;
    private bool _isTaskManagerClickPending;
    private long _leftWheelPress;
    private long _rightWheelPress;
    private DateTime _skipOccupiedAreaProbeUntilUtc;
    private TaskbarSafeRangeSnapshot? _lastStableSafeRange;
    internal bool HasNoTaskbarSpace => !IsTaskbarPresentationSuspended &&
        !_isEnvironmentSuspended && SettingsManager.Current.TaskbarBarEnabled && SettingsManager.Current.TaskbarBarAvoidIcons &&
        _lastStableSafeRange is { Range.Length: 0 } snapshot && snapshot.TaskbarHandle == _lastTaskbarHandle;
    private IReadOnlyList<TaskbarPrimaryRange>? _expansionProbe;
    private bool _isSystemTaskbarCentered = TaskbarAutoPositionPolicy.ReadSystemTaskbarCentered();
    private TaskbarBarPosition _resolvedPosition = TaskbarBarPosition.Start;
    private bool _taskbarButtonsMoved;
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
    private bool _hasDragPreviewPlacement;
    private TaskbarBarPosition _dragPreviewPosition;
    private int _dragPreviewManualPadding;
    private long _lastDragLayoutTicks;
    private int _lastAppliedDragCursorPrimary;
    private int _pendingDragCursorPrimary;
    private bool _hasPendingDragCursor;
    private MediaBarSizeRequest? _pendingSizeRequest;
    private MediaBarSizeRequest? _lastDesiredSizeRequest;
    private readonly AudioMonitorService _audioMonitorService;
    private readonly NativeMouseInputMonitor _mouseInputMonitor;
    private readonly AdaptiveForegroundSamplingSession _foregroundSamplingSession;
    private readonly float[] _spectrumBands = new float[SpectrumComponentSettings.MaximumBandCount];
    private readonly float[] _kineticWaveBands = new float[12];
    private long _spectrumSamplePeriod = Stopwatch.Frequency / SpectrumComponentSettings.Default.RefreshRateHz;
    private long _nextSpectrumSample;
    private long _nextMusicLightSample;
    private MediaSnapshot _lastSnapshot = MediaSnapshot.Disconnected;
    private IReadOnlyList<AudioDeviceOption> _outputDevices = Array.Empty<AudioDeviceOption>();
    private AudioDeviceOption? _pendingOutputDevice;
    private int? _outputDeviceMenuVersion;
    private QuickLaunchEntry? _pendingQuickLaunch;
    private readonly TaskbarVolumeSession _volume = new();
    private readonly PanelAudioCommandQueue _volumeWrites = new();
    private int? _lastWheelVolumePercent;
    private DateTime _lastWheelVolumeUtc;
    private int _wheelVolumeGeneration;
    private int _metricCycleIndex;
    private int _metricSampleCount;
    private IReadOnlyList<MetricKind> _subscribedMetricKinds = [];
    private TimeSpan? _subscribedMetricInterval;

    public event EventHandler<long>? OpenFullPanelRequested;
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
        MemoryPruneCoordinator memoryPruneCoordinator)
    {
        _taskbarPaintRegion = new TaskbarPaintRegionRetry(taskBarService.ApplyInputRegion);
        WindowHelper.SetNoActivate(this);
        InitializeComponent();

        _appearanceService = appearanceService;
        _targetMonitorDeviceId = targetMonitorDeviceId;
        _mouseInputMonitor = mouseInputMonitor;
        DataContext = viewModel;
        ContextMenuHelper.AttachOutsideClickDismissal(PlayerMenu);
        appearanceService.Attach(PlayerMenu, this);
        MediaControl.SuppressedClickSource = () => _mediaBarLeftReleaseId != 0 && _mediaBarLeftReleaseId == _leftWheelPress;
        InitializeCapsuleMotion();
        MediaControl.RequestPlaybackAsync = viewModel.SetPlaybackAsync;
        MediaControl.SkipPreviousRequested += MediaControl_SkipPreviousRequested;
        MediaControl.SkipNextRequested += MediaControl_SkipNextRequested;
        MediaControl.ActivateSourceRequested += MediaControl_ActivateSourceRequested;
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

        _taskBarService = taskBarService;
        _occupiedAreaService = occupiedAreaService;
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
        _timer.Interval = TimeSpan.FromMilliseconds(1500); // slow auto-update for display changes
        _timer.Tick += PositionTimer_Tick;
        _timer.Start();

        // Shell 展开期间 Background 优先级可能被布局与合成工作饿住，表现成任务栏已经出现而媒体栏迟到近一秒。
        // Input priority keeps the bounded stability probe responsive without running it at re-entrant Send priority.
        _taskbarMotionSettleTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TaskbarMotionSampleInterval };
        _taskbarMotionSettleTimer.Tick += (_, _) => ObserveTaskbarMotion(fromSettleTimer: true);
        _taskbarPostRevealVerifyTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TaskbarPostRevealVerifyDelay };
        _taskbarPostRevealVerifyTimer.Tick += (_, _) =>
        {
            _taskbarPostRevealVerifyTimer.Stop();
            if (_isClosing || _isEnvironmentSuspended || _isDragging || IsTaskbarPresentationSuspended || _lastTaskbarHandle == IntPtr.Zero)
                return;

            // Win11 自动隐藏任务栏滑入结束后补做一次几何断言，确保子窗口精准锚定在父客户区 (0, 0)。
            // Re-assert exact child (0, 0) anchoring once after Win11 auto-hide finishes sliding in.
            _lastAppliedHostPosition = null;
            UpdatePosition();
        };
        _taskbarButtonsSettleTimer.Tick += (_, _) =>
        {
            _taskbarButtonsSettleTimer.Stop();
            RefreshTaskbarButtons(_lastTaskbarHandle);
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
        _fullscreenProbeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _fullscreenProbeTimer.Tick += (_, _) => ProbeFullscreenForeground();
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
            if (pending is not null && !_isClosing)
            {
                if (_outputDeviceMenuVersion is { } version)
                {
                    if (_compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.OutputDevice) != true ||
                        _compactFlyout.PresentationVersion != version) return;
                    _compactFlyout.Dismiss();
                }
                await ApplyTaskbarOutputDeviceAsync(pending);
            }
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
        SettingsManager.ExtraFeaturesSettingsChanged += SettingsManager_ExtraFeaturesSettingsChanged;
        ApplyExtraFeaturesSettings();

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

    /// <summary>初始化任务栏宿主窗口句柄和消息钩子。/ Initializes the taskbar-host handle and message hook.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromDependencyObject(this) is HwndSource source)
        {
            _windowSource = source;
            _windowHandle = source.Handle;
            source.AddHook(WindowProc);
        }
        ApplyCapsuleAlphaSurface();
    }

    private void ApplyCapsuleAlphaSurface()
    {
        if (_isClosing || _windowHandle == IntPtr.Zero) return;
        // Share the expanded card's corner fix. Only WPF owns the capsule and light;
        // an Accent/DWM backing must not fill its rectangular paint margin.
        _appearanceService.ApplyPerPixelSurface(this);
    }

    /// <summary>任务栏正在自动隐藏/显示，或已经缩进屏幕边缘时，宿主不参与布局与输入。/ While the taskbar is moving or hidden at the screen edge, the host takes no part in layout or input.</summary>
    private bool IsTaskbarPresentationSuspended => _taskbarMotionState.IsMoving || _taskbarMotionState.IsHidden;

    private void RegisterTaskbarLocationHook(IntPtr taskbarHandle)
    {
        if (taskbarHandle == IntPtr.Zero || taskbarHandle == _hookedTaskbarHandle && _taskbarLocationHook != IntPtr.Zero)
            return;

        UnregisterTaskbarLocationHook();
        _taskbarLocationCallback ??= (_, eventType, hwnd, objectId, _, _, _) =>
        {
            if (eventType != EVENT_OBJECT_LOCATIONCHANGE || objectId != OBJID_WINDOW || _isClosing)
                return;

            if (hwnd == _lastTaskbarHandle)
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
                SettingsManager.Current.TaskbarBarAvoidIcons &&
                IsTaskbarLayoutChild(hwnd, tray))
            {
                // Left-aligned, Win10 classic, third-party, and vertical taskbars shift buttons or the tray band without moving Shell_TrayWnd itself.
                // 防抖合并子控件高频移动事件，防止游戏闪烁/托盘刷新时持续冲击任务栏重排。
                if (Interlocked.Exchange(ref _taskbarChildEventQueued, 1) == 0)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        Interlocked.Exchange(ref _taskbarChildEventQueued, 0);
                        if (_isClosing || _isEnvironmentSuspended || tray != _lastTaskbarHandle)
                            return;
                        _taskbarButtonsSettleTimer.Stop();
                        _taskbarButtonsSettleTimer.Start();
                    }, DispatcherPriority.Background);
                }
            }
        };

        var threadId = GetWindowThreadProcessId(taskbarHandle, out var processId);
        if (threadId == 0 || processId == 0)
            return;

        _taskbarLocationHook = SetWinEventHook(
            EVENT_OBJECT_LOCATIONCHANGE,
            EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            _taskbarLocationCallback,
            unchecked((uint)processId),
            threadId,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        if (_taskbarLocationHook != IntPtr.Zero)
            _hookedTaskbarHandle = taskbarHandle;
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

        return buffer.ToString() is
            "Start" or
            "TrayNotifyWnd" or
            "ReBarWindow32" or
            "MSTaskSwWClass" or
            "MSTaskListWClass" or
            "TrayButton";
    }

    private void UnregisterTaskbarLocationHook()
    {
        _taskbarButtonsSettleTimer.Stop();
        if (_taskbarLocationHook == IntPtr.Zero)
            return;

        UnhookWinEvent(_taskbarLocationHook);
        _taskbarLocationHook = IntPtr.Zero;
        _hookedTaskbarHandle = IntPtr.Zero;
    }

    private bool RefreshTaskbarButtons(IntPtr tray)
    {
        if (_isClosing || _isEnvironmentSuspended || tray == IntPtr.Zero || tray != _lastTaskbarHandle ||
            !SettingsManager.Current.TaskbarBarAvoidIcons)
            return false;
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
        if (_isClosing || _isEnvironmentSuspended || _lastTaskbarHandle == IntPtr.Zero ||
            !_taskBarService.TryGetTaskbarRect(_lastTaskbarHandle, out var taskbarRect))
        {
            return;
        }

        var previous = _taskbarMotionState;
        if (!TaskbarMotionPolicy.ShouldAdvanceObservation(previous, taskbarRect, fromSettleTimer))
            return;

        var orientation = _appliedOrientation ??
                          (taskbarRect.Bottom - taskbarRect.Top > taskbarRect.Right - taskbarRect.Left
                              ? LayoutOrientation.Vertical
                              : LayoutOrientation.Horizontal);
        var monitorBounds = MonitorUtil.GetMonitor(_lastTaskbarHandle).monitorArea;
        _taskbarMotionState = TaskbarMotionPolicy.Observe(previous, taskbarRect, monitorBounds, orientation);

        if (_taskbarMotionState.IsMoving)
        {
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

    private void ApplyTaskbarPresentationState(TaskbarMotionState previous)
    {
        var suspended = IsTaskbarPresentationSuspended;
        MediaControl.ApplyHostVisibilitySuspension(suspended);
        MediaControl.IsHitTestVisible = !suspended;
        WindowHelper.SetInputTransparent(this, suspended);

        if (suspended)
        {
            // 运动开始后旧几何不再有资格恢复可见；必须等稳定矩形重新完成一次 PositionBar 才能显示。
            // Once motion starts the old geometry is no longer eligible for presentation; a stable rectangle must complete PositionBar once before reveal.
            _hasSafePlacement = false;
            _taskbarPostRevealVerifyTimer.Stop();
            StopSizeAnimation();
            _spectrumTimer.Stop();
            DisposeMetricsSubscription();
            _foregroundSamplingSession.Invalidate(clearDecision: false);
            _compactFlyout?.Dismiss();
            PlayerMenu.IsOpen = false;
            if (_isDragging || _isDragPending)
            {
                EndTaskbarDrag(releaseCapture: true, commitPreview: false, triggerPositionUpdate: false);
            }

            if (_taskbarMotionState.IsHidden && !_taskbarMotionState.IsMoving)
            {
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
            return;
        }

        _taskbarHiddenTrimTimer.Stop();
        _lastAppliedHostPosition = null;
        _taskbarPaintRegion.Invalidate();
        if (previous.IsHidden || previous.IsMoving)
        {
            AppLogService.Current?.Info("Taskbar", $"任务栏动画稳定，宿主恢复 / taskbar motion settled; host resumed: {_targetMonitorDeviceId}");
            _taskbarPostRevealVerifyTimer.Stop();
            _taskbarPostRevealVerifyTimer.Start();
        }

        // 先恢复定位、输入区与长度，最后才显示窗口。反过来会先画出收起位置的旧帧，用户看到的就是屏幕边缘卡出一截。
        // Restore placement, input region, and length before making the window visible. Reversing the order paints one old hidden-position frame,
        // which is exactly the sliver seen stuck at the screen edge.
        ResumeOperationalTimers();

        if (_pendingSizeRequest is { } request && _appliedOrientation is { } orientation)
        {
            _pendingSizeRequest = null;
            ApplyDesiredSizeRequest(request, orientation);
        }
        else
        {
            // 收起期间窗口的位置、输入区域与长度夹取都没有更新；恢复前 MUST 用稳定矩形重新断言一次几何。
            // Placement, input region, and length clamping do not update while hidden; geometry MUST be asserted against the stable rectangle before reveal.
            UpdatePosition();
        }

        ApplyMediaBarVisibility();
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (TaskbarHostMessagePolicy.ShouldPreventMouseActivation(msg))
        {
            handled = true;
            return new IntPtr(TaskbarHostMessagePolicy.MaNoActivate);
        }
        if (TaskbarHostMessagePolicy.ShouldCancelDrag(msg))
        {
            CancelTaskbarDragFromWindowMessage();
            return IntPtr.Zero;
        }
        if (msg is 0x031A or 0x031E) // WM_THEMECHANGED / WM_DWMCOMPOSITIONCHANGED
            Dispatcher.BeginInvoke(ApplyCapsuleAlphaSurface, DispatcherPriority.ContextIdle);
        // No confirmed clip means the HWND may still cover the whole tray; do not claim a hit
        // while waiting for the requested native region (even if visibility changes are deferred).
        if (msg == 0x0084 && !_taskbarPaintRegion.HasConfirmedVisibleRegion(hwnd)) // WM_NCHITTEST
        {
            handled = true;
            return new IntPtr(-1); // HTTRANSPARENT
        }
        // The expanded paint region includes light only. Keep its margin transparent to input.
        if (msg == 0x0084 && !_isDragging) // WM_NCHITTEST
        {
            if (_isClosing || _isEnvironmentSuspended || IsTaskbarPresentationSuspended ||
                PresentationSource.FromVisual(MediaControl) is null ||
                MediaControl.ActualWidth <= 0 || MediaControl.ActualHeight <= 0)
            {
                handled = true;
                return new IntPtr(-1); // HTTRANSPARENT
            }

            long packed = lParam.ToInt64();
            try
            {
                var point = MediaControl.PointFromScreen(new Point(
                    unchecked((short)(packed & 0xFFFF)),
                    unchecked((short)((packed >> 16) & 0xFFFF))));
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
        if (msg == WM_NCDESTROY)
        {
            // Explorer 会在 TaskbarCreated 到达 MainWindow 前销毁任务栏子 HWND；立即阻止媒体回调。
            // Explorer destroys taskbar child HWNDs before TaskbarCreated reaches MainWindow;
            // block media callbacks immediately so they cannot show an already closed Window.
            _isClosing = true;
            _windowHandle = IntPtr.Zero;
            _isDragging = false;
            _isDragPending = false;
            _isTaskManagerClickPending = false;
            _hasDragPreviewPlacement = false;
            _hasPendingDragCursor = false;
            _lastAppliedHostPosition = null;
            _taskbarPaintRegion.Invalidate();
            _timer.Stop();
            StopSizeAnimation();
            _spectrumTimer.Stop();
            _fullscreenProbeTimer?.Stop();
            _taskbarMotionSettleTimer.Stop();
            _taskbarPostRevealVerifyTimer.Stop();
            _taskbarButtonsSettleTimer.Stop();
            _taskbarHiddenTrimTimer.Stop();
            UnregisterTaskbarLocationHook();
            DisposeMetricsSubscription();
            _outputDeviceApplyTimer.Stop();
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
            if (!_environmentLayoutQueued)
            {
                _environmentLayoutQueued = true;
                Dispatcher.BeginInvoke(() =>
                {
                    _environmentLayoutQueued = false;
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
            _lastAppliedHostPosition = null;
            _taskbarPaintRegion.Invalidate();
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

    private void PositionTimer_Tick(object? sender, EventArgs e)
    {
        if (_isClosing || _isEnvironmentSuspended)
            return;

        ObserveTaskbarMotion();
        if (IsTaskbarPresentationSuspended)
            return;

        // 全屏游戏在前台且任务栏胶囊已稳定定位时，跳过周期性重排与桌面截色，避免与游戏争抢 DWM 合成预算。
        // Skip periodic repositioning and desktop sampling while a fullscreen game owns the foreground and placement is already settled.
        // A failed clip is not a settled placement. Use this existing tick for recovery even
        // while a fullscreen app is foreground; successful hosts keep the usual shortcut.
        if (_fullscreenGameFocused && _hasSafePlacement &&
            _taskbarPaintRegion.HasConfirmedVisibleRegion(_windowHandle) && _pendingSizeRequest is null)
            return;

        if (!_isDragging &&
            DateTime.UtcNow >= _skipOccupiedAreaProbeUntilUtc &&
            _pendingSizeRequest is { } request &&
            _appliedOrientation is { } orientation)
        {
            _pendingSizeRequest = null;
            ApplyDesiredSizeRequest(request, orientation);
        }

        UpdatePosition();
        // 周期背景采样按性能档位预算节流（High ~4.5s / Balanced ~6s / Efficiency ~10s）；窗口加载、移动或主题切换仍立即采样。
        // Throttle periodic backdrop re-sampling to the active tier budget; load, resize, and theme changes still sample immediately.
        int ticksPerBackgroundSample = Math.Max(1, (int)Math.Round(
            HardwarePerformanceTierPolicy.CurrentBudget.BackgroundSampleIntervalMs / 1500.0));
        if (++_foregroundSampleTickCounter >= ticksPerBackgroundSample)
        {
            _foregroundSampleTickCounter = 0;
            _foregroundSamplingSession.RequestRefresh();
        }
    }

    private void OccupiedAreaService_SafeRangesUpdated(object? sender, TaskbarSafeRangesUpdatedEventArgs e)
    {
        if (_isClosing || e.TaskbarHandle != _lastTaskbarHandle)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosing && !_isEnvironmentSuspended && e.TaskbarHandle == _lastTaskbarHandle)
                UpdatePosition();
        }, DispatcherPriority.Input);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        SetupWindow();
        _setupComplete = true;
        Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
    }

    #region TaskBar Layout&Position

    private void SetupWindow()
    {
        try
        {
            var interop = new WindowInteropHelper(this);
            IntPtr taskbarWindowHandle = interop.Handle;

            IntPtr taskbarHandle = _taskBarService.GetSelectedTaskbarHandle(
                _targetMonitorDeviceId, out _);
            _lastTaskbarHandle = taskbarHandle;

            ApplyLayoutSettings(SettingsManager.Current.WindowMode, SettingsManager.Current.LayoutOrientationMode, taskbarHandle);

            // If this window is created faster than the taskbar is loaded, taskbarHandle will be NULL;
            // UpdatePosition will re-attach once the taskbar appears.
            RegisterTaskbarLocationHook(taskbarHandle);
            if (!_taskBarService.DockWindow(taskbarWindowHandle, taskbarHandle))
            {
                SetSafePlacement(false);
                ApplyMediaBarVisibility();
                return;
            }
            ApplyCapsuleAlphaSurface();
            ObserveTaskbarMotion();
            if (!IsTaskbarPresentationSuspended)
                CalculateAndSetPosition(taskbarHandle, taskbarWindowHandle);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private void UpdatePosition()
    {
        if (_isClosing || _isEnvironmentSuspended || _isDragging || IsTaskbarPresentationSuspended || _hostActions.IsEnvironmentRecovering)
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
                _taskbarMotionState = default;
                _hasSafePlacement = false;
                RegisterTaskbarLocationHook(taskbarHandle);
            }
            _lastTaskbarHandle = taskbarHandle;

            ApplyLayoutSettings(SettingsManager.Current.WindowMode, SettingsManager.Current.LayoutOrientationMode, taskbarHandle);

            if (interop.Handle == IntPtr.Zero)
            {
                // Our HWND was destroyed with the old taskbar; let MainWindow recreate the window.
                if (_hostActions.IsEnvironmentRecovering)
                    return;

                _timer.Stop();

                Dispatcher.BeginInvoke(_hostActions.RecreateTaskbarWindow, DispatcherPriority.Background);

                return;
            }

            // A live target change must use the host's stability-checked recreation path.
            // Direct reparenting remains valid only for an initially unattached HWND.
            var currentParent = GetParent(interop.Handle);
            if (currentParent != IntPtr.Zero && currentParent != taskbarHandle)
            {
                Dispatcher.BeginInvoke(_hostActions.RequestTaskbarHostReload, DispatcherPriority.Background);
                return;
            }

            if (currentParent != taskbarHandle)
            {
                _lastAppliedHostPosition = null;
                _taskbarPaintRegion.Invalidate();
                if (!_taskBarService.DockWindow(interop.Handle, taskbarHandle))
                {
                    SetSafePlacement(false);
                    ApplyMediaBarVisibility();
                    return;
                }
                ApplyCapsuleAlphaSurface();
            }

            if (taskbarHandle != IntPtr.Zero && interop.Handle != IntPtr.Zero)
            {
                Dispatcher.BeginInvoke(() => { CalculateAndSetPosition(taskbarHandle, interop.Handle); },
                    DispatcherPriority.Background);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private void CalculateAndSetPosition(IntPtr taskbarHandle, IntPtr taskbarWindowHandle)
    {
        if (taskbarHandle == IntPtr.Zero || taskbarWindowHandle == IntPtr.Zero ||
            GetParent(taskbarWindowHandle) != taskbarHandle)
            return;
        // Prevent overlapping updates - if a previous update is still running, skip this tick.
        if (_positionUpdateInProgress || IsTaskbarPresentationSuspended)
            return;
        _positionUpdateInProgress = true;

        try
        {
            // get DPI scaling
            double dpiScale = _taskBarService.GetTaskbarDpiScale(taskbarHandle);

            // Guard against invalid DPI (e.g. stale handle during explorer restart)
            if (dpiScale <= 0)
                return;

            if (!_taskBarService.TryGetTaskbarRect(taskbarHandle, out RECT taskbarRect))
                return;

            int taskbarWidth = taskbarRect.Right - taskbarRect.Left;
            int taskbarHeight = taskbarRect.Bottom - taskbarRect.Top;
            if (taskbarWidth <= 0 || taskbarHeight <= 0)
                return;

            // 仅当任务栏宿主几何实际变化，或子窗口因自动隐藏滑入/布局漂移而未对齐父任务栏时，再调用 SetWindowPos。
            // Only invoke cross-process SetWindowPos when host geometry actually changed or the child drifted out of alignment with the taskbar.
            var desiredHostPosition = (taskbarWindowHandle, taskbarHandle,
                taskbarRect.Left, taskbarRect.Top, taskbarRect.Right, taskbarRect.Bottom,
                taskbarWidth, taskbarHeight);
            bool hostAligned = GetWindowRect(taskbarWindowHandle, out var currentChildRect) &&
                               IsChildRectAlignedWithTaskbar(currentChildRect, taskbarRect);
            if (_lastAppliedHostPosition != desiredHostPosition || !hostAligned)
            {
                _taskBarService.SetWindowPosition(taskbarWindowHandle, taskbarHandle, taskbarRect,
                    taskbarWidth, taskbarHeight);
                _lastAppliedHostPosition = desiredHostPosition;
            }

            // Place the bar on the canvas and clip the window to it
            RECT barRect = PositionBar(taskbarRect, dpiScale);
            ApplyCapsulePaintRegion(taskbarWindowHandle, barRect, dpiScale);
            // 首次占用区探测完成前宿主保持隐藏；发布事件会立即重跑定位并在安全几何落地后显示。
            // Keep the host hidden until its first occupancy probe completes; publication immediately repositions and reveals it after safe geometry lands.
            ApplyMediaBarVisibility();
        }
        finally
        {
            _positionUpdateInProgress = false;
        }
    }

    private RECT PositionBar(RECT taskbarRect, double dpiScale, bool animationFrame = false)
    {
        int taskbarWidth = taskbarRect.Right - taskbarRect.Left;
        int taskbarHeight = taskbarRect.Bottom - taskbarRect.Top;

        var canvas = MediaControl.CurrentLayout?.Canvas;
        double barWidth = canvas?.Width ?? 300;
        var orientation = _appliedOrientation ?? LayoutOrientation.Horizontal;
        double barHeight = canvas?.Height ?? (orientation == LayoutOrientation.Horizontal ? TaskbarHorizontalLayout.HeightDip : 44);
        var preferredRange = GetPreferredSafeRange(taskbarRect, orientation, dpiScale, out var safePlacementResolved, animationFrame);
        if (!safePlacementResolved || preferredRange.Length == 0)
        {
            SetSafePlacement(false);
            _sizeDeferredForSafeRange = true;
            if (_sizeAnimationFrameCallbackActive || _capsuleResizeDelayTimer.IsEnabled)
                StopSizeAnimation();
            return default;
        }
        var maximumPrimary = preferredRange.Length / dpiScale;
        if (orientation == LayoutOrientation.Horizontal)
            _lengthConstraints.Update(this, MediaControl.MinimumPrimaryLength, maximumPrimary);
        else
            _lengthConstraints.Remove(this);
        double currentPrimary = orientation == LayoutOrientation.Horizontal ? barWidth : barHeight;
        double fittedPrimary = Math.Min(currentPrimary, maximumPrimary);
        bool probeSettled = !SettingsManager.Current.TaskbarBarAvoidIcons || DateTime.UtcNow >= _skipOccupiedAreaProbeUntilUtc;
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
        int physicalWidth = (int)Math.Round(barWidth * dpiScale);
        int physicalHeight = (int)Math.Round(barHeight * dpiScale);

        bool isVertical = _appliedOrientation == LayoutOrientation.Vertical;

        // 横轴最后一道保证：媒体栏 MUST NOT 比任务栏更高（竖向任务栏则是更宽）。`ResolveTaskbarThicknessScalePercent`
        // 正常时它本来就装得下——它按任务栏横轴尺寸与预设画布算出厚度上限；而它一旦读到错误的 DPI 或过期的任务栏矩形
        // （自动隐藏动画期间与多显示器切换时都可能），算出来的上限就偏大，媒体栏于是比任务栏高。这里把寄主的框直接夹到
        // 任务栏的横轴尺寸：宁可让内容在底部被裁掉，也绝不让顶边越过任务栏顶边——顶边越界正是用户看到的那种裁切。
        // Last-resort guarantee on the cross axis: the bar MUST NOT be taller than the taskbar (nor wider, on a vertical taskbar).
        // `ResolveTaskbarThicknessScalePercent` normally makes it fit — it derives the thickness ceiling from the taskbar's cross extent and the preset
        // canvas — but once it reads a wrong DPI or a stale taskbar rectangle (both possible during the auto-hide animation and on multi-monitor switches)
        // that ceiling comes out too large and the bar ends up taller than the taskbar. This clamps the host's own box to the taskbar's cross extent:
        // content being cut at the bottom is preferable to the top edge crossing the taskbar's top edge, which is exactly the clipping reported.
        if (isVertical)
            physicalWidth = Math.Min(physicalWidth, Math.Max(1, taskbarWidth));
        else
            physicalHeight = Math.Min(physicalHeight, Math.Max(1, taskbarHeight));

        int primaryLength = isVertical ? taskbarHeight : taskbarWidth;
        int primarySize = isVertical ? physicalHeight : physicalWidth;
        int crossLength = isVertical ? taskbarWidth : taskbarHeight;
        int crossSize = isVertical ? physicalWidth : physicalHeight;

        var edgePadding = ResolveEdgePaddingPixels(dpiScale);
        var manualPadding = _isDragging && _hasDragPreviewPlacement
            ? _dragPreviewManualPadding
            : SettingsManager.Current.TaskbarBarManualPadding;
        var placement = TaskbarBarPlacementCalculator.Calculate(
            primaryLength,
            primarySize,
            crossLength,
            crossSize,
            preferredRange,
            _resolvedPosition,
            manualPadding,
            SettingsManager.Current.TaskbarBarCrossAxisOffsetDip,
            dpiScale,
            edgePadding);
        var primaryPos = placement.Primary;
        var crossPos = placement.Cross;

        // Canvas coordinates and control size are DIPs, hence the dpiScale conversion
        Canvas.SetLeft(MediaControl, (isVertical ? crossPos : primaryPos) / dpiScale);
        Canvas.SetTop(MediaControl, (isVertical ? primaryPos : crossPos) / dpiScale);
        MediaControl.Width = physicalWidth / dpiScale;
        MediaControl.Height = physicalHeight / dpiScale;
        MediaControl.SetExteriorPaintBounds(new Rect(
            -(isVertical ? crossPos : primaryPos) / dpiScale,
            -(isVertical ? primaryPos : crossPos) / dpiScale,
            taskbarWidth / dpiScale, taskbarHeight / dpiScale));
        // 只有实际画布坐标与尺寸都写入后，安全区间才算真正落地；单纯查询最大长度不能提前放行窗口显示。
        // A safe range counts as applied only after the actual canvas coordinates and size have landed; a maximum-length query must not reveal the window early.
        SetSafePlacement(true);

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

        if (!SettingsManager.Current.TaskbarBarEnabled || _isClosing || _isEnvironmentSuspended)
            return;

        var wasConnected = _lastSnapshot.IsConnected;
        bool hidBar = MediaControl.ShouldHideTaskbarWindow;
        bool showedMetrics = MediaControl.IsPerformanceComponentVisible;
        bool trackChanged = _lastSnapshot.Title != snapshot.Title || _lastSnapshot.Artist != snapshot.Artist;
        bool sourceChanged = !string.Equals(_lastSnapshot.SourceId, snapshot.SourceId, StringComparison.OrdinalIgnoreCase) ||
                             !string.Equals(_lastSnapshot.SourceName, snapshot.SourceName, StringComparison.OrdinalIgnoreCase);
        bool appearanceChanged = wasConnected != snapshot.IsConnected || sourceChanged ||
                                 !ReferenceEquals(_lastSnapshot.Artwork, snapshot.Artwork);
        _lastSnapshot = snapshot;
        if (wasConnected != snapshot.IsConnected || sourceChanged)
        {
            _lastWheelVolumePercent = null;
            _wheelVolumeGeneration++;
            _volumeApplyTimer.Stop();
            _volume.Reset();
            if (_compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.Volume) == true)
                _compactFlyout.Dismiss();
            MediaControl.SetVolumeUnavailable();
        }
        if (snapshot.IsConnected && (!wasConnected || sourceChanged))
        {
            PrefetchCurrentMediaVolumeAsync(_wheelVolumeGeneration);
        }
        if (snapshot.IsConnected && !wasConnected)
        {
            _quickLaunchApplyTimer.Stop();
            _pendingQuickLaunch = null;
            _compactFlyout?.Dismiss();
        }

        if (!_timer.IsEnabled && !IsBackgroundPruned && !IsTaskbarPresentationSuspended)
            _timer.Start();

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
        if (appearanceChanged || trackChanged || hidBar != MediaControl.ShouldHideTaskbarWindow)
            Dispatcher.BeginInvoke(UpdatePosition, DispatcherPriority.Background);

        // 修改 Visibility 前在 UI 线程再次检查；Explorer 可能在媒体回调与显示步骤之间销毁子 HWND。
        // Recheck on the UI thread immediately before touching Window.Visibility. Explorer
        // can destroy the child HWND between a media callback and this presentation step.
        // "无媒体时完全隐藏"由控件判定（它知道静置层最后是否一个组件都没排），宿主只把结论落到窗口上：
        // 隐藏整条媒体栏 MUST 隐藏窗口本身，控件里做可见性只会留下一个仍然吃掉点击的透明子窗口。
        // "Hide completely without media" is decided by the control (it knows whether the rest layer ended up with no component at all)
        // and the host merely applies that verdict to the window: hiding the whole bar MUST hide the window itself, because a
        // control-level visibility change would leave a transparent child window that still swallows clicks.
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
        Dispatcher.BeginInvoke(UpdatePosition, DispatcherPriority.Background);
    }

    private void ApplyLayoutSettings(WindowMode windowMode, LayoutOrientationMode orientationMode, IntPtr taskbarHandle)
    {
        if (_isClosing)
            return;

        // 解析当前任务栏边缘，驱动自动横竖方向、气泡方向以及完整面板展开方向。
        // Resolve the active taskbar edge to drive automatic orientation, tooltip direction, and full-panel placement.
        var taskbarEdge = _taskBarService.GetTaskbarEdge(taskbarHandle);
        if (_appliedTaskbarEdge != taskbarEdge)
        {
            _appliedTaskbarEdge = taskbarEdge;
            CurrentTaskbarEdge = taskbarEdge;
            MediaControl.ApplyTaskbarEdge(taskbarEdge);
            _compactFlyout?.SetTaskbarEdge(taskbarEdge);
        }

        // 将 LayoutOrientationMode 转换为 LayoutOrientation
        // Convert LayoutOrientationMode to LayoutOrientation
        LayoutOrientation orientation;

        if (orientationMode == LayoutOrientationMode.Auto)
        {
            // 自动模式直接根据当前任务栏边缘判定，任务栏在左右边缘时为竖向。
            // Auto mode resolves the current taskbar edge; left/right docking is vertical.
            orientation = taskbarEdge is TaskbarEdge.Left or TaskbarEdge.Right
                ? LayoutOrientation.Vertical
                : LayoutOrientation.Horizontal;
        }
        else
        {
            // 手动模式：直接映射
            // Manual mode: direct mapping
            orientation = orientationMode == LayoutOrientationMode.Horizontal
                ? LayoutOrientation.Horizontal
                : LayoutOrientation.Vertical;
        }

        // 应用布局到媒体控件
        // Apply layout to media control
        var orientationChanged = _appliedOrientation != orientation;
        var lengthScalePercent = SettingsManager.Current.LayoutLengthScalePercent;
        var thicknessScalePercent = ResolveTaskbarThicknessScalePercent(
            taskbarHandle,
            orientation,
            SettingsManager.Current.LayoutThicknessScalePercent);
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

        SessionsMenuItem.Items.Clear();
        foreach (var option in options)
        {
            var item = new MenuItem
            {
                Header = option.DisplayName,
                IsCheckable = true,
                IsChecked = option.IsSelected,
                Command = _viewModel.SelectMediaSessionCommand,
                CommandParameter = option.Key
            };
            SessionsMenuItem.Items.Add(item);
        }

        if (diagnostics is { Count: > 0 })
        {
            if (SessionsMenuItem.Items.Count > 0)
                SessionsMenuItem.Items.Add(new Separator());

            foreach (var diagnostic in diagnostics.Take(4))
            {
                var key = diagnostic.IsFilteredByAllowList
                    ? "Menu.MediaSource.FilteredItem"
                    : "Menu.MediaSource.UnconnectedItem";
                SessionsMenuItem.Items.Add(new MenuItem
                {
                    Header = Translations.Format(key, diagnostic.DisplayName),
                    Command = _viewModel.OpenSettingsCommand
                });
            }
        }
        else if (options.Count == 0)
        {
            SessionsMenuItem.Items.Add(new MenuItem
            {
                Header = Translations.Get("Menu.MediaSource.EmptyHint"),
                IsEnabled = false
            });
            SessionsMenuItem.Items.Add(new MenuItem
            {
                Header = Translations.Get("Common.ReconnectSmtc"),
                Command = _viewModel.ReconnectMediaSessionCommand
            });
        }
    }

    /// <summary>立即应用播放器与右键菜单外观。 / Immediately applies player and context-menu appearance.</summary>
    public void ApplyAppearanceSettings()
    {
        ApplyCapsuleAlphaSurface();
        MediaControl.ApplyAppearanceSettings();
        if (SettingsManager.Current.Appearance.PlayerForegroundMode == PlayerForegroundMode.Automatic)
            Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
        else
            _foregroundSamplingSession.Invalidate(clearDecision: true);
    }

    private Int32Rect? GetAdaptiveForegroundSampleBounds()
    {
        if (_isClosing || IsBackgroundPruned || _isEnvironmentSuspended || Visibility != Visibility.Visible ||
            SettingsManager.Current.Appearance.PlayerForegroundMode != PlayerForegroundMode.Automatic)
        {
            return null;
        }

        if (!MediaControl.TryGetForegroundSampleBounds(out var bounds))
            return null;
        if (!_lastSnapshot.IsConnected || !_taskBarService.TryGetTaskbarRect(_lastTaskbarHandle, out var tray))
            return bounds;

        // Sample the exposed taskbar beside the lettering when there is room.
        // Sampling through a tinted shell can otherwise perpetuate its previous polarity.
        var capsule = GetMediaBarScreenPhysicalBounds();
        bool vertical = _appliedOrientation == LayoutOrientation.Vertical;
        int near = vertical ? tray.Left : tray.Top;
        int far = vertical ? tray.Right : tray.Bottom;
        int leadingGap = (vertical ? capsule.Left : capsule.Top) - near;
        int trailingGap = far - (vertical ? capsule.Right : capsule.Bottom);
        int gap = Math.Max(leadingGap, trailingGap);
        if (gap < 6)
            return bounds;
        int start = leadingGap >= trailingGap ? near + 2 : far - gap + 2;
        return vertical ? new Int32Rect(start, bounds.Y, gap - 4, bounds.Height)
                        : new Int32Rect(bounds.X, start, bounds.Width, gap - 4);
    }

    /// <summary>在全局左键点击位于菜单外时关闭右键菜单。 / Closes the context menu after a global left click outside it.</summary>
    public void CloseContextMenuIfOutside(int screenX, int screenY) =>
        ContextMenuHelper.CloseIfOutside(PlayerMenu, screenX, screenY);

    /// <summary>关闭任务栏媒体菜单。/ Closes the taskbar media menu.</summary>
    internal void ClosePlayerMenu() => PlayerMenu.IsOpen = false;

    // Explorer can dock a capsule on the primary taskbar when the selected screen has no taskbar.
    internal string HostMonitorDeviceId =>
        MonitorUtil.GetMonitor(_lastTaskbarHandle != IntPtr.Zero ? _lastTaskbarHandle : _windowHandle).deviceId ?? _targetMonitorDeviceId;

    /// <summary>当前任务栏停靠的屏幕边缘。/ Screen edge to which the active taskbar is currently docked.</summary>
    internal TaskbarEdge CurrentTaskbarEdge { get; private set; } = TaskbarEdge.Bottom;

    /// <summary>返回当前媒体栏的屏幕 DIP 边界，供完整面板定位。 / Returns the current media-bar screen DIP bounds for full-panel placement.</summary>
    public Rect GetMediaBarScreenBounds()
    {
        var active = GetActiveControl();
        var point = active.PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(active);
        return new Rect(
            point.X / dpi.DpiScaleX,
            point.Y / dpi.DpiScaleY,
            active.ActualWidth,
            active.ActualHeight);
    }

    /// <summary>返回音频弹窗所需的媒体栏物理像素边界。 / Returns media-bar physical-pixel bounds for the audio flyout.</summary>
    public TrayIconBounds GetMediaBarScreenPhysicalBounds()
    {
        var active = GetActiveControl();
        var point = active.PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(active);
        return new TrayIconBounds(
            (int)Math.Round(point.X),
            (int)Math.Round(point.Y),
            (int)Math.Round(point.X + active.ActualWidth * dpi.DpiScaleX),
            (int)Math.Round(point.Y + active.ActualHeight * dpi.DpiScaleY));
    }

    public void ApplyExperienceSettings()
    {
        // 静置层设置里包含媒体文字字号，必须重新应用布局才能把新字号写进文本块；
        // 布局状态未变化时 ApplyLayoutSettings 不会做任何工作。
        // Rest-layer settings include the media font size, so the layout has to be re-applied before the text update;
        // ApplyLayoutSettings does nothing when the layout state is unchanged.
        ApplyLayoutSettings(SettingsManager.Current.WindowMode, SettingsManager.Current.LayoutOrientationMode);
        ApplyExtraFeaturesSettings();
        MediaControl.UpdateSongInfo(_lastSnapshot);
        // 改设置就可能改变静置层还剩几个组件，因此"完全隐藏"的结论必须跟着重算一次：
        // 只在快照变化时同步会让"把无媒体保留组件全部取消"这一步要等下一首歌才生效。
        // A settings change can change how many components the rest layer keeps, so the "hide completely" verdict has to be recomputed
        // here: synchronizing it on snapshot changes alone would delay "keep nothing while idle" until the next track.
        ApplyMediaBarVisibility();
        Dispatcher.BeginInvoke(UpdatePosition, DispatcherPriority.Background);
    }

    /// <summary>
    /// 把控件算出的"整条媒体栏是否应当隐藏"与任务栏运动状态一起落到窗口上，并只在稳定可见后补一次背景采样。
    /// 判据只有一处（<see cref="TaskbarHostVisibilityPolicy"/>）：收起、展开和稳定隐藏期间都隐藏宿主，可见矩形稳定后才恢复。
    /// Applies the control's whole-bar visibility verdict together with taskbar motion state, refreshing background sampling only after the host is
    /// stably visible. <see cref="TaskbarHostVisibilityPolicy"/> is the sole authority: the host remains hidden while the taskbar hides, reveals, or
    /// stays auto-hidden, and returns only after the visible rectangle settles.
    /// </summary>
    private void ApplyMediaBarVisibility()
    {
        if (_isClosing || _isEnvironmentSuspended)
        {
            return;
        }

        // Do not reveal a full-width HWND with an empty, stale or unconfirmed clip.
        var resolved = _hasSafePlacement && _taskbarPaintRegion.HasConfirmedVisibleRegion(_windowHandle)
            ? TaskbarHostVisibilityPolicy.Resolve(_taskbarMotionState, MediaControl.ShouldHideTaskbarWindow)
            : TaskbarHostVisibility.Collapsed;
        var target = resolved == TaskbarHostVisibility.Collapsed ? Visibility.Collapsed : Visibility.Visible;
        if (Visibility == target)
        {
            return;
        }

        var wasHidden = Visibility != Visibility.Visible;
        var hwnd = _windowHandle != IntPtr.Zero ? _windowHandle : new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var parent = GetParent(hwnd);
            if (parent != IntPtr.Zero && !IsParentWindowResponsive(parent))
            {
                // Explorer 任务栏卡顿期间跳过同步 ShowWindow，避免跨进程父子窗口消息互等阻塞 UI 线程，待下一次时钟重试。
                // Skip synchronous Window.Visibility (ShowWindow) while the docked Explorer taskbar parent is unresponsive
                // so cross-process child-parent messaging cannot deadlock the UI thread; the next tick retries cleanly.
                return;
            }
        }
        Visibility = target;
        // 运动期间不请求背景采样：那一刻窗口正在被父窗口带着走，采样矩形没有意义，恢复后由位置计时器补一次。
        // No background sampling is requested while the taskbar moves: the window is being carried by its parent at that moment, the sample
        // rectangle means nothing, and the position timer asks for one after the motion settles.
        if (wasHidden && target == Visibility.Visible && !_taskbarMotionState.IsMoving)
        {
            Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
        }
    }

    /// <summary>安全停止任务栏宿主并解除 Explorer 停靠。/ Safely stops the taskbar host and detaches it from Explorer.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
            return;

        _isClosing = true;
        SuspendForEnvironmentRecovery();
        DetachFromTaskbar();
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
        UnregisterTaskbarLocationHook();
        _fullscreenProbeTimer.Stop();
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
        _pendingQuickLaunch = null;
        _volume.Reset();
        _foregroundSamplingSession.Invalidate(clearDecision: false);
        _pendingSizeRequest = null;
        PlayerMenu.IsOpen = false;
        _compactFlyout?.Dismiss();
        MediaControl.ApplyHostVisibilitySuspension(true);
        MediaControl.IsHitTestVisible = false;
        WindowHelper.SetInputTransparent(this, true);
    }

    internal void ResumeAfterEnvironmentRecovery()
    {
        if (_isClosing || !_isEnvironmentSuspended)
            return;

        _isEnvironmentSuspended = false;
        if (!IsBackgroundPruned) _fullscreenProbeTimer.Start();
        RegisterTaskbarLocationHook(_lastTaskbarHandle);
        _taskbarMotionState = default;
        ObserveTaskbarMotion();
        if (!IsTaskbarPresentationSuspended)
            ResumeOperationalTimers();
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

        _backgroundPruneLevel = e.Level;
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
        _backgroundPruneLevel = level;

        // 控件自己那几只计时器由宿主转达；控件不查询电源状态（所有权与依赖方向见 IMPLEMENTATION_CONSTRAINTS）。
        // The control's own timers are passed down by the host; the control never queries the power state, which keeps ownership and dependency
        // direction as IMPLEMENTATION_CONSTRAINTS requires.
        MediaControl.ApplyBackgroundPruneLevel(level);

        if (!IsBackgroundPruned)
        {
            if (!_isClosing && !_isEnvironmentSuspended) _fullscreenProbeTimer.Start();
            ResumeOperationalTimers();
            return;
        }

        _fullscreenProbeTimer.Stop();
        StopSizeAnimation();
        _foregroundSamplingSession.Invalidate(clearDecision: false);
        _timer.Stop();
        _spectrumTimer.Stop();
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
        if (_isClosing || _isEnvironmentSuspended || IsBackgroundPruned || IsTaskbarPresentationSuspended)
            return;

        MediaControl.ApplyHostVisibilitySuspension(false);
        MediaControl.IsHitTestVisible = true;
        WindowHelper.SetInputTransparent(this, false);
        if (!_timer.IsEnabled)
            _timer.Start();
        UpdateAudioSampling();
        ApplyExtraFeaturesSettings();
        UpdatePosition();
        Dispatcher.BeginInvoke(_foregroundSamplingSession.RequestRefresh, DispatcherPriority.ContextIdle);
    }

    internal void DetachFromTaskbar()
    {
        if (_isDetachedFromTaskbar || _windowHandle == IntPtr.Zero)
            return;

        _isDetachedFromTaskbar = true;
        _taskBarService.UndockWindow(_windowHandle);
    }

    private void MediaControl_SkipPreviousRequested(object? sender, EventArgs e) =>
        Execute(_viewModel.SkipPreviousCommand);

    private void MediaControl_SkipNextRequested(object? sender, EventArgs e) =>
        Execute(_viewModel.SkipNextCommand);

    private void MediaControl_ActivateSourceRequested(object? sender, EventArgs e) =>
        Execute(_viewModel.ActivateMediaSourceCommand);

    private static void Execute(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
            command.Execute(null);
    }

    private void MediaControl_OpenFullPanelRequested(object? sender, EventArgs e) =>
        ScheduleOpenFullPanelRequested(_mediaBarLeftReleaseId);

    private void ScheduleOpenFullPanelRequested(long releaseId)
    {
        if (_isClosing || _isEnvironmentSuspended)
            return;

        // 将完整面板的 Show/Activate 延后到鼠标消息返回 Explorer 之后，避免在 WS_CHILD 鼠标回调内跨进程抢占焦点引发死锁。
        // Dispatch panel Show/Activate after the Win32 mouse message returns to Explorer so a WS_CHILD input callback never deadlocks focus activation.
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing || _isEnvironmentSuspended)
                return;

            OpenFullPanelRequested?.Invoke(this, releaseId);
        }, DispatcherPriority.Background);
    }

    private void MediaControl_ProgressSeekPrewarmRequested(object? sender, EventArgs e)
    {
        if (_isClosing || _isEnvironmentSuspended)
            return;
        MediaSessionService.Current?.PrewarmSeekTarget();
    }

    private void MediaControl_ProgressSeekRequested(object? sender, double targetSeconds) =>
        ExecuteWithParameter(_viewModel.SeekCommand, targetSeconds);

    private async void MediaControl_WheelRequested(object? sender, PlayerSurfaceWheelEventArgs e)
    {
        var interaction = SettingsManager.Current.Interaction.Normalize();
        var resolvedAction = GlobalWheelGesturePolicy.Resolve(interaction, e.IsShiftDown, e.IsLeftButtonDown, e.IsRightButtonDown);
        if (e.Delta == 0 || resolvedAction == WheelAction.Disabled) return;
        if (e.IsLeftButtonDown)
        {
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
        int volumeEdit = _volume.EditVersion;
        bool optimisticStarted = false;

        if (isVolumeWheel)
        {
            int signedSteps = WheelInput.GetStepCount(e.Delta) * (e.Delta > 0 ? 1 : -1);
            int? cachedPercent = _lastWheelVolumePercent.HasValue && (DateTime.UtcNow - _lastWheelVolumeUtc) < TimeSpan.FromSeconds(12)
                ? _lastWheelVolumePercent.Value
                : _volume.Current?.VolumePercent;
            if (cachedPercent is int known)
            {
                int predicted = Math.Clamp(known + signedSteps * 2, 0, 100);
                _lastWheelVolumePercent = predicted;
                _lastWheelVolumeUtc = DateTime.UtcNow;
                MediaControl.ShowVolumeWaterFeedback(predicted, signedSteps, previousPercent: known);
                optimisticStarted = true;
            }
        }

        // 滚轮提示要回答"刚才发生了什么"：动作执行完立刻把结果写给媒体栏，用户不需要去别处确认。
        // The wheel tooltip answers "what just happened": the result is handed to the bar as soon as the action completes, so the
        // user needs no second place to check.
        var result = await _interactionRouter.ExecuteWheelAsync(e.Delta, e.IsShiftDown, e.IsLeftButtonDown, e.IsRightButtonDown);
        if (_isClosing || result is not { } wheelResult)
            return;

        if (wheelResult.VolumePercent is int confirmedVolume)
        {
            if (generation == _wheelVolumeGeneration)
            {
                _lastWheelVolumePercent = confirmedVolume;
                _lastWheelVolumeUtc = DateTime.UtcNow;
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
        var version = _volume.SourceVersion;
        var edit = _volume.EditVersion;
        var volume = await ReadTaskbarVolumeAsync(_lastSnapshot);
        if (_isClosing || generation != _wheelVolumeGeneration || !_volume.AcceptRefresh(version, edit, volume)) return;
        _lastWheelVolumePercent = _volume.DisplayedPercent;
        _lastWheelVolumeUtc = DateTime.UtcNow;
    }

    private async Task<ApplicationVolumeSnapshot?> ReadTaskbarVolumeAsync(MediaSnapshot source)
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
        => await PreviewOutputDeviceAsync(e.Delta, updateFlyout: _compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.OutputDevice) == true);

    /// <summary>
    /// 指针进入输出设备按钮时刷新提示；滚轮预览尚未落地时显示待应用候选，避免提示回退到旧设备。
    /// Refreshes the tooltip when the pointer enters the output-device button; while a wheel preview is still pending it
    /// shows that candidate so the tooltip cannot fall back to the previously applied device.
    /// </summary>
    private async void MediaControl_OutputDeviceInfoRequested(object? sender, EventArgs e)
    {
        if (_pendingOutputDevice is { } pending)
        {
            MediaControl.SetOutputDevicePreview(pending);
            return;
        }

        if (_isClosing) return;
        // 每次悬停都重新枚举，避免显示已被系统切换过的旧默认设备。
        // Re-enumerate on every hover so a default device changed elsewhere is not reported stale.
        _outputDevices = await ReadTaskbarDevicesAsync() ?? [];
        if (_isClosing) return;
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
        if (_outputDevices.Count == 0) _outputDevices = await ReadTaskbarDevicesAsync() ?? [];
        if (_isClosing || (updateFlyout && (_compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.OutputDevice) != true ||
            _compactFlyout.PresentationVersion != presentation))) return;
        if (_outputDevices.Count == 0) { MediaControl.SetOutputDeviceUnavailable(); return; }
        var current = _pendingOutputDevice is null
            ? _outputDevices.ToList().FindIndex(device => device.IsDefault)
            : _outputDevices.ToList().FindIndex(device => device.Id == _pendingOutputDevice.Id);
        var index = DeferredCircularSelection.Move(current, delta, _outputDevices.Count);
        if (index < 0) return;
        _pendingOutputDevice = _outputDevices[index];
        _outputDeviceMenuVersion = presentation;
        MediaControl.SetOutputDevicePreview(_pendingOutputDevice);
        if (updateFlyout) _compactFlyout?.SetOutputDevicePreview(_pendingOutputDevice);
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
        await ApplyTaskbarOutputDeviceAsync(device);
    }

    private async Task ApplyTaskbarOutputDeviceAsync(AudioDeviceOption device)
    {
        try
        {
            await _audioInteractionService.SetOutputDeviceAsync(device);
            _outputDevices = [];
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[TaskbarWindow] Device switch failed: {exception}");
            if (_isClosing) return;
            _outputDevices = [];
            MediaControl.SetOutputDeviceUnavailable();
            MediaControl.SetWheelResult(new WheelTooltipResult(Translations.Get("Common.OutputDevice"),
                Translations.Get("Panel.Feedback.DeviceFailed")));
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
            flyout.ShowOutputDevices([], null, placement, loading: true);
            var version = flyout.PresentationVersion;
            var devices = await ReadTaskbarDevicesAsync();
            if (_isClosing || version != flyout.PresentationVersion || !flyout.IsShowing(mode)) return;
            if (devices is null)
            {
                flyout.ShowDeviceReadFailure();
                return;
            }
            _outputDevices = devices;
            flyout.ShowOutputDevices(devices, devices.FirstOrDefault(device => device.IsDefault), placement);
            return;
        }

        var volumeAnchor = anchor ?? MediaControl.GetVolumeAnchor();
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
        => await PreviewVolumeAsync(e.Delta, updateFlyout: _compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.Volume) == true);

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
        _lastWheelVolumePercent = value;
        _lastWheelVolumeUtc = DateTime.UtcNow;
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
        _volume.Queue(value);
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
                _audioInteractionService.SetApplicationVolume(write.ProcessName, write.Percent)),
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
        else MediaControl.SetVolumePreview(actual.VolumePercent);
        if (_compactFlyout?.IsShowing(TaskbarCompactFlyoutMode.Volume) == true &&
            presentation == _compactFlyout.PresentationVersion)
            _compactFlyout.ShowVolumeWriteFailure(actual?.VolumePercent);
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
        var flyout = GetCompactFlyout();
        flyout.SetTaskbarEdge(CurrentTaskbarEdge);
        flyout.ShowQuickLaunch(
            SettingsManager.Current.QuickLaunch.Entries ?? [],
            MediaControl.GetQuickLaunchAnchor());
    }

    private void MediaControl_QuickLaunchWheelRequested(object? sender, PlayerSurfaceWheelEventArgs e)
    {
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
        try { Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); }
        catch (Exception ex) { Debug.WriteLine($"[TaskbarWindow] Could not open Task Manager: {ex}"); }
    }

    private void SettingsManager_ExtraFeaturesSettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(ApplyExtraFeaturesSettings);

    private void HardwarePerformanceTierPolicy_TierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e)
    {
        if (_isClosing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            ApplyExtraFeaturesSettings();
            MediaControl.ApplyAppearanceSettings();
            UpdateAudioSampling();
        }, DispatcherPriority.Background);
    }

    private void OnAudioPresentationChanged(object? sender, EventArgs e) => UpdateAudioSampling();

    private void OnAudioHostVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateAudioSampling();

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

    private bool ShouldSampleMusicLight() =>
        MediaControl.NeedsMusicLightSamples &&
        (HardwarePerformanceTierPolicy.CurrentBudget.KeepLoopbackForAmbientGlow || MediaControl.NeedsKineticStageSamples);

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
        bool presentLight = ShouldSampleMusicLight();
        bool presentSpectrum = _appliedOrientation == LayoutOrientation.Horizontal && MediaControl.IsSpectrumPresented;
        bool needsSamples = IsVisible && !_isClosing && !_isEnvironmentSuspended && !IsBackgroundPruned &&
            !IsTaskbarPresentationSuspended && (presentLight || presentSpectrum);
        if (!needsSamples)
        {
            _spectrumTimer.Stop();
            _nextMusicLightSample = _nextSpectrumSample = 0;
            return;
        }

        // 使用稳态周期并在实际变化时才改写 Interval，避免每次 Tick 销毁/重建 Win32 计时器。
        // Keep a steady timer interval and only mutate Interval when the target period actually changes.
        var desired = ResolveSteadyAudioTimerInterval(presentLight, presentSpectrum);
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
        if (_isClosing || _isEnvironmentSuspended || IsTaskbarPresentationSuspended)
            return;

        long now = Stopwatch.GetTimestamp();
        bool presentLight = ShouldSampleMusicLight();
        // Loopback includes games, browsers and players without media sessions.
        bool presentSpectrum = _appliedOrientation == LayoutOrientation.Horizontal && MediaControl.IsSpectrumPresented;
        long lightPeriod = Stopwatch.Frequency / ResolveEffectiveMusicLightHz();
        if (!presentLight)
            _nextMusicLightSample = 0;
        else if (TakeAudioSampleSlot(now, lightPeriod, ref _nextMusicLightSample))
        {
            bool available = _audioMonitorService.GetMusicBands(out var bands);
            if (MediaControl.NeedsKineticStageSamples)
            {
                if (!available || !_audioMonitorService.GetKineticWaveBands(_kineticWaveBands))
                    Array.Clear(_kineticWaveBands);
                MediaControl.ApplyKineticStageSample(available, bands, _kineticWaveBands);
            }
            MediaControl.ApplyMusicLightBandSample(available, bands);
        }

        if (!presentSpectrum)
            _nextSpectrumSample = 0;
        else if (TakeAudioSampleSlot(now, _spectrumSamplePeriod, ref _nextSpectrumSample))
        {
            int bandCount = MediaControl.EffectiveSpectrumBandCount;
            // Capture failures clear the requested bands so the visible spectrum can settle.
            _audioMonitorService.GetSpectrum(_spectrumBands, bandCount);
            MediaControl.ApplySpectrum(_spectrumBands.AsSpan(0, bandCount));
        }

        // One timer services both deadlines. Only update Interval when target cadence genuinely changes.
        if (!presentLight && !presentSpectrum)
        {
            UpdateAudioSampling();
            return;
        }

        var desired = ResolveSteadyAudioTimerInterval(presentLight, presentSpectrum);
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
        int effectiveSpectrumHz = ResolveEffectiveSpectrumHz();
        long period = Stopwatch.Frequency / effectiveSpectrumHz;
        if (_spectrumSamplePeriod != period)
        {
            _spectrumSamplePeriod = period;
            _nextSpectrumSample = 0;
            if (_spectrumTimer.IsEnabled)
            {
                bool presentLight = ShouldSampleMusicLight();
                bool presentSpectrum = _appliedOrientation == LayoutOrientation.Horizontal && MediaControl.IsSpectrumPresented;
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
        var shouldSubscribe = _hasSafePlacement && !_isClosing && !_isEnvironmentSuspended && !IsBackgroundPruned &&
                              !IsTaskbarPresentationSuspended && MediaControl.IsPerformanceComponentVisible;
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

    private static void ExecuteWithParameter(System.Windows.Input.ICommand command, object parameter)
    {
        if (command.CanExecute(parameter))
            command.Execute(parameter);
    }

    private void MediaControl_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            _mediaBarLeftPressId = _mouseInputMonitor.LastLeftButtonPressId;

        var nonDraggableHit = e.OriginalSource is DependencyObject source && MediaControl.IsNonDraggableControl(source);

        // 临时诊断线：预览阶段看到什么命中、不可拖动控件判定结果、拖动是否开启。定位后撤掉。
        // Temporary diagnostic: what the tunnel phase hit, the non-draggable verdict, and whether a drag starts.
        AppLogService.Current?.Info("Transport",
            $"preview down src={e.OriginalSource?.GetType().Name} nonDraggable={nonDraggableHit} " +
            $"suspended={IsTaskbarPresentationSuspended} hitVisible={MediaControl.IsHitTestVisible}");

        if (e.ChangedButton != MouseButton.Left ||
            SettingsManager.Current.TaskbarBarPositionLocked ||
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

        var taskbarHandle = _lastTaskbarHandle;
        if (taskbarHandle == IntPtr.Zero ||
            !_taskBarService.TryGetTaskbarRect(taskbarHandle, out var taskbarRect) ||
            !GetCursorPos(out var cursor))
        {
            return;
        }

        var dpiScale = _taskBarService.GetTaskbarDpiScale(taskbarHandle);
        if (dpiScale <= 0)
            return;

        var isVertical = _appliedOrientation == LayoutOrientation.Vertical;
        var primaryLength = isVertical
            ? taskbarRect.Bottom - taskbarRect.Top
            : taskbarRect.Right - taskbarRect.Left;
        var canvas = MediaControl.CurrentLayout?.Canvas;
        var primarySizeDip = isVertical ? canvas?.Height ?? 168 : canvas?.Width ?? 300;
        var primarySize = (int)Math.Round(primarySizeDip * dpiScale);

        _dragStartCursorPrimary = isVertical ? cursor.Y : cursor.X;
        _dragStartBarPrimary = (int)Math.Round((isVertical
            ? Canvas.GetTop(GetActiveControl())
            : Canvas.GetLeft(GetActiveControl())) * dpiScale);
        _dragPrimaryLimit = Math.Max(0, primaryLength - primarySize);
        // 延迟捕获鼠标直到超过拖动阈值：小于 4 DIP 的短按保持原生点击语义（打开完整层/切换播放/待机卡片），
        // 按住拖动超过阈值后才接管鼠标并抑制松手后的点击。
        // Defer mouse capture until the drag threshold is crossed so clicks under 4 DIP preserve normal click actions
        // (open full panel / toggle playback / idle card) while sustained drags seamlessly reposition the capsule.
        _isDragPending = true;
    }

    private void MediaControl_PreviewMouseMove(object sender, MouseEventArgs e)
    {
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
            _isDragging = true;
            _lastDragLayoutTicks = 0;
            _lastAppliedDragCursorPrimary = _dragStartCursorPrimary;
            _hasPendingDragCursor = false;
            _hasDragPreviewPlacement = false;
            MediaControl.SuppressNextSurfaceClick();
        }

        _pendingDragCursorPrimary = cursorPrimary;
        _hasPendingDragCursor = true;
        long nowTicks = Stopwatch.GetTimestamp();
        if (!ShouldApplyDragFrame(
                _lastDragLayoutTicks,
                nowTicks,
                DragUpdateMinIntervalTicks,
                _lastAppliedDragCursorPrimary,
                cursorPrimary,
                DragImmediateStepPixels))
        {
            e.Handled = true;
            return;
        }

        ApplyDragCursorPrimary(cursorPrimary, nowTicks);
        e.Handled = true;
    }

    private void ApplyDragCursorPrimary(int cursorPrimary, long timestampTicks)
    {
        var targetPrimary = Math.Clamp(
            _dragStartBarPrimary + cursorPrimary - _dragStartCursorPrimary,
            0,
            _dragPrimaryLimit);

        var dragDpiScale = _taskBarService.GetTaskbarDpiScale(_lastTaskbarHandle);
        if (dragDpiScale <= 0 ||
            !_taskBarService.TryGetTaskbarRect(_lastTaskbarHandle, out var dragTaskbarRect))
        {
            return;
        }

        var dragOrientation = _appliedOrientation ?? LayoutOrientation.Horizontal;
        var dragIsVertical = dragOrientation == LayoutOrientation.Vertical;
        var dragPrimaryLength = dragIsVertical
            ? dragTaskbarRect.Bottom - dragTaskbarRect.Top
            : dragTaskbarRect.Right - dragTaskbarRect.Left;
        var dragCanvas = MediaControl.CurrentLayout?.Canvas;
        var dragPrimarySize = (int)Math.Round(
            (dragIsVertical ? dragCanvas?.Height ?? 168 : dragCanvas?.Width ?? 300) * dragDpiScale);
        var safeRanges = GetAvailableSafeRangesForDrag(dragTaskbarRect, dragOrientation, dragDpiScale);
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
        _dragPreviewPosition = dragPlacement.Position;
        _dragPreviewManualPadding = dragPlacement.ManualPadding;
        _hasDragPreviewPlacement = true;
        _lastDragLayoutTicks = timestampTicks;
        _lastAppliedDragCursorPrimary = cursorPrimary;
        _hasPendingDragCursor = false;
        _expansionProbe = null;
        if (SettingsManager.Current.TaskbarBarAvoidIcons && dragPlacement.SelectedRange.Length > 0)
        {
            _lastStableSafeRange = new TaskbarSafeRangeSnapshot(
                _lastTaskbarHandle,
                dragPrimaryLength,
                dragOrientation,
                dragDpiScale,
                dragPlacement.Position,
                dragPlacement.Position,
                dragPlacement.SelectedRange);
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

        int offsetX = childRect.Left - taskbarRect.Left;
        int offsetY = childRect.Top - taskbarRect.Top;
        return offsetX is >= 0 and <= 2 &&
               offsetY is >= 0 and <= 2 &&
               Math.Abs(childWidth - taskbarWidth) <= 4 &&
               Math.Abs(childHeight - taskbarHeight) <= 4;
    }

    private void MediaControl_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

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

    private void OpenFullPanelMenuItem_Click(object sender, RoutedEventArgs e)
    {
        PlayerMenu.IsOpen = false;
        ScheduleOpenFullPanelRequested(0);
    }

    private IReadOnlyList<TaskbarPrimaryRange> GetAvailableSafeRangesForDrag(
        RECT taskbarRect,
        LayoutOrientation orientation,
        double dpiScale)
    {
        var primaryLength = orientation == LayoutOrientation.Horizontal
            ? taskbarRect.Right - taskbarRect.Left
            : taskbarRect.Bottom - taskbarRect.Top;
        var edgePadding = ResolveEdgePaddingPixels(dpiScale);
        var fallback = ResolveFullUsableRange(primaryLength, dpiScale);
        if (!SettingsManager.Current.TaskbarBarAvoidIcons)
            return [fallback];
        if (_lastTaskbarHandle == IntPtr.Zero) return [];

        if (_occupiedAreaService.TryGetSafePrimaryRanges(
                _lastTaskbarHandle, taskbarRect, orientation, dpiScale, edgePadding, out var ranges))
        {
            return ranges;
        }

        if (_lastStableSafeRange is { } snapshot &&
            snapshot.TaskbarHandle == _lastTaskbarHandle &&
            snapshot.PrimaryLength == primaryLength &&
            snapshot.Orientation == orientation &&
            snapshot.DpiScale.Equals(dpiScale) &&
            snapshot.Range.Length > 0)
        {
            return [snapshot.Range];
        }

        return [];
    }

    private void MediaControl_DesiredSizeChanged(object? sender, MediaBarSizeRequestEventArgs eventArgs)
    {
        var request = eventArgs.Request;
        if (_isClosing || _appliedOrientation is not { } orientation)
            return;

        _lastDesiredSizeRequest = request;
        if (_isDragging || IsTaskbarPresentationSuspended || DateTime.UtcNow < _skipOccupiedAreaProbeUntilUtc)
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

    private double GetAvailablePrimaryLengthDip(LayoutOrientation orientation)
    {
        if (_lastTaskbarHandle == IntPtr.Zero || !_taskBarService.TryGetTaskbarRect(_lastTaskbarHandle, out var rect))
            return 0;

        var dpi = _taskBarService.GetTaskbarDpiScale(_lastTaskbarHandle);
        if (dpi <= 0)
            return 0;

        var range = GetPreferredSafeRange(rect, orientation, dpi, out var resolved);
        return resolved ? range.Length / dpi : 0;
    }

    private TaskbarPrimaryRange GetPreferredSafeRange(
        RECT taskbarRect,
        LayoutOrientation orientation,
        double dpiScale,
        out bool isSafePlacement,
        bool animationFrame = false)
    {
        isSafePlacement = false;
        var primaryLength = orientation == LayoutOrientation.Horizontal
            ? taskbarRect.Right - taskbarRect.Left
            : taskbarRect.Bottom - taskbarRect.Top;
        var edgePadding = ResolveEdgePaddingPixels(dpiScale);
        var fallback = ResolveFullUsableRange(primaryLength, dpiScale);
        var configuredPosition = _isDragging && _hasDragPreviewPlacement
            ? _dragPreviewPosition
            : SettingsManager.Current.Position;

        if (!SettingsManager.Current.TaskbarBarAvoidIcons)
        {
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
        bool hasPrevious = TryReuseStableSafeRange(primaryLength, orientation, dpiScale, configuredPosition, out var previousRange, out var previousResolvedPosition);
        // Animation frames use the last accepted geometry. Probe publications call PositionBar
        // independently and can still shrink or hide a capsule in mid-animation.
        if (_hostActions.IsEnvironmentRecovering || IsTaskbarPresentationSuspended || animationFrame ||
            DateTime.UtcNow < _skipOccupiedAreaProbeUntilUtc ||
            !_occupiedAreaService.TryGetSafePrimaryRanges(_lastTaskbarHandle, taskbarRect, orientation,
                dpiScale, edgePadding, out var ranges))
        {
            _resolvedPosition = hasPrevious
                ? previousResolvedPosition
                : TaskbarAutoPositionPolicy.Resolve(configuredPosition, CurrentTaskbarEdge, _isSystemTaskbarCentered, []);
            isSafePlacement = hasPrevious && previousRange.Length > 0;
            return hasPrevious ? previousRange : fallback;
        }

        double requested = _lastDesiredSizeRequest is { } request && request.Orientation == orientation
            ? RequestedCapsuleLength(request, orientation)
            : CurrentCapsuleLength;
        int requiredPixels = Math.Max(1, (int)Math.Round(requested * dpiScale));
        var effectivePosition = TaskbarAutoPositionPolicy.Resolve(
            configuredPosition,
            CurrentTaskbarEdge,
            _isSystemTaskbarCentered,
            ranges,
            requiredPixels,
            primaryLength);
        // A native button move corroborates the new probe. Other expansions must be
        // confirmed before exposing more of the bar where UIA may have missed icons.
        var selected = TaskbarFreeRangeCalculator.SelectStable(ranges, effectivePosition, requiredPixels,
            hasPrevious && !_taskbarButtonsMoved && previousResolvedPosition == effectivePosition ? previousRange : null,
            ref _expansionProbe);
        _taskbarButtonsMoved = false;
        _resolvedPosition = effectivePosition;
        _lastStableSafeRange = new TaskbarSafeRangeSnapshot(
            _lastTaskbarHandle,
            primaryLength,
            orientation,
            dpiScale,
            configuredPosition,
            effectivePosition,
            selected);
        isSafePlacement = selected.Length > 0;
        return selected;
    }

    private bool TryReuseStableSafeRange(
        int primaryLength,
        LayoutOrientation orientation,
        double dpiScale,
        TaskbarBarPosition configuredPosition,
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
        if (_isDragging || _isDragPending)
            EndTaskbarDrag(releaseCapture: false);
    }

    private void CancelTaskbarDragFromWindowMessage()
    {
        if (!_isDragging && !_isDragPending && !_isTaskManagerClickPending)
            return;

        bool shouldCommit = _hasDragPreviewPlacement;
        var committedPosition = _dragPreviewPosition;
        var committedPadding = _dragPreviewManualPadding;
        _isDragging = false;
        _isDragPending = false;
        _isTaskManagerClickPending = false;
        _hasDragPreviewPlacement = false;
        _hasPendingDragCursor = false;
        _lastDragLayoutTicks = 0;

        if (MediaControl.IsMouseCaptured || MediaControl.IsMouseCaptureWithin)
            Mouse.Capture(null);

        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing || _isEnvironmentSuspended)
                return;

            if (shouldCommit)
            {
                if (SettingsManager.Current.Position != committedPosition)
                    SettingsManager.Current.Position = committedPosition;
                if (SettingsManager.Current.TaskbarBarManualPadding != committedPadding)
                    SettingsManager.Current.TaskbarBarManualPadding = committedPadding;
            }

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
        if (_isDragging && commitPreview && _hasPendingDragCursor && _pendingDragCursorPrimary != _lastAppliedDragCursorPrimary)
        {
            ApplyDragCursorPrimary(_pendingDragCursorPrimary, Stopwatch.GetTimestamp());
        }

        bool shouldCommit = commitPreview && _hasDragPreviewPlacement;
        var committedPosition = _dragPreviewPosition;
        var committedPadding = _dragPreviewManualPadding;
        _isDragging = false;
        _isDragPending = false;
        _isTaskManagerClickPending = false;
        _hasDragPreviewPlacement = false;
        _hasPendingDragCursor = false;
        _lastDragLayoutTicks = 0;

        if (releaseCapture && (MediaControl.IsMouseCaptured || MediaControl.IsMouseCaptureWithin))
            Mouse.Capture(null);

        if (shouldCommit)
        {
            if (SettingsManager.Current.Position != committedPosition)
                SettingsManager.Current.Position = committedPosition;
            if (SettingsManager.Current.TaskbarBarManualPadding != committedPadding)
                SettingsManager.Current.TaskbarBarManualPadding = committedPadding;
        }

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
        // Keyboard context-menu requests have no cursor location.
        if (e.CursorLeft != -1 && _rightWheelPress != 0 && _rightWheelPress == _mouseInputMonitor.LastRightButtonPressId)
        {
            _rightWheelPress = 0;
            e.Handled = true;
            PlayerMenu.IsOpen = false;
            return;
        }

        // 将进程/音频会话诊断延后到 ContextMenuOpening 返回之后，避免右键菜单阻塞 Explorer 关联 UI 线程。
        // Defer process/audio-session diagnostic refresh until after ContextMenuOpening returns so right-clicking never stalls the Explorer-coupled UI thread.
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosing && !_isEnvironmentSuspended)
                SessionsMenuRefreshing?.Invoke(this, EventArgs.Empty);
        }, DispatcherPriority.Background);
        RebuildQuickOpenMenuItems();
        CapsuleStageMenuItem.IsChecked = SettingsManager.Current.TaskbarExperience.CapsuleMotionMode == CapsuleMotionMode.KineticStage;
        CapsuleAlbumBgMenuItem.IsChecked = SettingsManager.Current.TaskbarExperience.CapsuleBackgroundMode == CapsuleBackgroundMode.AlbumColor;
        if (DesktopCardMenuItem is not null)
            DesktopCardMenuItem.IsChecked = SettingsManager.Current.DesktopCard.IsOpen;
    }

    private void DesktopCardMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var current = SettingsManager.Current.DesktopCard;
        SettingsManager.SetDesktopCardSettings(current with { IsOpen = !current.IsOpen });
    }

    private void CapsuleStageMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var current = SettingsManager.Current.TaskbarExperience;
        var next = current.CapsuleMotionMode == CapsuleMotionMode.KineticStage
            ? CapsuleMotionMode.Quiet
            : CapsuleMotionMode.KineticStage;
        SettingsManager.SetTaskbarExperienceSettings((current with { CapsuleMotionMode = next }).Normalize());
    }

    private void CapsuleAlbumBgMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var current = SettingsManager.Current.TaskbarExperience;
        var next = current.CapsuleBackgroundMode == CapsuleBackgroundMode.AlbumColor
            ? CapsuleBackgroundMode.Transparent
            : CapsuleBackgroundMode.AlbumColor;
        SettingsManager.SetTaskbarExperienceSettings((current with { CapsuleBackgroundMode = next }).Normalize());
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
            var item = new Wpf.Ui.Controls.MenuItem { Header = captured.DisplayName };
            item.Click += (_, _) => MediaControl_QuickLaunchRequested(captured);
            QuickOpenMenuItem.Items.Add(item);
        }

        QuickOpenMenuItem.Visibility = QuickOpenMenuItem.Items.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;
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
        if (_isClosing)
            return;

        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
            {
                SetFullscreenGameFocused(false);
                return;
            }

            NativeMethods.GetWindowThreadProcessId(hwnd, out var processId);
            var isOwnProcess = processId == Environment.ProcessId;
            var classNameBuilder = new System.Text.StringBuilder(256);
            _ = NativeMethods.GetClassName(hwnd, classNameBuilder, classNameBuilder.Capacity);
            var className = classNameBuilder.ToString();
            var style = NativeMethods.GetWindowLong(hwnd, -16);            // GWL_STYLE
            var exStyle = NativeMethods.GetWindowLong(hwnd, -20);          // GWL_EXSTYLE
            var hasCaption = (style & 0x00C0_0000) == 0x00C0_0000;           // WS_CAPTION
            var isToolWindow = (exStyle & 0x0000_0080) != 0;                // WS_EX_TOOLWINDOW

            var suspended = false;
            if (NativeMethods.GetWindowRect(hwnd, out var windowRect))
            {
                var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                var monitorInfo = new NativeMethods.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFOEX>() };
                if (monitor != IntPtr.Zero && NativeMethods.GetMonitorInfo(monitor, ref monitorInfo))
                {
                    var windowWidth = (double)Math.Max(0, Math.Min(windowRect.Right, monitorInfo.rcMonitor.Right) -
                        Math.Max(windowRect.Left, monitorInfo.rcMonitor.Left));
                    var windowHeight = (double)Math.Max(0, Math.Min(windowRect.Bottom, monitorInfo.rcMonitor.Bottom) -
                        Math.Max(windowRect.Top, monitorInfo.rcMonitor.Top));
                    var monitorWidth = (double)Math.Max(1, monitorInfo.rcMonitor.Right - monitorInfo.rcMonitor.Left);
                    var monitorHeight = (double)Math.Max(1, monitorInfo.rcMonitor.Bottom - monitorInfo.rcMonitor.Top);
                    var coverage = windowWidth * windowHeight / (monitorWidth * monitorHeight);
                    suspended = FullscreenSuspensionPolicy.ShouldSuspendAnimations(
                        isOwnProcess,
                        isToolWindow,
                        hasCaption,
                        className,
                        coverage,
                        IsExclusiveFullscreenReported());
                }
            }

            SetFullscreenGameFocused(suspended);
        }
        catch
        {
            // 探测失败保持现状：挂起态多留 2 秒无害，恢复态少探测一拍也无害。
            // A failed probe keeps the previous state: a 2-second-stale suspension is harmless, so is a
            // skipped detection beat.
        }
    }

    /// <summary>shell 是否宣告 D3D 独占全屏（QUNS_RUNNING_D3D_FULL_SCREEN）。/ Whether the shell reports D3D exclusive fullscreen (QUNS_RUNNING_D3D_FULL_SCREEN).</summary>
    private static bool IsExclusiveFullscreenReported()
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
    private void SetFullscreenGameFocused(bool focused)
    {
        if (_fullscreenGameFocused == focused)
            return;

        _fullscreenGameFocused = focused;
        MediaControl.SetFullscreenGameSuspension(focused);
        UpdateAudioSampling();
        if (focused && (_readingExpanded || _readingOpensAt.HasValue || _capsuleResize.IsAnimating || _capsuleResize.HasPending))
            MediaControl.RefreshDesiredSize();
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        _windowSource?.RemoveHook(WindowProc);
        _windowSource = null;
        _memoryPruneCoordinator.LevelChanged -= MemoryPruneCoordinator_LevelChanged;
        _timer.Stop();
        _fullscreenProbeTimer.Stop();
        DisposeCapsuleMotion();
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
        MediaControl.RequestPlaybackAsync = null;
        MediaControl.SkipPreviousRequested -= MediaControl_SkipPreviousRequested;
        MediaControl.SkipNextRequested -= MediaControl_SkipNextRequested;
        MediaControl.ActivateSourceRequested -= MediaControl_ActivateSourceRequested;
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
        if (_compactFlyout is { } compactFlyout)
        {
            _compactFlyout = null;
            compactFlyout.IsVisibleChanged -= CompactFlyout_IsVisibleChanged;
            compactFlyout.IsVisibleChanged -= CapsuleInteractionPropertyChanged;
            compactFlyout.Dispose();
        }
        base.OnClosed(e);
    }

    private FrameworkElement GetActiveControl() => MediaControl;

    private void SetSafePlacement(bool hasPlacement)
    {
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

    private const uint WmNull = 0x0000;
    private const uint SmtoBlock = 0x0001;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint ExplorerResponsiveTimeoutMs = 120;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        IntPtr lParam,
        uint flags,
        uint timeout,
        out UIntPtr result);

    private static bool IsParentWindowResponsive(IntPtr handle) =>
        handle != IntPtr.Zero &&
        IsWindow(handle) &&
        SendMessageTimeout(
            handle,
            WmNull,
            UIntPtr.Zero,
            IntPtr.Zero,
            SmtoAbortIfHung | SmtoBlock,
            ExplorerResponsiveTimeoutMs,
            out _) != IntPtr.Zero;

    private readonly record struct TaskbarSafeRangeSnapshot(
        IntPtr TaskbarHandle,
        int PrimaryLength,
        LayoutOrientation Orientation,
        double DpiScale,
        TaskbarBarPosition ConfiguredPosition,
        TaskbarBarPosition ResolvedPosition,
        TaskbarPrimaryRange Range);
}
