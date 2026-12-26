using System.Diagnostics;
using System.Windows;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private static readonly long AnchorPollIntervalTicks = Stopwatch.Frequency / 4;

    private bool _workAreaAnchor;
    private TaskbarWindow? _anchorTaskbar;
    private TaskbarEdge? _anchorEdge;
    private long _lastAnchorRefreshTicks;

    private long _showRequest;
    private nint? _clickForeground;
    private nint? _passiveForeground;

    protected override void OnActivated(EventArgs e)
    {
        _passiveForeground = null;
        base.OnActivated(e);
    }

    // A card that never became active won't receive Deactivated. Reuse the tray's
    // existing outside-press notification and the anchor clock for app switches.
    private bool CanDismissPassivePanel => _passiveForeground.HasValue && !IsActive &&
        IsVisible && !_surfaceDisposed && !_isClosing && !KeepsPanelOpen && !_quickLaunchMenuOpen;

    internal void DismissPassivePanelOutside(int screenX, int screenY)
    {
        if (!CanDismissPassivePanel) return;
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == 0 || !NativeMethods.GetWindowRect(handle, out var bounds)) return;
        if (screenX >= bounds.Left && screenX < bounds.Right && screenY >= bounds.Top && screenY < bounds.Bottom)
            return;

        // The capsule toggles on release. Its width can change without moving the panel anchor.
        if (_anchorTaskbar is { CanAnchorPanel: true } taskbar)
        {
            try
            {
                if (taskbar.GetMediaBarScreenPhysicalBounds().ToRect().Contains(screenX, screenY)) return;
            }
            catch (InvalidOperationException) { _anchorTaskbar = null; }
        }
        RequestClose();
    }

    internal async Task ToggleFromClickAsync(TaskbarWindow taskbar, string monitorDeviceId, nint foreground)
    {
        if (!IsVisible)
        {
            long request = ++_showRequest;
            // Cold device templates and artwork can outlive the 120 ms tray reply.
            // Finish those while hidden, then check the host just before showing.
            SetTaskbarAnchor(taskbar);
            PreparePanelSurface();
            UiFreezeWatchdog.MarkPanel("ProbePreparedIndependent");
            long probeStarted = Environment.TickCount64;
            bool responsive = await taskbar.CheckPanelHostAsync();
            // A later click, another entry point or shutdown now owns the panel.
            if (request != _showRequest || _surfaceDisposed || _isClosing || IsVisible) return;
            if (!responsive || !taskbar.CanAnchorPanel || taskbar.GetMediaBarScreenPhysicalBounds() == default ||
                !string.Equals(taskbar.HostMonitorDeviceId, monitorDeviceId,
                    StringComparison.OrdinalIgnoreCase) || NativeMethods.GetForegroundWindow() != foreground)
            {
                if (!responsive)
                {
                    UiFreezeWatchdog.MarkPanel("PreparedHostRejected");
                    AppLogService.Current?.Info("PanelOpen", $"prepared host rejected waitMs={Environment.TickCount64 - probeStarted}");
                }
                // Never leave an unshown window in the factory cache with live subscriptions.
                Close();
                return;
            }
            _clickForeground = foreground;
        }
        ToggleNearTaskbar(taskbar, monitorDeviceId);
    }

    internal void ToggleNearTaskbar(TaskbarWindow taskbar, string monitorDeviceId, bool showOnly = false)
    {
        var bounds = taskbar.GetMediaBarScreenPhysicalBounds();
        if (bounds == default) return;
        SetTaskbarAnchor(taskbar);
        ToggleNearPhysical(bounds.ToRect(), monitorDeviceId, showOnly);
    }

    private void SetTaskbarAnchor(TaskbarWindow taskbar)
    {
        _workAreaAnchor = false;
        _anchorTaskbar = taskbar;
        _anchorEdge = taskbar.CurrentTaskbarEdge;
        _lastAnchorRefreshTicks = Stopwatch.GetTimestamp();
    }

    internal void ShowAtWorkArea(Rect work, string monitorDeviceId)
    {
        _anchorTaskbar = null;
        _workAreaAnchor = true;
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
        if (!IsVisible || _isClosing || _isResizing || _isSpringResetting || _anchorTaskbar is not { CanAnchorPanel: true } ||
            _targetMonitorDeviceId is null || _anchor is not { } current)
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
