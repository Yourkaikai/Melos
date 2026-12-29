using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models.Layout;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 管理任务栏占用区域探测的缓存、代际和结果发布。
/// Manages caching, generations, and result publication for taskbar occupancy probes.
///
/// 平台探测由 <see cref="ITaskbarOccupiedAreaProbe"/> 在后台执行；UI 线程只读取不可变缓存或使用保守区间。
/// Platform probing runs in the background through <see cref="ITaskbarOccupiedAreaProbe"/>; the UI thread only reads immutable cache snapshots or uses conservative ranges.
/// </summary>
public sealed class TaskbarOccupiedAreaService
{
    private static readonly TimeSpan ProbeCacheDuration = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan ProbeResultTimeout = TimeSpan.FromMilliseconds(TaskbarOccupiedAreaProbe.WorkerHardTimeoutMilliseconds);
    private readonly ITaskbarOccupiedAreaProbe _probe;
    private readonly object _cacheGate = new();
    private readonly Dictionary<ProbeCacheKey, CacheEntry> _cache = [];
    private readonly Dictionary<ProbeCacheKey, ActiveProbe> _activeProbes = [];
    private readonly Dictionary<ProbeCacheKey, (int Count, long Until, long NextWake)> _failures = [];
    internal Func<long> Ticks { private get; init; } = static () => Environment.TickCount64;
    internal Func<DateTime> UtcNow { private get; init; } = static () => DateTime.UtcNow;
    internal Func<nint, bool> IsTrayShellElevated { private get; init; } =
        static tray => TaskbarDockService.IsTrayElevatedBand(tray);
    private long _cacheGeneration;
    private long _nextProbeId;

    /// <summary>
    /// 某个任务栏的新安全区间已经发布。事件可能从后台探测线程触发。
    /// Raised when fresh safe ranges have been published for a taskbar. The event can be raised from a background probe thread.
    /// </summary>
    public event EventHandler<TaskbarSafeRangesUpdatedEventArgs>? SafeRangesUpdated;

