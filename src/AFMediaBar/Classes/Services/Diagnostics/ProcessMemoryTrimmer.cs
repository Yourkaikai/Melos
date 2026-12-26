using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 一次进程内存读数，用于剪枝前后的对照与日志。
/// One process memory reading, used to compare the state before and after a prune and to write the log line.
/// </summary>
/// <param name="WorkingSetBytes">工作集（物理内存）。/ Working set, the physical memory in use.</param>
/// <param name="PrivateBytes">私有字节（提交量）。/ Private bytes, the committed private memory.</param>
/// <param name="ManagedHeapBytes">托管堆大小。/ Managed heap size.</param>
/// <param name="HandleCount">句柄数。/ Handle count.</param>
/// <param name="ThreadCount">线程数。/ Thread count.</param>
public readonly record struct ProcessMemoryCounters(
    long WorkingSetBytes,
    long PrivateBytes,
    long ManagedHeapBytes,
    int HandleCount,
    int ThreadCount)
{
    /// <summary>格式化为一行便于对比的读数（MB，一位小数）。/ Formats the reading as one comparable line in megabytes with one decimal.</summary>
    /// <returns>读数文本。/ The formatted reading.</returns>
    public string Describe() =>
        $"WorkSet {Megabytes(WorkingSetBytes)} / Private {Megabytes(PrivateBytes)} / GC {Megabytes(ManagedHeapBytes)} / " +
        $"句柄 handles {HandleCount} / 线程 threads {ThreadCount}";

    private static string Megabytes(long bytes) => $"{bytes / 1024d / 1024d:0.0} MB";
}

/// <summary>
/// 一次回收的结果：剪枝前后的读数，以及哪几项原生手段真正生效。
/// The result of one reclaim: the readings before and after, plus which native actions actually took effect.
/// </summary>
/// <param name="Level">执行的档位。/ The level that was executed.</param>
/// <param name="Before">剪枝前的读数。/ The reading before.</param>
/// <param name="After">剪枝后的读数。/ The reading after.</param>
/// <param name="EmptiedWorkingSet">工作集是否已被交还。/ Whether the working set was returned.</param>
/// <param name="MemoryPriority">实际写入的内存优先级。/ The memory priority that was actually written.</param>
/// <param name="EcoQosEnabled">是否已开启执行速度节流。/ Whether execution-speed throttling is on.</param>
public readonly record struct MemoryReclaimResult(
    MemoryPruneLevel Level,
    ProcessMemoryCounters Before,
    ProcessMemoryCounters After,
    bool EmptiedWorkingSet,
    uint MemoryPriority,
    bool EcoQosEnabled);

/// <summary>
/// 一次按需回收的结果：强度与前后读数。
/// The result of one on-demand reclaim: the strength and the readings before and after.
/// </summary>
/// <param name="Strength">使用的强度。/ The strength used.</param>
/// <param name="Before">回收前的读数。/ The reading before.</param>
/// <param name="After">回收后的读数。/ The reading after.</param>
/// <param name="ReturnedWorkingSet">是否真的交还了工作集（温和路径恒为 false）。/ Whether the working set was actually returned; always false on the gentle path.</param>
public readonly record struct WorkingSetTrimResult(
    MemoryTrimStrength Strength,
    ProcessMemoryCounters Before,
    ProcessMemoryCounters After,
    bool ReturnedWorkingSet);

/// <summary>
/// 执行进程级的内存回收：GC 压缩、交还工作集、降低内存优先级、开启执行速度节流（EcoQoS）。
/// Performs the process-level reclaim: a compacting GC, returning the working set, lowering the memory priority, and turning on
/// execution-speed throttling (EcoQoS).
///
/// 压缩 GC 和交还工作集只用于深度回收。按需回收保留当前电源策略，电源档位切换另行处理优先级和节流。
/// Only deep trims compact the heap and return the working set. On-demand trims preserve the power policy.
/// Power-level changes handle priority and throttling separately.
///
/// 数据不会被丢掉：交还的是物理页，内容仍在换页文件里，下次访问会重新读回，代价是恢复瞬间的一次页错误高峰。
/// No data is lost: what is returned is the physical page, whose contents stay in the pagefile and are read back on the next access, at the price
/// of a page-fault peak right after resuming.
/// </summary>
public sealed class ProcessMemoryTrimmer : IDisposable
{
    private const int ErrorInvalidFunction = 1;
    private const int ErrorNotSupported = 50;

    private readonly AppLogService? _log;

