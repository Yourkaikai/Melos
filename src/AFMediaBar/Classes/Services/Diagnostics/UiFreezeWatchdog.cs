using System.Diagnostics;
using System.Windows.Threading;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// UI 线程卡顿看门狗的分级判定纯策略（无定时器与 UI 依赖，便于单测）。
/// Pure escalation and sleep-gap policy for <see cref="UiFreezeWatchdog"/>.
/// </summary>
public static class UiFreezeWatchdogPolicy
{
    /// <summary>心跳探测周期（毫秒）。/ Heartbeat probe interval in milliseconds.</summary>
    public const int ProbeIntervalMilliseconds = 500;

    /// <summary>首次告警阈值（毫秒）：超过 2.5 秒未响应即立刻落盘。/ Stage-1 freeze threshold in milliseconds.</summary>
    public const long Stage1ThresholdMilliseconds = 2500;

    /// <summary>持续卡死二级告警阈值（毫秒）。/ Stage-2 prolonged freeze threshold in milliseconds.</summary>
    public const long Stage2ThresholdMilliseconds = 8000;

    /// <summary>重度卡死三级告警阈值（毫秒）。/ Stage-3 severe freeze threshold in milliseconds.</summary>
    public const long Stage3ThresholdMilliseconds = 25000;

    /// <summary>
    /// 若后台定时器相邻两次触发间隔远超预期（例如系统休眠/睡眠恢复），视为时钟跳变而非 UI 卡死，避免误报。
    /// Returns true when the background timer gap is far larger than expected (e.g. OS sleep/resume), avoiding false freeze reports.
    /// </summary>
    public static bool IsLikelySystemWakeGap(long tickDeltaMilliseconds, long probeIntervalMilliseconds = ProbeIntervalMilliseconds) =>
        tickDeltaMilliseconds > Math.Max(15000, probeIntervalMilliseconds * 6);

    /// <summary>
    /// 按当前 UI 未响应时长判断是否进入新的告警阶段（1 / 2 / 3），同一阶段只记录一次，不刷屏。
    /// Determines whether the stalled duration crossed into a higher diagnostic stage (1, 2, or 3) without spamming.
    /// </summary>
    public static bool ShouldEmitWarning(long stalledMilliseconds, int emittedStage, out int nextStage)
    {
        nextStage = emittedStage;
        int target = stalledMilliseconds >= Stage3ThresholdMilliseconds ? 3
            : stalledMilliseconds >= Stage2ThresholdMilliseconds ? 2
            : stalledMilliseconds >= Stage1ThresholdMilliseconds ? 1
            : 0;
        if (target > emittedStage)
        {
            nextStage = target;
            return true;
        }
        return false;
    }
}

/// <summary>
/// 轻量级后台 UI 线程卡死看门狗：每 2 秒向主 UI <see cref="Dispatcher"/> 投递一次零分配心跳；
/// 一旦 UI 线程卡顿超过 2.5 秒，立即把耗时与当前内存/句柄/线程快照同步冲刷写入 <c>app.log</c>，
/// 即使随后被任务管理器强杀也能完整保留卡死现场。
/// Lightweight background UI-thread freeze watchdog that pings the WPF dispatcher every 2 seconds and flushes
/// process diagnostics immediately to <c>app.log</c> whenever the UI thread stops responding for >= 2.5 seconds.
/// </summary>
public sealed class UiFreezeWatchdog : IDisposable
{
    // The monitored dispatcher is the only writer. No titles, device IDs or window text.
    private static volatile int _uiThread;
    private static volatile string? _operation;
    internal static string? CurrentOperation => _operation;

    // There is no synchronous call frame between Show and ContentRendered.
    // Keep the last checkpoint distinct from the currently blocking operation.
    private sealed record PanelCheckpoint(string Phase, long Tick);
    private static volatile PanelCheckpoint? _panelCheckpoint;

    internal static void MarkPanel(string phase) =>
        _panelCheckpoint = new(phase,Environment.TickCount64);

    internal static string RecentPanelPhase(long currentTick)
    {
        var checkpoint = _panelCheckpoint;
        if (checkpoint == null) return string.Empty;
        long age = currentTick - checkpoint.Tick;
        return age is >= 0 and <= 30_000 ? $", lastPanel={checkpoint.Phase}, ageMs={age}" : string.Empty;
    }

    internal readonly struct Operation : IDisposable
    {
        private readonly string? _previous;
        private readonly bool _tracking;

        internal Operation(string name)
        {
            _tracking = Environment.CurrentManagedThreadId == _uiThread;
            if (!_tracking) return;
            _previous = _operation;
            _operation = name;
        }

        public void Dispose()
        {
            if (_tracking) _operation = _previous;
        }
    }

