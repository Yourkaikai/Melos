using System.Diagnostics;

namespace AFMediaBar.Classes.Services;

// Windows UI Automation can block inside a single provider call. Only the
// read-only walk runs on the worker. Never let it publish, click or retry.
internal sealed class QQMusicFooterReader
{
    private TaskCompletionSource? _reading;
    internal bool IsBusy => Volatile.Read(ref _reading) is not null;

    // Hover/press often precedes release by only one or two input frames. Give
    // the click priority before entering a synchronous accessibility provider.
    // A seek invalidates pending hover work even if it finishes before the timer.
    private int _seekGeneration;
    internal int SeekGeneration => Volatile.Read(ref _seekGeneration);
    internal void InvalidatePrewarm() => Interlocked.Increment(ref _seekGeneration);

    internal async Task<bool> WaitForHoverAsync(int generation)
    {
        await Task.Delay(125).ConfigureAwait(false);
        return generation == SeekGeneration && !IsBusy;
    }

    // Wait for the cancelled hover's current provider call, never for a new traversal.
    internal async Task<bool> WaitForReleaseAsync(TimeSpan budget)
    {
        if (Volatile.Read(ref _reading) is not { } pending) return true;
        try { await pending.Task.WaitAsync(budget).ConfigureAwait(false); }
        catch (TimeoutException) { return false; }
        return !IsBusy;
    }

    internal async Task<T> ReadAsync<T>(Func<Func<bool>, T> read, Func<bool> current, TimeSpan budget)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _reading, completion, null) is not null)
            throw new TimeoutException("footer reader busy");

        var started = Stopwatch.GetTimestamp();
        var expired = 0;
        bool InTime() => Volatile.Read(ref expired) == 0 && Stopwatch.GetElapsedTime(started) < budget;
        bool Continue() => InTime() && current();

        // A caller timing out must not free the slot while TXGui is still
        // servicing that call. The worker always releases its own slot.
        var work = Task.Run(() =>
        {
            try
            {
                if (!Continue()) return default;
                return read(Continue);
            }
            finally
            {
                Volatile.Write(ref _reading, null);
                completion.TrySetResult();
            }
        });

        try
        {
            var value = await work.WaitAsync(budget).ConfigureAwait(false);
            if (!InTime()) throw new TimeoutException("footer lookup expired");
            return current() ? value! : default!;
        }
        catch (TimeoutException timeout)
        {
            Volatile.Write(ref expired, 1);
            _ = work.ContinueWith(t => _ = t.Exception,
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            // WaitAsync's platform/localized message is not a stable diagnostic key.
            throw new TimeoutException("footer lookup expired", timeout);
        }
    }

    internal static bool Responsive(nint window, int pid) => BackgroundPlayerWindow.Responsive(window, pid);
}
