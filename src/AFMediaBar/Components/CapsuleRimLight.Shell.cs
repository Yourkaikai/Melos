using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Components;

public sealed partial class CapsuleRimLight
{
    private const double ShellBorderInset = 0.5;

    // Fill, keyline, and bloom clip share this instance even as the host resizes.
    public RectangleGeometry ShellGeometry { get; } = new();

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        var size = sizeInfo.NewSize;
        double width = Math.Max(0, size.Width - 2 * ShellBorderInset);
        double height = Math.Max(0, size.Height - 2 * ShellBorderInset);
        ShellGeometry.Rect = new Rect(ShellBorderInset, ShellBorderInset, width, height);
        ShellGeometry.RadiusX = ShellGeometry.RadiusY = Math.Min(width, height) / 2;
    }

    private static Point SampleShellEdge(double along, double straight, double radius, bool vertical,
        out Vector tangent, out double cap, out double bottom, out double leftCap)
    {
        var point = SamplePerimeter(along, straight, radius, out tangent, out cap);
        bottom = SmoothStep(0.32, 0.94, point.Y / (2 * radius));
        leftCap = tangent.Y < 0 ? tangent.Y * tangent.Y : 0;
        point += ShellBorderInset * new Vector(-tangent.Y, tangent.X);
        if (!vertical) return point;
        tangent = new Vector(-tangent.Y, tangent.X);
        return new Point(2 * radius - point.Y, point.X);
    }
}
