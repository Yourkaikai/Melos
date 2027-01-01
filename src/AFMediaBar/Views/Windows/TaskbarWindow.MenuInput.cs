using System.Windows;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using static AFMediaBar.Classes.Interop.NativeMethods;
using Dock = AFMediaBar.Classes.Services.TaskbarDockService.DockBinding;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    // BUG-1466. The covering tray still gets the native click, so Windows can
    // dismiss the flyout. Only a press on the displayed Melos crop may carry an
    // action through that transition. Ordinary WPF clicks never use this path.
    private sealed record MenuPress(long Id, POINT Down, long At, long Opening, int SourceVersion,
        MenuFrameProcess Session, MenuFrame Frame, DependencyObject Target);

    private long _menuOpening, _lastMenuClick, _lastWpfPress;

    internal static bool IsMenuClick(long id, long currentId, long handledId, long wpfId,
        long elapsed, POINT down, POINT up, uint dpi)
    {
        if (id <= 0 || id != currentId || id == handledId || id == wpfId ||
            elapsed is < 0 or >= CapsuleCardGesture.HoldMs || dpi is < 96 or > 480) return false;
        long threshold = 4L * dpi;
        return Math.Abs((long)up.X - down.X) * 96 < threshold &&
            Math.Abs((long)up.Y - down.Y) * 96 < threshold;
    }

    // BUG-1467. Only answer our own shown child. Read the live cursor and
    // the same target as a click without invoking it or touching press state.
    private void ReplyToMenuCursor(nint source, nint surface, nint serial)
    {
        if (serial <= 0 || _independentDock is not { } dock || source != dock.Child ||
            !_shellBand.Holds(dock) || _menuFrame is not { } session || !session.OwnsSurface(surface) ||
            _coveredCrop is not { } frame || GetParent(surface) != dock.Tray || !IsWindowVisible(surface) ||
            !CanDrawMenuFrame(dock) || !GetCursorPos(out var point)) return;

        int pixel = MenuFrameCursor.Pixel(frame.Paint, point);
        if (pixel != 0 && MediaControl.MenuHit(point.X, point.Y) == null) pixel = 0;
        MenuFrameCursor.PostMessageW(surface, MenuFrameCursor.Reply, pixel, serial);
    }

    private MenuPress? ObserveMenuPress(Dock dock, POINT point, long pressId)
    {
        if (pressId <= 0 || !_shellBand.Holds(dock) || _menuFrame is not { IsShowing: true } session ||
            _coveredCrop is not { } frame || !DesktopPointerAvoidance.ContainsPointer(frame.Paint, point) ||
            !TryReadFrame(dock, out var current) || current != frame ||
            !TaskbarDockService.IsTrayElevatedBand(dock.Tray, dock.Child) ||
            GetAncestor(WindowFromPoint(point), GA_ROOT) != dock.Tray ||
            MediaControl.MenuHit(point.X, point.Y) is not { } hit) return null;

        return new MenuPress(pressId, point, Environment.TickCount64, _menuOpening,
            _mediaSessions.TransportSourceVersion, session, frame, hit);
    }

    private bool CompleteMenuPress(Dock dock, MenuPress press, POINT up, long currentId)
    {
        if (!IsMenuClick(press.Id, currentId, _lastMenuClick, _lastWpfPress,
                Environment.TickCount64 - press.At, press.Down, up, press.Frame.Dpi) ||
            _menuOpening != press.Opening || _menuFrame != press.Session ||
            _mediaSessions.TransportSourceVersion != press.SourceVersion ||
            _mediaBarLeftPressId == press.Id || _isDragPending || _isDragging || _leftWheelPress == press.Id ||
            !DesktopPointerAvoidance.ContainsPointer(press.Frame.Paint, up) ||
            !TryReadFrame(dock, out var current) || current != press.Frame) return false;

        // By button up, the original can already be back on top. Reject
        // pointers owned by any other popup or application.
        var root = GetAncestor(WindowFromPoint(up), GA_ROOT);
        if ((root != dock.Tray && root != dock.Child) ||
            MediaControl.MenuHit(up.X, up.Y) != press.Target) return false;
        _lastMenuClick = press.Id;
        _mediaBarLeftReleaseId = press.Id;
        try
        {
            if (!MediaControl.InvokeMenuHit(press.Target)) return false;
            ScheduleMenuPlayback(settle: true);
            return true;
        }
        finally { _mediaBarLeftReleaseId = 0; }
    }
}
