using System.Windows.Interop;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Views.Windows;

internal static class TaskbarPopupPlacement
{
    internal static TaskbarEdge ResolveAnchorEdge(Rect work, Rect anchor, TaskbarEdge? explicitEdge = null)
    {
        if (explicitEdge is { } edge)
            return edge;

        if (anchor.Right <= work.Left + 4)
            return TaskbarEdge.Left;

        if (anchor.Left >= work.Right - 4)
            return TaskbarEdge.Right;

        if (anchor.Bottom <= work.Top + 4)
            return TaskbarEdge.Top;

        if (anchor.Top >= work.Bottom - 4) return TaskbarEdge.Bottom;
        // With auto-hide the work area includes the tray icon itself.
        if (anchor.Width > 0 && anchor.Height > 0 && anchor.Width <= anchor.Height * 1.5)
        {
            double dx = Math.Min(anchor.Left - work.Left, work.Right - anchor.Right);
            double dy = Math.Min(anchor.Top - work.Top, work.Bottom - anchor.Bottom);
            if (Math.Min(dx, dy) <= Math.Max(16, anchor.Height))
                return dx < dy ? (anchor.Left - work.Left < work.Right - anchor.Right ? TaskbarEdge.Left : TaskbarEdge.Right)
                               : (anchor.Top - work.Top < work.Bottom - anchor.Bottom ? TaskbarEdge.Top : TaskbarEdge.Bottom);
        }

        if (anchor.Height > anchor.Width)
        {
            if (anchor.Left <= work.Left + 16)
                return TaskbarEdge.Left;

            if (anchor.Right >= work.Right - 16)
                return TaskbarEdge.Right;
        }

        return TaskbarEdge.Bottom;
    }

    // Anchor, work area, size and returned origin share physical desktop coordinates.
    internal static Point CalculateOrigin(Rect work, Rect anchor, Size popup, double gap, bool alignRight = false) =>
        CalculateOrigin(work, anchor, popup, gap, alignRight, edge: null);

