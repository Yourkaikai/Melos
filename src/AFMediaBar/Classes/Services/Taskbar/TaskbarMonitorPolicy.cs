using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 任务栏归属依照 Shell 的物理边缘判断，不受胶囊排版方向或邻屏缩放影响。
/// Resolves a shell bar's physical edge independently of capsule layout and neighbouring display scales.
/// </summary>
internal static class TaskbarMonitorPolicy
{
    internal static LayoutOrientation PhysicalOrientation(RECT tray) =>
        tray.Bottom - tray.Top > tray.Right - tray.Left
            ? LayoutOrientation.Vertical
            : LayoutOrientation.Horizontal;

    // A hidden window can extend almost entirely onto an adjacent display. Among overlapping
    // displays, use the shell class, matching edge span and trigger strip before intersection area.
    internal static DisplayMonitorInfo? ResolveOwner(
        IReadOnlyList<DisplayMonitorInfo> monitors, RECT tray, bool? mainTaskbar)
    {
        if (monitors.Count == 1)
            return monitors[0];

        bool horizontal = PhysicalOrientation(tray) == LayoutOrientation.Horizontal;
        DisplayMonitorInfo? owner = null;
        (bool Span, bool Shell, bool Trigger, double Area) best = default;
        foreach (var monitor in monitors)
        {
            var bounds = monitor.MonitorArea;
            double width = Math.Min(bounds.Right, tray.Right) - Math.Max(bounds.Left, tray.Left);
            double height = Math.Min(bounds.Bottom, tray.Bottom) - Math.Max(bounds.Top, tray.Top);
            if (width <= 0 || height <= 0)
                continue;

            bool spansEdge = horizontal
                ? tray.Left == bounds.Left && tray.Right == bounds.Right
                : tray.Top == bounds.Top && tray.Bottom == bounds.Bottom;
            bool trigger = spansEdge && (horizontal ? height : width) <= TaskbarMotionPolicy.HiddenEdgePixels;
            var rank = (spansEdge, mainTaskbar == monitor.IsPrimary, trigger, width * height);
            if (owner is not null && rank.CompareTo(best) <= 0)
                continue;
            best = rank;
            owner = monitor;
        }
        return owner;
    }

    // Per-monitor WPF resolves the seed against the destination transform. Keep both
    // edges inside that monitor even for a hidden tray whose body lies on a neighbour.
    internal static Point InitialOrigin(RECT tray, Rect monitor, Size size, double primaryScale, double targetScale)
    {
        double scale = double.IsFinite(targetScale) && targetScale > 0 ? targetScale :
            double.IsFinite(primaryScale) && primaryScale > 0 ? primaryScale : 1;
        if (monitor.IsEmpty || monitor.Width <= 0 || monitor.Height <= 0)
            return new Point(tray.Left / scale, tray.Top / scale);

        static double Seed(double position, double start, double end, double length)
        {
            double padding = Math.Clamp((end - start - length) / 2, 0, 8);
            return Math.Clamp(position, start + padding, Math.Max(start + padding, end - length - padding));
        }
        return new Point(Seed(tray.Left, monitor.Left, monitor.Right, size.Width * scale) / scale,
            Seed(tray.Top, monitor.Top, monitor.Bottom, size.Height * scale) / scale);
    }
}
