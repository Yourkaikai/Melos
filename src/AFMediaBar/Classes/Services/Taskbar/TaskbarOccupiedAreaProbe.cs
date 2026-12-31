using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows.Automation;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models.Layout;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 使用 UI Automation 和 Shell 子窗口回退探测任务栏占用区域。
/// Probes taskbar occupancy with UI Automation and Shell child-window fallbacks.
///
/// 所有探测复用单个常驻 MTA 后台工作线程与合并信号；仅当旧线程卡在无响应的 Explorer UIA 调用超过硬超时后才分离并替换新工作线程，避免每次探测新建线程及槽位耗尽永久死锁。
/// Probes share a single persistent MTA background worker thread with request coalescing; a hung worker stuck in an unresponsive Explorer UIA call past the hard timeout is detached and replaced cleanly so probing neither churns threads nor permanently deadlocks.
/// </summary>
public sealed class TaskbarOccupiedAreaProbe : ITaskbarOccupiedAreaProbe
{
    private const int MinimumElementPrimaryPixels = 8;
    private const double MaximumElementPrimaryDip = 340;
    private const int DwmwaCloaked = 14;
    private const long ProcessNameCacheTtlMilliseconds = 30_000;
    private const int MaxProcessNameCacheEntries = 128;
    internal const double OccupiedGapDip = 6.0;
    internal const int MaxConcurrentProbeThreads = 4;
    internal const int WorkerHardTimeoutMilliseconds = 4000;

    private static readonly object WorkerGate = new();
    private static ProbeWorker? _currentWorker;
    private static int _abandonedStuckWorkers;
    private static int _frozenExplorerPid;