    /// <summary>
    /// 使用指定后台平台探测器创建任务栏占用区域服务。
    /// Creates the taskbar occupancy service with the specified background platform probe.
    /// </summary>
    /// <param name="probe">后台任务栏平台探测器 / Background taskbar platform probe.</param>
    public TaskbarOccupiedAreaService(ITaskbarOccupiedAreaProbe probe)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
    }

    /// <summary>
    /// 调度任务栏占用区域探测，并返回带安全间距的已缓存可用主轴区间。
    /// Schedules a taskbar occupancy probe and returns cached free primary-axis ranges with safety gaps.
    /// </summary>
    /// <param name="taskbarHandle">任务栏窗口句柄 / Taskbar window handle.</param>
    /// <param name="taskbarRect">任务栏屏幕矩形 / Taskbar screen rectangle.</param>
    /// <param name="orientation">布局主轴方向 / Layout primary-axis orientation.</param>
    /// <param name="dpiScale">任务栏 DPI 缩放 / Taskbar DPI scale.</param>
    /// <param name="edgePaddingPixels">媒体栏边缘留白 / Media-bar edge padding.</param>
    /// <returns>按主轴顺序排列的已缓存安全区间；探测未完成时返回空集合。 / Cached safe ranges ordered along the primary axis; empty while a probe is pending.</returns>
    public IReadOnlyList<TaskbarPrimaryRange> GetSafePrimaryRanges(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        double dpiScale,
        int edgePaddingPixels)
    {
        TryGetSafePrimaryRanges(taskbarHandle, taskbarRect, orientation, dpiScale, edgePaddingPixels, out var ranges);
        return ranges;
    }

    /// <summary>A completed probe can report zero free ranges. False means there is no matching result yet.</summary>
    internal bool TryGetSafePrimaryRanges(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        double dpiScale,
        int edgePaddingPixels,
        out IReadOnlyList<TaskbarPrimaryRange> ranges,
        TimeSpan? maxCacheAge = null) =>
        TryGetSafePrimaryRanges(taskbarHandle, taskbarRect, orientation, dpiScale, edgePaddingPixels,
            out ranges, out _, maxCacheAge);

    // The cache can be refreshed without a UI event. A later reader still needs to know
    // that a successful measurement separated two cache misses, even if it already expired.
    internal bool TryGetSafePrimaryRanges(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        double dpiScale,
        int edgePaddingPixels,
        out IReadOnlyList<TaskbarPrimaryRange> ranges,
        out long lastCompletedProbeId,
        TimeSpan? maxCacheAge = null,
        ColdProbeCheck? coldCheck = null, bool confirmExpansion = false)
    {
        var key = new ProbeCacheKey(
            taskbarHandle,
            taskbarRect,
            orientation,
            dpiScale,
            edgePaddingPixels);
        var cacheDuration = maxCacheAge is { } custom && custom > ProbeCacheDuration
            ? custom
            : ProbeCacheDuration;
        var staleHoldDuration = TimeSpan.FromTicks(Math.Max(ProbeResultTimeout.Ticks, cacheDuration.Ticks));
        lastCompletedProbeId = 0;
        IReadOnlyList<TaskbarPrimaryRange>? availableCache = null;
        var startProbe = false;
        var probeGeneration = 0L;
        var probeId = 0L;
        var probeStartedAtUtc = default(DateTime);
        lock (_cacheGate)
        {
            var now = UtcNow();
            bool failed = _failures.ContainsKey(key);
            if (_cache.TryGetValue(key, out var entry))
            {
                lastCompletedProbeId = entry.ProbeId;
                // BUG-1403: Start/Search can hide the entire controls tree. Freeze only
                // a matching, previously healthy sample. Never extend its timestamp.
                bool fresh = !failed && now >= entry.CachedAtUtc && now - entry.CachedAtUtc < cacheDuration;
                if (fresh || IsTrayShellElevated(taskbarHandle))
                {
                    coldCheck?.Cancel();
                    bool usable = !failed && now >= entry.CachedAtUtc;
                    ranges = usable ? entry.Ranges : [];
                    return usable;
                }
                // Keep the old slot during an ordinary refresh, but after a real
                // failure the window's PendingProbe owns the only grace period.
                if (!failed && now >= entry.CachedAtUtc && now - entry.CachedAtUtc <= staleHoldDuration)
                    availableCache = entry.Ranges;
            }

            if (_activeProbes.TryGetValue(key, out var activeProbe) &&
                !activeProbe.IsPending(_cacheGeneration, now))
            {
                // UIA 偶尔会永久卡在失效的 Explorer 树上；只释放这个任务栏的槽位，旧回调靠 probeId 淘汰。
                // UIA can occasionally remain stuck on a stale Explorer tree forever. Release only this taskbar's slot and discard the old callback by probeId.
                _activeProbes.Remove(key);
                availableCache = null;
            }

            if (!_activeProbes.ContainsKey(key) && _failures.TryGetValue(key, out var failure) &&
                Ticks() < failure.Until)
            {
                coldCheck?.Cancel();
                ranges = availableCache ?? [];
                return availableCache is not null;
            }
            if (!_activeProbes.ContainsKey(key))
            {
                probeGeneration = _cacheGeneration;
                probeId = ++_nextProbeId;
                probeStartedAtUtc = now;
                _activeProbes[key] = new ActiveProbe(probeGeneration, probeId, probeStartedAtUtc);
                startProbe = true;
            }
            // A waiter with no usable slot must see a completion even if a
            // concurrent refresh returns exactly the previous coordinates.
            if (confirmExpansion || availableCache is null)
                _activeProbes[key] = _activeProbes[key] with { ConfirmExpansion = true };
            if (coldCheck is not null)
            {
                var current = _activeProbes[key];
                if (availableCache is not null)
                    coldCheck.Cancel();
                else if (coldCheck.Observe(current.RetryOf ?? current.Id) && current.RetryOf is null)
                    _activeProbes[key] = current with { Check = coldCheck };
            }
        }

        if (startProbe)
        {
            StartProbe(
                key,
                probeGeneration,
                probeId,
                probeStartedAtUtc);
        }

        // UI Automation 可能等待 Explorer；持有 Explorer 子 HWND 的 WPF 线程绝不能同步等待。
        // UI Automation may wait on Explorer. Never block the WPF thread that owns an
        // Explorer child HWND; use the previous matching snapshot or the caller's fallback.
        ranges = availableCache ?? [];
        return availableCache is not null;
    }

    /// <summary>
    /// 使当前占用区缓存失效；正在运行的旧探测完成后不会发布结果。
    /// Invalidates the current occupancy cache; an in-flight older probe will not publish its result.
    /// </summary>
    public void InvalidateCache()
    {
        lock (_cacheGate)
        {
            _cacheGeneration++;
            _cache.Clear();
            _failures.Clear();
        }
    }

    // BUG-1403: coalesce unchanged button notifications behind a slow UIA read.
    // A different tray, retired generation or timed-out read must not delay work.
    internal bool HasPendingRead(nint tray)
    {
        lock (_cacheGate)
        {
            if (_activeProbes.Count == 0) return false;
            var now = UtcNow();
            foreach (var (key, probe) in _activeProbes)
                if (key.TaskbarHandle == tray && probe.IsPending(_cacheGeneration, now))
                    return true;
            return false;
        }
    }

    // Once Shell returns to the desktop band, the caller schedules fresh
    // placement. Retire any pre-exit reads by id, including late successes,
    // without disturbing independent trays or the window's last verified slot.
    internal void ResumeAfterShellElevation(nint tray) => InvalidateCache(tray);

    // A genuine foreground change can arrive while all six dock checks
    // would fit inside a failed probe's backoff. Allow one attempt, preserving
    // the count, the previous sample and any active work on this or other trays.
    internal void WakeAfterShellChange(nint tray, ColdProbeCheck? recovery = null)
    {
        lock (_cacheGate)
        {
            long now = Ticks();
            // BUG-1401: Escape can precede the last inaccessible UIA reply.
            // Join only the newest request for this tray. Its owner can retry
            // once on late failure, even after the final timer tick has passed.
            if (recovery != null && _activeProbes.Count > 0)
            {
                ProbeCacheKey key = default;
                ActiveProbe probe = default;
                foreach (var item in _activeProbes)
                    if (item.Key.TaskbarHandle == tray && item.Value.Id > probe.Id)
                        (key, probe) = item;
                if (probe.Id != 0 && !probe.Cancelled)
                {
                    var previous = _failures.GetValueOrDefault(key);
                    if (probe.RetryOf is null && now >= previous.NextWake)
                    {
                        recovery.Arm(probe.Id);
                        probe = probe with { Check = recovery };
                        if (previous.Count > 0)
                            _failures[key] = (previous.Count, previous.Until, now + 500);
                    }
                    _activeProbes[key] = probe with { ConfirmExpansion = true };
                }
            }
            foreach (var (key, failure) in _failures)
            {
                if (key.TaskbarHandle == tray && now < failure.Until && now >= failure.NextWake &&
                    !_activeProbes.ContainsKey(key))
                    _failures[key] = (failure.Count, now, now + 500);
            }
        }
    }

    /// <summary>Discard this taskbar's cached and in-flight geometry when its buttons move.</summary>
    public void InvalidateCache(IntPtr taskbarHandle)
    {
        lock (_cacheGate)
        {
            foreach (var key in _cache.Keys.Concat(_activeProbes.Keys).Concat(_failures.Keys)
                         .Where(key => key.TaskbarHandle == taskbarHandle).ToArray())
            {
                _cache.Remove(key);
                _failures.Remove(key);
                _activeProbes.Remove(key);
            }
        }
    }

    private void StartProbe(
        ProbeCacheKey key,
        long probeGeneration,
        long probeId,
        DateTime probeStartedAtUtc)
    {
        try
        {
            _probe.Start(
                key.TaskbarHandle,
                key.TaskbarRect,
                key.Orientation,
                key.DpiScale,
                key.EdgePaddingPixels,
                ranges => CompleteProbe(
                    key,
                    probeGeneration,
                    probeId,
                    probeStartedAtUtc,
                    ranges),
                () => FailProbe(key, probeId),
                () => SuspendProbe(key, probeId));
        }
        catch (Exception)
        {
            FailProbe(key, probeId);
        }
    }

    private void CompleteProbe(
        ProbeCacheKey key,
        long probeGeneration,
        long probeId,
        DateTime probeStartedAtUtc,
        IReadOnlyList<TaskbarPrimaryRange> ranges)
    {
        bool elevated = IsTrayShellElevated(key.TaskbarHandle);
        TaskbarSafeRangesUpdatedEventArgs? updated = null;
        lock (_cacheGate)
        {
            var completedAtUtc = UtcNow();
            if (_activeProbes.TryGetValue(key, out var activeProbe) &&
                probeId == activeProbe.Id &&
                probeGeneration == _cacheGeneration && !activeProbe.Cancelled &&
                (!elevated || !_cache.ContainsKey(key)) &&
                completedAtUtc >= probeStartedAtUtc && completedAtUtc - probeStartedAtUtc <= ProbeResultTimeout)
            {
                var hadPrevious = _cache.TryGetValue(key, out var previousEntry);
                var snapshot = ranges.ToArray();
                _cache[key] = new CacheEntry(completedAtUtc, snapshot, probeId);
                bool recovered = _failures.Remove(key);
                PruneOldEntries();
                // 稳态重复探测结果与上次缓存完全一致时静默续期，不触发冗余 UI 定位回流；首次探测、失效重建或区间真实变化仍立即广播。
                // Refresh cache silently when a steady-state probe produces identical ranges; initial probes, invalidations, and actual geometry changes still broadcast immediately.
                if (activeProbe.ConfirmExpansion || recovered || !hadPrevious || !previousEntry!.Ranges.SequenceEqual(snapshot))
                {
                    updated = new TaskbarSafeRangesUpdatedEventArgs(
                        key.TaskbarHandle,
                        key.TaskbarRect,
                        key.Orientation,
                        key.DpiScale,
                        key.EdgePaddingPixels,
                        snapshot);
                }
            }

            if (_activeProbes.TryGetValue(key, out activeProbe) && probeId == activeProbe.Id)
                _activeProbes.Remove(key);
        }

        if (updated is not null)
            RaiseSafeRangesUpdated(updated);
    }

    private void SuspendProbe(ProbeCacheKey key, long probeId)
    {
        lock (_cacheGate)
        {
            if (_activeProbes.TryGetValue(key, out var current) && current.Id == probeId)
                _activeProbes.Remove(key);
        }
    }

    private void FailProbe(ProbeCacheKey key, long probeId, bool onOwner = false)
    {
        // Timeouts and older probe implementations can also report a generic
        // failure while Shell is elevated. Do not burn the recovery retry.
        if (IsTrayShellElevated(key.TaskbarHandle))
        {
            SuspendProbe(key, probeId);
            return;
        }
        ActiveProbe probe;
        lock (_cacheGate)
        {
            if (!_activeProbes.TryGetValue(key, out probe) || probeId != probe.Id)
                return;
            var now = UtcNow();
            if (probe.RetryOf is not null || probe.Check?.IsArmed(probeId) != true ||
                probe.Generation != _cacheGeneration || now < probe.StartedAtUtc || now - probe.StartedAtUtc > ProbeResultTimeout)
            {
                _activeProbes.Remove(key);
                if (probe.Generation == _cacheGeneration && !probe.Cancelled)
                {
                    if (_failures.Count >= 16 && !_failures.ContainsKey(key))
                        _failures.Remove(_failures.MinBy(item => item.Value.Until).Key);
                    int count = Math.Min(5, _failures.GetValueOrDefault(key).Count + 1);
                    // Keep the first ordinary retry immediate, including the one armed cold retry.
                    int delay = count == 1 ? 0 : 250 << (count - 1);
                    _failures[key] = (count, Ticks() + delay, _failures.GetValueOrDefault(key).NextWake);
                    TaskbarOccupiedAreaProbe.LogFailure($"probe unavailable, cooldown={delay}ms");
                }
                return;
            }
            if (onOwner)
                _activeProbes[key] = probe = new(_cacheGeneration, ++_nextProbeId, now, probe.Check, probeId, probe.ConfirmExpansion);
        }

        // 按任务栏合并的队列里，旧尺寸不能抢掉新尺寸。回原调度器串行复核后再发。
        // Revalidate on the owner so a stale retry cannot supersede a newer layout in the per-tray queue.
        if (onOwner)
            StartProbe(key, probe.Generation, probe.Id, probe.StartedAtUtc);
        else
            probe.Check!.Post(() => FailProbe(key, probeId, onOwner: true));
    }

    private void RaiseSafeRangesUpdated(TaskbarSafeRangesUpdatedEventArgs args)
    {
        foreach (EventHandler<TaskbarSafeRangesUpdatedEventArgs> handler in
                 SafeRangesUpdated?.GetInvocationList().Cast<EventHandler<TaskbarSafeRangesUpdatedEventArgs>>() ?? [])
        {
            try
            {
                handler(this, args);
            }
            catch (Exception ex)
            {
                TaskbarOccupiedAreaProbe.LogFailure($"subscriber {ex.GetType().Name}");
                // 探测线程不能因为某个已经关闭的宿主事件处理器而终止。
                // A stale host event handler must not terminate the probe thread.
            }
        }
    }

    private void PruneOldEntries()
    {
        const int maximumEntries = 16;
        if (_cache.Count <= maximumEntries)
            return;

        foreach (var key in _cache
                     .OrderBy(pair => pair.Value.CachedAtUtc)
                     .Take(_cache.Count - maximumEntries)
                     .Select(pair => pair.Key)
                     .ToArray())
        {
            _cache.Remove(key);
        }
    }

    private readonly record struct ProbeCacheKey(
        IntPtr TaskbarHandle,
        RECT TaskbarRect,
        LayoutOrientation Orientation,
        double DpiScale,
        int EdgePaddingPixels);

    private readonly record struct ActiveProbe(long Generation, long Id, DateTime StartedAtUtc,
        ColdProbeCheck? Check = null, long? RetryOf = null, bool ConfirmExpansion = false)
    {
        internal bool Cancelled => RetryOf is { } id && Check?.IsArmed(id) != true;
        internal bool IsPending(long generation, DateTime now) =>
            Generation == generation && now >= StartedAtUtc && now - StartedAtUtc <= ProbeResultTimeout && !Cancelled;
    }

    // 仅当 220 ms 复查仍遇到同一次请求时保留这次机会。失败回调不持有窗口。
    // A cold recheck that joined the original in-flight request gets one retry on failure. Never capture its window.
    internal sealed class ColdProbeCheck(SynchronizationContext owner)
    {
        internal void Post(Action retry) => owner.Post(_ => retry(), null);

        private long _observed;
        private bool _scheduled;
        private bool _ticked;
        private long _armed;
        internal bool IsArmed(long id) => Volatile.Read(ref _armed) == id;
        internal void Arm(long id) => Volatile.Write(ref _armed, id);
        internal void Schedule() => _scheduled = true;
        internal void Tick() => _ticked = _scheduled;

        internal bool Observe(long id)
        {
            if (_observed != id)
                Cancel();
            _observed = id;
            if (_ticked)
            {
                Arm(id);
                _ticked = _scheduled = false;
                return true;
            }
            return false;
        }

        internal void Cancel()
        {
            _observed = 0;
            _ticked = _scheduled = false;
            Volatile.Write(ref _armed, 0);
        }
    }

    private sealed record CacheEntry(DateTime CachedAtUtc, IReadOnlyList<TaskbarPrimaryRange> Ranges, long ProbeId);
}

