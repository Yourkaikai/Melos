using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

internal enum CapsuleRimMode
{
    Resting,
    Breathing,
    TransitioningToFlow,
    Flowing,
    TransitioningToBreath
}

/// <summary>
/// 用专辑封面色绘制胶囊边缘光，缓存透明度切片以复用光形。
/// Draws an album-tinted capsule rim and caches alpha slices so the light shape can be reused.
/// </summary>
public sealed partial class CapsuleRimLight : FrameworkElement
{
    public const double Extent = 10;
    public static readonly DependencyProperty AvailablePaintBoundsProperty = DependencyProperty.Register(
        nameof(AvailablePaintBounds), typeof(Rect), typeof(CapsuleRimLight),
        new FrameworkPropertyMetadata(Rect.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Host client bounds in this element's coordinates; empty leaves standalone previews unconstrained.</summary>
    public Rect AvailablePaintBounds
    {
        get => (Rect)GetValue(AvailablePaintBoundsProperty);
        set => SetValue(AvailablePaintBoundsProperty, value);
    }
    public static readonly DependencyProperty SourcePositionProperty = DependencyProperty.Register(
        nameof(SourcePosition), typeof(double), typeof(CapsuleRimLight),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender,
            (element, change) =>
            {
                var rim = (CapsuleRimLight)element;
                if (!double.IsFinite((double)change.NewValue)) rim.SurfaceReflectionMask.Opacity = 0;
            }));

    /// <summary>Actual artwork centre on the primary axis; NaN gives a quiet, unanchored surface.</summary>
    public double SourcePosition
    {
        get => (double)GetValue(SourcePositionProperty);
        set => SetValue(SourcePositionProperty, value);
    }
    public static readonly DependencyProperty IsDarkThemeProperty = DependencyProperty.Register(
        nameof(IsDarkTheme), typeof(bool), typeof(CapsuleRimLight),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsDarkTheme
    {
        get => (bool)GetValue(IsDarkThemeProperty);
        set => SetValue(IsDarkThemeProperty, value);
    }

    public static readonly DependencyProperty IsKineticStageProperty = DependencyProperty.Register(
        nameof(IsKineticStage), typeof(bool), typeof(CapsuleRimLight),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender,
            static (element, _) =>
            {
                var rim = (CapsuleRimLight)element;
                rim._kineticOrbitSpeed = KineticIdleSpeedMultiplier;
                rim._kineticTreble = 0;
            }));

    /// <summary>是否启用多频声光剧场的双色边光。 / Whether the Kinetic Stage's two rim highlights are active.</summary>
    public bool IsKineticStage
    {
        get => (bool)GetValue(IsKineticStageProperty);
        set => SetValue(IsKineticStageProperty, value);
    }

    // Concentric round-join strokes on the retained ShellGeometry reproduce the narrow
    // Gaussian rim falloff along the fixed glass edge (zero per-frame bitmaps).
    private static readonly (double Width, double Alpha)[] RimStrokeProfile =
    [
        (6.8, 0.035),
        (5.0, 0.060),
        (3.6, 0.100),
        (2.5, 0.150),
        (1.7, 0.210),
        (1.2, 0.240),
        (0.7, 0.180)
    ];
    internal const double OrbitSpeed = 64; // Mean DIPs per second over a full lap.
    private const double PhraseEntranceSeconds = 0.50;
    private const double PhraseExitSeconds = 0.56;
    private const double RestingHaloOpacity = 0.20;
    // Full pen widths in DIPs. Only the portion outside the 1-DIP glass edge is visible;
    // wider, gentler stops feather outward into atmospheric mist instead of hugging a sharp rim.
    private static readonly (double Width, double Alpha)[] HaloFalloff =
    [
        (11.0, 0.010), (8.8, 0.018), (6.8, 0.030), (5.2, 0.046),
        (3.8, 0.062), (2.6, 0.068), (1.6, 0.048)
    ];
    private const double KineticIdleSpeedMultiplier = 1.12;
    private static readonly Brush GlintFeather = CreateGlintFeather();
    private static readonly Brush WireframePearlCoreBrush = CreateFrozenBrush(Color.FromArgb(0x54, 0xFF, 0xFF, 0xFF));
    private static readonly Brush WireframeFlowHighlightBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly Brush WireframeCounterHighlightBrush = CreateFrozenBrush(Color.FromArgb(0x4C, 0xFF, 0xFF, 0xFF));
    private readonly EllipseGeometry _headFootprint = new();
    private readonly DrawingGroup _headSpot = new();
    private double _pointBeat;
    private double _tailLight;
    private double _wakeLength;
    // Lag and reach are measured in capsule diameters. Overlapping feathers follow
    // the arc itself, so the tail stays on the previous rail as the head turns.
    private sealed class TrailSample(double lag, double reach, double opacity)
    {
        public double Lag { get; } = lag;
        public double Reach { get; } = reach;
        public double BaseOpacity { get; } = opacity;
        public TranslateTransform Position { get; } = new();
        public EllipseGeometry Footprint { get; } = new();
        public DrawingGroup Light { get; } = new() { Opacity = 0 };
    }

    private readonly TrailSample[] _trail =
    [
        new(0.00, 0.36, 0.88),
        new(0.32, 0.42, 0.78),
        new(0.68, 0.46, 0.64),
        new(1.08, 0.48, 0.48),
        new(1.52, 0.50, 0.33),
        new(2.02, 0.52, 0.20),
        new(2.58, 0.52, 0.10)
    ];
    private readonly TrailSample[] _counterTrail =
    [
        new(0.00, 0.34, 0.54),
        new(0.38, 0.40, 0.42),
        new(0.82, 0.44, 0.28),
        new(1.32, 0.46, 0.16),
        new(1.88, 0.48, 0.08)
    ];
    internal double KineticMix { get; set; } = 1;
    internal CapsuleRimMode ActiveMode { get; private set; } = CapsuleRimMode.Resting;
    internal double MelodyBreathLevel { get; private set; }
    private readonly DrawingGroup _instrumentalLight = new() { Opacity = 0.34 };
    private readonly DrawingGroup _instrumentalHalo = new() { Opacity = RestingHaloOpacity };
    private readonly DrawingGroup _wireframeOverlay = new();
    private readonly DrawingGroup _wireframeBreathTint = new() { Opacity = 0.20 };
    private readonly DrawingGroup _wireframeBreathCore = new() { Opacity = 0.02 };
    private readonly DrawingGroup _innerBreathOverlay = new() { Opacity = 0.06 };
    private double _haloPresence = 1;
    private double _phraseProgress;
    internal double VocalFlow { get; private set; }
    private double _orbitPhase;
    private double? _phraseOrigin;
    private double _kineticOrbitSpeed = KineticIdleSpeedMultiplier;
    private double _kineticTreble;
    private readonly SolidColorBrush _tint = new(Colors.Transparent);
    private readonly SolidColorBrush _secondaryTint = new(Colors.Transparent);
    private Color? _targetColor;
    private Color? _targetSecondaryColor;
    private readonly CapsuleColorTransitions _colors = new();
    private (Rect Bounds, Size Size, double DpiX, double DpiY) _paintFadeKey;
    private Brush? _horizontalPaintFade, _verticalPaintFade;

    public Color AccentColor => _targetColor ?? Colors.Transparent;
    public Brush AccentBrush => _tint;
    public Color SecondaryAccentColor => _targetSecondaryColor ?? Colors.Transparent;
    public Brush SecondaryAccentBrush => _secondaryTint;

    /// <summary>设置剧场模式副高光的协调色。 / Sets the complementary hue for the Kinetic Stage's secondary highlight.</summary>
    public void SetSecondaryAccentColor(Color accent, bool animate)
    {
        _targetSecondaryColor = accent;
        _colors.Set(_secondaryTint, accent, animate && IsLoaded && IsVisible);
    }

    public void StopSecondaryColorTransition() => _colors.Finish(_secondaryTint);

    public void SetAccentColor(Color accent, bool animate)
    {
        _targetColor = accent;
        _colors.Set(_tint, accent, animate && IsLoaded && IsVisible);
    }

    public void StopColorTransition() => _colors.Finish(_tint);

    static CapsuleRimLight()
    {
        IsHitTestVisibleProperty.OverrideMetadata(typeof(CapsuleRimLight), new FrameworkPropertyMetadata(false));
        FocusableProperty.OverrideMetadata(typeof(CapsuleRimLight), new FrameworkPropertyMetadata(false));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateVisual();
    }

    // ActualWidth bindings can differ from the rounded layout slot by a fraction
    // of a DIP. FrameworkElement then clips all overdraw to a rectangle, cutting
    // the intended exterior light at both caps and along the bottom rail.
    protected override Geometry? GetLayoutClip(Size layoutSlotSize) =>
        ClipToBounds ? base.GetLayoutClip(layoutSlotSize) : null;

    protected override void OnRender(DrawingContext drawing)
    {
        double diameter = Math.Min(ActualWidth, ActualHeight);
        double length = Math.Max(ActualWidth, ActualHeight);
        if (diameter <= 0 || !double.IsFinite(length))
        {
            using (_wireframeOverlay.Open()) { }
            using (_innerBreathOverlay.Open()) { }
            return;
        }
        bool vertical = ActualHeight > ActualWidth;
        double crossSpace = vertical ? AvailablePaintBounds.Width : AvailablePaintBounds.Height;
        double reach = AvailablePaintBounds.IsEmpty ? Extent : Math.Clamp((crossSpace - diameter) / 2, 4, Extent);

        // The taskbar is often only a few pixels taller than the capsule. Let the
        // exterior light reach zero before the HWND clips it into a straight strip.
        // This masks decoration only; the body, lyrics and controls keep their size.
        GetPaintFades();
        if (_horizontalPaintFade is not null) drawing.PushOpacityMask(_horizontalPaintFade);
        if (_verticalPaintFade is not null) drawing.PushOpacityMask(_verticalPaintFade);

        double radius = diameter / 2;
        PositionGlint(length, radius);

        // Stroke the retained live ShellGeometry with concentric round-join pens anchored
        // to a fixed overdraw viewbox to keep the moving light registered to the keyline.
        var paintRect = new Rect(-Extent, -Extent, ActualWidth + 2 * Extent, ActualHeight + 2 * Extent);
        double strokeScale = (IsDarkTheme ? 1.0 : 0.74) * Math.Clamp(reach / 4.7, 0.75, 1.0);
        double alphaScale = IsDarkTheme ? 1.0 : 0.78;
        var shape = new DrawingGroup();
        using (var maskDrawing = shape.Open())
        {
            maskDrawing.DrawRectangle(Brushes.Transparent, null, paintRect);
            foreach (var (width, alpha) in RimStrokeProfile)
            {
                byte a = (byte)Math.Clamp(Math.Round(alpha * alphaScale * 255), 1, 255);
                var brush = new SolidColorBrush(Color.FromArgb(a, 255, 255, 255));
                brush.Freeze();
                var pen = new Pen(brush, Math.Max(0.5, width * strokeScale))
                {
                    LineJoin = PenLineJoin.Round
                };
                pen.Freeze();
                maskDrawing.DrawGeometry(null, pen, ShellGeometry);
            }
        }

        var shellBounds = new Rect(RenderSize);
        var haloFalloffMask = CreateSourceFalloffMask(shellBounds, vertical, SourcePosition, farAlpha: 0.22, reachFactor: 0.96);
        var rimFalloffMask = CreateSourceFalloffMask(shellBounds, vertical, SourcePosition, farAlpha: 0.05, reachFactor: 0.86);
        var catchlightFalloffMask = CreateSourceFalloffMask(shellBounds, vertical, SourcePosition, farAlpha: 0.00, reachFactor: 0.52);

        // The soft light occupies the desktop side of the keyline. Its falloff radiates
        // outward from the album cover and feathers softly toward the far end.
        using (var halo = _instrumentalHalo.Open())
        {
            var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(paintRect),
                new RectangleGeometry(new Rect(RenderSize), radius, radius));
            outside.Freeze();
            halo.PushClip(outside);
            halo.PushOpacityMask(haloFalloffMask);
            foreach (var (width, alpha) in HaloFalloff)
            {
                halo.PushOpacity(alpha * alphaScale);
                halo.DrawGeometry(null, new Pen(_tint, width) { LineJoin = PenLineJoin.Round }, ShellGeometry);
                halo.Pop();
            }
            halo.Pop();
            halo.Pop();
        }
        drawing.DrawDrawing(_instrumentalHalo);

        // Soft feathered directional rim glow instead of a uniform hard 360-degree stroke.
        using (var fixedLight = _instrumentalLight.Open())
        {
            fixedLight.PushOpacityMask(rimFalloffMask);
            foreach (var (width, alpha) in new[] { (3.2, 0.08), (1.9, 0.14), (1.0, 0.18) })
            {
                fixedLight.PushOpacity(alpha * alphaScale);
                fixedLight.DrawGeometry(null, new Pen(_tint, width) { LineJoin = PenLineJoin.Round }, ShellGeometry);
                fixedLight.Pop();
            }
            fixedLight.Pop();
        }
        drawing.DrawDrawing(_instrumentalLight);

        // A fixed viewbox keeps the travelling highlights in shell coordinates.
        // Playback moves the light samples along the fixed contour.
        var spots = new DrawingGroup();
        using (var light = spots.Open())
        {
            light.DrawRectangle(Brushes.Transparent, null, paintRect);
            light.DrawDrawing(_headSpot);
            foreach (var sample in _trail)
            {
                using (var spot = sample.Light.Open())
                    spot.DrawGeometry(GlintFeather, null, sample.Footprint);
                sample.Light.Transform = sample.Position;
                light.DrawDrawing(sample.Light);
            }
        }
        var spotsMask = new DrawingBrush(spots)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = paintRect,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = paintRect,
            Stretch = Stretch.Fill
        };
        var primaryShape = new DrawingGroup { OpacityMask = spotsMask };
        primaryShape.Children.Add(shape);
        var primaryMask = new DrawingBrush(primaryShape)
        {
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = paintRect, Stretch = Stretch.Fill
        };
        drawing.PushOpacityMask(primaryMask);
        drawing.DrawRectangle(_tint, null, paintRect);
        drawing.Pop();

