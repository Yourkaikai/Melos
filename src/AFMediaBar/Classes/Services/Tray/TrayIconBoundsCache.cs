using System.Diagnostics;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 托盘位置缓存。查询时释放锁，防止慢速 Shell 访问拖住界面或鼠标钩子。
/// Cache tray positions without holding the lock across a Shell call.
/// </summary>
internal sealed class TrayIconBoundsCache(Func<TrayIconBounds?> read)
{
    private const long PositiveTtlMs = 2_500;
    private const long NegativeTtlMs = 1_000;
    private readonly object _gate = new();
    private long _version;
    private long _expires;
    private TrayIconBounds? _cached;
    private sealed record Probe(long Version, long Until, Task<TrayIconBounds?> Work);
    private Probe? _probe;

    // A busy cache is a miss. Never make WH_MOUSE_LL wait for another thread, even to check TTL.
    internal bool TryGetCached(out TrayIconBounds? bounds, out long version)
    {
        version = Volatile.Read(ref _version);
        bounds = null;
        if (!Monitor.TryEnter(_gate)) return false;
        try
        {
            version = _version;
            if (Environment.TickCount64 >= _expires) return false;
            bounds = _cached;
            return true;
        }
        finally { Monitor.Exit(_gate); }
    }

    internal bool IsCurrent(long version) => Volatile.Read(ref _version) == version;
    internal bool ReadPending => Volatile.Read(ref _probe) is { Work.IsCompleted: false };
    internal bool ReadBlocked => Volatile.Read(ref _probe) is { Work.IsCompleted: false } pending &&
        Environment.TickCount64 >= pending.Until;

    internal long Invalidate()
    {
        lock (_gate)
        {
            _expires = 0;
            _cached = null;
            return ++_version;
        }
    }

    // 菜单等待有时限。原生查询无法取消，返回前不再堆积新的后台查询。
    // Only bound the menu wait. A stuck native call must not spawn more background reads.
    internal void Expire(long version, long deadline)
    {
        lock (_gate)
        {
            if (_probe is { } probe && probe.Version == version && probe.Until == deadline)
                Volatile.Write(ref _probe, probe with { Until = 0 });
        }
    }

    internal Task<TrayIconBounds?> ReadForMenuAsync() =>
        ReadAsync(Volatile.Read(ref _version), Environment.TickCount64 + 120, menu: true);

    internal async Task<TrayIconBounds?> ReadAsync(long version, long deadline, bool menu = false)
    {
        // Share only a still-live read from the same Explorer generation. The hook never waits
        // for a lock or schedules a second worker behind a timed-out shell call.
        Task<TrayIconBounds?> work;
        if (!Monitor.TryEnter(_gate)) return null;
        try
        {
            if (version != _version || Environment.TickCount64 >= deadline) return null;
            if (_probe is { Work.IsCompleted: false } probe)
            {
                if (probe.Version != version || Environment.TickCount64 >= probe.Until) return null;
                deadline = Math.Min(deadline, probe.Until);
                work = probe.Work;
            }
            else
            {
                work = Task.Run(() =>
                {
                    try { return Environment.TickCount64 < deadline && IsCurrent(version) ? read() : null; }
                    catch (Exception e)
                    {
                        Debug.WriteLine($"[Tray] Bounds unavailable: {e.Message}");
                        return null;
                    }
                });
                Volatile.Write(ref _probe, new Probe(version, deadline, work));
            }
        }
        finally { Monitor.Exit(_gate); }
        TrayIconBounds? result;
        var budget = TimeSpan.FromMilliseconds(Math.Max(0, deadline - Environment.TickCount64));
        try { result = await work.WaitAsync(budget).ConfigureAwait(ConfigureAwaitOptions.ForceYielding); }
        catch (TimeoutException)
        {
            lock (_gate)
            {
                if (_probe is { } current && ReferenceEquals(current.Work, work))
                    Volatile.Write(ref _probe, current with { Until = 0 });
            }
            return null;
        }

        lock (_gate)
        {
            if (version != _version || Environment.TickCount64 >= deadline || (menu && !result.HasValue)) return null;
            // Discard overlapping reads started before this fresh placement.
            // 新菜单已定位，忽略仍在途的旧位置。
            if (_probe is not { } live || !ReferenceEquals(live.Work, work) || Environment.TickCount64 >= live.Until) return null;
            _expires = Environment.TickCount64 + (result.HasValue ? PositiveTtlMs : NegativeTtlMs);
            return _cached = result;
        }
    }
}