/// <summary>
/// 描述一次已发布的任务栏安全区间快照。
/// Describes one published taskbar safe-range snapshot.
/// </summary>
public sealed class TaskbarSafeRangesUpdatedEventArgs : EventArgs
{
    /// <summary>创建任务栏安全区间更新参数。/ Creates taskbar safe-range update arguments.</summary>
    public TaskbarSafeRangesUpdatedEventArgs(
        IntPtr taskbarHandle,
        RECT taskbarRect,
        LayoutOrientation orientation,
        double dpiScale,
        int edgePaddingPixels,
        IReadOnlyList<TaskbarPrimaryRange> ranges)
    {
        TaskbarHandle = taskbarHandle;
        TaskbarRect = taskbarRect;
        Orientation = orientation;
        DpiScale = dpiScale;
        EdgePaddingPixels = edgePaddingPixels;
        Ranges = ranges;
    }

    /// <summary>任务栏窗口句柄。/ Taskbar window handle.</summary>
    public IntPtr TaskbarHandle { get; }

    /// <summary>探测时的任务栏屏幕矩形。/ Taskbar screen rectangle at probe time.</summary>
    public RECT TaskbarRect { get; }

    /// <summary>探测使用的主轴方向。/ Primary-axis orientation used by the probe.</summary>
    public LayoutOrientation Orientation { get; }

    /// <summary>探测使用的 DPI 缩放。/ DPI scale used by the probe.</summary>
    public double DpiScale { get; }

    /// <summary>探测使用的边缘留白。/ Edge padding used by the probe.</summary>
    public int EdgePaddingPixels { get; }

    /// <summary>已发布的不可变安全区间。/ Published immutable safe ranges.</summary>
    public IReadOnlyList<TaskbarPrimaryRange> Ranges { get; }
}
