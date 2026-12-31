using System.Diagnostics;
using System.Windows.Threading;

namespace AFMediaBar.Classes.Services;

// BUG-606. A Core Audio call can hold the application volume lock for an
// unbounded time. Never wait for it on the taskbar dispatcher, even at idle
// priority. One scan per owner, on demand only, without a polling timer.
internal sealed class PlayerPresenceProbe<T>(
    Dispatcher dispatcher, Func<T?> scan, TimeSpan? timeout = null, bool notifyUnavailable = false) : IDisposable where T : class
{
    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(1);
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(2);
    private Task<T?>? _worker;
    private HashSet<Action>? _listeners;
    private T? _snapshot;
    private long _published;
    private volatile bool _disposed;

    internal bool IsPending => _listeners is not null;

    internal T? Read(Action? refresh, Func<T, bool>? isCurrent = null)
    {
        dispatcher.VerifyAccess();
        if (_disposed || dispatcher.HasShutdownStarted) return null;
        if (_published != 0 && Stopwatch.GetElapsedTime(_published) < FreshFor)
        {
            if (_snapshot is not null && (isCurrent is null || isCurrent(_snapshot))) return _snapshot;
            if (_snapshot is null && (_worker is not { IsCompleted: false } || refresh is null)) return null;
            // A newer directory or playback event can supersede even a just-finished read.
            _published = 0;
            _snapshot = null;
        }

        var listeners = _listeners;
        if (listeners is null)
        {
            // A timeout can abandon the listeners but not cancel the COM call.
            // Do not queue another worker behind a stuck one.
            _listeners = listeners = [];
            if (_worker is not { IsCompleted: false }) _worker = RunScan(scan);
            _ = PublishAsync(_worker);
        }
        if (refresh is not null) listeners.Add(refresh);
        return null;
    }

    private static Task<T?> RunScan(Func<T?> read) => Task.Run(() =>
    {
        try { return read(); }
        catch (Exception ex)
        {
            Debug.WriteLine($"Player presence unavailable: {ex.GetType().Name}");
            return null;
        }
    });

    private async Task PublishAsync(Task<T?> work)
    {
        T? result = null;
        long started = Stopwatch.GetTimestamp();
        try { result = await work.WaitAsync(_timeout).ConfigureAwait(false); }
        catch (TimeoutException) { }
        if (_disposed || dispatcher.HasShutdownStarted) return;
        _ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            var listeners = _listeners;
            _listeners = null;
            if (_disposed || listeners is null) return;
            _published = Stopwatch.GetTimestamp();
            _snapshot = _timeout == Timeout.InfiniteTimeSpan || Stopwatch.GetElapsedTime(started, _published) <= _timeout
                ? result : null;
            if (_snapshot is null && !notifyUnavailable) return;
            foreach (var refresh in listeners)
            {
                if (_disposed) return;
                refresh();
            }
        }));
    }

    public void Dispose()
    {
        _disposed = true;
        _listeners = null;
        _snapshot = null;
    }
}
