using PixelPoint = System.Drawing.Point;
using PixelRect = System.Drawing.Rectangle;

namespace AFMediaBar.Classes.Services.Layout;

internal readonly record struct DesktopCardWorkArea(PixelRect Bounds, uint DpiX = 96, uint DpiY = 96);

internal static class DesktopCardPlacementPolicy
{
    // WPF can report Left/Top in the previous monitor's units during a DPI transition.
    // Persist system DIPs from the HWND rectangle, the same units WPF uses before creating the next HWND.
    internal static (double Left, double Top) Capture(PixelPoint origin, uint systemDpi)
    {
        double scale = Scale(systemDpi);
        return (Math.Round(origin.X / scale, 1), Math.Round(origin.Y / scale, 1));
    }

    internal static PixelPoint? Restore(double left, double top, uint systemDpi, IReadOnlyList<DesktopCardWorkArea> monitors)
    {
        PixelPoint? Project(uint dpiX, uint dpiY)
        {
            double x = Math.Round(left * Scale(dpiX));
            double y = Math.Round(top * Scale(dpiY));
            // Leave room for the HWND size when forming a native rectangle.
            return Math.Abs(x) <= int.MaxValue / 2 && Math.Abs(y) <= int.MaxValue / 2
                ? new PixelPoint((int)x, (int)y)
                : null;
        }

        var canonical = Project(systemDpi, systemDpi);
        if (canonical is not { } origin || monitors.Any(m => ContainsCardOrigin(m, origin)))
            return canonical;

        // Older versions could persist secondary-screen DIPs. Only reinterpret an off-screen
        // origin when that monitor's own transform puts the origin back inside its work area.
        foreach (var monitor in monitors)
            if (Project(monitor.DpiX, monitor.DpiY) is { } legacy && monitor.Bounds.Contains(legacy))
                return legacy;
        return canonical;
    }

    // Before the HWND exists, Width/Height still use the primary system DPI.
    // Restore the origin and the intended monitor's physical size together.
    internal static PixelRect WindowAt(PixelPoint origin, uint systemDpi,
        double widthDip, double heightDip, IReadOnlyList<DesktopCardWorkArea> monitors)
    {
        // A neighboring screen may contain only the transparent shadow. Compare
        // the fraction of the window on each display at that display's own scale.
        DesktopCardWorkArea owner = default;
        double best = 0;
        foreach (var m in monitors)
        {
            if (!ContainsCardOrigin(m, origin)) continue;
            double w = widthDip * Scale(m.DpiX), h = heightDip * Scale(m.DpiY);
            if (!(w > 0 && h > 0)) continue;
            var visible = (Math.Min(m.Bounds.Right, origin.X + w) - Math.Max(m.Bounds.Left, origin.X)) / w *
                          (Math.Min(m.Bounds.Bottom, origin.Y + h) - Math.Max(m.Bounds.Top, origin.Y)) / h;
            if (visible > best) (owner, best) = (m, visible);
        }
        return new PixelRect(origin.X, origin.Y,
            (int)Math.Round(widthDip * Scale(owner.DpiX > 0 ? owner.DpiX : systemDpi)),
            (int)Math.Round(heightDip * Scale(owner.DpiY > 0 ? owner.DpiY : systemDpi)));
    }

    private static bool ContainsCardOrigin(DesktopCardWorkArea m, PixelPoint origin)
    {
        // A shadow may overhang a docked edge while the card itself is fully visible.
        var work = m.Bounds;
        return origin.X >= work.Left - 32 * Scale(m.DpiX) && origin.Y >= work.Top - 32 * Scale(m.DpiY) &&
            origin.X < work.Right && origin.Y < work.Bottom;
    }

    // Preserve the local edge when swapping card shapes, including portrait screens left of the primary.
    internal static bool IsTemporarilyOffscreen(double left, double top, uint systemDpi,
        double widthDip, double heightDip, IReadOnlyList<DesktopCardWorkArea> monitors)
    {
        if (Restore(left, top, systemDpi, monitors) is not { } origin) return false;
        if (monitors.Count == 0) return true;
        var saved = WindowAt(origin, systemDpi, widthDip, heightDip, monitors);
        return FindRecoveryPosition(saved, widthDip, heightDip, monitors) is not null;
    }

    internal static PixelPoint Reflow(PixelRect window, double widthDip, double heightDip, DesktopCardWorkArea monitor)
    {
        var work = monitor.Bounds;
        if (work.Width <= 0 || work.Height <= 0)
            return window.Location;

        static int Align(int start, int end, int min, int max, int size)
        {
            int proposed = end > min + (max - min) * 0.55 ? end - size : start;
            return Math.Clamp(proposed, min, Math.Max(min, max - size));
        }

        return new PixelPoint(
            Align(window.Left, window.Right, work.Left, work.Right, (int)Math.Round(widthDip * Scale(monitor.DpiX))),
            Align(window.Top, window.Bottom, work.Top, work.Bottom, (int)Math.Round(heightDip * Scale(monitor.DpiY))));
    }

    // 判断真实工作区的物理像素交集，不把错位屏幕之间的空白当成可见屏幕。
    // Check actual work-area intersections in physical pixels, not the virtual desktop's bounding box.
    internal static PixelPoint? FindRecoveryPosition(
        PixelRect window, double widthDip, double heightDip, IReadOnlyList<DesktopCardWorkArea> monitors)
    {
        if (window.Width <= 0 || window.Height <= 0)
            return null;

        DesktopCardWorkArea? nearest = null;
        double bestDistance = double.PositiveInfinity;
        long bestOverlap = -1;
        foreach (var monitor in monitors)
        {
            var bounds = monitor.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
                continue;

            var overlap = PixelRect.Intersect(window, bounds);
            double scaleX = Scale(monitor.DpiX);
            double scaleY = Scale(monitor.DpiY);
            var minimumWidth = Math.Min(40 * scaleX, Math.Min(window.Width, bounds.Width));
            var minimumHeight = Math.Min(40 * scaleY, Math.Min(window.Height, bounds.Height));
            if (overlap.Width >= minimumWidth && overlap.Height >= minimumHeight)
                return null;

            var gapX = Math.Max(0, Math.Max((double)bounds.Left - window.Right, (double)window.Left - bounds.Right));
            var gapY = Math.Max(0, Math.Max((double)bounds.Top - window.Bottom, (double)window.Top - bounds.Bottom));
            var distance = gapX * gapX + gapY * gapY;
            long overlapArea = (long)overlap.Width * overlap.Height;
            if (distance < bestDistance || (distance == bestDistance && overlapArea > bestOverlap))
            {
                bestDistance = distance;
                bestOverlap = overlapArea;
                nearest = monitor;
            }
        }

        if (nearest is not { } target)
            return null;
        var work = target.Bounds;
        var targetScaleX = Scale(target.DpiX);
        var targetScaleY = Scale(target.DpiY);
        double width = widthDip * targetScaleX;
        double height = heightDip * targetScaleY;
        double x = Math.Max(work.Left, work.Right - width - 26 * targetScaleX);
        double maxY = Math.Max(work.Top, work.Bottom - height);
        double y = Math.Clamp(Math.Max(work.Top + 24 * targetScaleY, work.Bottom - height - 22 * targetScaleY),
            work.Top, maxY);
        return new PixelPoint((int)Math.Round(x), (int)Math.Round(y));
    }

    private static double Scale(uint dpi) => (dpi == 0 ? 96u : dpi) / 96.0;
}