        DrawingBrush? counterSpotsMask = null;
        if (IsKineticStage)
        {
            var counterSpots = new DrawingGroup();
            using (var counterLight = counterSpots.Open())
            {
                counterLight.DrawRectangle(Brushes.Transparent, null, paintRect);
                foreach (var sample in _counterTrail)
                {
                    using (var spot = sample.Light.Open())
                        spot.DrawGeometry(GlintFeather, null, sample.Footprint);
                    sample.Light.Transform = sample.Position;
                    counterLight.DrawDrawing(sample.Light);
                }
            }
            counterSpotsMask = new DrawingBrush(counterSpots)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = paintRect,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = paintRect,
                Stretch = Stretch.Fill
            };
            var counterShape = new DrawingGroup();
            counterShape.Children.Add(shape);
            counterShape.OpacityMask = counterSpotsMask;
            var counterMask = new DrawingBrush(counterShape)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = paintRect,
                Stretch = Stretch.Fill
            };
            drawing.PushOpacityMask(counterMask);
            drawing.DrawRectangle(_secondaryTint.Color.A > 0 ? _secondaryTint : _tint, null, paintRect);
            drawing.Pop();
        }

        if (IsDarkTheme)
        {
            var catchlight = new DrawingGroup();
            using (var catchDrawing = catchlight.Open())
            {
                catchDrawing.DrawRectangle(Brushes.Transparent, null, paintRect);
                foreach (var (width, alpha) in new[] { (1.15, 0.13), (0.65, 0.17) })
                {
                    byte a = (byte)Math.Clamp(Math.Round(alpha * 255), 1, 255);
                    var brush = new SolidColorBrush(Color.FromArgb(a, 255, 255, 255));
                    brush.Freeze();
                    var pen = new Pen(brush, Math.Max(0.45, width * strokeScale))
                    {
                        LineJoin = PenLineJoin.Round
                    };
                    pen.Freeze();
                    catchDrawing.DrawGeometry(null, pen, ShellGeometry);
                }
            }
            if (counterSpotsMask is not null)
            {
                var primaryCatchlight = new DrawingGroup();
                primaryCatchlight.Children.Add(catchlight);
                primaryCatchlight.OpacityMask = spotsMask;
                drawing.DrawDrawing(primaryCatchlight);

                var counterCatchlight = new DrawingGroup { Opacity = 0.45, OpacityMask = counterSpotsMask };
                counterCatchlight.Children.Add(catchlight);
                drawing.DrawDrawing(counterCatchlight);
            }
            else
            {
                catchlight.OpacityMask = spotsMask;
                drawing.DrawDrawing(catchlight);
            }
        }

        // The fine reflection gathers on the keyline before departure and
        // dissolves into it after the last moving feather has gone.
        var headMask = new DrawingGroup();
        using (var headDrawing = headMask.Open())
        {
            headDrawing.DrawRectangle(Brushes.Transparent, null, paintRect);
            headDrawing.DrawDrawing(_headSpot);
        }
        var headBrush = new DrawingBrush(headMask)
        {
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = paintRect, Stretch = Stretch.Fill,
            ViewportUnits = BrushMappingMode.Absolute, Viewport = paintRect
        };
        var headPen = new Pen(IsDarkTheme ? Brushes.FloralWhite : _tint, 1.65 * strokeScale);
        drawing.PushOpacity(IsDarkTheme ? 0.82 : 0.90);
        drawing.PushOpacityMask(headBrush);
        drawing.DrawGeometry(null, headPen, ShellGeometry);
        drawing.Pop();
        drawing.Pop();

        WireframeLightBrush.Viewbox = shellBounds;
        using (var wire = _wireframeOverlay.Open())
        {
            wire.DrawRectangle(Brushes.Transparent, null, shellBounds);

            // Feathered album-anchored rim sheen that fades gracefully across the capsule instead of a stiff uniform outline.
            using (var tintBreath = _wireframeBreathTint.Open())
            {
                tintBreath.PushOpacityMask(rimFalloffMask);
                foreach (var (width, alpha) in new[] { (2.6, 0.11), (1.5, 0.19), (0.85, 0.24) })
                {
                    tintBreath.PushOpacity(alpha);
                    tintBreath.DrawGeometry(null, new Pen(_tint, width) { LineJoin = PenLineJoin.Round }, ShellGeometry);
                    tintBreath.Pop();
                }
                tintBreath.Pop();
            }
            wire.DrawDrawing(_wireframeBreathTint);

            // Delicate liquid-glass specular catch-light strictly hugging the album shoulder and dissolving to zero along the body.
            using (var coreBreath = _wireframeBreathCore.Open())
            {
                coreBreath.PushOpacityMask(catchlightFalloffMask);
                var coreOuterPen = new Pen(IsDarkTheme ? WireframePearlCoreBrush : _tint, IsDarkTheme ? 1.25 : 1.15)
                {
                    LineJoin = PenLineJoin.Round
                };
                if (coreOuterPen.Brush.IsFrozen) coreOuterPen.Freeze();
                coreBreath.PushOpacity(0.28);
                coreBreath.DrawGeometry(null, coreOuterPen, ShellGeometry);
                coreBreath.Pop();

                var coreInnerPen = new Pen(IsDarkTheme ? WireframePearlCoreBrush : _tint, IsDarkTheme ? 0.65 : 0.72)
                {
                    LineJoin = PenLineJoin.Round
                };
                if (coreInnerPen.Brush.IsFrozen) coreInnerPen.Freeze();
                coreBreath.PushOpacity(0.42);
                coreBreath.DrawGeometry(null, coreInnerPen, ShellGeometry);
                coreBreath.Pop();
                coreBreath.Pop();
            }
            wire.DrawDrawing(_wireframeBreathCore);

            var flowGroup = new DrawingGroup { OpacityMask = spotsMask };
            using (var flowDc = flowGroup.Open())
            {
                flowDc.PushOpacity(0.28);
                flowDc.DrawGeometry(null, new Pen(_tint, 2.20) { LineJoin = PenLineJoin.Round }, ShellGeometry);
                flowDc.Pop();
                flowDc.PushOpacity(0.62);
                flowDc.DrawGeometry(null, new Pen(_tint, 1.05) { LineJoin = PenLineJoin.Round }, ShellGeometry);
                flowDc.Pop();
                if (IsDarkTheme)
                {
                    var hiPen = new Pen(WireframeFlowHighlightBrush, 0.62) { LineJoin = PenLineJoin.Round };
                    hiPen.Freeze();
                    flowDc.DrawGeometry(null, hiPen, ShellGeometry);
                }
            }
            wire.DrawDrawing(flowGroup);

            if (counterSpotsMask is not null)
            {
                var counterFlowGroup = new DrawingGroup { OpacityMask = counterSpotsMask };
                using (var counterDc = counterFlowGroup.Open())
                {
                    var secBrush = _secondaryTint.Color.A > 0 ? _secondaryTint : _tint;
                    counterDc.DrawGeometry(null, new Pen(secBrush, 1.25) { LineJoin = PenLineJoin.Round }, ShellGeometry);
                    if (IsDarkTheme)
                    {
                        var hiPen = new Pen(WireframeCounterHighlightBrush, 0.62) { LineJoin = PenLineJoin.Round };
                        hiPen.Freeze();
                        counterDc.DrawGeometry(null, hiPen, ShellGeometry);
                    }
                }
                wire.DrawDrawing(counterFlowGroup);
            }

            var wireHeadGroup = new DrawingGroup { OpacityMask = headBrush, Opacity = IsDarkTheme ? 0.42 : 0.55 };
            using (var headWireDc = wireHeadGroup.Open())
            {
                var headWirePen = new Pen(IsDarkTheme ? Brushes.FloralWhite : _tint, 1.15) { LineJoin = PenLineJoin.Round };
                if (headWirePen.Brush.IsFrozen) headWirePen.Freeze();
                headWireDc.DrawGeometry(null, headWirePen, ShellGeometry);
            }
            wire.DrawDrawing(wireHeadGroup);
        }

        InnerBreathBrush.Viewbox = shellBounds;
        using (var innerDc = _innerBreathOverlay.Open())
        {
            innerDc.DrawRectangle(Brushes.Transparent, null, shellBounds);
            foreach (var (width, alpha) in new[] { (5.4, 0.08), (3.4, 0.16), (1.8, 0.26) })
            {
                innerDc.PushOpacity(alpha);
                innerDc.DrawGeometry(null, new Pen(_tint, width) { LineJoin = PenLineJoin.Round }, ShellGeometry);
                innerDc.Pop();
            }
        }

        if (_verticalPaintFade is not null) drawing.Pop();
        if (_horizontalPaintFade is not null) drawing.Pop();
    }

    internal (Brush? Horizontal, Brush? Vertical) GetPaintFades()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var key = (AvailablePaintBounds, RenderSize, dpi.DpiScaleX, dpi.DpiScaleY);
        if (_paintFadeKey != key)
        {
            _paintFadeKey = key;
            _horizontalPaintFade = CreatePaintFade(true, dpi.DpiScaleX);
            _verticalPaintFade = CreatePaintFade(false, dpi.DpiScaleY);
        }
        return (_horizontalPaintFade, _verticalPaintFade);
    }

    private Brush? CreatePaintFade(bool horizontal, double dpi)
    {
        if (AvailablePaintBounds.IsEmpty) return null;
        double paintStart = -Extent;
        double paintEnd = (horizontal ? ActualWidth : ActualHeight) + Extent;
        double hostStart = horizontal ? AvailablePaintBounds.Left : AvailablePaintBounds.Top;
        double hostEnd = horizontal ? AvailablePaintBounds.Right : AvailablePaintBounds.Bottom;
        bool fadeStart = hostStart > paintStart, fadeEnd = hostEnd < paintEnd;
        if (!fadeStart && !fadeEnd) return null;
        // Leave the complete boundary pixel transparent, including its filtered footprint.
        double start = fadeStart ? hostStart + 1 / dpi : paintStart;
        double end = fadeEnd ? hostEnd - 1 / dpi : paintEnd;
        double span = Math.Max(0.01, end - start);
        // A 44-DIP capsule in a 48-DIP taskbar has only ~2 DIPs outside each
        // straight rail. A fixed 4-DIP fade suppresses the light's peak there,
        // leaving only the round caps visible. Finish each fade at its own shell
        // edge; when flush, retain a short inner feather instead of a hard cut.
        double startFeather = Math.Min(span / 2, Math.Clamp(-start, 1.5 / dpi, 4)) / span;
        double endFeather = Math.Min(span / 2, Math.Clamp(end - (horizontal ? ActualWidth : ActualHeight), 1.5 / dpi, 4)) / span;
        var mask = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = horizontal ? new Point(start, 0) : new Point(0, start),
            EndPoint = horizontal ? new Point(end, 0) : new Point(0, end)
        };
        if (fadeStart) AddEdge(false);
        else mask.GradientStops.Add(new GradientStop(Colors.White, 0));
        if (fadeEnd) AddEdge(true);
        else mask.GradientStops.Add(new GradientStop(Colors.White, 1));
        mask.Freeze();
        return mask;

        void AddEdge(bool trailing)
        {
            for (int i = 0; i <= 10; i++)
            {
                double t = trailing ? 1 - i / 10d : i / 10d;
                double gain = t * t * t * (t * (t * 6 - 15) + 10);
                double offset = trailing ? 1 - endFeather * t : startFeather * t;
                byte alpha = (byte)Math.Round(255 * gain);
                mask.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 255, 255, 255), offset));
            }
        }
    }

    // Integrate a reversible blend rather than starting two competing animations
    // on a lyric change. Pausing holds the phase, including a partly finished handoff.
    internal void SetPhraseLight(bool vocal, double elapsed, double beat, bool immediate = false,
        double tailLight = 0, double instrumentalBreath = 0, bool isActive = true)
    {
        double previousProgress = _phraseProgress;
        if (immediate) _phraseProgress = vocal ? 1 : 0;
        else _phraseProgress = Math.Clamp(_phraseProgress + elapsed * (vocal ? 1 / PhraseEntranceSeconds : -1 / PhraseExitSeconds), 0, 1);
        // The first and last 16% belong to gathering and dissolving in place.
        // Reversing direction simply retraces the same visible state.
        VocalFlow = SmoothStep(0.16, 1, _phraseProgress);
        _pointBeat = Math.Clamp(beat, 0, 1);
        _tailLight = Math.Clamp(tailLight, 0, 1);
        double instrumental = 1 - SmoothStep(0.12, 0.94, _phraseProgress);
        // Let the head start travelling before the last ambient light leaves the
        // desktop. In the opposite direction the tail settles before the next crest.
        if (immediate) _haloPresence = vocal ? 0 : 1;
        else _haloPresence = Math.Clamp(_haloPresence + elapsed * (vocal ? -1 / 0.72 : 1 / 0.90), 0, 1);

        double haloSmooth = SmoothStep(0, 1, _haloPresence);
        double breath = double.IsFinite(instrumentalBreath) ? Math.Clamp(instrumentalBreath, 0, 1) : 0;
        double breathCurve = Math.Pow(breath, 0.85);
        MelodyBreathLevel = haloSmooth * breath;

        _instrumentalHalo.Opacity = haloSmooth * (RestingHaloOpacity + 0.48 * breath);
        _instrumentalLight.Opacity = instrumental * (0.20 + 0.36 * breathCurve);
        _wireframeBreathTint.Opacity = (IsDarkTheme ? 0.08 : 0.06) * VocalFlow +
            instrumental * (IsDarkTheme ? 0.16 + 0.72 * breathCurve : 0.14 + 0.66 * breathCurve);
        _wireframeBreathCore.Opacity = instrumental * (IsDarkTheme ? 0.02 + 0.52 * breath * breath : 0);
        _innerBreathOverlay.Opacity = haloSmooth * (IsDarkTheme ? 0.06 + 0.62 * breathCurve : 0.04 + 0.38 * breathCurve);

        if (VocalFlow == 0) _wakeLength = 0;
        double radius = Math.Min(ActualWidth, ActualHeight) / 2;
        if (radius > 0 && _phraseProgress > 0) _phraseOrigin ??= SourcePosition;
        else if (_phraseProgress == 0) _phraseOrigin = null;

        ActiveMode = !isActive ? CapsuleRimMode.Resting
            : VocalFlow >= 0.999 && _haloPresence <= 0.001 ? CapsuleRimMode.Flowing
            : _phraseProgress <= 0.001 && _haloPresence >= 0.999 ? CapsuleRimMode.Breathing
            : vocal ? CapsuleRimMode.TransitioningToFlow
            : CapsuleRimMode.TransitioningToBreath;

        if (radius > 0 && (immediate || elapsed == 0 ||
            (VocalFlow == 0 && previousProgress != _phraseProgress)))
            PositionGlint(Math.Max(ActualWidth, ActualHeight), radius);
    }

    internal void ResetToResting(bool resetOrbitPhase = false)
    {
        _phraseProgress = 0;
        _haloPresence = 1;
        VocalFlow = 0;
        _wakeLength = 0;
        _phraseOrigin = null;
        MelodyBreathLevel = 0;
        if (resetOrbitPhase) _orbitPhase = 0;
        SetPhraseLight(false, 0, 0, immediate: true, isActive: false);
    }

    internal void AdvanceOrbit(double elapsedSeconds, double? musicLevel = null, double speedMultiplier = 1, double treble = 0)
    {
        double radius = Math.Min(ActualWidth, ActualHeight) / 2;
        if (radius <= 0 || VocalFlow == 0) return;
        double length = Math.Max(ActualWidth, ActualHeight);
        double perimeter = 2 * (length - 2 * radius) + 2 * Math.PI * radius;

        if (!IsKineticStage)
        {
            if (musicLevel is { } level)
                _reflectionEnergy += (level - _reflectionEnergy) * (1 - Math.Exp(-elapsedSeconds / 0.38));
            double flowEnergy = Math.Clamp(_reflectionEnergy, 0, 1);
            Advance(OrbitSpeed * (0.90 + 0.35 * flowEnergy));
            return;
        }

        double safeSpeed = double.IsFinite(speedMultiplier) ? Math.Clamp(speedMultiplier, 0.5, 4.0) : KineticIdleSpeedMultiplier;
        double safeTreble = double.IsFinite(treble) ? Math.Clamp(treble, 0, 1) : 0;
        if (musicLevel is { } kineticLevel)
            _reflectionEnergy += (kineticLevel - _reflectionEnergy) * (1 - Math.Exp(-elapsedSeconds / 0.18));

        // The moving reflection responds to the phrase along the fixed shell.
        // Store the eased levels so a layout or palette redraw can reuse the exact same frame.
        double smoothing = 1 - Math.Exp(-elapsedSeconds / 0.18);
        double targetSpeed = KineticIdleSpeedMultiplier + 0.5 * (safeSpeed - KineticIdleSpeedMultiplier);
        _kineticOrbitSpeed += (targetSpeed - _kineticOrbitSpeed) * smoothing;
        _kineticTreble += (safeTreble - _kineticTreble) * smoothing;
        Advance(OrbitSpeed * _kineticOrbitSpeed);

        void Advance(double speed)
        {
            double travelled = speed * elapsedSeconds * VocalFlow;
            _orbitPhase = (_orbitPhase + travelled / perimeter) % 1;
            _wakeLength += travelled;
            PositionGlint(length, radius);
        }
    }

    internal double ProgressReflectionGain(Point tip)
    {
        double diameter = Math.Min(ActualWidth, ActualHeight);
        if (diameter <= 0 || !double.IsFinite(SourcePosition) ||
            !double.IsFinite(tip.X) || !double.IsFinite(tip.Y))
            return 0;

        bool vertical = ActualHeight > ActualWidth;
        double alongCutoff = 0.85 * diameter;
        double crossCutoff = 0.48 * diameter;
        double crossFull = 0.22 * diameter;

        double remaining = 1;
        foreach (var sample in _trail)
        {
            double dx = Math.Abs(sample.Position.X - tip.X);
            double dy = Math.Abs(sample.Position.Y - tip.Y);
            double alongDist = vertical ? dy : dx;
            double crossDist = vertical ? dx : dy;
            if (alongDist >= alongCutoff || crossDist >= crossCutoff) continue;

            double alongGain = SmoothStep(alongCutoff, 0, alongDist);
            double crossGain = SmoothStep(crossCutoff, crossFull, crossDist);
            // Let a rounded shoulder start catching the light as it turns onto the lower rail.
            double side = vertical ? diameter - sample.Position.X : sample.Position.Y;
            double lowerSide = SmoothStep(0.48 * diameter, 0.84 * diameter, side);
            double contribution = Math.Min(1, sample.Light.Opacity * 1.45) * alongGain * crossGain * lowerSide;
            remaining *= 1 - contribution;
        }

        double energy = Math.Clamp(_reflectionEnergy, 0, 1);
        return Math.Clamp((1 - remaining) * (0.74 + 0.26 * energy), 0, 1);
    }

    internal double ArtworkReflectionGain(Point centre, double radius, out Vector direction)
    {
        direction = default;
        double diameter = Math.Min(ActualWidth, ActualHeight);
        if (diameter <= 0 || radius <= 0 || !double.IsFinite(radius) ||
            !double.IsFinite(SourcePosition) || !double.IsFinite(centre.X) || !double.IsFinite(centre.Y))
            return 0;

        double innerDist = radius + 0.28 * diameter;
        double outerDist = radius + 1.35 * diameter;
        double outerDistSq = outerDist * outerDist;

        double remaining = 1;
        double dirX = 0, dirY = 0;
        foreach (var sample in _trail)
        {
            double dx = sample.Position.X - centre.X;
            double dy = sample.Position.Y - centre.Y;
            double distSq = dx * dx + dy * dy;
            if (distSq >= outerDistSq) continue;

            double dist = Math.Sqrt(distSq);
            double proximity = SmoothStep(outerDist, innerDist, dist);
            double contribution = Math.Min(1, sample.Light.Opacity * 1.40) * proximity;
            remaining *= 1 - contribution;

            if (dist > 1e-6)
            {
                double dirWeight = sample.Light.Opacity * proximity * proximity;
                dirX += (dx / dist) * dirWeight;
                dirY += (dy / dist) * dirWeight;
            }
        }

        double dirLen = Math.Sqrt(dirX * dirX + dirY * dirY);
        if (dirLen <= 1e-6) return 0;

        double energy = Math.Clamp(_reflectionEnergy, 0, 1);
        double gain = Math.Clamp((1 - remaining) * (0.72 + 0.28 * energy), 0, 1);
        if (gain <= 0) return 0;

        direction = new Vector(dirX / dirLen, dirY / dirLen);
        return gain;
    }

    private void PositionGlint(double length, double radius)
    {
        double straight = Math.Max(0, length - 2 * radius);
        double turn = Math.PI * radius;
        double perimeter = 2 * (straight + turn);
        // Late artwork can retint the glass without moving a phrase in flight.
        double anchor = _phraseOrigin ?? SourcePosition;
        double home = double.IsFinite(anchor) ? Math.Clamp(anchor * length - radius, 0, straight) : straight / 2;
        double distance = home + _orbitPhase * perimeter;
        bool kinetic = IsKineticStage;
        double stretch = kinetic ? Math.Clamp((_kineticOrbitSpeed - KineticIdleSpeedMultiplier) / 1.4, 0, 1) : 0;
        double trailScale = Math.Min(1.75 * radius, perimeter * 0.145) * (1 + 0.20 * stretch * KineticMix);
        bool vertical = ActualHeight > ActualWidth;

        // Each feather retraces the head at an earlier time. It gathers on entry,
        // then spans the bend and the outgoing rail as the leading light accelerates.
        double halfLap = straight + turn;
        double tip = straight + turn / 2;
        double window = Math.Min(4.2 * radius, halfLap / 2);
        double BendOffset(double s) => Math.IEEERemainder(s - tip, halfLap);
        double Travel(double s)
        {
            double offset = BendOffset(s);
            // Ease inside the curved cap, keeping both joins and every point on
            // the straight rail fixed in either mode, including the sleeve anchor.
            double weight = SmoothStep(turn / 2, 0, Math.Abs(offset));
            return s - 0.24 * offset * weight;
        }

        double head = Travel(distance);
        var headPoint = SampleShellEdge(head, straight, radius, vertical, out _, out _, out _, out _);
        _headFootprint.Center = headPoint;
        double gathering = SmoothStep(0, 0.43, _phraseProgress);
        double pointRadius = 2.4 + (Math.Clamp(0.29 * radius, 4.2, 6.2) - 2.4) * gathering + 0.7 * VocalFlow;
        _headFootprint.RadiusX = _headFootprint.RadiusY = pointRadius;
        _headSpot.Opacity = gathering * (0.64 + 0.30 * _pointBeat * VocalFlow);
        if (VocalFlow == 0)
        {
            foreach (var sample in _trail) sample.Light.Opacity = 0;
            foreach (var sample in _counterTrail) sample.Light.Opacity = 0;
            SurfaceReflectionMask.Opacity = 0;
            return;
        }
        // A newly launched ribbon can only occupy the length its head has
        // travelled. Shortening this same length draws the tail back to the head.
        _wakeLength = Math.Min(_wakeLength, _trail[^1].Lag * trailScale * VocalFlow);
        double open = SmoothStep(0, 0.74 * trailScale, _wakeLength);
        double crest = SmoothStep(window, 0, Math.Abs(BendOffset(head)));
        double release = SmoothStep(window, 0, Math.Abs(BendOffset(head - 1.5 * radius)));
        double crestLift = kinetic ? 0.54 - 0.29 * KineticMix : 0.54;
        double tailLift = kinetic ? 0.70 - 0.38 * KineticMix : 0.70;
        foreach (var sample in _trail)
        {
            double lag = sample.Lag * trailScale;
            double along = Travel(distance - Math.Min(lag, _wakeLength));
            var p = SampleShellEdge(along, straight, radius, vertical,
                out _, out _, out _, out _);
            sample.Position.X = p.X;
            sample.Position.Y = p.Y;
            double tail = Math.Min(1, sample.Lag);
            double extent = (2 * radius * sample.Reach) * (0.26 + 0.74 * open);
            sample.Footprint.RadiusX = sample.Footprint.RadiusY = extent;
            double reveal = SmoothStep(Math.Max(0, lag - 0.34 * trailScale), lag + 0.16 * trailScale, _wakeLength);
            // The afterglow reaches just the first two feathers of the existing
            // trail. A kick changes the light on the rim, never its width.
            double nearHead = 1 - SmoothStep(0, 0.90, sample.Lag);
            double gain = 1 + 0.22 * _tailLight * nearHead;
            sample.Light.Opacity = VocalFlow * reveal * Math.Min(1.0, sample.BaseOpacity * gain *
                (0.86 + crestLift * crest * (1 - tail) + tailLift * release * tail));
        }

        if (kinetic)
        {
            double counterPhase = _orbitPhase + 0.48 + 0.03 * Math.Sin(_orbitPhase * 2 * Math.PI);
            double counterDistance = home + counterPhase * perimeter;
            double counterScale = trailScale * 0.92;
            double counterOpen = SmoothStep(0.35, 1.18, _wakeLength / trailScale);
            double counterCrest = SmoothStep(window, 0, Math.Abs(BendOffset(Travel(counterDistance))));
            double counterGain = 0.75 + 0.19 * _kineticTreble;
            foreach (var sample in _counterTrail)
            {
                double lag = sample.Lag * counterScale;
                double along = Travel(counterDistance - Math.Min(lag, _wakeLength));
                var p = SampleShellEdge(along, straight, radius, vertical,
                    out _, out _, out _, out _);
                sample.Position.X = p.X;
                sample.Position.Y = p.Y;
                double tail = Math.Min(1, sample.Lag);
                double extent = 2 * radius * sample.Reach * (0.26 + 0.74 * open);
                sample.Footprint.RadiusX = sample.Footprint.RadiusY = extent;
                double reveal = SmoothStep(Math.Max(0, lag - 0.34 * counterScale), lag + 0.16 * counterScale, _wakeLength);
                sample.Light.Opacity = VocalFlow * counterOpen * reveal * Math.Min(1.0, sample.BaseOpacity * counterGain * KineticMix *
                    (0.82 + 0.22 * counterCrest * (1 - tail)));
            }
        }

        // Match the inner reflection to the current span of the trailing light.
        double reflectionSpan = head - Travel(distance - Math.Min(_wakeLength, trailScale));
        PositionSurfaceReflection(radius, straight, head, reflectionSpan);
    }

    private static Point SamplePerimeter(double along, double straight, double radius, out Vector tangent, out double cap)
    {
        double turn = Math.PI * radius;
        double perimeter = 2 * (straight + turn);
        along %= perimeter;
        if (along < 0) along += perimeter;

        double shoulderMargin = 1.1 * radius;
        if (along < straight)
        {
            tangent = new Vector(1, 0);
            double startNear = SmoothStep(shoulderMargin, 0, along);
            double endNear = SmoothStep(shoulderMargin, 0, straight - along);
            cap = 0.65 * (startNear + endNear - startNear * endNear);
            return new Point(radius + along, 0);
        }
        if (along < straight + turn)
        {
            double a = (along - straight) / radius;
            tangent = new Vector(Math.Cos(a), Math.Sin(a));
            cap = 0.65 + 0.35 * tangent.Y * tangent.Y;
            return new Point(straight + radius + radius * tangent.Y, radius * (1 - tangent.X));
        }
        if (along < 2 * straight + turn)
        {
            double u = along - straight - turn;
            tangent = new Vector(-1, 0);
            double startNear = SmoothStep(shoulderMargin, 0, u);
            double endNear = SmoothStep(shoulderMargin, 0, straight - u);
            cap = 0.65 * (startNear + endNear - startNear * endNear);
            return new Point(straight + radius - u, 2 * radius);
        }
        double angle = (along - 2 * straight - turn) / radius;
        tangent = new Vector(-Math.Cos(angle), -Math.Sin(angle));
        cap = 0.65 + 0.35 * tangent.Y * tangent.Y;
        return new Point(radius * (1 + tangent.Y), radius * (1 - tangent.X));
    }


    private static Brush CreateSourceFalloffMask(
        Rect shellBounds,
        bool vertical,
        double sourcePosition,
        double farAlpha,
        double reachFactor)
    {
        double along = double.IsFinite(sourcePosition) ? Math.Clamp(sourcePosition, 0.04, 0.96) : 0.14;
        double cx = vertical ? shellBounds.Width * 0.28 : shellBounds.Width * along;
        double cy = vertical ? shellBounds.Height * along : shellBounds.Height * 0.28;
        double span = Math.Max(shellBounds.Width, shellBounds.Height);
        double rx = Math.Max(28, (vertical ? shellBounds.Width * 1.45 : span * reachFactor));
        double ry = Math.Max(28, (vertical ? span * reachFactor : shellBounds.Height * 1.65));

        byte midA = (byte)Math.Clamp(Math.Round((0.68 + 0.32 * farAlpha) * 255), 0, 255);
        byte softA = (byte)Math.Clamp(Math.Round((0.24 + 0.76 * farAlpha) * 255), 0, 255);
        byte farA = (byte)Math.Clamp(Math.Round(farAlpha * 255), 0, 255);

        var mask = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation,
            Center = new Point(cx, cy),
            GradientOrigin = new Point(cx, cy),
            RadiusX = rx,
            RadiusY = ry
        };
        mask.GradientStops.Add(new GradientStop(Colors.White, 0.00));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(midA, 255, 255, 255), 0.30));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(softA, 255, 255, 255), 0.66));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(farA, 255, 255, 255), 1.00));
        mask.Freeze();
        return mask;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Brush CreateGlintFeather()
    {
        var feather = new RadialGradientBrush();
        feather.GradientStops.Add(new GradientStop(Colors.White, 0));
        feather.GradientStops.Add(new GradientStop(Color.FromArgb(230, 255, 255, 255), 0.25));
        feather.GradientStops.Add(new GradientStop(Color.FromArgb(144, 255, 255, 255), 0.50));
        feather.GradientStops.Add(new GradientStop(Color.FromArgb(42, 255, 255, 255), 0.76));
        feather.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        feather.Freeze();
        return feather;
    }
}
