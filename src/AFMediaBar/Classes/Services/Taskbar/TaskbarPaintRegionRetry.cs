using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>Tracks the paint region requested by one taskbar host.</summary>
internal sealed class TaskbarPaintRegionRetry(Func<IntPtr, IReadOnlyList<RECT>, bool> applyRegion)
{
    private readonly record struct Key(IntPtr Window, bool HasRect, int Left, int Top, int Right, int Bottom);
    private Key? _applied;

    internal void Invalidate() => _applied = null;

    internal bool HasConfirmedVisibleRegion(IntPtr window) =>
        _applied is { HasRect: true } applied && applied.Window == window;

    internal bool TryApply(IntPtr window, RECT rect, long nowMilliseconds)
    {
        if (window == IntPtr.Zero)
            return false;

        bool hasRect = rect.Right > rect.Left && rect.Bottom > rect.Top;
        var requested = hasRect
            ? new Key(window, true, rect.Left, rect.Top, rect.Right, rect.Bottom)
            : new Key(window, false, 0, 0, 0, 0);
        if (_applied == requested)
            return true;

        // Preserve the baseline behavior in the red test: an attempt is treated as applied.
        _applied = requested;
        return applyRegion(window, hasRect ? [rect] : []);
    }
}
