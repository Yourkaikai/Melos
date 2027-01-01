using AFMediaBar.Classes.Models.Layout;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services;
using static AFMediaBar.Classes.Interop.NativeMethods;
using Dock = AFMediaBar.Classes.Services.TaskbarDockService.DockBinding;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    private MenuFrameProcess? _menuFrame;
    private MenuFrame _menuReservation;
    private MenuFrame? _coveredCrop, _preparedCrop;
    private readonly FrameDelivery _delivery = new();
    private bool _renderingMenuFrame;
    private long _reserveAfter;
    private int _reserveFailures;

    // BUG-1461. A child may notice a return and a second open between two
    // dispatcher checks. Allow just one recheck in the same observed interval.
    internal sealed class FrameDelivery
    {
        private bool _submitted, _retried;
        internal bool CanSubmit => !_submitted;
        internal void Submitted() => _submitted = true;
        internal void Withdrawn()
        {
            if (!_submitted || _retried) return;
            _submitted = false;
            _retried = true;
        }
        internal void Reset() => _submitted = _retried = false;
    }

    private void ResetShellWatch()
    {
        _shellBand.Reset();
        DismissMenuFrame();
    }

    private void DismissMenuFrame()
    {
        StopMenuPlayback();
        _delivery.Reset();
        _coveredCrop = _preparedCrop = null;
        _menuFrame?.Dispose();
        _menuFrame = null;
        _menuReservation = default;
    }

    private bool CanDrawMenuFrame(Dock dock) =>
        _independentDock == dock && !HostUnavailable && !_isDragging &&
        !IsBackgroundPruned && !_fullscreenCoversTaskbar && !IsTaskbarPresentationSuspended &&
        IsVisible && MediaControl.IsVisible && CanPresentCapsule && !_hostActions.IsEnvironmentRecovering &&
        _lastAppliedPaintRegion is { HasRect: true } region && region.WindowHandle == dock.Child && dock.IsCurrent;

    private bool TryReadFrame(Dock dock, out MenuFrame frame)
    {
        frame = default;
        if (!CanDrawMenuFrame(dock) ||
            _lastAppliedPaintRegion is not { } clip || !MatchesNativePaintRegion(clip) ||
            !TryGetConfirmedTaskbarViewport(out var viewport) ||
            !GetWindowRect(dock.Child, out var host) || !IsChildRectAlignedWithTaskbar(host, viewport.ClientOnScreen) ||
            !GetWindowRect(dock.Tray, out var tray) || !_taskbarMotionState.LastRect.Equals(tray) ||
            !(viewport.DpiScale > 0) || Math.Abs(GetDpiForWindow(dock.Child) - 96 * viewport.DpiScale) > 1)
            return false;

        var paint = new RECT
        {
            Left = host.Left + clip.Left, Top = host.Top + clip.Top,
            Right = host.Left + clip.Right, Bottom = host.Top + clip.Bottom
        };
        frame = new MenuFrame(dock.Tray, dock.Child, Environment.ProcessId, dock.ProcessId,
            dock.ThreadId, GetDpiForWindow(dock.Child), tray, paint);
        return frame.IsValid;
    }

    // No button prediction. Use a verified ordinary placement on Win11, including
    // the first one after a DPI switch or display wake. Never render a standby image.
    private void ReserveMenuFrame(Dock dock)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || HoldingShell) return;
        if (_menuFrame != null)
        {
            if (_menuReservation.Tray == dock.Tray && _menuReservation.Source == dock.Child &&
                _menuReservation.TrayProcess == dock.ProcessId && _menuReservation.TrayThread == dock.ThreadId &&
                _menuReservation.Dpi == GetDpiForWindow(dock.Child)) return;
            DismissMenuFrame();
        }
        if (Environment.TickCount64 < _reserveAfter || !TryReadFrame(dock, out var frame) ||
            !MenuFrameHost.CanReserve(frame)) return;

        MenuFrameProcess? session = null;
        void Notify(bool withdrawn)
        {
            if (Dispatcher.HasShutdownStarted) return;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (HostUnavailable || session == null || _menuFrame != session || _independentDock != dock) return;
                if (withdrawn) _delivery.Withdrawn();
                if (withdrawn && !session.IsShowing) StopMenuPlayback();
                if (withdrawn && session.IsReady) _preparedCrop = null;
                if (session.IsShowing) ScheduleMenuPlayback(settle: true);
                if (_shellBand.Holds(dock)) QueueDockOrderRepair(dock);
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
        session = MenuFrameProcess.Reserve(frame, state =>
        {
            ReportFrame(state);
            if (state is "Reserved" or "Shown") Notify(false);
        }, () => Notify(true));
        _menuReservation = frame;
        _menuFrame = session;
        _ = ObserveFrameExitAsync(session);
    }

    // Never respawn on an elevated tray. A failed helper is retried by a later
    // normal placement only, with a cooldown for repeated startup failures.
    private async Task ObserveFrameExitAsync(MenuFrameProcess session)
    {
        await session.Completion.ConfigureAwait(false);
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_menuFrame != session) return;
            DismissMenuFrame();
            _reserveAfter = Environment.TickCount64 + (_reserveFailures++ == 0 ? 1500 : 60_000);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    // BUG-1464. The compatibility Start HWND can be hidden or lag behind the
    // XAML button row. Use the free edge only to save work, never to decide
    // whether to display. A missing hint or keyboard activation uses normal delivery.
    internal static bool NearStart(RECT tray, POINT point, int? freeEnd)
    {
        long width = (long)tray.Right - tray.Left, height = (long)tray.Bottom - tray.Top;
        if (height <= 0 || height >= width || !DesktopPointerAvoidance.ContainsPointer(tray, point)) return false;
        long x = (long)point.X - tray.Left;
        if (x < 2 * height) return true;
        return freeEnd is > 0 && freeEnd <= width / 2
            ? x >= freeEnd - 2 * height && x < freeEnd + 3 * height
            : x < width / 2 + height;
    }

    private void PrepareMenuFrame(Dock dock, POINT point)
    {
        if (HoldingShell || _menuFrame is not { IsReady: true }) return;
        var tray = _taskbarMotionState.LastRect;
        int? edge = _lastStableSafeRange is { Orientation: LayoutOrientation.Horizontal } slot &&
            slot.TaskbarHandle == dock.Tray && slot.PrimaryLength == tray.Right - tray.Left
            ? (slot.Measured ?? slot.Range).End : null;
        if (NearStart(tray, point, edge) && GetAncestor(WindowFromPoint(point), GA_ROOT) == dock.Tray)
            SubmitMenuFrame(dock, prepare: true);
    }

    private void TryShowMenuFrame(Dock dock)
    {
        if (!_delivery.CanSubmit || !_shellBand.Holds(dock)) return;
        if (_preparedCrop is { } prepared && _menuFrame is { IsReady: false })
        {
            // A prepaint may have been shown before the dispatcher observed the
            // transition. Revalidate before accounting for the covered interval.
            if (MenuFrameHost.StillCovered(prepared) && TryReadFrame(dock, out var current) && current == prepared)
            {
                _coveredCrop = prepared;
                _delivery.Submitted();
                _preparedCrop = null;
                ScheduleMenuPlayback(settle: true);
            }
            return;
        }
        SubmitMenuFrame(dock, prepare: false);
    }

    private void SubmitMenuFrame(Dock dock, bool prepare)
    {
        if (_renderingMenuFrame || _menuFrame is not { IsReady: true } session ||
            !TryReadFrame(dock, out var frame) || !frame.SameDock(_menuReservation) ||
            !(prepare ? MenuFrameHost.CanReserve(frame) : MenuFrameHost.StillCovered(frame))) return;

        _renderingMenuFrame = true;
        try
        {
            var pixels = RenderMenuFrame(WidgetCanvas, frame);
            if (pixels == null || _menuFrame != session || !TryReadFrame(dock, out var current) || current != frame)
                return;

            // If the press already became a menu while drawing, either deliver
            // immediately or leave the regular shell notification to try again.
            bool valid = prepare
                ? MenuFrameHost.CanReserve(frame) || MenuFrameHost.StillCovered(frame)
                : _shellBand.Holds(dock) && MenuFrameHost.StillCovered(frame);
            if (!valid) return;
            if (!session.TryPresent(frame with { AwaitMenu = prepare }, pixels)) return;

            _reserveFailures = 0;
            _preparedCrop = prepare ? frame : null;
            if (!prepare)
            {
                _coveredCrop = frame;
                _delivery.Submitted();
            }
        }
        catch (Exception)
        {
            // A visual tree can detach during a desktop change. Keep the original untouched.
            ReportFrame("Failed");
        }
        finally { _renderingMenuFrame = false; }
    }

    private static void ReportFrame(string state) =>
        AppLogService.Current?.Info("Taskbar", $"Dock frame: {state}");

    private static byte[]? RenderMenuFrame(FrameworkElement source, MenuFrame frame,
        RenderTargetBitmap? target = null, byte[]? buffer = null)
    {
        // The visual belongs to Melos. Never sample the desktop, Explorer or another app.
        var start = source.PointFromScreen(new Point(frame.Paint.Left, frame.Paint.Top));
        var end = source.PointFromScreen(new Point(frame.Paint.Right, frame.Paint.Bottom));
        var viewbox = new Rect(start, end);
        if (viewbox.IsEmpty || viewbox.Width <= 0 || viewbox.Height <= 0) return null;

        var brush = new VisualBrush(source)
        {
            AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = viewbox, Stretch = Stretch.Fill
        };
        try
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
                context.DrawRectangle(brush, null, new Rect(0, 0, frame.Width, frame.Height));
            target?.Clear();
            var image = target ?? new RenderTargetBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            var pixels = buffer ?? new byte[frame.ByteCount];
            image.CopyPixels(pixels, frame.Width * 4, 0);
            for (int alpha = 3; alpha < pixels.Length; alpha += 4)
                if (pixels[alpha] > 0) return pixels;
            return null;
        }
        finally { brush.Visual = null; }
    }
}