    /// <summary>缓存的当前进程对象；`Process.GetCurrentProcess()` 每次都会新建一个对象，常驻路径上不该反复分配。
    /// Cached process object: `Process.GetCurrentProcess()` allocates a new one every call, which a resident path should not keep doing.</summary>
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly object _processGate = new();

    private uint _appliedMemoryPriority = NativeMethods.MemoryPriorityNormal;
    private bool _ecoQosEnabled;
    private bool _ecoQosUnsupported;
    private bool _disposed;

    /// <summary>
    /// 创建进程内存回收器。
    /// Creates the process memory trimmer.
    /// </summary>
    /// <param name="log">程序日志；省略时不记录（单元测试）。/ The application log, omitted by unit tests.</param>
    public ProcessMemoryTrimmer(AppLogService? log = null)
    {
        _log = log;
    }

    /// <summary>
    /// 读取当前进程的内存与句柄读数。每次采样前先刷新缓存的进程信息，避免连续温和回收一直读到启动初期的旧值。
    /// Reads the current process's memory and handle counters, refreshing the cached process snapshot first so repeated gentle trims never report stale figures.
    /// </summary>
    /// <returns>内存读数。/ The memory reading.</returns>
    public ProcessMemoryCounters Capture() => ReadCounters(Timeout.Infinite) ?? default;

    // A stall warning must not queue behind the operation it is diagnosing.
    internal ProcessMemoryCounters? TryCapture() => ReadCounters(0);

    private ProcessMemoryCounters? ReadCounters(int timeout)
    {
        if (!Monitor.TryEnter(_processGate, timeout)) return null;
        try
        {
            if (_disposed)
            {
                return default;
            }

            _process.Refresh();
            return new ProcessMemoryCounters(
                _process.WorkingSet64,
                _process.PrivateMemorySize64,
                GC.GetTotalMemory(forceFullCollection: false),
                _process.HandleCount,
                _process.Threads.Count);
        }
        catch (Exception ex)
        {
            // 进程对象在极端情况下（句柄被回收）会失败，读数只是诊断，不能影响剪枝本身。
            // The process object can fail in edge cases; the reading is diagnostics only and must never break the prune itself.
            _log?.Warn("Prune", $"读取内存读数失败 / cannot read memory counters: {ex.Message}");
            return null;
        }
        finally
        {
            Monitor.Exit(_processGate);
        }
    }

    /// <summary>
    /// 只开启常态节流（EcoQoS）：空闲档位下让调度器把这个进程放到效率核与低优先级时间片，不做任何破坏性回收。
    /// Turns on ordinary throttling (EcoQoS) alone: at the idle level the scheduler keeps this process on efficiency cores and low-priority time
    /// slices, with no destructive reclaim.
    /// </summary>
    /// <returns>节流是否已生效。/ Whether throttling is in effect.</returns>
    public bool ApplyIdleThrottling() => SetEcoQos(enabled: true);

    /// <summary>
    /// 按强度做一次"按需回收"：不改变内存优先级与 EcoQoS，只处理托管垃圾（必要时连工作集一起交还）。
    /// Performs one on-demand reclaim at the given strength: the memory priority and EcoQoS are left untouched, and only managed garbage is handled —
    /// together with the working set when the strength asks for it.
    ///
    /// 它与 <see cref="Reclaim"/> 的分工是：`Reclaim` 属于**档位路径**（系统状态决定，含优先级与节流），本方法属于**事件路径**
    /// （某个窗口刚关掉、用户刚点了按钮）。事件路径不动优先级，因为进程此刻仍在正常使用中。
    /// It divides the work with <see cref="Reclaim"/> like this: `Reclaim` belongs to the **level path** — the system state decides, and priority and
    /// throttling come with it — while this method belongs to the **event path**, where a window has just closed or the user just clicked. The event path
    /// leaves the priority alone, because the process is still in normal use at that moment.
    /// </summary>
    /// <param name="strength">回收强度。/ The reclaim strength.</param>
    /// <returns>本次回收的结果与前后读数。/ The result of this reclaim with the readings before and after.</returns>
    public WorkingSetTrimResult TrimWorkingSet(MemoryTrimStrength strength) =>
        TrimWorkingSetIfCurrent(strength, static () => true)!.Value;

