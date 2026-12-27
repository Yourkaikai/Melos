using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Components;

public sealed partial class CapsuleRimLight
{
    internal double HostCornerRadius { get; set; } = double.PositiveInfinity;
    private const double ShellBorderInset = 0.5;

    // Fill, keyline, and bloom clip share this instance even as the host resizes.
    public RectangleGeometry ShellGeometry { get; } = new();

    /// <summary>
    /// 按宿主胶囊实时尺寸同步外壳几何；即使外环光效宿主因关闭边光而 Collapsed，胶囊玻璃底与外框也始终紧贴主容器。
    /// Synchronizes the shared capsule shell geometry directly from the host dimensions so the glass fill, border, and clip
    /// track MainBorder 1:1 even when CapsuleRimBreathHost is collapsed with rim light disabled.
    /// </summary>
    internal void UpdateShellGeometry(Size size)
    {
        if (!double.IsFinite(size.Width) || !double.IsFinite(size.Height))
        {
            return;
        }

        double width = Math.Max(0, size.Width - 2 * ShellBorderInset);
        double height = Math.Max(0, size.Height - 2 * ShellBorderInset);
        var targetRect = new Rect(ShellBorderInset, ShellBorderInset, width, height);
        double targetRadius = Math.Min(Math.Max(0, HostCornerRadius - ShellBorderInset), Math.Min(width, height) / 2);
        if (ShellGeometry.Rect != targetRect || Math.Abs(ShellGeometry.RadiusX - targetRadius) > 0.001)
        {
            ShellGeometry.Rect = targetRect;
            ShellGeometry.RadiusX = ShellGeometry.RadiusY = targetRadius;
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateShellGeometry(sizeInfo.NewSize);
    }

    private Point SampleShellEdge(double along, double straight, double radius, bool vertical,
        out Vector tangent, out double cap, out double bottom, out double leftCap)
    {
        var point = SamplePerimeter(along, straight, radius, HostCornerRadius, out tangent, out cap);
        bottom = SmoothStep(0.32, 0.94, point.Y / (2 * radius));
        leftCap = tangent.Y < 0 ? tangent.Y * tangent.Y : 0;
        point += ShellBorderInset * new Vector(-tangent.Y, tangent.X);
        if (!vertical) return point;
        tangent = new Vector(-tangent.Y, tangent.X);
        return new Point(2 * radius - point.Y, point.X);
    }
}
