using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace AFMediaBar.Views.Windows;

// The card's position belongs to this open panel. Its taskbar anchor continues to
// belong to the originating capsule, even after a drag to a different monitor.
internal readonly record struct PinnedPanelPlacement(string DeviceId, Point Center)
{
    internal static bool CanStart(bool visible, bool pinned, bool closing, bool resizing, bool resetting, bool busy) =>
        visible && pinned && !closing && !resizing && !resetting && !busy;

    internal static DisplayMonitorInfo? DropMonitor(IReadOnlyList<DisplayMonitorInfo> monitors, Point cursor)
    {
        DisplayMonitorInfo? closest = null;
        double best = double.PositiveInfinity;
        foreach (var monitor in monitors)
        {
            Rect bounds = monitor.MonitorArea;
            if (bounds.Width <= 0 || bounds.Height <= 0 || monitor.WorkArea.Width <= 0 || monitor.WorkArea.Height <= 0)
                continue;
            // Win32 pixel bounds are half-open, including on a negative-origin display.
            if (cursor.X >= bounds.Left && cursor.X < bounds.Right &&
                cursor.Y >= bounds.Top && cursor.Y < bounds.Bottom)
                return monitor;
            var delta = cursor - new Point(Math.Clamp(cursor.X, bounds.Left, bounds.Right),
                Math.Clamp(cursor.Y, bounds.Top, bounds.Bottom));
            if (delta.LengthSquared >= best) continue;
            best = delta.LengthSquared;
            closest = monitor;
        }
        return closest;
    }

    // Use the full stack (including notices) and the maximum shadow insets.
    // At every scale the visible card is inside the same, stationary resize envelope.
    internal static Rect Bounds(Rect work, double maxFit)
    {
        var (horizontal, top, bottom) = FullPanelResizePolicy.ComputeShadowMargins(maxFit);
        return new Rect(work.Left + horizontal, work.Top + top,
            Math.Max(0, work.Width - horizontal * 2), Math.Max(0, work.Height - top - bottom));
    }

    internal static PinnedPanelPlacement Drop(string deviceId, Rect work, Size size, double maxFit,
        Point cursor, Point grabFromTopRight)
    {
        Rect safe = Bounds(work, maxFit);
        static double Snap(double x, double low, double high) =>
            x <= low + FullPanelResizePolicy.PanelGap ? low :
            x >= high - FullPanelResizePolicy.PanelGap ? high : x;
        double left = Snap(cursor.X + grabFromTopRight.X - size.Width, safe.Left, safe.Right - size.Width);
        double top = Snap(cursor.Y - grabFromTopRight.Y, safe.Top, safe.Bottom - size.Height);
        return new(deviceId, new Point((left + size.Width / 2 - work.Left) / work.Width,
            (top + size.Height / 2 - work.Top) / work.Height));
    }

    internal Rect Card(Rect work, Size size, double maxFit)
    {
        Rect safe = Bounds(work, maxFit);
        double left = work.Left + work.Width * Center.X - size.Width / 2;
        double top = work.Top + work.Height * Center.Y - size.Height / 2;
        return new Rect(Math.Clamp(left, safe.Left, Math.Max(safe.Left, safe.Right - size.Width)),
            Math.Clamp(top, safe.Top, Math.Max(safe.Top, safe.Bottom - size.Height)), size.Width, size.Height);
    }
}

public partial class TaskbarFullPanelWindow
{
    private readonly record struct PanelGrab(nint Handle, Point Start, Vector WindowOffset, Point HeroInset, DpiScale Dpi);
    private readonly record struct PanelDrop(Point Cursor, Point HeroInset);
    private PanelGrab? _panelGrab;
    private bool _panelMoved;
    private PinnedPanelPlacement? _pinnedPlacement;

    private void PanelDragHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.LeftButton != MouseButtonState.Pressed ||
            !PinnedPanelPlacement.CanStart(IsVisible, IsPanelPinned, _isClosing || _surfaceDisposed,
                _isResizing, _isSpringResetting, _gpuResizeActive || _panelGrab.HasValue ||
                Mouse.Captured != null || _isSeeking || _isKeyboardSeeking || PanelMenuIsOpen ||
                _quickLaunchMenuOpen || DeviceCombo.IsDropDownOpen || FocusFlightTransitionWindow.IsFlightActive))
            return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0 || !NativeMethods.GetWindowRect(hwnd, out var rect) ||
            !NativeMethods.GetCursorPos(out var cursor)) return;
        var hero = e.GetPosition(HeroDeck);
        var dpi = VisualTreeHelper.GetDpi(this);
        if (!PanelDragHandle.CaptureMouse()) return;
        _panelGrab = new(hwnd, new(cursor.X, cursor.Y),
            new((cursor.X - rect.Left) / dpi.DpiScaleX, (cursor.Y - rect.Top) / dpi.DpiScaleY),
            new(HeroDeck.ActualWidth - hero.X, hero.Y), dpi);
        _panelMoved = false;
        e.Handled = true;
    }

    private void PanelDragHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (_panelGrab is not { } grab) return;
        e.Handled = true;
        if (e.LeftButton != MouseButtonState.Pressed || !IsPanelPinned)
        {
            EndPanelDrag(commit: IsPanelPinned);
            return;
        }
        if (!NativeMethods.GetCursorPos(out var cursor)) return;
        if (!_panelMoved &&
            Math.Abs(cursor.X - grab.Start.X) < SystemParameters.MinimumHorizontalDragDistance * grab.Dpi.DpiScaleX &&
            Math.Abs(cursor.Y - grab.Start.Y) < SystemParameters.MinimumVerticalDragDistance * grab.Dpi.DpiScaleY)
            return;

        // Move only the existing envelope. Cross-monitor DPI changes can arrive
        // during capture; rebuild layout once, at the final pointer position.
        _panelMoved = true;
        var dpi = VisualTreeHelper.GetDpi(this);
        NativeMethods.SetWindowPos(grab.Handle, 0,
            cursor.X - (int)Math.Round(grab.WindowOffset.X * dpi.DpiScaleX),
            cursor.Y - (int)Math.Round(grab.WindowOffset.Y * dpi.DpiScaleY), 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    private void PanelDragHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_panelGrab is null) return;
        e.Handled = true;
        EndPanelDrag(commit: true);
    }

    private void PanelDragHandle_LostMouseCapture(object sender, MouseEventArgs e) =>
        EndPanelDrag(commit: false);

    private void EndPanelDrag(bool commit, bool reposition = true)
    {
        if (_panelGrab is not { } grab) return;
        _panelGrab = null;
        if (PanelDragHandle.IsMouseCaptured) PanelDragHandle.ReleaseMouseCapture();
        // A native move invalidates even an otherwise identical cached envelope.
        if (_panelMoved) _lastEnvPhysW = -1;
        if (!reposition || _isClosing || _surfaceDisposed || !IsVisible) return;
        UpdateGearVisibility();
        if (commit && _panelMoved && IsPanelPinned && _anchor is { } anchor && NativeMethods.GetCursorPos(out var cursor))
        {
            Point point = new(cursor.X, cursor.Y);
            if (PinnedPanelPlacement.DropMonitor(_displayMonitorService.GetMonitors(), point) is { } screen)
            {
                PlacePanel(anchor, screen, new PanelDrop(point, grab.HeroInset));
                return;
            }
        }
        RepositionPanelAfterResize();
    }
}