    internal WorkingSetTrimResult? TrimWorkingSetIfCurrent(MemoryTrimStrength strength, Func<bool> current)
    {
        if (!current()) return null;
        var before = Capture();
        if (!current()) return null;
        if (strength == MemoryTrimStrength.Gentle)
        {
            // 温和路径刻意不交还工作集：它用在"刚关掉一个窗口、用户随时可能再打开"的场合，
            // 而剥离工作集换来的是下一次交互时的硬缺页。
            // The gentle path deliberately leaves the working set alone: it is used where a window has just closed and may be reopened at any moment, and
            // returning the working set would cost a hard page fault on the next interaction.
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            return new WorkingSetTrimResult(strength, before, Capture(), ReturnedWorkingSet: false);
        }

        ForceCompactingCollection();
        if (!current()) return null;
        var returned = ReturnWorkingSet();
        return new WorkingSetTrimResult(strength, before, Capture(), returned);
    }

    /// <summary>
    /// 执行一次深度回收：压缩 GC → 降低内存优先级 → 开启节流 → 交还工作集。
    /// Performs one deep reclaim: a compacting GC, a lower memory priority, throttling, and then returning the working set.
    /// </summary>
    /// <param name="level">必须是 <see cref="MemoryPruneLevel.DisplayOff"/> 或更高；更低档位只做节流。
    /// Must be <see cref="MemoryPruneLevel.DisplayOff"/> or higher; lower levels only throttle.</param>
    /// <returns>本次回收的结果与前后读数。/ The result of this reclaim with the readings before and after.</returns>
    public MemoryReclaimResult Reclaim(MemoryPruneLevel level) =>
        ReclaimIfCurrent(level, static () => true)!.Value;

    internal MemoryReclaimResult? ReclaimIfCurrent(MemoryPruneLevel level, Func<bool> current)
    {
        if (!current()) return null;
        if (level < MemoryPruneLevel.DisplayOff)
        {
            var idleBefore = Capture();
            return new MemoryReclaimResult(level, idleBefore, idleBefore, false, _appliedMemoryPriority, ApplyIdleThrottling());
        }

        var before = Capture();

        // The display can wake while reading the counters. Never start a stale
        // compaction or evict pages that the next click is already touching.
        if (!current()) return null;
        // 先压缩再交还工作集，避免 GC 立即重新访问刚交还的页。
        // Compact first so GC does not immediately touch the pages just returned.
        ForceCompactingCollection();

        if (!current()) return null;
        var priority = level >= MemoryPruneLevel.Suspended
            ? NativeMethods.MemoryPriorityVeryLow
            : NativeMethods.MemoryPriorityLow;
        var priorityApplied = TrySetMemoryPriority(priority);
        var ecoQos = SetEcoQos(enabled: true);
        if (!current()) return null;
        var emptied = ReturnWorkingSet();

        return new MemoryReclaimResult(
            level,
            before,
            Capture(),
            emptied,
            priorityApplied ? priority : _appliedMemoryPriority,
            ecoQos);
    }

    /// <summary>
    /// 恢复正常运行：内存优先级回到系统默认、关掉执行速度节流。工作集不需要"恢复"，它是按需读回的。
    /// Restores normal operation: the memory priority returns to the system default and execution-speed throttling is turned off. The working set
    /// needs no restore, because it is read back on demand.
    /// </summary>
    /// <returns>是否确实处于正常运行状态（未开启节流且优先级为默认）。/ Whether normal operation is in effect: throttling off and the default priority.</returns>
    public bool Restore() => ApplyRunningPriority(idle: false);

    internal bool ApplyRunningPriority(bool idle)
    {
        var priorityRestored = TrySetMemoryPriority(NativeMethods.MemoryPriorityNormal);
        var throttlingApplied = SetEcoQos(enabled: idle);
        return priorityRestored && throttlingApplied;
    }

    /// <summary>释放缓存的进程对象。/ Releases the cached process object.</summary>
    public void Dispose()
    {
        lock (_processGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _process.Dispose();
        }
    }

    internal static event Action? LongCollection;

    private static void ForceCompactingCollection()
    {
        // 任一终结器都可能卡在外部调用上。串行回收线程只压缩一次，终结器释放的对象留给后续 GC。
        // A finalizer can stall on an external call. Compact once and let a later GC reclaim finalized objects.
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        var before = GC.GetTotalPauseDuration();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        if (GC.GetTotalPauseDuration() - before >= TimeSpan.FromMilliseconds(250))
            LongCollection?.Invoke();
    }

    /// <summary>
    /// 交还工作集：先清空，再设下限/上限为 `-1`。
    /// Returns the working set: first emptying it, then asking for the smallest possible working set.
    ///
    /// 两项一起调用是有意的：`K32EmptyWorkingSet` 之后仍会有少量页被立刻摸回来（正在执行的栈、GC 自身），
    /// `SetProcessWorkingSetSize(-1, -1)` 把这部分也压下去，实测的对照项目用的就是这一对。
    /// Calling both is deliberate: a few pages are touched back immediately after `K32EmptyWorkingSet` — the running stack, the GC itself — and
    /// `SetProcessWorkingSetSize(-1, -1)` pushes those down too, which is the pair the reference project uses.
    /// </summary>
    /// <returns>至少一项成功时为 true。/ True when at least one of the two succeeded.</returns>
    private bool ReturnWorkingSet()
    {
        var emptied = TryEmptyWorkingSet();
        var sized = TrySetWorkingSetSize();
        return emptied || sized;
    }

