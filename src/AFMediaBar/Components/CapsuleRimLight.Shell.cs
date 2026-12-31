using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Components;

public sealed partial class CapsuleRimLight
{
    internal double HostCornerRadius { get; set; } = double.PositiveInfinity;
    private double _renderedRadius;
    private const double ShellBorderInset = 0.5;

    // Fill, keyline, and bloom clip share this instance even as the host resizes.
    /// <summary>底色、描边和光效共用的实时外轮廓。/ Live contour shared by fill, keyline and lighting.</summary>
    public StreamGeometry ShellGeometry { get; } = new();

    private CornerRadius? _corners;
    private Size _shellSize;
    private int _shellVersion;
    private const int MaxSteps = 16;
    private readonly Point[] _points = new Point[1 + 4 * (MaxSteps + 1)];
    private readonly double[] _distances = new double[1 + 4 * (MaxSteps + 1)];
    private int _lastPoint;

    // Use the same outline for the glass and the travelling light. Rebuild only for size or corner changes.
    private void Trace(Rect box, CornerRadius corners)
    {
        using var path = ShellGeometry.Open();
        double Limit(double r) => Math.Clamp(r - ShellBorderInset, 0, Math.Min(box.Width, box.Height) / 2);
        double tl = Limit(corners.TopLeft), tr = Limit(corners.TopRight);
        double bl = Limit(corners.BottomLeft), br = Limit(corners.BottomRight);
        _lastPoint = 0;
        _points[0] = new Point(box.Left + tl, box.Top);
        path.BeginFigure(_points[0], true, true);
        void Add(Point p)
        {
            double d = (p - _points[_lastPoint]).Length;
            if (d < 1e-7) return;
            _distances[_lastPoint + 1] = _distances[_lastPoint] + d;
            _points[++_lastPoint] = p;
        }
        void Turn(double x, double y, double r, double start)
        {
            // Keep the actual mask circular. Chords only parameterize the moving glint.
            var begin = new Point(x + r * Math.Cos(start), y + r * Math.Sin(start));
            path.LineTo(begin, true, true);
            if (r > 0)
                path.ArcTo(new Point(x - r * Math.Sin(start), y + r * Math.Cos(start)),
                    new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
            // At most 16 chords per quarter turn, including the exact endpoints.
            int steps = Math.Clamp((int)Math.Ceiling(Math.Sqrt(r) * 3), 1, MaxSteps);
            for (int i = 0; i <= steps; i++)
            {
                double a = start + i * Math.PI / (2 * steps);
                Add(new Point(x + r * Math.Cos(a), y + r * Math.Sin(a)));
            }
        }
        Turn(box.Right - tr, box.Top + tr, tr, -Math.PI / 2);
        Turn(box.Right - br, box.Bottom - br, br, 0);
        Turn(box.Left + bl, box.Bottom - bl, bl, Math.PI / 2);
        Turn(box.Left + tl, box.Top + tl, tl, Math.PI);
    }

    /// <summary>
    /// 按宿主胶囊实时尺寸同步外壳几何；即使外环光效宿主因关闭边光而 Collapsed，胶囊玻璃底与外框也始终紧贴主容器。
    /// Synchronizes the shared capsule shell geometry directly from the host dimensions so the glass fill, border, and clip
    /// track MainBorder 1:1 even when CapsuleRimBreathHost is collapsed with rim light disabled.
    /// </summary>
    internal void UpdateShellGeometry(Size size, CornerRadius? corners = null)
    {
        if (!double.IsFinite(size.Width) || !double.IsFinite(size.Height))
        {
            return;
        }

        double width = Math.Max(0, size.Width - 2 * ShellBorderInset);
        double height = Math.Max(0, size.Height - 2 * ShellBorderInset);
        var targetRect = new Rect(ShellBorderInset, ShellBorderInset, width, height);
        if (_shellSize == size && _corners == corners && _renderedRadius == HostCornerRadius) return;
        _renderedRadius = HostCornerRadius;
        _outsideClip = null;
        _shellSize = size;
        _corners = corners;
        _shellVersion++;
        if (corners is { } custom)
            Trace(targetRect, custom);
        else
        {
            _lastPoint = 0;
            double r = Math.Min(Math.Max(0, HostCornerRadius - ShellBorderInset), Math.Min(width, height) / 2);
            using var path = ShellGeometry.Open();
            path.BeginFigure(new Point(targetRect.Left + r, targetRect.Top), true, true);
            void Arc(double x, double y) => path.ArcTo(new Point(x, y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(targetRect.Right - r, targetRect.Top), true, true);
            Arc(targetRect.Right, targetRect.Top + r);
            path.LineTo(new Point(targetRect.Right, targetRect.Bottom - r), true, true);
            Arc(targetRect.Right - r, targetRect.Bottom);
            path.LineTo(new Point(targetRect.Left + r, targetRect.Bottom), true, true);
            Arc(targetRect.Left, targetRect.Bottom - r);
            path.LineTo(new Point(targetRect.Left, targetRect.Top + r), true, true);
            Arc(targetRect.Left + r, targetRect.Top);
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateShellGeometry(sizeInfo.NewSize, _corners);
    }

    private Point SampleShellEdge(double along, double straight, double radius, bool vertical,
        out Vector tangent, out double cap, out double bottom, out double leftCap)
    {
        if (_lastPoint > 0)
        {
            double length = _distances[_lastPoint];
            double d = along % length;
            if (d < 0) d += length;
            int i = Array.BinarySearch(_distances, 1, _lastPoint, d);
            if (i < 0) i = ~i;
            i = Math.Min(i, _lastPoint);
            tangent = _points[i] - _points[i - 1];
            tangent.Normalize();
            var p = _points[i - 1] + tangent * (d - _distances[i - 1]);
            cap = Math.Abs(tangent.Y);
            bottom = SmoothStep(0.32, 0.94, p.Y / _shellSize.Height);
            leftCap = tangent.Y < 0 ? tangent.Y * tangent.Y : 0;
            return p;
        }
        var point = SamplePerimeter(along, straight, radius, HostCornerRadius, out tangent, out cap);
        bottom = SmoothStep(0.32, 0.94, point.Y / (2 * radius));
        leftCap = tangent.Y < 0 ? tangent.Y * tangent.Y : 0;
        point += ShellBorderInset * new Vector(-tangent.Y, tangent.X);
        if (!vertical) return point;
        tangent = new Vector(-tangent.Y, tangent.X);
        return new Point(2 * radius - point.Y, point.X);
    }
}