    // Anchor, work area, size and returned origin share physical desktop coordinates.
    internal static Point CalculateOrigin(Rect work, Rect anchor, Size popup, double gap, bool alignRight, TaskbarEdge? edge)
    {
        var resolvedEdge = ResolveAnchorEdge(work, anchor, edge);
        double x;
        double y;
        switch (resolvedEdge)
        {
            case TaskbarEdge.Left:
                x = Math.Max(work.Left, anchor.Right) + gap;
                y = anchor.Top + (anchor.Height - popup.Height) / 2;
                break;

            case TaskbarEdge.Right:
                x = Math.Min(work.Right, anchor.Left) - popup.Width - gap;
                y = anchor.Top + (anchor.Height - popup.Height) / 2;
                break;

            case TaskbarEdge.Top:
                x = alignRight ? anchor.Right - popup.Width : anchor.Left + (anchor.Width - popup.Width) / 2;
                var below = anchor.Bottom + gap;
                y = below + popup.Height <= work.Bottom ? below : anchor.Top - popup.Height - gap;
                break;

            default:
                x = alignRight ? anchor.Right - popup.Width : anchor.Left + (anchor.Width - popup.Width) / 2;
                var above = anchor.Top - popup.Height - gap;
                y = above >= work.Top ? above : anchor.Bottom + gap;
                break;
        }

        return new Point(Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - popup.Width)),
                         Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - popup.Height)));
    }

    /// <summary>
    /// 按任务栏停靠边缘返回完整面板与弹窗的缩放原点，使展开动画始终从任务栏一侧推向桌面。
    /// Returns the scale-transform origin for a taskbar edge so popups and the full panel bloom outward from the taskbar toward the desktop.
    /// </summary>
    public static Point ResolveTransformOrigin(TaskbarEdge edge) => edge switch
    {
        TaskbarEdge.Top => new Point(0.5, 0),
        TaskbarEdge.Left => new Point(0, 0.5),
        TaskbarEdge.Right => new Point(1, 0.5),
        _ => new Point(0.5, 1)
    };

    internal static Point ResolveTransformOrigin(Rect work, Rect anchor, Point origin, bool alignRight, TaskbarEdge? edge = null) =>
        ResolveAnchorEdge(work, anchor, edge) switch
        {
            TaskbarEdge.Left => ResolveTransformOrigin(TaskbarEdge.Left),
            TaskbarEdge.Right => ResolveTransformOrigin(TaskbarEdge.Right),
            _ => new Point(alignRight ? 0.85 : 0.5, origin.Y < anchor.Top ? 1 : 0)
        };

    // Solve start = pivot * (expanded - collapsed). This also keeps a clamped
    // corner stationary on a monitor to the left or above the primary display.
    internal static Point PanelPivot(Rect anchor, Rect card, TaskbarEdge edge)
    {
        static double Along(double offset, double span, double seed) =>
            span <= seed + .01 ? .5 : Math.Clamp(offset / (span - seed), 0, 1);
        bool side = edge is TaskbarEdge.Left or TaskbarEdge.Right;
        return side
            ? new Point(edge == TaskbarEdge.Left ? 0 : 1, Along(anchor.Top - card.Top, card.Height, anchor.Height))
            : new Point(Along(anchor.Left - card.Left, card.Width, anchor.Width), edge == TaskbarEdge.Top ? 0 : 1);
    }

    internal static void PositionFlyout(Window window, FrameworkElement root, TrayIconBounds? bounds,
        double maximumWidth, double maximumHeight, bool alignRight, TaskbarEdge? edge = null)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var monitor = bounds is { } icon
            ? MonitorUtil.GetMonitorAt(new NativeMethods.POINT { X = (icon.Left + icon.Right) / 2, Y = (icon.Top + icon.Bottom) / 2 })
            : MonitorUtil.GetMonitor(handle);
        var work = monitor.workArea;
        if (handle == IntPtr.Zero || work.Width <= 0 || work.Height <= 0)
            return;

        var sx = Math.Max(1, monitor.dpiX / 96d);
        var sy = Math.Max(1, monitor.dpiY / 96d);
        window.MinWidth = Math.Min(window.MinWidth, work.Width / sx);
        window.MaxWidth = Math.Min(maximumWidth, work.Width / sx);
        window.MaxHeight = Math.Min(maximumHeight, work.Height / sy);
        window.UpdateLayout();
        var before = System.Windows.Media.VisualTreeHelper.GetDpi(window);
        var size = new Size(Math.Ceiling(window.ActualWidth * sx), Math.Ceiling(window.ActualHeight * sy));
        Point origin;
        if (bounds is { } target)
        {
            var anchor = target.ToRect();
            var resolvedEdge = ResolveAnchorEdge(work, anchor, edge);
            var gap = Math.Round(8 * (resolvedEdge is TaskbarEdge.Left or TaskbarEdge.Right ? sx : sy));
            origin = CalculateOrigin(work, anchor, size, gap, alignRight, resolvedEdge);
            root.RenderTransformOrigin = ResolveTransformOrigin(work, anchor, origin, alignRight, resolvedEdge);
        }
        else
        {
            origin = new Point(work.Left + Math.Max(0, (work.Width - size.Width) / 2),
                               work.Top + Math.Max(0, (work.Height - size.Height) / 2));
        }
        if (size.Width <= 0 || size.Height <= 0) return;
        NativeMethods.SetWindowPos(handle, -1, (int)Math.Round(origin.X), (int)Math.Round(origin.Y),
            (int)size.Width, (int)size.Height, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        if (window.IsVisible && System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX != before.DpiScaleX)
        {
            window.UpdateLayout();
            var actual = System.Windows.Media.VisualTreeHelper.GetDpi(window);
            if (actual.DpiScaleX != sx || actual.DpiScaleY != sy) return;
            size = new Size(Math.Ceiling(window.ActualWidth * sx), Math.Ceiling(window.ActualHeight * sy));
            if (bounds is { } current)
            {
                var anchor = current.ToRect();
                var resolved = ResolveAnchorEdge(work, anchor, edge);
                var gap = Math.Round(8 * (resolved is TaskbarEdge.Left or TaskbarEdge.Right ? sx : sy));
                origin = CalculateOrigin(work, anchor, size, gap, alignRight, resolved);
            }
            else origin = new Point(work.Left + Math.Max(0, (work.Width - size.Width) / 2),
                                    work.Top + Math.Max(0, (work.Height - size.Height) / 2));
            NativeMethods.SetWindowPos(handle, 0, (int)Math.Round(origin.X), (int)Math.Round(origin.Y),
                (int)size.Width, (int)size.Height, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
        }
    }
}