    private bool TrySetWorkingSetSize()
    {
        int error;
        lock (_processGate)
        {
            if (_disposed)
            {
                return false;
            }

            if (NativeMethods.SetProcessWorkingSetSize(_process.Handle, new IntPtr(-1), new IntPtr(-1)))
            {
                return true;
            }

            error = Marshal.GetLastWin32Error();
        }

        _log?.Warn("Prune", $"设置工作集上限失败 / setting the working-set size failed (error {error})");
        return false;
    }

    private bool TryEmptyWorkingSet()
    {
        int error;
        lock (_processGate)
        {
            if (_disposed)
            {
                return false;
            }

            if (NativeMethods.K32EmptyWorkingSet(_process.Handle))
            {
                return true;
            }

            error = Marshal.GetLastWin32Error();
        }

        _log?.Warn("Prune", $"交还工作集失败 / returning the working set failed (error {error})");
        return false;
    }

    private bool TrySetMemoryPriority(uint priority)
    {
        var information = new NativeMethods.MemoryPriorityInformation { MemoryPriority = priority };
        int error;
        lock (_processGate)
        {
            if (_disposed)
            {
                return false;
            }

            if (NativeMethods.SetProcessInformation(
                    _process.Handle,
                    NativeMethods.ProcessMemoryPriority,
                    ref information,
                    (uint)Marshal.SizeOf<NativeMethods.MemoryPriorityInformation>()))
            {
                _appliedMemoryPriority = priority;
                return true;
            }

            error = Marshal.GetLastWin32Error();
        }

        _log?.Warn("Prune", $"设置内存优先级失败 / setting the memory priority failed (error {error})");
        return false;
    }

    internal static bool IsUnsupportedPowerThrottlingError(int win32Error) =>
        win32Error is ErrorInvalidFunction or ErrorNotSupported;

    private bool SetEcoQos(bool enabled)
    {
        lock (_processGate)
        {
            if (_disposed)
            {
                return false;
            }

            // 某些桌面处理器或电源计划不支持 EcoQoS（返回 ERROR_INVALID_FUNCTION / ERROR_NOT_SUPPORTED）；
            // 记住结果，避免每次进出空闲档反复调用和刷告警。恢复路径下它本来就未开启，直接视为已清除。
            // Some desktop CPUs or power plans do not support EcoQoS (ERROR_INVALID_FUNCTION / ERROR_NOT_SUPPORTED);
            // remember that verdict to avoid repeating calls and warning logs on every idle transition. On restore it
            // was never enabled, so throttling is already clear.
            if (_ecoQosUnsupported)
            {
                return !enabled;
            }

            if (!enabled && !_ecoQosEnabled)
            {
                return true;
            }

            var state = new NativeMethods.ProcessPowerThrottlingState
            {
                Version = NativeMethods.ProcessPowerThrottlingVersion,
                ControlMask = enabled ? NativeMethods.ProcessPowerThrottlingExecutionSpeed : 0,
                StateMask = enabled ? NativeMethods.ProcessPowerThrottlingExecutionSpeed : 0
            };

            if (NativeMethods.SetProcessInformation(
                    _process.Handle,
                    NativeMethods.ProcessPowerThrottling,
                    ref state,
                    (uint)Marshal.SizeOf<NativeMethods.ProcessPowerThrottlingState>()))
            {
                _ecoQosEnabled = enabled;
                return true;
            }

            var error = Marshal.GetLastWin32Error();
            if (IsUnsupportedPowerThrottlingError(error))
            {
                _ecoQosUnsupported = true;
                _ecoQosEnabled = false;
                _log?.Info(
                    "Prune",
                    $"当前处理器或电源计划不支持电源节流（EcoQoS，error {error}），后续剪枝将跳过此项 / " +
                    $"process power throttling (EcoQoS) is unsupported on this CPU or power plan (error {error}); skipping further attempts");
                return !enabled;
            }

            _log?.Warn("Prune", $"设置电源节流失败 / setting power throttling failed (error {error})");
            return enabled ? _ecoQosEnabled : !_ecoQosEnabled;
        }
    }
}
