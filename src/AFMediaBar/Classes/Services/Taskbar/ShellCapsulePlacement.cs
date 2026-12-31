using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 为系统菜单打开时的胶囊在任务栏内侧找一块同屏空位，全部使用屏幕物理像素。
/// Fits the temporary capsule beside its own taskbar in physical screen pixels while a shell menu is open.
/// </summary>
internal static class ShellCapsulePlacement
{
    // BUG-1451: the taskbar can be visible even when it occupies no work area (auto-hide).
    internal static TrayIconBounds? Find(TrayIconBounds monitor, TrayIconBounds work, TrayIconBounds tray,
        TrayIconBounds painted, TaskbarEdge edge, int gap, IReadOnlyList<TrayIconBounds> obstacles)
    {
        if (edge is not (TaskbarEdge.Top or TaskbarEdge.Bottom or TaskbarEdge.Left or TaskbarEdge.Right))
            return null;

        // Transposition makes the primary axis horizontal, including on a negative-origin display.
        bool vertical = edge is TaskbarEdge.Left or TaskbarEdge.Right;
        TrayIconBounds Transpose(TrayIconBounds r) => vertical ? new(r.Top, r.Left, r.Bottom, r.Right) : r;
        monitor = Transpose(monitor);
        work = Intersect(monitor, Transpose(work));
        tray = Intersect(monitor, Transpose(tray));
        painted = Transpose(painted);
        if (!Valid(monitor) || !Valid(work) || !Valid(tray) || !Valid(painted) ||
            tray.Bottom - tray.Top <= TaskbarMotionPolicy.HiddenEdgePixels || !Valid(Intersect(painted, tray)))
            return null;

        gap = Math.Max(0, gap);
        bool forward = edge is TaskbarEdge.Top or TaskbarEdge.Left;
        long anchor = forward ? Math.Max(work.Top, (long)tray.Bottom + gap) : Math.Min(work.Bottom, (long)tray.Top - gap);
        long room = forward ? work.Bottom - anchor : anchor - work.Top;
        if (room <= 0) return null;

        int width = painted.Right - painted.Left;
        int height = painted.Bottom - painted.Top;
        int depth = (int)Math.Min(height, room);
        var occupied = new List<TaskbarPrimaryRange>();
        TrayIconBounds? best = null;
        long bestArea = 0, bestDistance = long.MaxValue;

        // Reducing the depth can open a new slot only when we clear a menu's near edge.
        // Try those breakpoints instead of scanning every pixel or shrinking on the first collision.
        while (5L * depth >= 4L * height)
        {
            occupied.Clear();
            int nextDepth = 0;
            foreach (var obstacle in obstacles)
            {
                var menu = Intersect(monitor, Transpose(obstacle));
                if (!Valid(menu) || (forward ? (long)menu.Bottom + gap <= anchor : (long)menu.Top - gap >= anchor))
                    continue;
                long clearance = (forward ? menu.Top - anchor : anchor - menu.Bottom) - gap;
                if (clearance >= depth) continue;
                if (clearance > nextDepth) nextDepth = (int)clearance;
                occupied.Add(new(menu.Left - work.Left, menu.Right - work.Left));
            }

            var slots = TaskbarFreeRangeCalculator.Calculate(work.Right - work.Left, occupied, 0, gap);
            foreach (var slot in slots)
            {
                if (5L * slot.Length < 4L * width) continue;

                // Round the uniform fit outwards so a fractional pixel never cuts off the visual.
                int w = Math.Min(slot.Length, ScaleUpToPixel(width, depth, height));
                int h = Math.Min(depth, ScaleUpToPixel(height, w, width));
                int x = Math.Clamp(painted.Left + (width - w) / 2, work.Left + slot.Start, work.Left + slot.End - w);
                int y = (int)(forward ? anchor : anchor - h);
                long area = (long)w * h;
                long distance = Math.Abs(2L * x + w - painted.Left - painted.Right);
                if (area < bestArea || (area == bestArea && distance >= bestDistance)) continue;
                best = new(x, y, x + w, y + h);
                bestArea = area;
                bestDistance = distance;
            }
            if (bestArea == (long)width * height) break;
            depth = nextDepth;
        }
        return best is { } bounds ? Transpose(bounds) : null;
    }

    private static int ScaleUpToPixel(int length, int numerator, int denominator) =>
        (int)(((long)length * numerator + denominator - 1) / denominator);

    private static TrayIconBounds Intersect(TrayIconBounds a, TrayIconBounds b) =>
        new(Math.Max(a.Left, b.Left), Math.Max(a.Top, b.Top), Math.Min(a.Right, b.Right), Math.Min(a.Bottom, b.Bottom));

    private static bool Valid(TrayIconBounds r) =>
        (long)r.Right - r.Left is > 0 and <= int.MaxValue && (long)r.Bottom - r.Top is > 0 and <= int.MaxValue;
}
