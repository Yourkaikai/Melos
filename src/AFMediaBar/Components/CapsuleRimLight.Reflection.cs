using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

public sealed partial class CapsuleRimLight
{
    private readonly record struct StampSpec(double Lag, double Weight, double DepthScale);

    private sealed class ReflectionLayer(DrawingGroup group, MatrixTransform transform, StampSpec spec)
    {
        public DrawingGroup Group { get; } = group;
        public MatrixTransform Transform { get; } = transform;
        public StampSpec Spec { get; } = spec;
        public Matrix LastMatrix;
        public double LastOpacity = -1;
    }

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

    private readonly ReflectionLayer[] _sheetLayers;
    private readonly ReflectionLayer[] _bevelLayers;
    private readonly RadialGradientBrush _reflectionSheetBrush = CreateReflectionStampBrush(0.85, 0.48, 0.14);
    private readonly RadialGradientBrush _reflectionBevelBrush = CreateReflectionStampBrush(1.00, 0.62, 0.18);
    private double _reflectionEnergy = 0.5;
    internal Rect ReadingDimRect { get; set; } = Rect.Empty;

    /// <summary>直接绘制于胶囊内层的玻璃反光矢量图组（零 DrawingBrush 离屏 D3D9 纹理分配）。 / Direct DrawingGroup for capsule inner surface reflection (zero DrawingBrush offscreen D3D9 tile texture allocation).</summary>
    public DrawingGroup SurfaceReflectionDrawing { get; }

    /// <summary>直接绘制于胶囊边线层的流光矢量图组（零 DrawingBrush 离屏 D3D9 纹理分配）。 / Direct DrawingGroup for capsule wireframe light (zero DrawingBrush offscreen D3D9 tile texture allocation).</summary>
    public DrawingGroup WireframeLightDrawing => _wireframeOverlay;

    /// <summary>直接绘制于胶囊内层的呼吸微光矢量图组（零 DrawingBrush 离屏 D3D9 纹理分配）。 / Direct DrawingGroup for capsule inner breath overlay (zero DrawingBrush offscreen D3D9 tile texture allocation).</summary>
    public DrawingGroup InnerBreathDrawing => _innerBreathOverlay;

    private Color? _lastReflectionTint;

    public CapsuleRimLight()
    {
        _tint.Changed += (_, _) => SyncFalloffBrushColors();
        _primaryOuterLayer = new CometStrokeLayer(_primaryCometDrawing);
        _primaryMidLayer = new CometStrokeLayer(_primaryCometDrawing);
        _primaryCoreLayer = new CometStrokeLayer(_primaryCometDrawing);
        _primarySpecLayer = new CometStrokeLayer(_primaryCometDrawing);
        _counterOuterLayer = new CometStrokeLayer(_counterCometDrawing);
        _counterCoreLayer = new CometStrokeLayer(_counterCometDrawing);
        _headOuterLayer = new CometStrokeLayer(_headCometDrawing);
        _headCoreLayer = new CometStrokeLayer(_headCometDrawing);
        _wirePrimaryOuterLayer = new CometStrokeLayer(_wireframeCometDrawing);
        _wirePrimaryCoreLayer = new CometStrokeLayer(_wireframeCometDrawing);
        _wireCounterLayer = new CometStrokeLayer(_wireframeCometDrawing);
        _wireHeadLayer = new CometStrokeLayer(_wireframeCometDrawing);
        SurfaceReflectionDrawing = new DrawingGroup { Opacity = 0 };
        _sheetLayers = CreateLayers(SurfaceReflectionDrawing, _reflectionSheetBrush, SheetSpecs);
        _bevelLayers = CreateLayers(SurfaceReflectionDrawing, _reflectionBevelBrush, BevelSpecs);
    }

