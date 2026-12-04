using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AFMediaBar.Components;

/// <summary>A diffuse album-tinted light pool without decorative orbit lines.
/// The parent owns motion; this component has no timers or rendering callbacks.</summary>
public sealed class RecordBackdrop : Control
{
    private readonly SmoothGlowRaster _raster = new();
    private const double DesignDiameter = 184;
    private static readonly Brush DefaultAccent = new SolidColorBrush(Color.FromRgb(183, 202, 219));
    private Color? _glowColor;
    private BitmapSource? _glow;
    private DpiScale _dpi;
    private Size _transformSize;
    private MatrixTransform? _transform;

    static RecordBackdrop()
    {
        DefaultAccent.Freeze();
        ForegroundProperty.OverrideMetadata(typeof(RecordBackdrop),
            new FrameworkPropertyMetadata(DefaultAccent, FrameworkPropertyMetadataOptions.AffectsRender));
        FocusableProperty.OverrideMetadata(typeof(RecordBackdrop), new FrameworkPropertyMetadata(false));
        IsHitTestVisibleProperty.OverrideMetadata(typeof(RecordBackdrop), new FrameworkPropertyMetadata(false));
    }

    protected override Size MeasureOverride(Size constraint) =>
        new(Math.Min(DesignDiameter, constraint.Width), Math.Min(DesignDiameter, constraint.Height));

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double diameter = Math.Min(RenderSize.Width, RenderSize.Height);
        if (!double.IsFinite(diameter) || diameter < 1) return;
        if (_transform is null || _transformSize != RenderSize)
        {
            _transformSize = RenderSize;
            double scale = diameter / DesignDiameter;
            _transform = new MatrixTransform(scale, 0, 0, scale,
                (RenderSize.Width - diameter) / 2, (RenderSize.Height - diameter) / 2);
            _transform.Freeze();
        }
        Brush accent = Foreground ?? DefaultAccent;
        Color color = accent is SolidColorBrush solid ? solid.Color : Colors.White;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        if (_glow is null || _glowColor != color || _dpi.DpiScaleX != dpi.DpiScaleX || _dpi.DpiScaleY != dpi.DpiScaleY)
        {
            _glowColor = color;
            _dpi = dpi;
            var glow = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.5), GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.5, RadiusY = 0.5
            };
            // 平滑收束亮边，不在唱片外缘留下线性光环的折点。
            // A soft shoulder fades with a continuous slope at both ends.
            for (int i = 0; i <= 24; i++)
            {
                double t = i / 24.0;
                double fade = 1 - t * t * t * (t * (t * 6 - 15) + 10);
                glow.GradientStops.Add(new GradientStop(
                    Color.FromScRgb((float)(color.A / 255.0 * 0.38 * fade), color.ScR, color.ScG, color.ScB),
                    0.62 + t * 0.38));
            }
            _glow = _raster.Create(glow, new Size(184, 184), new Rect(0, 0, 184, 184), dpi);
        }
        drawing.PushTransform(_transform);
        drawing.DrawImage(_glow, new Rect(0, 0, 184, 184));
        drawing.Pop();
    }

}
