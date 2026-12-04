using System.Windows.Controls;
using System.Windows.Media;

namespace AFMediaBar.Components;

/// <summary>Stationary vinyl, label seat and spindle bevel. The rotating label
/// stays clear; only the surrounding annulus carries the groove/reflection detail.</summary>
public sealed class RecordGlassDetail : Control
{
    private const double DesignDiameter = 152;
    public const double LabelInset = 17;
    public const double SpindleHoleRadius = 2.4;
    public static readonly DependencyProperty ShowSpindleProperty = DependencyProperty.Register(
        nameof(ShowSpindle), typeof(bool), typeof(RecordGlassDetail),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender,
            (control, _) => ((RecordGlassDetail)control)._drawing = null));

    public bool ShowSpindle
    {
        get => (bool)GetValue(ShowSpindleProperty);
        set => SetValue(ShowSpindleProperty, value);
    }

    private static readonly Brush VinylBody = Gradient(
        (0.00, Color.FromRgb(38, 41, 45)), (0.28, Color.FromRgb(14, 16, 19)),
        (0.61, Color.FromRgb(9, 11, 14)), (1.00, Color.FromRgb(31, 34, 38)));
    private static readonly Brush EdgeBevel = Gradient(
        (0.00, Color.FromArgb(96, 235, 239, 244)), (0.26, Color.FromArgb(35, 235, 239, 244)),
        (0.53, Color.FromArgb(5, 235, 239, 244)), (1.00, Color.FromArgb(47, 235, 239, 244)));
    private static readonly Brush LabelSeat = Gradient(
        (0.00, Color.FromArgb(70, 0, 0, 0)), (0.50, Color.FromArgb(35, 0, 0, 0)),
        (1.00, Color.FromArgb(24, 255, 255, 255)));
    private static readonly Brush GrooveDark = Brush(Color.FromArgb(94, 0, 0, 0));
    private static readonly Brush GrooveLight = Brush(Color.FromArgb(27, 227, 234, 241));
    // A broad studio reflection, clipped to the vinyl so the artwork keeps its colour.
    private static readonly Brush SatinReflection = Gradient(
        (0.00, Color.FromArgb(5, 220, 232, 244)), (0.27, Colors.Transparent),
        (0.40, Color.FromArgb(5, 226, 234, 244)), (0.47, Color.FromArgb(52, 226, 234, 244)),
        (0.53, Color.FromArgb(8, 226, 234, 244)), (0.66, Colors.Transparent),
        (1.00, Color.FromArgb(24, 226, 234, 244)));
    private static readonly Brush GrooveReflection = Gradient(
        (0.00, Colors.Transparent), (0.33, Color.FromArgb(64, 237, 242, 248)),
        (0.68, Color.FromArgb(31, 237, 242, 248)), (1.00, Colors.Transparent));
    private static readonly Brush HubShadow = Brush(Color.FromArgb(108, 0, 0, 0));
    private static readonly Brush HubLight = Gradient(
        (0.00, Color.FromArgb(12, 255, 255, 255)), (0.42, Color.FromArgb(8, 255, 255, 255)),
        (0.78, Color.FromArgb(112, 244, 240, 233)), (1.00, Color.FromArgb(55, 244, 240, 233)));

    private DrawingGroup? _drawing;
    private Geometry? _accentArc;
    private Size _drawingSize;
    private Brush? _accent;
    private readonly Pen _accentPen = new(Brushes.Transparent, 0.55);

    static RecordGlassDetail()
    {
        ForegroundProperty.OverrideMetadata(typeof(RecordGlassDetail),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
        FocusableProperty.OverrideMetadata(typeof(RecordGlassDetail), new FrameworkPropertyMetadata(false));
        IsHitTestVisibleProperty.OverrideMetadata(typeof(RecordGlassDetail), new FrameworkPropertyMetadata(false));
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double diameter = Math.Min(RenderSize.Width, RenderSize.Height);
        if (!double.IsFinite(diameter) || diameter < 16) return;
        if (_drawing is null || _drawingSize != RenderSize) BuildDrawing(diameter);
        drawing.DrawDrawing(_drawing);
        if (!ReferenceEquals(_accent, Foreground))
        {
            _accent = Foreground;
            _accentPen.Brush = Foreground ?? Brushes.Transparent;
        }
        drawing.PushOpacity(0.22);
        drawing.DrawGeometry(null, _accentPen, _accentArc);
        drawing.Pop();
    }

    private void BuildDrawing(double diameter)
    {
        _drawingSize = RenderSize;
        double scale = diameter / DesignDiameter;
        double radius = diameter / 2;
        double labelRadius = radius - LabelInset * scale;
        Point centre = new(RenderSize.Width / 2, RenderSize.Height / 2);
        var drawing = new DrawingGroup();
        using (DrawingContext context = drawing.Open())
        {
            // Printed cover and vinyl meet with a slight overlap, avoiding a
            // bright one-pixel seam on white artwork at fractional DPI scales.
            var annulus = new CombinedGeometry(GeometryCombineMode.Exclude,
                new EllipseGeometry(centre, radius - 0.25 * scale, radius - 0.25 * scale),
                new EllipseGeometry(centre, labelRadius - 0.2 * scale, labelRadius - 0.2 * scale));
            annulus.Freeze();
            context.DrawGeometry(VinylBody, null, annulus);
            context.DrawGeometry(SatinReflection, null, annulus);
            Ring(context, EdgeBevel, 0.8 * scale, centre, radius - 0.65 * scale);
            Ring(context, GrooveDark, 0.65 * scale, centre, radius - 1.65 * scale);
            Ring(context, LabelSeat, 0.65 * scale, centre, labelRadius - 0.1 * scale);

            // The grooves sit inside the dark material, with one coherent pool
            // of reflected light. They never run over the album label.
            for (double inset = 3; inset < LabelInset - 1.2; inset += 0.95)
            {
                double grooveRadius = radius - inset * scale;
                Ring(context, GrooveDark, 0.30 * scale, centre, grooveRadius);
                Ring(context, GrooveLight, 0.22 * scale, centre, grooveRadius - 0.38 * scale);
                context.DrawGeometry(null, Pen(GrooveReflection, 0.38 * scale), Arc(centre, grooveRadius, -153, -54));
                context.DrawGeometry(null, Pen(GrooveReflection, 0.23 * scale), Arc(centre, grooveRadius, 28, 105));
            }
            if (ShowSpindle)
            {
                double hole = SpindleHoleRadius * scale;
                // A small pressed lip, without the former large target-like hub.
                Ring(context, HubShadow, 1.15 * scale, centre, hole + 0.95 * scale);
                Ring(context, HubLight, 0.6 * scale, centre, hole + 0.36 * scale);
            }
        }
        drawing.Freeze();
        _drawing = drawing;
        _accentArc = Arc(centre, radius - 1.05 * scale, 20, 68);
    }

    private static void Ring(DrawingContext drawing, Brush brush, double width, Point centre, double radius) =>
        drawing.DrawEllipse(null, Pen(brush, width), centre, radius, radius);

    private static Geometry Arc(Point centre, double radius, double start, double end)
    {
        Point At(double angle) => new(centre.X + Math.Cos(angle * Math.PI / 180) * radius,
            centre.Y + Math.Sin(angle * Math.PI / 180) * radius);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(At(start), false, false);
            context.ArcTo(At(end), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    private static Pen Pen(Brush brush, double width)
    {
        var pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    private static Brush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Brush Gradient(params (double Offset, Color Color)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.12, 0), EndPoint = new Point(0.88, 1) };
        foreach (var stop in stops) brush.GradientStops.Add(new GradientStop(stop.Color, stop.Offset));
        brush.Freeze();
        return brush;
    }
}