    private readonly AppLogService _log;
    private readonly ProcessMemoryTrimmer _trimmer;
    private readonly object _gate = new();
    private bool _suspended;

    private Dispatcher? _dispatcher;
    private Timer? _timer;
    private long _pendingSinceTicks;
    private long _lastTimerTicks;
    private int _emittedStage;
    private volatile bool _disposed;

    public UiFreezeWatchdog(AppLogService log, ProcessMemoryTrimmer trimmer)
    {
        _log = log;
        _trimmer = trimmer;

    }

    /// <summary>在 UI 线程就绪后启动后台看门狗。/ Starts the background watchdog targeting the given UI dispatcher.</summary>
    /// <param name="dispatcher">主 UI 线程的调度器。/ Main UI thread dispatcher.</param>
    public void Start(Dispatcher dispatcher)
    {
        lock (_gate)
        {
            if (_disposed || _timer is not null)
                return;

            _dispatcher = dispatcher;
            _uiThread = dispatcher.Thread.ManagedThreadId;
            _lastTimerTicks = Stopwatch.GetTimestamp();
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerChanged;
            _timer = new Timer(OnProbeTick, null,
                UiFreezeWatchdogPolicy.ProbeIntervalMilliseconds,
                UiFreezeWatchdogPolicy.ProbeIntervalMilliseconds);
        }
    }

    private void OnProbeTick(object? state)
    {
        if (_disposed) return;

        Dispatcher? dispatcher;
        long now = Stopwatch.GetTimestamp();
        int warnStage = 0;
        long stalledMs = 0;
        bool shouldDispatchProbe = false;

        lock (_gate)
        {
            if (_disposed || _suspended || _dispatcher is null)
                return;

            dispatcher = _dispatcher;
            long deltaMs = (long)Stopwatch.GetElapsedTime(_lastTimerTicks, now).TotalMilliseconds;
            _lastTimerTicks = now;

            if (UiFreezeWatchdogPolicy.IsLikelySystemWakeGap(deltaMs))
            {
                _pendingSinceTicks = 0;
                _emittedStage = 0;
                return;
            }

            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;

            if (_pendingSinceTicks == 0)
            {
                _pendingSinceTicks = now;
                shouldDispatchProbe = true;
            }
            else
            {
                stalledMs = (long)Stopwatch.GetElapsedTime(_pendingSinceTicks, now).TotalMilliseconds;
                if (UiFreezeWatchdogPolicy.ShouldEmitWarning(stalledMs, _emittedStage, out int nextStage))
                {
                    _emittedStage = nextStage;
                    warnStage = nextStage;
                }
            }
        }

        if (shouldDispatchProbe)
        {
            try
            {
                // A Normal callback can keep running while frames starve clicks.
                // Measure the same queue priority as the input we are diagnosing.
                _ = dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => OnUiThreadHeartbeat(now)));
            }
            catch (Exception)
            {
                // Dispatcher shutting down; ignore cleanly.
            }
            return;
        }

        if (warnStage > 0)
        {
            string? operation = CurrentOperation;
            string counters = _trimmer.TryCapture()?.Describe() ?? "process counters unavailable";
            _log.WarnImmediate(
                "Watchdog",
                $"UI 线程疑似无响应 / UI thread unresponsive ({stalledMs} ms, stage {warnStage}, priority=Input, tier={HardwarePerformanceTierPolicy.CurrentTier}, prune={MemoryPruneCoordinator.Current?.CurrentLevel}, operation={operation ?? "unknown"}{RecentPanelPhase(Environment.TickCount64)}): {counters}");
        }
    }

    private void OnPowerChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.StatusChange) return;
        lock (_gate)
        {
            _suspended = e.Mode == Microsoft.Win32.PowerModes.Suspend;
            _pendingSinceTicks = 0;
            _emittedStage = 0;
            _lastTimerTicks = Stopwatch.GetTimestamp();
        }
    }

    private void OnUiThreadHeartbeat(long sent)
    {
        long recoveredAfterMs = 0;
        lock (_gate)
        {
            if (_disposed || _pendingSinceTicks != sent) return;
            if (_emittedStage > 0)
            {
                recoveredAfterMs = (long)Stopwatch.GetElapsedTime(_pendingSinceTicks, Stopwatch.GetTimestamp()).TotalMilliseconds;
            }
            _pendingSinceTicks = 0;
            _emittedStage = 0;
        }

        if (recoveredAfterMs > 0)
        {
            _log.Info("Watchdog", $"UI 线程已恢复响应 / UI thread recovered after {recoveredAfterMs} ms");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Timer? timer;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            timer = _timer;
            _timer = null;
            if (_dispatcher?.Thread.ManagedThreadId == _uiThread)
                _uiThread = 0;
            _dispatcher = null;
        }
        if (timer != null) Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerChanged;
        timer?.Dispose();
    }
}