    private static ReflectionLayer[] CreateLayers(DrawingGroup parent, Brush stampBrush, StampSpec[] specs)
    {
        var layers = new ReflectionLayer[specs.Length];
        var unitEllipse = new EllipseGeometry(new Point(0, -0.15), 1.0, 0.85);
        unitEllipse.Freeze();
        for (int i = 0; i < specs.Length; i++)
        {
            var transform = new MatrixTransform();
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawGeometry(stampBrush, null, unitEllipse);
            }
            group.Transform = transform;
            group.Opacity = 0;
            parent.Children.Add(group);
            layers[i] = new ReflectionLayer(group, transform, specs[i]);
        }
        return layers;
    }

    private static RadialGradientBrush CreateReflectionStampBrush(double a0, double a1, double a2)
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.25),
            GradientOrigin = new Point(0.5, 0.15),
            RadiusX = 0.52,
            RadiusY = 0.72,
            ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(a0 * 255), 255, 255, 255), 0.00));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(a1 * 255), 255, 255, 255), 0.36));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(a2 * 255), 255, 255, 255), 0.72));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.00));
        return brush;
    }

    private void SyncReflectionTint(Color tint)
    {
        if (_lastReflectionTint == tint)
            return;
        _lastReflectionTint = tint;
        UpdateStampTint(_reflectionSheetBrush, tint, 0.85, 0.48, 0.14);
        UpdateStampTint(_reflectionBevelBrush, tint, 1.00, 0.62, 0.18);
    }

    private static void UpdateStampTint(RadialGradientBrush brush, Color tint, double a0, double a1, double a2)
    {
        double baseA = tint.A / 255.0;
        var stops = new GradientStopCollection(4)
        {
            new(Color.FromArgb((byte)Math.Clamp(Math.Round(baseA * a0 * 255), 0, 255), tint.R, tint.G, tint.B), 0.00),
            new(Color.FromArgb((byte)Math.Clamp(Math.Round(baseA * a1 * 255), 0, 255), tint.R, tint.G, tint.B), 0.36),
            new(Color.FromArgb((byte)Math.Clamp(Math.Round(baseA * a2 * 255), 0, 255), tint.R, tint.G, tint.B), 0.72),
            new(Color.FromArgb(0, tint.R, tint.G, tint.B), 1.00)
        };
        stops.Freeze();
        brush.GradientStops = stops;
    }

    private double ReadingZoneAttenuation(Point edge)
    {
        if (ReadingDimRect.IsEmpty || ReadingDimRect.Width <= 0)
            return 1.0;
        bool vertical = ActualHeight > ActualWidth;
        double span = vertical ? ReadingDimRect.Height : ReadingDimRect.Width;
        double cx = (vertical ? ReadingDimRect.Top : ReadingDimRect.Left) + span * 0.5;
        double halfW = span * 0.5 + 30.0;
        double dx = Math.Abs((vertical ? edge.Y : edge.X) - cx) / Math.Max(1.0, halfW);
        return 0.42 + 0.58 * SmoothStep(0.55, 1.05, dx);
    }

    internal bool EfficiencyReflection { get; set; }

    internal static bool AllowsSurfaceReflection(PerformanceTierBudget budget, bool efficiencyOptIn) =>
        budget.AllowCapsuleSurfaceReflection ||
        (efficiencyOptIn && budget.Tier == HardwarePerformanceTier.Efficiency && budget.AllowContinuousMotion);

    private void PositionSurfaceReflection(double radius, double straight, double distance, double trailScale)
    {
        var bounds = new Rect(RenderSize);
        bool dark = IsDarkTheme;
        double energy = Math.Clamp(_reflectionEnergy, 0, 1);
        double targetSurfaceOpacity = VocalFlow * (dark
            ? 0.80 + 0.16 * energy
            : 0.48 + 0.10 * energy);

        if (!AllowsSurfaceReflection(HardwarePerformanceTierPolicy.CurrentBudget, EfficiencyReflection) ||
            targetSurfaceOpacity <= 0.002 ||
            radius <= 0 || trailScale <= 0.001 || bounds.Width <= 0 || bounds.Height <= 0 || !double.IsFinite(SourcePosition))
        {
            if (SurfaceReflectionDrawing.Opacity != 0)
                SurfaceReflectionDrawing.Opacity = 0;
            return;
        }

        bool vertical = ActualHeight > ActualWidth;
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

            double opacity = sheetBaseOpacity * spec.Weight * ReadingZoneAttenuation(edge) * (1 - 0.48 * cap) * (1 - 0.68 * bottom) * (1 - 0.14 * leftCap);
            if (Math.Abs(layer.LastOpacity - opacity) >= 0.0025)
            {
                layer.LastOpacity = opacity;
                layer.Group.Opacity = opacity;
            }
            if (opacity <= 0.002)
                continue;

            // Let the trailing reflection stretch along the rail and narrow around the cap.
            double halfWidth = trailScale * (0.78 + 0.16 * spec.Lag - 0.24 * cap);
            double depth = sheetBaseDepth * spec.DepthScale * (1 - 0.56 * cap) * (1 - 0.52 * bottom);
            PlaceEdgeStamp(layer, edge, tangent, halfWidth, depth, depth * 0.08);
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

            double opacity = bevelBaseOpacity * spec.Weight * ReadingZoneAttenuation(edge) * (1 + 0.14 * cap) * (1 - 0.30 * bottom) * (1 - 0.08 * leftCap);
            if (Math.Abs(layer.LastOpacity - opacity) >= 0.0025)
            {
                layer.LastOpacity = opacity;
                layer.Group.Opacity = opacity;
            }
            if (opacity <= 0.002)
                continue;

            double halfWidth = trailScale * (0.56 - 0.08 * cap);
            double depth = bevelBaseDepth * spec.DepthScale * (1 - 0.22 * cap) * (1 - 0.18 * bottom);
            PlaceEdgeStamp(layer, edge, tangent, halfWidth, depth, depth * 0.10);
        }

        if (Math.Abs(SurfaceReflectionDrawing.Opacity - targetSurfaceOpacity) >= 0.0025)
            SurfaceReflectionDrawing.Opacity = targetSurfaceOpacity;

        static void PlaceEdgeStamp(ReflectionLayer layer, Point edge, Vector tangent, double halfWidth, double depth, double overhang)
        {
            var inward = new Vector(-tangent.Y, tangent.X);
            double halfDepth = 0.5 * (depth + overhang);
            var centre = edge + 0.5 * (depth - overhang) * inward;
            var next = new Matrix(
                halfWidth * tangent.X, halfWidth * tangent.Y,
                halfDepth * inward.X, halfDepth * inward.Y,
                centre.X, centre.Y);
            if (AreMatricesClose(in layer.LastMatrix, in next))
                return;
            layer.LastMatrix = next;
            layer.Transform.Matrix = next;
        }

        static bool AreMatricesClose(in Matrix a, in Matrix b) =>
            Math.Abs(a.OffsetX - b.OffsetX) < 0.05 &&
            Math.Abs(a.OffsetY - b.OffsetY) < 0.05 &&
            Math.Abs(a.M11 - b.M11) < 0.03 &&
            Math.Abs(a.M12 - b.M12) < 0.03 &&
            Math.Abs(a.M21 - b.M21) < 0.03 &&
            Math.Abs(a.M22 - b.M22) < 0.03;
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        if (edge0 == edge1) return x < edge0 ? 0 : 1;
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}

