using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

// These providers stop independent native polling whenever Windows has
// their session, including while a different player owns the display.
internal interface INativeSessionFallback
{
    void SetNativeSessionActive(bool active);
}

internal static class MediaProviderPolling
{
    // Stop may run between the caller's check and the CAS. Check eligibility
    // again after taking ownership. Only the worker disposes its own token.
    public static void Start(ref CancellationTokenSource? owner, Func<bool> allowed,
        Func<CancellationTokenSource, CancellationToken, Task> poll)
    {
        if (Volatile.Read(ref owner) is not null || !allowed()) return;
        var next = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref owner, next, null) is not null)
        {
            next.Dispose();
            return;
        }
        if (!allowed() || next.IsCancellationRequested)
        {
            Interlocked.CompareExchange(ref owner, null, next);
            next.Dispose();
            return;
        }
        _ = Task.Run(() => poll(next, next.Token), CancellationToken.None);
    }

    public static void Stop(ref CancellationTokenSource? owner)
    {
        var previous = Interlocked.Exchange(ref owner, null);
        try { previous?.Cancel(); }
        catch (ObjectDisposedException) { } // The worker already finished.
    }

    public static bool SameTrack(MediaSnapshot? active, MediaSnapshot expected) =>
        active is { IsConnected: true } && expected.IsConnected &&
        string.Equals(active.SourceId, expected.SourceId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(active.Title, expected.Title, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(active.Artist, expected.Artist, StringComparison.OrdinalIgnoreCase) &&
        (active.Duration <= 0 || expected.Duration <= 0 || Math.Abs(active.Duration - expected.Duration) < 2);
}
