using PixelPoint = System.Drawing.Point;
using PixelRect = System.Drawing.Rectangle;

namespace AFMediaBar.Classes.Services.Layout;

internal readonly record struct DesktopCardWorkArea(PixelRect Bounds, uint DpiX = 96, uint DpiY = 96);

internal static class DesktopCardPlacementPolicy
{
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
