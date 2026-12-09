namespace AFMediaBar.Classes.Services;

/// Coordinates native reads. Periodic fallback polls must not invalidate the very
/// read they are waiting for. Explicit refreshes (including commands/track
/// changes) still supersede old results and may start immediately.
internal sealed class NativeSnapshotReads
{
    private readonly object _sync = new();
    private long _next;
    private long? _active;

    internal long Begin()
    {
        lock (_sync) { _active = ++_next; return _next; }
    }

    internal long? TryBeginPoll()
    {
        lock (_sync) { return _active.HasValue ? null : (_active = ++_next); }
    }

    internal bool IsCurrent(long read)
    {
        lock (_sync) { return _active == read; }
    }

    internal void End(long read)
    {
        lock (_sync) { if (_active == read) _active = null; }
    }

    internal void Invalidate()
    {
        lock (_sync) { _active = null; }
    }
}
