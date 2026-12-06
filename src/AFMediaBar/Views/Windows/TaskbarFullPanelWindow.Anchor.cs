using System.Windows;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private Func<Rect>? _taskbarAnchorProvider;
    private TaskbarEdge? _anchorEdge;

    internal void ToggleNearTaskbar(TaskbarWindow taskbar, string monitorDeviceId, bool showOnly = false)
    {
        _anchorEdge = taskbar.CurrentTaskbarEdge;
        Rect GetAnchorPixels() => taskbar.GetMediaBarScreenPhysicalBounds().ToRect();
        ToggleNearPhysical(GetAnchorPixels(), monitorDeviceId, showOnly);
        if (IsVisible && !_isClosing) _taskbarAnchorProvider = GetAnchorPixels;
    }

    internal void ShowAtWorkArea(Rect work, string monitorDeviceId)
    {
        _taskbarAnchorProvider = null;
        _anchorEdge = null;
        var bottomCenter = new Rect(work.Left + work.Width / 2, work.Bottom, 1, 1);
        ToggleNearPhysical(bottomCenter, monitorDeviceId, showOnly: true);
    }

    // Keep the open panel rock-steady while listening — do NOT chase capsule primary-axis changes
    // every time a lyric line grows or shrinks. Only re-anchor if the taskbar itself relocates
    // along its cross axis or jumps far away (e.g., monitor switch or taskbar unlock drag).
    private void RefreshTaskbarAnchor()
    {
        if (!IsVisible || _isClosing || _taskbarAnchorProvider is null || _targetMonitorDeviceId is null || _anchor is not { } current)
            return;

        Rect next;
        try { next = _taskbarAnchorProvider(); }
        catch (InvalidOperationException) { _taskbarAnchorProvider = null; return; }
        if (next.IsEmpty || next.Width <= 0 || next.Height <= 0) return;

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        bool isVerticalAnchor = _anchorEdge is TaskbarEdge.Left or TaskbarEdge.Right;
        bool shouldReposition = isVerticalAnchor
            ? Math.Abs(next.Left - current.Left) > 4 * dpi.DpiScaleX ||
              Math.Abs(next.Right - current.Right) > 4 * dpi.DpiScaleX ||
              Math.Abs(next.Top - current.Top) > 140 * dpi.DpiScaleY
            : Math.Abs(next.Top - current.Top) > 4 * dpi.DpiScaleY ||
              Math.Abs(next.Bottom - current.Bottom) > 4 * dpi.DpiScaleY ||
              Math.Abs(next.Left - current.Left) > 140 * dpi.DpiScaleX;
        if (!shouldReposition) return;

        _anchor = next;
        PositionNear(next, _targetMonitorDeviceId);
    }
}