/// <summary>
/// 直接在主渲染管线绘制 <see cref="DrawingGroup"/> 的轻量载体，避免 <see cref="DrawingBrush"/> 在胶囊动态拉伸时反复分配 D3D9 离屏纹理。
/// Lightweight direct host that draws a <see cref="DrawingGroup"/> onto the main WPF pass, eliminating intermediate D3D9 TileBrush VRAM allocations during dynamic capsule resizing.
/// </summary>
public sealed class DrawingGroupLayer : FrameworkElement
{
    /// <summary>要直接绘制的矢量图组。 / Vector drawing group rendered directly in <see cref="OnRender"/>.</summary>
    public static readonly DependencyProperty DrawingProperty = DependencyProperty.Register(
        nameof(Drawing),
        typeof(DrawingGroup),
        typeof(DrawingGroupLayer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>要直接绘制的矢量图组。 / Vector drawing group rendered directly in <see cref="OnRender"/>.</summary>
    public DrawingGroup? Drawing
    {
        get => (DrawingGroup?)GetValue(DrawingProperty);
        set => SetValue(DrawingProperty, value);
    }

    /// <summary>将矢量图组直接提交到保留式渲染树，后续对图组内部的增量更新由 WPF MIL 自动生效。 / Submits the drawing group directly to the retained render graph so subsequent mutations take effect without offscreen tile textures.</summary>
    protected override void OnRender(DrawingContext drawingContext)
    {
        if (Drawing is { } drawing)
        {
            drawingContext.DrawDrawing(drawing);
        }
    }
}
