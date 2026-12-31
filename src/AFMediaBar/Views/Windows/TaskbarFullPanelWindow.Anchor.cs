using System.Diagnostics;
using System.Windows;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Settings;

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
        if (PresentationSource.FromVisual(HeroDeck) is null) return;
        var bounds = new Rect(HeroDeck.PointToScreen(new Point()),
            HeroDeck.PointToScreen(new Point(HeroDeck.ActualWidth, HeroDeck.ActualHeight)));
        if (bounds.Contains(screenX, screenY))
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
        if (IsVisible && !_isClosing && !SettingsManager.Current.Interaction.CloseOnSecondClick) return;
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
        if (ToggleExistingMovedPanel(showOnly)) return;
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

    internal bool HasMovablePanel => IsVisible && !_isClosing && IsPanelPinned &&
        (_pinnedPlacement.HasValue || _panelGrab.HasValue);

    internal string? PinnedMonitorId => _pinnedPlacement?.DeviceId;

    // Settings or a capsule on the destination screen must not retarget the
    // return trip or create another panel. Only a host rebuild can change it.
    private bool ToggleExistingMovedPanel(bool showOnly)
    {
        if (!HasMovablePanel || _anchor is not { } current || _targetMonitorDeviceId is not { } source)
            return false;
        ToggleNearPhysical(current, source, showOnly);
        return true;
    }

    internal void RebindPanelAnchor(TaskbarWindow? taskbar)
    {
        if (taskbar is not null)
        {
            SetTaskbarAnchor(taskbar);
            _targetMonitorDeviceId = taskbar.HostMonitorDeviceId;
        }
        else
        {
            _anchorTaskbar = null;
            _anchorEdge = null;
            _workAreaAnchor = true;
        }
        RestorePanelAnchor();
    }

    private void RestorePanelAnchor()
    {
        if (_anchorTaskbar is { CanAnchorPanel: true } taskbar)
        {
            try
            {
                var bounds = taskbar.GetMediaBarScreenPhysicalBounds().ToRect();
                if (bounds is { Width: > 0, Height: > 0 })
                {
                    _anchor = bounds;
                    _anchorEdge = taskbar.CurrentTaskbarEdge;
                }
            }
            catch (InvalidOperationException)
            {
                _anchorTaskbar = null;
                _workAreaAnchor = true;
            }
        }
        RepositionPanelAfterResize();
    }

    internal void ShowAtWorkArea(Rect work, string monitorDeviceId)
    {
        if (ToggleExistingMovedPanel(showOnly: true)) return;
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
