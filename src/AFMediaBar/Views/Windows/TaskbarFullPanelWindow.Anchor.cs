using System.Diagnostics;
using System.Windows;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private static readonly long AnchorPollIntervalTicks = Stopwatch.Frequency / 4;

    private TaskbarWindow? _anchorTaskbar;
    private TaskbarEdge? _anchorEdge;
    private long _lastAnchorRefreshTicks;

    internal void ToggleNearTaskbar(TaskbarWindow taskbar, string monitorDeviceId, bool showOnly = false)
    {
        _anchorEdge = taskbar.CurrentTaskbarEdge;
        _lastAnchorRefreshTicks = Stopwatch.GetTimestamp();
        ToggleNearPhysical(taskbar.GetMediaBarScreenPhysicalBounds().ToRect(), monitorDeviceId, showOnly);
        if (IsVisible && !_isClosing) _anchorTaskbar = taskbar;
    }

    internal void ShowAtWorkArea(Rect work, string monitorDeviceId)
    {
        _anchorTaskbar = null;
        _anchorEdge = null;
        _lastAnchorRefreshTicks = 0;
        var bottomCenter = new Rect(work.Left + work.Width / 2, work.Bottom, 1, 1);
        ToggleNearPhysical(bottomCenter, monitorDeviceId, showOnly: true);
    }

    // Keep the open panel rock-steady while listening — do NOT chase capsule primary-axis changes
    // every time a lyric line grows or shrinks. Only re-anchor if the taskbar itself relocates
    // along its cross axis or jumps far away (e.g., monitor switch or taskbar unlock drag).
    private void RefreshTaskbarAnchor()
    {
        if (!IsVisible || _isClosing || _isResizing || _isSpringResetting || _anchorTaskbar is null || _targetMonitorDeviceId is null || _anchor is not { } current)
            return;

        // Throttle taskbar geometry polling to 4Hz instead of 20Hz during active playback.
        long now = Stopwatch.GetTimestamp();
        if (_lastAnchorRefreshTicks != 0 && now - _lastAnchorRefreshTicks < AnchorPollIntervalTicks)
            return;
        _lastAnchorRefreshTicks = now;

        Rect next;
        try { next = _anchorTaskbar.GetMediaBarScreenPhysicalBounds().ToRect(); }
        catch (InvalidOperationException) { _anchorTaskbar = null; return; }
        if (next.IsEmpty || next.Width <= 0 || next.Height <= 0) return;

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var edge = _anchorTaskbar.CurrentTaskbarEdge;
        bool isVerticalAnchor = edge is TaskbarEdge.Left or TaskbarEdge.Right;
        bool shouldReposition = isVerticalAnchor
            ? Math.Abs(next.Left - current.Left) > 4 * dpi.DpiScaleX ||
              Math.Abs(next.Right - current.Right) > 4 * dpi.DpiScaleX ||
              Math.Abs(next.Top - current.Top) > 140 * dpi.DpiScaleY
            : Math.Abs(next.Top - current.Top) > 4 * dpi.DpiScaleY ||
              Math.Abs(next.Bottom - current.Bottom) > 4 * dpi.DpiScaleY ||
              Math.Abs(next.Left - current.Left) > 140 * dpi.DpiScaleX;
        if (!shouldReposition && edge == _anchorEdge) return;

        _anchorEdge = edge;
        _anchor = next;
        PositionNear(next, _targetMonitorDeviceId);
    }
}
