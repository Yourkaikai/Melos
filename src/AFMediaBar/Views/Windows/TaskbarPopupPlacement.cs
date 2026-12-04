using System.Windows.Interop;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Views.Windows;

internal static class TaskbarPopupPlacement
{
    // Anchor, work area, size and returned origin share physical desktop coordinates.
    internal static Point CalculateOrigin(Rect work, Rect anchor, Size popup, double gap, bool alignRight = false)
    {
        var x = alignRight ? anchor.Right - popup.Width : anchor.Left + (anchor.Width - popup.Width) / 2;
        var above = anchor.Top - popup.Height - gap;
        var y = above >= work.Top ? above : anchor.Bottom + gap;
        return new Point(Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - popup.Width)),
                         Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - popup.Height)));
    }

    internal static void PositionFlyout(Window window, FrameworkElement root, TrayIconBounds? bounds,
        double maximumWidth, double maximumHeight, bool alignRight)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var monitor = bounds is { } icon
            ? MonitorUtil.GetMonitorAt(new NativeMethods.POINT { X = (icon.Left + icon.Right) / 2, Y = (icon.Top + icon.Bottom) / 2 })
            : MonitorUtil.GetMonitor(handle);
        var work = monitor.workArea;
        if (handle == IntPtr.Zero || work.Width <= 0 || work.Height <= 0)
            return;

        var sx = monitor.dpiX / 96d;
        var sy = monitor.dpiY / 96d;
        window.MinWidth = Math.Min(window.MinWidth, work.Width / sx);
        window.MaxWidth = Math.Min(maximumWidth, work.Width / sx);
        window.MaxHeight = Math.Min(maximumHeight, work.Height / sy);
        window.UpdateLayout();
        var size = new Size(Math.Ceiling(window.ActualWidth * sx), Math.Ceiling(window.ActualHeight * sy));
        Point origin;
        if (bounds is { } target)
        {
            var anchor = target.ToRect();
            origin = CalculateOrigin(work, anchor, size, Math.Round(8 * sy), alignRight);
            root.RenderTransformOrigin = new Point(alignRight ? 0.85 : 0.5, origin.Y < anchor.Top ? 1 : 0);
        }
        else
        {
            origin = new Point(work.Left + Math.Max(0, (work.Width - size.Width) / 2),
                               work.Top + Math.Max(0, (work.Height - size.Height) / 2));
        }
        NativeMethods.SetWindowPos(handle, -1, (int)Math.Round(origin.X), (int)Math.Round(origin.Y), 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }
}
