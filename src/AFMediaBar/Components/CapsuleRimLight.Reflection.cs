using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AFMediaBar.Components;

public sealed partial class CapsuleRimLight
{
    private readonly record struct StampSpec(double Lag, double Weight, double DepthScale);
    private sealed record ReflectionLayer(DrawingGroup Group, MatrixTransform Transform, StampSpec Spec);

    // Overlapping arc-following stations keep both the crisp inner bevel and its rooted
    // frosted-glass sheet continuous around straight rails and tight semicircular caps.
    private static readonly StampSpec[] BevelSpecs =
    [
        new(-0.04, 0.52, 0.88),
        new(0.18, 0.94, 0.98),
        new(0.40, 1.00, 1.00),
        new(0.62, 0.84, 0.98),
        new(0.84, 0.65, 0.94),
        new(1.06, 0.48, 0.90),
        new(1.28, 0.34, 0.85),
        new(1.50, 0.21, 0.80),
        new(1.72, 0.11, 0.74)
    ];

    private static readonly StampSpec[] SheetSpecs =
    [
        new(0.04, 0.42, 0.80),
        new(0.31, 0.90, 0.98),
        new(0.58, 1.00, 1.06),
        new(0.85, 0.82, 1.02),
        new(1.12, 0.60, 0.94),
        new(1.39, 0.38, 0.84),
        new(1.66, 0.19, 0.72)
    ];

    private static readonly BitmapSource BevelTexture = CreateEdgeTexture(128, 64, 0.12, 4.2, 2.2);
    private static readonly BitmapSource SheetTexture = CreateEdgeTexture(128, 96, 0.10, 1.25, 1.45);

    private readonly ReflectionLayer[] _sheetLayers;
    private readonly ReflectionLayer[] _bevelLayers;
    private double _reflectionEnergy = 0.5;
    public DrawingBrush SurfaceReflectionMask { get; }
    public DrawingBrush WireframeLightBrush { get; }
    public DrawingBrush InnerBreathBrush { get; }