    private static readonly object ProcessNameCacheGate = new();
    private static readonly Dictionary<int, (string? Name, long ExpiresTick)> ProcessNameCache = [];

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int valueSize);

    /// <summary>
    /// 按任务栏 DPI 解析图标/组件避让安全间距（6 DIP，兼顾紧凑左留白与不碰撞系统图标）。
    /// Resolves the DPI-scaled safety gap around occupied taskbar controls (6 DIP: crisp yet collision-safe).
    /// </summary>
    internal static int ResolveOccupiedGapPixels(double dpiScale) =>
        Math.Max(6, (int)Math.Ceiling(OccupiedGapDip * Math.Max(1.0, double.IsFinite(dpiScale) ? dpiScale : 1.0)));

    /// <summary>
    /// 决定是否叠加旧版 Win32 <c>Start</c> 子窗口回退：Windows 11 XAML 任务栏在居中模式下会在最左端保留不可见/被覆盖的兼容 <c>Start</c> 代理窗口，
    /// 当 UIA 已经成功探测到 XAML 任务栏控件时跳过该代理，避免在左侧白白吃掉 60–100 px 空间。
    /// Decides whether to include the legacy Win32 <c>Start</c> child fallback: Windows 11 XAML taskbars keep a compatibility proxy at the far-left edge
    /// even when Start is centered, so skip it whenever UIA already reported live XAML controls.
    /// </summary>
    internal static bool ShouldIncludeLegacyStartFallback(bool hasXamlTaskbarHost, int automationHitCount) =>
        !hasXamlTaskbarHost || automationHitCount <= 0;

    /// <summary>
    /// 每个任务栏上一次写进日志的外部窗口描述：探测会重复运行，内容不变时不重复写。
    /// 多显示器会并发探测不同任务栏，因此签名按 HWND 隔离并在锁内更新。
    /// Last overlay description written to the log for each taskbar; repeated probes do not log unchanged content.
    /// Different taskbars are probed concurrently on multi-monitor systems, so signatures are isolated by HWND and updated under a lock.
    /// </summary>
    private static readonly object OverlaySignatureGate = new();
    private static readonly Dictionary<IntPtr, string> LastOverlaySignatures = [];
    private static long _nextFailureLog;

    internal static void LogFailure(string reason)
    {
        long now = Environment.TickCount64;
        long next = Volatile.Read(ref _nextFailureLog);
        if (now >= next && Interlocked.CompareExchange(ref _nextFailureLog, now + 30000, next) == next)
            AppLogService.Current?.Warn("Taskbar", $"Occupancy: {reason}");
    }

    /// <summary>
    /// 原子申请一个后台 UIA 探测线程名额；若已有足够多并发探测挂起在慢响应的 Explorer 上，立即拒绝以避免线程与句柄无限堆积。
    /// Atomically acquires a concurrent UIA probe thread slot; rejects immediately when Explorer stalls saturate the cap to prevent unbounded thread/handle leaks.
    /// </summary>
    internal static bool TryAcquireProbeSlot(ref int activeCount, int maxConcurrent = MaxConcurrentProbeThreads)
    {
        while (true)
        {
            int current = Volatile.Read(ref activeCount);
            if (current >= maxConcurrent)
                return false;
            if (Interlocked.CompareExchange(ref activeCount, current + 1, current) == current)
                return true;
        }
    }

    /// <summary>释放一个后台 UIA 探测线程名额（不低于 0）。/ Releases a concurrent UIA probe thread slot without underflowing below zero.</summary>
    internal static void ReleaseProbeSlot(ref int activeCount)
    {
        while (true)
        {
            int current = Volatile.Read(ref activeCount);
            if (current <= 0)
                return;
            if (Interlocked.CompareExchange(ref activeCount, current - 1, current) == current)
                return;
        }
    }

    /// <summary>
    /// 判断被拒的覆盖窗口是否应写入现场诊断日志：仅真正落在任务栏带上的窄非 Shell 浮层值得记录，普通桌面高/宽窗口（TooTall/TooWide）一律排除。
    /// Determines whether a rejected candidate belongs in diagnostic overlay logs: only taskbar-sized non-Shell overlays qualify; normal TooTall/TooWide desktop windows are excluded.
    /// </summary>
    internal static bool ShouldLogRejectedOverlay(TaskbarOverlayRejection rejection) =>
        rejection == TaskbarOverlayRejection.NotShellOwned;

    /// <inheritdoc />
    public void Start(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        double dpiScale,
        int edgePaddingPixels,
        Action<IReadOnlyList<TaskbarPrimaryRange>> succeeded,
        Action failed) =>
        Start(taskbarHandle, taskbarRect, orientation, dpiScale, edgePaddingPixels, succeeded, failed, failed);

    /// <inheritdoc />
    public void Start(IntPtr taskbarHandle, RECT taskbarRect, LayoutOrientation orientation,
        double dpiScale, int edgePaddingPixels, Action<IReadOnlyList<TaskbarPrimaryRange>> succeeded,
        Action failed, Action suspended)
    {
        ArgumentNullException.ThrowIfNull(succeeded);
        ArgumentNullException.ThrowIfNull(failed);
        ArgumentNullException.ThrowIfNull(suspended);

        var workItem = new ProbeWorkItem(
            taskbarHandle,
            taskbarRect,
            orientation,
            dpiScale,
            edgePaddingPixels,
            succeeded,
            failed,
            suspended);

        List<Action>? callbacksToFail = null;
        Action? supersededFailure = null;
        var started = false;

        try
        {
            lock (WorkerGate)
            {
                var nowTick = Environment.TickCount64;
                if (_currentWorker is not null &&
                    _currentWorker.IsStuck(nowTick, WorkerHardTimeoutMilliseconds, out var stuckPid))
                {
                    callbacksToFail = _currentWorker.AbandonAndDrainPending();
                    Interlocked.Increment(ref _abandonedStuckWorkers);
                    if (stuckPid > 0)
                    {
                        _frozenExplorerPid = stuckPid;
                    }

                    _currentWorker = null;
                }

                if (_currentWorker is null)
                {
                    _ = GetWindowThreadProcessId(taskbarHandle, out var currentExplorerPid);
                    if (Volatile.Read(ref _abandonedStuckWorkers) >= MaxConcurrentProbeThreads &&
                        _frozenExplorerPid > 0 &&
                        currentExplorerPid == _frozenExplorerPid)
                    {
                        started = false;
                    }
                    else
                    {
                        var replacement = new ProbeWorker();
                        replacement.Start();
                        _currentWorker = replacement;
                    }
                }

                if (_currentWorker is not null)
                {
                    started = _currentWorker.TryEnqueue(workItem, out supersededFailure);
                }
            }
        }
        catch (Exception ex)
        {
            LogFailure($"enqueue {ex.GetType().Name}");
            started = false;
        }

        if (callbacksToFail is not null)
        {
            foreach (var callback in callbacksToFail)
            {
                InvokeSafe(callback);
            }
        }

        if (supersededFailure is not null)
        {
            InvokeSafe(supersededFailure);
        }

        if (!started)
        {
            InvokeSafe(failed);
        }
    }

    private static void InvokeSafe(Action callback)
    {
        try
        {
            callback();
        }
        catch
        {
        }
    }

    private static void OnAbandonedWorkerUnwound()
    {
        ReleaseProbeSlot(ref _abandonedStuckWorkers);
        if (Volatile.Read(ref _abandonedStuckWorkers) == 0)
        {
            lock (WorkerGate)
            {
                if (Volatile.Read(ref _abandonedStuckWorkers) == 0)
                {
                    _frozenExplorerPid = 0;
                }
            }
        }
    }

    private static void OnWorkerProbeCompleted(int explorerPid)
    {
        if (explorerPid > 0 && Volatile.Read(ref _frozenExplorerPid) == explorerPid)
        {
            lock (WorkerGate)
            {
                if (_frozenExplorerPid == explorerPid)
                {
                    _frozenExplorerPid = 0;
                }
            }
        }
    }

    private readonly record struct ProbeWorkItem(
        IntPtr TaskbarHandle,
        RECT TaskbarRect,
        LayoutOrientation Orientation,
        double DpiScale,
        int EdgePaddingPixels,
        Action<IReadOnlyList<TaskbarPrimaryRange>> Succeeded,
        Action Failed,
        Action Suspended);

    private sealed class ProbeWorker
    {
        private readonly object _queueGate = new();
        private readonly AutoResetEvent _signal = new(false);
        private readonly Dictionary<IntPtr, ProbeWorkItem> _pendingByTaskbar = [];
        private readonly Queue<IntPtr> _order = new();
        private readonly Thread _thread;
        private long _activeStartedTick;
        private int _activeExplorerPid;
        private volatile bool _abandoned;

        public ProbeWorker()
        {
            _thread = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "AFMediaBar.TaskbarUiaProbe"
            };
            _thread.SetApartmentState(ApartmentState.MTA);
        }

        public void Start() => _thread.Start();

        public bool IsStuck(long nowTick, int timeoutMilliseconds, out int stuckPid)
        {
            var started = Volatile.Read(ref _activeStartedTick);
            stuckPid = Volatile.Read(ref _activeExplorerPid);
            return started != 0 && nowTick - started > timeoutMilliseconds;
        }

        public bool TryEnqueue(ProbeWorkItem item, out Action? supersededFailed)
        {
            supersededFailed = null;
            lock (_queueGate)
            {
                if (_abandoned)
                    return false;

                if (_pendingByTaskbar.TryGetValue(item.TaskbarHandle, out var previous))
                {
                    supersededFailed = previous.Failed;
                    _pendingByTaskbar[item.TaskbarHandle] = item;
                }
                else
                {
                    _pendingByTaskbar[item.TaskbarHandle] = item;
                    _order.Enqueue(item.TaskbarHandle);
                }
            }

            try
            {
                _signal.Set();
            }
            catch (ObjectDisposedException)
            {
                return false;
            }

            return true;
        }

        public List<Action> AbandonAndDrainPending()
        {
            var stranded = new List<Action>();
            lock (_queueGate)
            {
                _abandoned = true;
                while (_order.Count > 0)
                {
                    var key = _order.Dequeue();
                    if (_pendingByTaskbar.Remove(key, out var item))
                    {
                        stranded.Add(item.Failed);
                    }
                }

                foreach (var remaining in _pendingByTaskbar.Values)
                {
                    stranded.Add(remaining.Failed);
                }

                _pendingByTaskbar.Clear();
            }

            try
            {
                _signal.Set();
            }
            catch (ObjectDisposedException)
            {
            }

            return stranded;
        }

        private bool TryDequeue(out ProbeWorkItem item)
        {
            lock (_queueGate)
            {
                while (_order.Count > 0 && !_abandoned)
                {
                    var key = _order.Dequeue();
                    if (_pendingByTaskbar.Remove(key, out item))
                    {
                        return true;
                    }
                }
            }

            item = default;
            return false;
        }

        private void RunLoop()
        {
            var countedAsAbandoned = false;
            try
            {
                while (!_abandoned)
                {
                    if (!TryDequeue(out var item))
                    {
                        try
                        {
                            _signal.WaitOne(5000);
                        }
                        catch (ObjectDisposedException)
                        {
                            break;
                        }

                        continue;
                    }

                    if (_abandoned)
                    {
                        InvokeSafe(item.Failed);
                        countedAsAbandoned = true;
                        break;
                    }

                    _ = GetWindowThreadProcessId(item.TaskbarHandle, out var explorerPid);
                    Volatile.Write(ref _activeExplorerPid, explorerPid);
                    Volatile.Write(ref _activeStartedTick, Environment.TickCount64);
                    try
                    {
                        Probe(
                            item.TaskbarHandle,
                            item.TaskbarRect,
                            item.Orientation,
                            item.DpiScale,
                            item.EdgePaddingPixels,
                            ranges =>
                            {
                                if (_abandoned)
                                    InvokeSafe(item.Failed);
                                else
                                    item.Succeeded(ranges);
                            },
                            () => InvokeSafe(item.Failed),
                            () => InvokeSafe(item.Suspended));
                    }
                    finally
                    {
                        Volatile.Write(ref _activeStartedTick, 0);
                    }

                    if (_abandoned)
                    {
                        countedAsAbandoned = true;
                        break;
                    }

                    OnWorkerProbeCompleted(explorerPid);
                }

                if (_abandoned)
                {
                    countedAsAbandoned = true;
                }
            }
            finally
            {
                if (countedAsAbandoned)
                {
                    OnAbandonedWorkerUnwound();
                }

                try
                {
                    _signal.Dispose();
                }
                catch
                {
                }
            }
        }
    }

    private static void Probe(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        double dpiScale,
        int edgePaddingPixels,
        Action<IReadOnlyList<TaskbarPrimaryRange>> succeeded,
        Action failed,
        Action suspended)
    {
        IReadOnlyList<TaskbarPrimaryRange> ranges;
        try
        {
            if (!TryProbeSafePrimaryRanges(
                    taskbarHandle,
                    taskbarRect,
                    orientation,
                    dpiScale,
                    edgePaddingPixels,
                    out ranges, out bool shellElevated))
            {
                if (shellElevated)
                {
                    suspended();
                    return;
                }
                // UIA 未发现任何控件（经典/第三方任务栏未暴露树或 Explorer 正在切换）：
                // 绝不把中间区域误判为“全空”去覆盖应用图标；交由上层保留上次安全位置或安全收起到托盘。
                // UIA returned zero controls (incomplete probe or classic/third-party taskbar not exposing its tree):
                // never treat the entire middle band as empty and cover user app icons; let the host keep its last confirmed slot or collapse safely to tray.
                failed();
                return;
            }
        }
        catch (Exception ex)
        {
            LogFailure($"read {ex.GetType().Name}");
            // Explorer 可能正在重启或替换 UI Automation 树；外层服务不会发布本次结果。
            // Explorer may be restarting or replacing its UI Automation tree; the outer service will not publish this result.
            failed();
            return;
        }

        succeeded(ranges);
    }

    private static bool TryProbeSafePrimaryRanges(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        double dpiScale,
        int edgePaddingPixels,
        out IReadOnlyList<TaskbarPrimaryRange> safeRanges,
        out bool shellElevated)
    {
        safeRanges = [];
        shellElevated = false;
        var primaryLength = orientation == LayoutOrientation.Horizontal
            ? taskbarRect.Right - taskbarRect.Left
            : taskbarRect.Bottom - taskbarRect.Top;
        if (primaryLength <= 0)
            return true;

        var automationOccupied = new List<TaskbarPrimaryRange>();
        if (!TryCollectAutomationRanges(taskbarHandle, taskbarRect, orientation, primaryLength, dpiScale, automationOccupied))
        {
            shellElevated = TaskbarDockService.IsTrayElevatedBand(taskbarHandle);
            if (!shellElevated) LogFailure("controls unavailable");
            return false;
        }
        if (automationOccupied.Count == 0)
        {
            shellElevated = TaskbarDockService.IsTrayElevatedBand(taskbarHandle);
            if (!shellElevated) LogFailure("no controls");
            return false;
        }

        var shellOccupied = new List<TaskbarPrimaryRange>();
        // Native Shell controls remain useful when XAML or classic taskbars omit individual buttons.
        // Do NOT add whole-band task containers (MSTaskSwWClass / MSTaskListWClass): on Win10, ExplorerPatcher, and StartAllBack
        // they span the entire empty region between Start and the system tray and would collapse free space to zero.
        // On Win11 XAML taskbars where UIA already enumerated real controls, skip the legacy far-left Start Win32 proxy so centered taskbars
        // with Widgets disabled do not lose 60–100 px of phantom dead space on the left edge.
        AddShellFallbackRanges(taskbarHandle, taskbarRect, orientation, shellOccupied, automationOccupied.Count);

        // 别的进程叠在任务栏上的窗口（Windows 10 的搜索框与任务视图）既枚举不到也躲不开，只能按"盖在任务栏上"识别。
        // Windows over the taskbar from other processes (the Windows 10 search box and Task View) are neither descendants nor
        // avoidable any other way, so they are identified by covering the taskbar.
        if (!TryAddOverlayRanges(taskbarHandle, taskbarRect, orientation, primaryLength, shellOccupied))
            return false;

        // Intersect the physical free space first. A fixed visual margin here
        // would throw away the only pixels that can keep the record visible.
        return TryCalculateSafeRanges(primaryLength, automationOccupied, shellOccupied, edgePaddingPixels,
            ProbeGap(orientation, dpiScale), out safeRanges);
    }

    internal static int ProbeGap(LayoutOrientation orientation, double dpiScale) =>
        orientation == LayoutOrientation.Horizontal
            ? TaskbarFreeRangeCalculator.HardGapPixels : ResolveOccupiedGapPixels(dpiScale);

    /// <summary>
    /// 校验 UIA 探测完整性并计算安全空闲区间；若 UIA 没有任何命中（0 控件），拒绝发布“全空”结果，防止覆盖任务栏应用图标。
    /// Validates UIA probe completeness and computes safe free ranges; refuses to publish a false "all-empty" result when UIA yields zero controls so app icons are never covered.
    /// </summary>
    internal static bool TryCalculateSafeRanges(
        int primaryLength,
        IReadOnlyList<TaskbarPrimaryRange> automationOccupied,
        IReadOnlyList<TaskbarPrimaryRange> shellAndOverlayOccupied,
        int edgePaddingPixels,
        int gapPixels,
        out IReadOnlyList<TaskbarPrimaryRange> safeRanges)
    {
        safeRanges = [];
        if (primaryLength <= 0)
            return true;

        if (automationOccupied.Count == 0)
            return false;

        var combined = new List<TaskbarPrimaryRange>(automationOccupied.Count + shellAndOverlayOccupied.Count);
        combined.AddRange(automationOccupied);
        combined.AddRange(shellAndOverlayOccupied);
        safeRanges = TaskbarFreeRangeCalculator.Calculate(primaryLength, combined, Math.Max(0, edgePaddingPixels), gapPixels);
        return true;
    }

    /// <summary>
    /// 把"盖在任务栏上、又不属于任务栏"的顶层窗口计入占用区间，两条采集方式取并集：
    ///
    /// ① **Z 序扫描**（`EnumWindows`，只看到任务栏**之上**的窗口）：与谁盖在谁上面无关，因此媒体栏自己压在搜索框上时也能发现它——
    /// 这正是 Windows 10 上"启动后卡在搜索框里、播放时又被放到正确位置"的成因：窄媒体栏落在搜索框那一段，采样时命中的是媒体栏
    /// 自己（属于任务栏），搜索框因此永远发现不了。
    /// ② **命中测试**（`WindowFromPoint`）：返回的正是**会抢走鼠标输入的那个窗口**，用来补上矩形不规则的覆盖窗口。
    ///
    /// 两条都按类名、进程与几何条件过滤，并把**被拒的候选**也写进同一行日志——现场机器（Release 构建）拿不到调试输出，
    /// 这一行是"媒体栏为什么放在这里/为什么没发现搜索框"的唯一证据。
    /// Counts top-level windows lying over the taskbar that do not belong to it, taking the union of two collections:
    ///
    /// 1. **Z-order scan** (`EnumWindows`, only windows **above** the taskbar): independent of who covers whom, so it still finds the
    ///    search box while the media bar sits on top of it — which is exactly the Windows 10 loop of "stuck in the search box at
    ///    startup, placed correctly while playing": a narrow bar lands on the search box, and hit testing then returns the bar itself
    ///    (part of the taskbar), so the search box can never be discovered.
    /// 2. **Hit test** (`WindowFromPoint`): returns the very window that would take the mouse input, covering overlays with irregular
    ///    rectangles.
    ///
    /// Both apply the class, process, and geometry filters, and **rejected candidates are logged in the same line**: a reporting
    /// machine runs a Release build with no debug output, and that line is the only evidence for why the bar ended up where it did.
    /// </summary>
    private static bool TryAddOverlayRanges(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        int primaryLength,
        List<TaskbarPrimaryRange> occupied)
    {
        var ownProcessId = Environment.ProcessId;
        var seen = new HashSet<IntPtr>();
        var accepted = new List<(IntPtr Handle, int ProcessId, RECT WindowRect, TaskbarPrimaryRange Range)>();
        var rejected = new List<(IntPtr Handle, int ProcessId, RECT WindowRect, TaskbarOverlayRejection Reason)>();

        void Consider(IntPtr candidate, bool hit)
        {
            if (candidate == IntPtr.Zero || candidate == taskbarHandle || IsDescendantOf(candidate, taskbarHandle))
                return;

            // 排除本进程窗口，独立停靠的胶囊不能占掉自己的位置。
            // Exclude our windows so the independent capsule never counts itself as an obstacle.
            _ = GetWindowThreadProcessId(candidate, out var processId);
            if (processId == ownProcessId)
                return;

            if (!IsWindowVisible(candidate) || IsWindowCloaked(candidate))
                return;

            if (!seen.Add(candidate))
                return;

            // 普通桌面窗口（TooTall / TooWide / 不重叠）在触碰 OpenProcess 或格式化日志前直接剔除，杜绝 Alt-Tab Z 序抖动刷屏与进程句柄开销。
            // Reject normal desktop windows (TooTall / TooWide / non-overlapping) before touching OpenProcess or formatting logs.
            if (!TryResolveOverlayBounds(candidate, hit, taskbarRect, orientation, out var windowRect, out var range))
                return;

            // Geometry alone cannot distinguish an interactive taskbar widget from a floating toolbar.
            var processName = TryGetProcessName(processId);
            bool sodaWidget = hit && string.Equals(processName, "SodaMusic", StringComparison.OrdinalIgnoreCase) &&
                TaskbarOverlayOwnerPolicy.IsSodaTaskbarWidget(processName, ReadWindowClass(candidate), windowRect, taskbarRect, hit);
            if (!sodaWidget && !TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner(processName, windowRect, taskbarRect))
            {
                if (ShouldLogRejectedOverlay(TaskbarOverlayRejection.NotShellOwned))
                {
                    rejected.Add((candidate, processId, windowRect, TaskbarOverlayRejection.NotShellOwned));
                }

                return;
            }

            accepted.Add((candidate, processId, windowRect, range));
            occupied.Add(range);
        }

        // Check actual pointer ownership before the Z-order walk de-duplicates the same HWND.
        CollectHitTestWindows(taskbarHandle, taskbarRect, orientation, primaryLength, ownProcessId,
            candidate => Consider(candidate, hit: true));
        if (!TryCollectWindowsAboveTaskbar(taskbarHandle, candidate => Consider(candidate, hit: false)))
            return false;

        if (accepted.Count == 0 && rejected.Count == 0)
        {
            lock (OverlaySignatureGate)
            {
                LastOverlaySignatures.Remove(taskbarHandle);
            }

            return true;
        }

        // 按 HWND 稳定排序而非按 Z 序拼接，避免焦点切换时相同窗口集合反复触发日志落盘。
        // Order deterministically by HWND instead of Z-order so focus switches do not re-log identical window sets.
        var description = string.Join(
            "; ",
            accepted
                .OrderBy(static candidate => candidate.Handle.ToInt64())
                .Select(candidate => $"{DescribeWindow(candidate.Handle, candidate.ProcessId, candidate.WindowRect)} range={candidate.Range.Start}..{candidate.Range.End}")
                .Concat(rejected
                    .OrderBy(static candidate => candidate.Handle.ToInt64())
                    .Select(candidate => $"{DescribeWindow(candidate.Handle, candidate.ProcessId, candidate.WindowRect)} 被拒/{candidate.Reason}")));

        lock (OverlaySignatureGate)
        {
            if (LastOverlaySignatures.TryGetValue(taskbarHandle, out var previous) &&
                string.Equals(previous, description, StringComparison.Ordinal))
            {
                return true;
            }

            if (LastOverlaySignatures.Count >= 16 && !LastOverlaySignatures.ContainsKey(taskbarHandle))
            {
                foreach (var handle in LastOverlaySignatures.Keys.Where(h => GetWindowThreadProcessId(h, out _) == 0).ToArray())
                    LastOverlaySignatures.Remove(handle);
                if (LastOverlaySignatures.Count >= 16) LastOverlaySignatures.Remove(LastOverlaySignatures.Keys.First());
            }
            LastOverlaySignatures[taskbarHandle] = description;
        }
        AppLogService.Current?.Info("Taskbar", $"任务栏上的外部窗口 / foreign windows over the taskbar: {description}");
        return true;
    }

    internal static bool TryResolveOverlayBounds(nint candidate, bool hit, RECT tray, LayoutOrientation orientation,
        out RECT windowRect, out TaskbarPrimaryRange range)
    {
        range = default;
        if (!GetWindowRect(candidate, out windowRect) ||
            !TaskbarOverlayRangePolicy.TryResolve(windowRect, tray, orientation, out range)) return false;
        // BUG-1379: the Z-order scan sees the whole outer HWND. Its clip can
        // stop at the tray edge. Never discard a real hit or a partial overlap.
        return hit || !DisplayMonitorService.TryReadWindowClip(candidate, windowRect, out var clip, out _) ||
            (clip.Left < tray.Right && clip.Right > tray.Left && clip.Top < tray.Bottom && clip.Bottom > tray.Top);
    }

    /// <summary>
    /// 按 Z 序枚举任务栏**之上**的顶层窗口（`EnumWindows` 从最上面开始，遇到任务栏即停止）。
    /// Enumerates the top-level windows **above** the taskbar in Z-order (`EnumWindows` starts at the top and stops at the taskbar).
    /// </summary>
    private static bool TryCollectWindowsAboveTaskbar(nint tray, Action<nint> consider)
    {
        var windows = new List<nint>();
        bool reached = false;
        _ = EnumWindows((handle, _) =>
        {
            if (handle == tray) { reached = true; return false; }
            windows.Add(handle);
            return true;
        }, 0);

        if (!reached)
        {
            // The Start/Search transition can leave EnumWindows without the tray.
            // The unbounded prefix could include windows *below* it. Start over
            // from the actual tray, keeping the UIA and hit-test requirements.
            uint thread = GetWindowThreadProcessId(tray, out int process);
            if (thread == 0 || !IsWindowVisible(tray) || !GetWindowRect(tray, out var before) ||
                !TryReadStablePredecessors(tray, windows, TaskbarDockService.WindowAbove, () => TaskbarDockService.IsTrayElevatedBand(tray)) ||
                GetWindowThreadProcessId(tray, out int current) != thread || current != process ||
                !IsWindowVisible(tray) || !GetWindowRect(tray, out var after) || !before.Equals(after))
            {
                LogFailure("tray order unavailable");
                return false;
            }
            LogFailure("tray order recovered");
        }
        foreach (var window in windows) consider(window);
        return true;
    }

    // A menu can leave between the two passes. Discard the entire walk and
    // retry once only for a changed link, never for a cycle or an excessive chain.
    internal static bool TryReadStablePredecessors(nint tray, List<nint> windows, Func<nint, nint?> above,
        Func<bool> elevated) =>
        TryReadPredecessors(tray, windows, above, out var changed) ||
        (changed && !elevated() && TryReadPredecessors(tray, windows, above));

    internal static bool TryReadPredecessors(nint tray, List<nint> windows, Func<nint, nint?> above) =>
        TryReadPredecessors(tray, windows, above, out _);

    private static bool TryReadPredecessors(nint tray, List<nint> windows, Func<nint, nint?> above, out bool changed)
    {
        changed = false;
        windows.Clear();
        var seen = new HashSet<nint> { tray };
        nint current = tray;
        while (true)
        {
            if (above(current) is not { } window) return false;
            if (window == 0) break;
            if (windows.Count == 512 || !seen.Add(window)) return false;
            windows.Add(window);
            current = window;
        }

        // GetWindow is not an atomic snapshot. Reject a changed link or a
        // truncated walk, even when the first neighbor is still the same.
        nint parent = tray;
        foreach (nint expected in windows)
        {
            if (above(parent) != expected)
            {
                changed = true;
                return false;
            }
            parent = expected;
        }
        changed = above(parent) != 0;
        return !changed;
    }

    /// <summary>沿任务栏中线取样，把命中的顶层窗口交给同一个判定。/ Samples the taskbar's centre line and hands the hit top-level windows to the same decision.</summary>
    private static void CollectHitTestWindows(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        int primaryLength,
        int ownProcessId,
        Action<IntPtr> consider)
    {
        const int SampleStepPixels = 16;
        var crossCentre = orientation == LayoutOrientation.Horizontal
            ? taskbarRect.Top + (taskbarRect.Bottom - taskbarRect.Top) / 2
            : taskbarRect.Left + (taskbarRect.Right - taskbarRect.Left) / 2;
        var primaryStart = orientation == LayoutOrientation.Horizontal ? taskbarRect.Left : taskbarRect.Top;

        for (var offset = 0; offset < primaryLength; offset += SampleStepPixels)
        {
            var primary = primaryStart + offset;
            var point = orientation == LayoutOrientation.Horizontal
                ? new POINT { X = primary, Y = crossCentre }
                : new POINT { X = crossCentre, Y = primary };
            var hit = WindowFromPoint(point);
            if (hit == IntPtr.Zero)
                continue;

            var root = GetAncestor(hit, GA_ROOT);
            if (root == IntPtr.Zero)
                root = hit;

            // 命中媒体栏自己时 MUST NOT 当作"没有外部窗口"：媒体栏压在搜索框上时，正是它挡住了搜索框。
            // A hit on the bar itself MUST NOT be read as "nothing is over the taskbar": while the bar covers the search box, the bar
            // is exactly what hides it.
            _ = GetWindowThreadProcessId(root, out var processId);
            if (root == taskbarHandle || processId == ownProcessId || IsDescendantOf(root, taskbarHandle))
                continue;

            consider(root);
        }
    }

    private static string ReadWindowClass(IntPtr handle)
    {
        var className = new System.Text.StringBuilder(128);
        _ = GetClassName(handle, className, className.Capacity);
        return className.ToString();
    }

    private static string DescribeWindow(IntPtr handle, int processId, RECT rect)
    {
        var className = ReadWindowClass(handle);
        var processName = TryGetProcessName(processId) ?? "?";
        return $"{className} process={processName} pid={processId} rect=({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom})";
    }

    private static string? TryGetProcessName(int processId)
    {
        if (processId <= 0)
            return null;

        var nowTick = Environment.TickCount64;
        lock (ProcessNameCacheGate)
        {
            if (ProcessNameCache.TryGetValue(processId, out var cached) && nowTick < cached.ExpiresTick)
            {
                return cached.Name;
            }
        }

        var resolved = ReadProcessName(processId);

        lock (ProcessNameCacheGate)
        {
            if (ProcessNameCache.Count >= MaxProcessNameCacheEntries)
            {
                ProcessNameCache.Clear();
            }

            ProcessNameCache[processId] = (resolved, nowTick + ProcessNameCacheTtlMilliseconds);
        }

        return resolved;
    }

    internal static string? ReadProcessName(int processId)
    {
        string? resolved = null;
        try
        {
            using var process = Process.GetProcessById(processId);
            resolved = process.ProcessName;
        }
        catch (ArgumentException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }

        return resolved;
    }

    private static bool IsDescendantOf(IntPtr handle, IntPtr ancestor)
    {
        for (var current = GetParent(handle); current != IntPtr.Zero; current = GetParent(current))
        {
            if (current == ancestor)
                return true;
        }

        return false;
    }

    private static bool TryCollectAutomationRanges(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        int primaryLength,
        double dpiScale,
        List<TaskbarPrimaryRange> occupied) =>
        TryReadCompleteTree(occupied,
            () => CollectAutomationRanges(taskbarHandle, taskbarRect, orientation, primaryLength, dpiScale, occupied),
            () => TaskbarDockService.IsTrayElevatedBand(taskbarHandle));

    // A disappearing branch invalidates the entire UIA snapshot. Retry once
    // on the dedicated MTA worker only, and never while Start owns the tray.
    internal static bool TryReadCompleteTree(List<TaskbarPrimaryRange> occupied, Action collect, Func<bool> elevated)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                collect();
                return true;
            }
            catch (ElementNotAvailableException)
            {
                occupied.Clear();
                if (attempt != 0 || elevated()) return false;
                Thread.Sleep(30);
                if (elevated()) return false;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                occupied.Clear();
                return false;
            }
        }
    }

    private static void CollectAutomationRanges(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        int primaryLength,
        double dpiScale,
        List<TaskbarPrimaryRange> occupied)
    {
        var root = AutomationElement.FromHandle(taskbarHandle);
        var interactiveControlCondition = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.SplitButton),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
        // Skip our direct child before entering its subtree. A predicate on Descendants
        // alone still marshals every WPF provider request back to the capsule dispatcher.
        // Keep the process check inside other branches as well (nested hosts).
        var otherProcess = new NotCondition(
            new PropertyCondition(AutomationElement.ProcessIdProperty, Environment.ProcessId));
        var branches = root.FindAll(TreeScope.Children, otherProcess);
        var otherProcessControls = new AndCondition(interactiveControlCondition, otherProcess);
        var cacheRequest = new CacheRequest
        {
            TreeScope = TreeScope.Element,
            TreeFilter = Automation.ControlViewCondition,
            AutomationElementMode = AutomationElementMode.None
        };
        cacheRequest.Add(AutomationElement.IsOffscreenProperty);
        cacheRequest.Add(AutomationElement.BoundingRectangleProperty);
        cacheRequest.Add(AutomationElement.ControlTypeProperty);

        using var scope = cacheRequest.Activate();
        foreach (AutomationElement branch in branches)
        {
            // Include the branch itself for direct buttons and its subtree for XAML.
            var elements = branch.FindAll(TreeScope.Subtree, otherProcessControls);
            foreach (AutomationElement element in elements)
            {
                var cached = element.Cached;
                if (!cached.IsOffscreen)
                    AddAutomationRange(cached.BoundingRectangle, taskbarRect,
                        orientation, primaryLength, dpiScale, occupied, cached.ControlType);
            }
        }
    }

    internal static void AddAutomationRange(
        System.Windows.Rect bounds,
        RECT taskbarRect,
        LayoutOrientation orientation,
        int primaryLength,
        double dpiScale,
        List<TaskbarPrimaryRange> occupied,
        ControlType? controlType = null)
    {
        if (!IsUsefulTaskbarElement(bounds, taskbarRect, orientation, primaryLength, dpiScale, controlType))
            return;

        var rawStart = orientation == LayoutOrientation.Horizontal
            ? (int)Math.Round(bounds.Left - taskbarRect.Left)
            : (int)Math.Round(bounds.Top - taskbarRect.Top);
        var rawEnd = orientation == LayoutOrientation.Horizontal
            ? (int)Math.Round(bounds.Right - taskbarRect.Left)
            : (int)Math.Round(bounds.Bottom - taskbarRect.Top);
        var start = Math.Clamp(rawStart, 0, primaryLength);
        var end = Math.Clamp(rawEnd, start, primaryLength);
        if (end - start < MinimumElementPrimaryPixels)
            return;
        occupied.Add(new TaskbarPrimaryRange(start, end));
    }

    internal static bool IsUsefulTaskbarElement(
        System.Windows.Rect bounds,
        RECT taskbarRect,
        LayoutOrientation orientation,
        int primaryLength,
        double dpiScale,
        ControlType? controlType = null)
    {
        if (bounds.IsEmpty ||
            !double.IsFinite(bounds.Left) ||
            !double.IsFinite(bounds.Top) ||
            !double.IsFinite(bounds.Width) ||
            !double.IsFinite(bounds.Height) ||
            bounds.Width <= 0 ||
            bounds.Height <= 0 ||
            primaryLength <= 0)
        {
            return false;
        }

        var crossLength = orientation == LayoutOrientation.Horizontal
            ? taskbarRect.Bottom - taskbarRect.Top
            : taskbarRect.Right - taskbarRect.Left;
        var crossOverlap = orientation == LayoutOrientation.Horizontal
            ? Math.Min(bounds.Bottom, taskbarRect.Bottom) - Math.Max(bounds.Top, taskbarRect.Top)
            : Math.Min(bounds.Right, taskbarRect.Right) - Math.Max(bounds.Left, taskbarRect.Left);
        if (crossOverlap < Math.Max(4.0, crossLength * 0.25))
            return false;

        var primaryOverlap = orientation == LayoutOrientation.Horizontal
            ? Math.Min(bounds.Right, taskbarRect.Right) - Math.Max(bounds.Left, taskbarRect.Left)
            : Math.Min(bounds.Bottom, taskbarRect.Bottom) - Math.Max(bounds.Top, taskbarRect.Top);
        if (primaryOverlap < MinimumElementPrimaryPixels)
            return false;

        var primary = orientation == LayoutOrientation.Horizontal ? bounds.Width : bounds.Height;
        // Windows exposes the horizontal Search box as either a button or
        // an edit control. Keep the tighter limit for lists and whole bands.
        bool search = orientation == LayoutOrientation.Horizontal &&
            (controlType == ControlType.Button || controlType == ControlType.Edit);
        double maxDip = search ? 400 : MaximumElementPrimaryDip;
        return primary >= MinimumElementPrimaryPixels &&
               primary <= Math.Min(maxDip * Math.Max(1.0, dpiScale), primaryLength * (search ? 0.55 : 0.45));
    }

    // Layout and resize frames read only known direct child classes. No
    // UIA, child enumeration, text retrieval or synchronous Explorer messages.
    internal static TaskbarFreeRangeCalculator.LiveButtons ReadLiveButtons(nint tray, RECT bounds, double dpi, bool centered)
    {
        if (tray == 0) return default;
        var start = centered ? ReadLiveStart(tray, bounds, dpi) : null;
        var search = TryReadButton(tray, "TrayDummySearchControl", out var button)
            ? SearchBounds(bounds, button, dpi) : null;
        var notification = TryReadButton(tray, "TrayNotifyWnd", out var area)
            ? NotificationBounds(bounds, area) : null;
        return new(start, search, notification);
    }

    internal static TaskbarPrimaryRange? NotificationBounds(RECT tray, RECT child)
    {
        if (child.Left < tray.Left || child.Right > tray.Right ||
            !TryCreateShellFallbackRange(child, tray, LayoutOrientation.Horizontal, true, out var area))
            return null;
        // Match the worker's physical exclusion. DockMargins grants decorative
        // space only when the remaining pixels can still fit a record.
        const int gap = TaskbarFreeRangeCalculator.HardGapPixels;
        return new(Math.Max(0, area.Start - gap), Math.Min(tray.Right - tray.Left, area.End + gap));
    }

    internal static TaskbarPrimaryRange? ReadLiveStart(nint tray, RECT bounds, double dpi) =>
        tray != 0 && TryReadButton(tray, "Start", out var button)
            ? CenteredStartBounds(bounds, button, dpi) : null;

    private static bool TryReadButton(nint tray, string className, out RECT button)
    {
        button = default;
        nint child = FindWindowEx(tray, 0, className, null);
        return child != 0 && IsWindowVisible(child) && GetWindowRect(child, out button) && GetParent(child) == tray;
    }

    internal static TaskbarPrimaryRange? CenteredStartBounds(RECT tray, RECT button, double dpi)
    {
        // Ignore the x=0 compatibility proxy and large container rectangles.
        if (button.Left <= tray.Left || button.Right > tray.Right ||
            !TryCreateShellFallbackRange(button, tray, LayoutOrientation.Horizontal, true, out var start) ||
            start.Length > 2 * (tray.Bottom - tray.Top))
            return null;
        return PadButton(start, tray.Right - tray.Left, dpi);
    }

    internal static TaskbarPrimaryRange? SearchBounds(RECT tray, RECT button, double dpi)
    {
        if (!TryCreateShellFallbackRange(button, tray, LayoutOrientation.Horizontal, true, out var search,
            isSearch: true)) return null;
        return PadButton(search, tray.Right - tray.Left, dpi);
    }

    private static TaskbarPrimaryRange PadButton(TaskbarPrimaryRange button, int length, double dpi)
    {
        int gap = ResolveOccupiedGapPixels(dpi);
        return new(Math.Max(0, button.Start - gap), Math.Min(length, button.End + gap));
    }

    /// <summary>
    /// 将 Shell 子窗口矩形转换为安全的主轴占用区间；忽略不可见窗口、未与任务栏重叠的窗口、零宽/幽灵窗口以及超过任务栏半长的大容器。
    /// Converts a Shell child-window rectangle into a safe primary-axis occupied range, ignoring invisible, zero-width/phantom,
    /// non-overlapping windows, and oversized containers spanning more than half of the taskbar.
    /// </summary>
    internal static bool TryCreateShellFallbackRange(
        RECT childRect,
        RECT taskbarRect,
        LayoutOrientation orientation,
        bool isVisible,
        out TaskbarPrimaryRange range,
        bool isSearch = false)
    {
        range = default;
        if (!isVisible)
            return false;

        var primaryLength = orientation == LayoutOrientation.Horizontal
            ? taskbarRect.Right - taskbarRect.Left
            : taskbarRect.Bottom - taskbarRect.Top;
        var crossLength = orientation == LayoutOrientation.Horizontal
            ? taskbarRect.Bottom - taskbarRect.Top
            : taskbarRect.Right - taskbarRect.Left;
        if (primaryLength <= 0 || crossLength <= 0)
            return false;

        if (childRect.Right <= childRect.Left || childRect.Bottom <= childRect.Top)
            return false;

        var crossOverlap = orientation == LayoutOrientation.Horizontal
            ? Math.Min(childRect.Bottom, taskbarRect.Bottom) - Math.Max(childRect.Top, taskbarRect.Top)
            : Math.Min(childRect.Right, taskbarRect.Right) - Math.Max(childRect.Left, taskbarRect.Left);
        if (crossOverlap < Math.Max(4.0, crossLength * 0.25))
            return false;

        var start = orientation == LayoutOrientation.Horizontal
            ? childRect.Left - taskbarRect.Left
            : childRect.Top - taskbarRect.Top;
        var end = orientation == LayoutOrientation.Horizontal
            ? childRect.Right - taskbarRect.Left
            : childRect.Bottom - taskbarRect.Top;
        start = Math.Clamp(start, 0, primaryLength);
        end = Math.Clamp(end, start, primaryLength);
        var length = end - start;
        if (length < MinimumElementPrimaryPixels || length > primaryLength * (isSearch ? 0.55 : 0.5))
            return false;

        range = new TaskbarPrimaryRange(start, end);
        return true;
    }

    internal static bool HasClassicTaskList(IntPtr taskbar)
    {
        if (taskbar == IntPtr.Zero) return false;
        if (!HasVisibleList(taskbar, "ReBarWindow32", "MSTaskSwWClass") &&
            !HasVisibleList(taskbar, "WorkerW", "MSTaskListWClass")) return false;

        // BUG-1382: centered Win11 also exposes the visible legacy band. A
        // full-size XAML surface supersedes it, even inside a secondary host.
        if (!GetWindowRect(taskbar, out var tray) || tray.Right <= tray.Left || tray.Bottom <= tray.Top)
            return true;
        return !HasXamlTaskbarHost(taskbar, tray);

        static bool HasVisibleList(nint tray, string container, string list)
        {
            var parent = FindWindowEx(tray, 0, container, null);
            if (parent == 0 || !IsWindowVisible(parent)) return false;
            var child = FindWindowEx(parent, 0, list, null);
            return child != 0 && IsWindowVisible(child);
        }
    }

    private const string XamlBridgeClass = "Windows.UI.Composition.DesktopWindowContentBridge";

    internal static bool HasXamlTaskbarHost(nint parent, RECT? requiredBounds = null, int maxDepth = 6)
    {
        if (parent == IntPtr.Zero || maxDepth <= 0)
            return false;

        for (nint bridge = 0; (bridge = FindWindowEx(parent, bridge, XamlBridgeClass, null)) != 0;)
        {
            if (requiredBounds is not { } bounds || Covers(bridge, bounds))
                return true;
        }

        if (maxDepth == 1)
            return false;

        for (var child = FindWindowEx(parent, IntPtr.Zero, null, null);
             child != IntPtr.Zero;
             child = FindWindowEx(parent, child, null, null))
        {
            // A nested surface cannot extend beyond its parent. Skip the
            // notification area, clock and other partial or hidden branches.
            if (requiredBounds is { } bounds && !Covers(child, bounds)) continue;
            if (HasXamlTaskbarHost(child, requiredBounds, maxDepth - 1))
                return true;
        }

        return false;

        static bool Covers(nint window, RECT tray) =>
            IsWindowVisible(window) && GetWindowRect(window, out var surface) &&
            surface.Left <= tray.Left && surface.Right >= tray.Right &&
            surface.Top <= tray.Top && surface.Bottom >= tray.Bottom;
    }

    internal static bool IsWindowCloaked(IntPtr hwnd)
    {
        try
        {
            return DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
        }
        catch
        {
            return false;
        }
    }

    internal static void AddShellFallbackRanges(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        List<TaskbarPrimaryRange> occupied,
        int automationHitCount)
    {
        // A null parent would enumerate the desktop. Collect the native controls in a single
        // pass, without allocating a class name string for every descendant.
        if (taskbarHandle == IntPtr.Zero) return;
        bool? includeStart = null;
        var rebar = FindWindowEx(taskbarHandle, IntPtr.Zero, "ReBarWindow32", null);
        EnumChildWindows(taskbarHandle, (child, _) =>
        {
            Span<char> buffer = stackalloc char[64];
            var length = ReadWindowClassName(child, buffer, buffer.Length);
            if (length <= 0) return true;
            var name = buffer[..length];
            if (name is "Start")
            {
                includeStart ??= HasClassicTaskList(taskbarHandle) ||
                    ShouldIncludeLegacyStartFallback(HasXamlTaskbarHost(taskbarHandle), automationHitCount);
                if (!includeStart.Value) return true;
            }
            else if (TaskbarHostMessagePolicy.IsClassicSearchOrWeather(name))
            {
                // Win10 exposes weather as a pane and the search box can exceed the UIA width cap.
                // Only the taskbar's own direct controls reserve space, never the surrounding task band.
                if (GetParent(child) != taskbarHandle) return true;
            }
            else if (name is not ("TrayButton" or "TrayNotifyWnd" or "ClockButton"))
            {
                // Reserve individual visible desk bands, never the full task-list container.
                if (rebar == IntPtr.Zero || name is "MSTaskSwWClass" or "MSTaskListWClass" ||
                    GetParent(child) != rebar || !IsWindowVisible(rebar) || IsWindowCloaked(child)) return true;
            }

            if (IsWindowVisible(child) && GetWindowRect(child, out var rect) &&
                TryCreateShellFallbackRange(rect, taskbarRect, orientation, true, out var range,
                    isSearch: orientation == LayoutOrientation.Horizontal && name is "TrayDummySearchControl"))
                occupied.Add(range);
            return true;
        }, IntPtr.Zero);
    }
}
