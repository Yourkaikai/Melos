using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// Tracks the last successfully installed paint region for one UI-thread-owned taskbar host.
/// A failed replacement may have hidden the host via an empty safety region, so neither the old
/// nor the requested paint region is safe to advertise until the native adapter confirms success.
/// </summary>
internal sealed class TaskbarPaintRegionRetry(Func<IntPtr, IReadOnlyList<RECT>, bool> applyRegion)
{
    private readonly record struct Key(IntPtr Window, bool HasRect, int Left, int Top, int Right, int Bottom);
    private const int FirstRetryMilliseconds = 250;
    private const int SecondRetryMilliseconds = 750;
    private const int MaximumRetryMilliseconds = 1500; // same cadence as the existing position timer
    private Key? _applied;
    private IntPtr _window;
    private int _retryDelayMilliseconds;
    private long _lastRejectedAt;
    private int _generation;
    private bool _applying;

    // Invalidation requires reasserting the region, but repeated display/size events on the same
    // HWND must not reset its failure throttle. A genuinely new HWND gets a fresh budget.
    internal void Invalidate()
    {
        _applied = null;
        _generation++;
    }

    internal bool HasConfirmedVisibleRegion(IntPtr window) =>
        _applied is { HasRect: true } applied && applied.Window == window;

    internal bool TryApply(IntPtr window, RECT rect, long nowMilliseconds)
    {
        if (window == IntPtr.Zero || _applying)
            return false;

        if (_window != window)
        {
            _window = window;
            Invalidate();
            _retryDelayMilliseconds = 0;
        }

        bool hasRect = rect.Right > rect.Left && rect.Bottom > rect.Top;
        var requested = hasRect
            ? new Key(window, true, rect.Left, rect.Top, rect.Right, rect.Bottom)
            : new Key(window, false, 0, 0, 0, 0);
        if (_applied == requested)
            return true;

        // The caller supplies a monotonic time. Back off per HWND, not per rectangle, so live
        // resize cannot send new Win32 requests every frame when GDI is rejecting them.
        if (_retryDelayMilliseconds > 0 && nowMilliseconds - _lastRejectedAt < _retryDelayMilliseconds)
            return false;

        _applied = null;
        int generation = _generation;
        _applying = true;
        try
        {
            if (applyRegion(window, hasRect ? [rect] : []))
            {
                _retryDelayMilliseconds = 0;
                // SetWindowRgn can synchronously dispatch window-position messages. A reentrant
                // invalidation must not turn an old successful request into the current one.
                if (generation != _generation)
                    return false;

                _applied = requested;
                return true;
            }

            _lastRejectedAt = nowMilliseconds;
            _retryDelayMilliseconds = _retryDelayMilliseconds switch
            {
                0 => FirstRetryMilliseconds,
                FirstRetryMilliseconds => SecondRetryMilliseconds,
                _ => MaximumRetryMilliseconds
            };
            return false;
        }
        finally
        {
            _applying = false;
        }
    }
}