    public CapsuleRimLight()
    {
        _headSpot.Children.Add(new GeometryDrawing(GlintFeather, null, _headFootprint));
        var reflection = new DrawingGroup();
        _sheetLayers = CreateLayers(reflection, SheetTexture, SheetSpecs);
        _bevelLayers = CreateLayers(reflection, BevelTexture, BevelSpecs);
        SurfaceReflectionMask = new DrawingBrush(reflection)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.Fill,
            Opacity = 0
        };
        WireframeLightBrush = new DrawingBrush(_wireframeOverlay)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.Fill
        };
        InnerBreathBrush = new DrawingBrush(_innerBreathOverlay)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.Fill
        };
    }

    private static ReflectionLayer[] CreateLayers(DrawingGroup parent, BitmapSource texture, StampSpec[] specs)
    {
        var layers = new ReflectionLayer[specs.Length];
        for (int i = 0; i < specs.Length; i++)
        {
            var transform = new MatrixTransform();
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawImage(texture, new Rect(-1, -1, 2, 2));
            }
            group.Transform = transform;
            group.Opacity = 0;
            parent.Children.Add(group);
            layers[i] = new ReflectionLayer(group, transform, specs[i]);
        }
        return layers;
    }

    private void PositionSurfaceReflection(double radius, double straight, double distance, double trailScale)
    {
        var bounds = new Rect(RenderSize);
        if (radius <= 0 || trailScale <= 0.001 || bounds.Width <= 0 || bounds.Height <= 0 || !double.IsFinite(SourcePosition))
        {
            SurfaceReflectionMask.Opacity = 0;
            return;
        }
        // Match the fixed Extent-padded interior surface to keep the reflection registered with the glass.
        var paintBounds = new Rect(-Extent, -Extent, bounds.Width + 2 * Extent, bounds.Height + 2 * Extent);
        if (SurfaceReflectionMask.Viewbox != paintBounds) SurfaceReflectionMask.Viewbox = paintBounds;

        bool vertical = ActualHeight > ActualWidth;
        bool dark = IsDarkTheme;
        double energy = Math.Clamp(_reflectionEnergy, 0, 1);
        double phase = _orbitPhase * 2 * Math.PI;
        double breath = 0.5 + 0.5 * Math.Sin(phase - 0.6);

        // The inner light sheet is rooted directly to the fixed bevel lip: it opens across
        // the straight face with music, gathers cleanly along both rounded shoulders
        // without detaching into a floating hook, and rests calmly along the bottom rail.
        double sheetBaseDepth = radius * (dark
            ? 0.46 + 0.30 * energy + 0.08 * breath
            : 0.24 + 0.12 * energy + 0.03 * breath);
        double kineticSheetBoost = IsKineticStage ? (dark ? 1.14 : 1.08) : 1.0;
        double sheetBaseOpacity = (dark ? 0.245 : 0.068) * kineticSheetBoost * (0.68 + 0.46 * energy) * (0.88 + 0.12 * breath);

        foreach (var layer in _sheetLayers)
        {
            var spec = layer.Spec;
            var edge = SampleShellEdge(
                distance - spec.Lag * trailScale, straight, radius, vertical,
                out var tangent, out double cap, out double bottom, out double leftCap);

            // Let the trailing reflection stretch along the rail and narrow around the cap.
            double halfWidth = trailScale * (0.78 + 0.16 * spec.Lag - 0.24 * cap);
            double depth = sheetBaseDepth * spec.DepthScale * (1 - 0.56 * cap) * (1 - 0.52 * bottom);
            PlaceEdgeStamp(layer.Transform, edge, tangent, halfWidth, depth, depth * 0.08);
            layer.Group.Opacity = sheetBaseOpacity * spec.Weight * (1 - 0.48 * cap) * (1 - 0.68 * bottom) * (1 - 0.14 * leftCap);
        }

        double bevelBaseDepth = radius * (dark ? 0.25 : 0.22) * (0.94 + 0.12 * energy);
        double kineticBevelBoost = IsKineticStage ? 1.12 : 1.0;
        double bevelBaseOpacity = (dark ? 0.30 : 0.27) * kineticBevelBoost * (0.88 + 0.18 * energy);

        foreach (var layer in _bevelLayers)
        {
            var spec = layer.Spec;
            var edge = SampleShellEdge(
                distance - spec.Lag * trailScale, straight, radius, vertical,
                out var tangent, out double cap, out double bottom, out double leftCap);

            double halfWidth = trailScale * (0.56 - 0.08 * cap);
            double depth = bevelBaseDepth * spec.DepthScale * (1 - 0.22 * cap) * (1 - 0.18 * bottom);
            PlaceEdgeStamp(layer.Transform, edge, tangent, halfWidth, depth, depth * 0.10);
            layer.Group.Opacity = bevelBaseOpacity * spec.Weight * (1 + 0.14 * cap) * (1 - 0.30 * bottom) * (1 - 0.08 * leftCap);
        }

        SurfaceReflectionMask.Opacity = VocalFlow * (dark
            ? 0.80 + 0.16 * energy
            : 0.48 + 0.10 * energy);

        static void PlaceEdgeStamp(MatrixTransform transform, Point edge, Vector tangent, double halfWidth, double depth, double overhang)
        {
            var inward = new Vector(-tangent.Y, tangent.X);
            double halfDepth = 0.5 * (depth + overhang);
            var centre = edge + 0.5 * (depth - overhang) * inward;
            transform.Matrix = new Matrix(
                halfWidth * tangent.X, halfWidth * tangent.Y,
                halfDepth * inward.X, halfDepth * inward.Y,
                centre.X, centre.Y);
        }
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        if (edge0 == edge1) return x < edge0 ? 0 : 1;
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    // Monotonic rim-rooted alpha mask: peaks directly at the inner bevel lip and
    // dissolves cleanly inward and toward the longitudinal ends with static sub-LSB dither.
    private static BitmapSource CreateEdgeTexture(int width, int height, double peakT, double gaussianDecay, double endPower)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            double t = (y + 0.5) / height;
            double radial;
            if (t < peakT)
            {
                radial = SmoothStep(0, peakT, t);
            }
            else
            {
                double r = (t - peakT) / (1 - peakT);
                radial = Math.Exp(-gaussianDecay * r * r) * Math.Pow(1 - r, endPower);
            }

            for (int x = 0; x < width; x++)
            {
                double u = 2 * (x + 0.5) / width - 1;
                double uWindow = 1 - u * u;
                double along = Math.Exp(-0.5 * (u / 0.55) * (u / 0.55)) * uWindow * uWindow;
                double alpha = radial * along;
                byte a = 0;
                if (alpha > 0.0005)
                {
                    uint hash = unchecked((uint)(x * 374761393 + y * 668265263));
                    hash = (hash ^ (hash >> 13)) * 1274126177u;
                    a = (byte)Math.Clamp((int)Math.Floor(alpha * 255 + (hash & 255) / 255.0), 0, 255);
                }
                int i = (y * width + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = a;
                pixels[i + 3] = a;
            }
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
