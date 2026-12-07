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
                if (!double.IsFinite((double)change.NewValue)) rim.SurfaceReflectionDrawing.Opacity = 0;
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
    private static readonly (double Width, double Alpha)[] FixedLightStops =
    [
        (3.2, 0.08), (1.9, 0.14), (1.0, 0.18)
    ];
    private static readonly (double Width, double Alpha)[] WireframeTintStops =
    [
        (2.6, 0.11), (1.5, 0.19), (0.85, 0.24)
    ];
    private static readonly (double Width, double Alpha)[] InnerBreathStops =
    [
        (5.4, 0.08), (3.4, 0.16), (1.8, 0.26)
    ];
    private const double KineticIdleSpeedMultiplier = 1.12;
    private static readonly Brush GlintFeather = CreateGlintFeather();
    private static readonly Brush WireframeFlowHighlightBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private readonly EllipseGeometry _headFootprint = new();
    private double _headSpotOpacity;
    private double _pointBeat;
    private double _tailLight;
    private double _wakeLength;
    // Lag and reach are measured in capsule diameters. Overlapping feathers follow
    // the arc itself, so the tail stays on the previous rail as the head turns.
    // Plain value fields avoid 60 detached Freezable DP mutations per frame while feeding reflection gain queries.
    private sealed class TrailSample(double lag, double reach, double opacity)
    {
        public double Lag { get; } = lag;
        public double Reach { get; } = reach;
        public double BaseOpacity { get; } = opacity;
        public double X;
        public double Y;
        public double Opacity;
    }

    private const double CounterTrailMaxLag = 1.88;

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
    internal double KineticMix { get; set; } = 1;
    internal CapsuleRimMode ActiveMode { get; private set; } = CapsuleRimMode.Resting;
    internal double MelodyBreathLevel { get; private set; }
    private readonly DrawingGroup _instrumentalLight = new() { Opacity = 0.34 };
    private readonly DrawingGroup _instrumentalHalo = new() { Opacity = RestingHaloOpacity };
    private readonly DrawingGroup _primaryCometDrawing = new();
    private readonly DrawingGroup _counterCometDrawing = new();
    private readonly DrawingGroup _headCometDrawing = new();
    private readonly DrawingGroup _wireframeOverlay = new();
    private readonly DrawingGroup _wireframeBreathTint = new() { Opacity = 0.20 };
    private readonly DrawingGroup _wireframeBreathCore = new() { Opacity = 0.02 };
    private readonly DrawingGroup _wireframeCometDrawing = new();
    private readonly DrawingGroup _innerBreathOverlay = new() { Opacity = 0.06 };
    private readonly RadialGradientBrush _haloFalloffBrush = CreateLiveFalloffBrush();
    private readonly RadialGradientBrush _rimFalloffBrush = CreateLiveFalloffBrush();
    private readonly RadialGradientBrush _catchlightFalloffBrush = CreateLiveFalloffBrush();
    private readonly CometBrushSlot _primaryComet = new();
    private readonly CometBrushSlot _primarySpecComet = new();
    private readonly CometBrushSlot _counterComet = new();
    private readonly CometBrushSlot _headComet = new();
    private readonly ReusablePerimeterArc _primaryArc = new();
    private readonly ReusablePerimeterArc _counterArc = new();
    private readonly ReusablePerimeterArc _headArc = new();
    private (Rect Bounds, bool Vertical, double Source, bool Dark, Color Tint) _falloffCacheKey;
    private bool _falloffCacheValid;
    private Pen? _primaryOuterPen, _primaryMidPen, _primaryCorePen, _primarySpecPen;
    private Pen? _counterOuterPen, _counterCorePen;
    private Pen? _headOuterPen, _headCorePen;
    private Pen? _wirePrimaryOuterPen, _wirePrimaryCorePen, _wireCounterPen, _wireHeadPen;
    private readonly Pen?[] _haloPens = new Pen?[HaloFalloff.Length];
    private readonly Pen?[] _fixedLightPens = new Pen?[FixedLightStops.Length];
    private readonly Pen?[] _wireframeTintPens = new Pen?[WireframeTintStops.Length];
    private readonly Pen?[] _innerBreathPens = new Pen?[InnerBreathStops.Length];
    private Pen? _coreOuterPen, _coreInnerPen;
    private Size _outsideClipSize;
    private Rect _outsideClipBounds;
    private Geometry? _outsideClip;
    private double _lastCometStrokeScale = 1.0;
    private double _lastCometAlphaScale = 1.0;
    private double _lastCometReach = Extent;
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
            using (_primaryCometDrawing.Open()) { }
            using (_counterCometDrawing.Open()) { }
            using (_headCometDrawing.Open()) { }
            using (_wireframeCometDrawing.Open()) { }
            return;
        }
        bool vertical = ActualHeight > ActualWidth;
        double crossSpace = vertical ? AvailablePaintBounds.Width : AvailablePaintBounds.Height;
        double reach = AvailablePaintBounds.IsEmpty ? Extent : Math.Clamp((crossSpace - diameter) / 2, 4, Extent);

        // Keep GetPaintFades() cache synchronized for callers (e.g. volume water overlay),
        // and apply edge fade strictly to the static exterior halo so 60 FPS moving strokes never
        // force offscreen D3D9Ex OpacityMask render-target allocations on every frame.
        GetPaintFades();

        double radius = diameter / 2;
        var paintRect = new Rect(-Extent, -Extent, ActualWidth + 2 * Extent, ActualHeight + 2 * Extent);
        double strokeScale = (IsDarkTheme ? 1.0 : 0.74) * Math.Clamp(reach / 4.7, 0.75, 1.0);
        double alphaScale = IsDarkTheme ? 1.0 : 0.78;
        _lastCometStrokeScale = strokeScale;
        _lastCometAlphaScale = alphaScale;
        _lastCometReach = reach;

        var shellBounds = new Rect(RenderSize);
        UpdateTintedFalloffBrushes(shellBounds, vertical);
        PositionGlint(length, radius);

        // The soft light occupies the desktop side of the keyline. Its falloff radiates
        // outward from the album cover and feathers softly toward the far end.
        // Use a pure vector clip (intersected with AvailablePaintBounds when present) instead of nested
        // PushOpacityMask calls so FollowContent width changes never allocate per-width D3D9Ex RT textures.
        Rect clippedPaintRect = AvailablePaintBounds.IsEmpty ? paintRect : Rect.Intersect(paintRect, AvailablePaintBounds);
        if (_outsideClip is null || _outsideClipSize != RenderSize || _outsideClipBounds != clippedPaintRect)
        {
            var outer = clippedPaintRect.IsEmpty ? new RectangleGeometry(Rect.Empty) : new RectangleGeometry(clippedPaintRect);
            var outside = new CombinedGeometry(GeometryCombineMode.Exclude, outer,
                new RectangleGeometry(shellBounds, radius, radius));
            outside.Freeze();
            _outsideClip = outside;
            _outsideClipSize = RenderSize;
            _outsideClipBounds = clippedPaintRect;
        }
        using (var halo = _instrumentalHalo.Open())
        {
            halo.PushClip(_outsideClip);
            for (int i = 0; i < HaloFalloff.Length; i++)
            {
                var (width, alpha) = HaloFalloff[i];
                double clampedWidth = Math.Min(width, Math.Max(1.0, reach * 1.55));
                halo.PushOpacity(alpha * alphaScale);
                halo.DrawGeometry(null, EnsureRoundJoinPen(ref _haloPens[i], _haloFalloffBrush, clampedWidth), ShellGeometry);
                halo.Pop();
            }
            halo.Pop();
        }
        drawing.DrawDrawing(_instrumentalHalo);

        // Soft feathered directional rim glow drawn directly with a tinted radial gradient pen (zero OpacityMask).
        using (var fixedLight = _instrumentalLight.Open())
        {
            for (int i = 0; i < FixedLightStops.Length; i++)
            {
                var (width, alpha) = FixedLightStops[i];
                fixedLight.PushOpacity(alpha * alphaScale);
                fixedLight.DrawGeometry(null, EnsureRoundJoinPen(ref _fixedLightPens[i], _rimFalloffBrush, width), ShellGeometry);
                fixedLight.Pop();
            }
        }
        drawing.DrawDrawing(_instrumentalLight);

        // Travelling primary comet, optional kinetic counter-comet, and pearl head glint:
        // rendered as direct tapered perimeter vector arcs with zero nested DrawingBrush OpacityMasks.
        drawing.DrawDrawing(_primaryCometDrawing);
        if (IsKineticStage)
            drawing.DrawDrawing(_counterCometDrawing);
        drawing.DrawDrawing(_headCometDrawing);

        using (var wire = _wireframeOverlay.Open())
        {
            // Feathered album-anchored rim sheen that fades gracefully across the capsule instead of a stiff uniform outline.
            using (var tintBreath = _wireframeBreathTint.Open())
            {
                for (int i = 0; i < WireframeTintStops.Length; i++)
                {
                    var (width, alpha) = WireframeTintStops[i];
                    tintBreath.PushOpacity(alpha);
                    tintBreath.DrawGeometry(null, EnsureRoundJoinPen(ref _wireframeTintPens[i], _rimFalloffBrush, width), ShellGeometry);
                    tintBreath.Pop();
                }
            }
            wire.DrawDrawing(_wireframeBreathTint);

            // Delicate liquid-glass specular catch-light strictly hugging the album shoulder and dissolving to zero along the body.
            using (var coreBreath = _wireframeBreathCore.Open())
            {
                var coreOuterPen = EnsureRoundJoinPen(ref _coreOuterPen, _catchlightFalloffBrush, IsDarkTheme ? 1.25 : 1.15);
                coreBreath.PushOpacity(0.28);
                coreBreath.DrawGeometry(null, coreOuterPen, ShellGeometry);
                coreBreath.Pop();

                var coreInnerPen = EnsureRoundJoinPen(ref _coreInnerPen, _catchlightFalloffBrush, IsDarkTheme ? 0.65 : 0.72);
                coreBreath.PushOpacity(0.42);
                coreBreath.DrawGeometry(null, coreInnerPen, ShellGeometry);
                coreBreath.Pop();
            }
            wire.DrawDrawing(_wireframeBreathCore);
            wire.DrawDrawing(_wireframeCometDrawing);
        }

        using (var innerDc = _innerBreathOverlay.Open())
        {
            for (int i = 0; i < InnerBreathStops.Length; i++)
            {
                var (width, alpha) = InnerBreathStops[i];
                innerDc.PushOpacity(alpha);
                innerDc.DrawGeometry(null, EnsureRoundJoinPen(ref _innerBreathPens[i], _tint, width), ShellGeometry);
                innerDc.Pop();
            }
        }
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
            double dx = Math.Abs(sample.X - tip.X);
            double dy = Math.Abs(sample.Y - tip.Y);
            double alongDist = vertical ? dy : dx;
            double crossDist = vertical ? dx : dy;
            if (alongDist >= alongCutoff || crossDist >= crossCutoff) continue;

            double alongGain = SmoothStep(alongCutoff, 0, alongDist);
            double crossGain = SmoothStep(crossCutoff, crossFull, crossDist);
            // Let a rounded shoulder start catching the light as it turns onto the lower rail.
            double side = vertical ? diameter - sample.X : sample.Y;
            double lowerSide = SmoothStep(0.48 * diameter, 0.84 * diameter, side);
            double contribution = Math.Min(1, sample.Opacity * 1.45) * alongGain * crossGain * lowerSide;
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
            double dx = sample.X - centre.X;
            double dy = sample.Y - centre.Y;
            double distSq = dx * dx + dy * dy;
            if (distSq >= outerDistSq) continue;

            double dist = Math.Sqrt(distSq);
            double proximity = SmoothStep(outerDist, innerDist, dist);
            double contribution = Math.Min(1, sample.Opacity * 1.40) * proximity;
            remaining *= 1 - contribution;

            if (dist > 1e-6)
            {
                double dirWeight = sample.Opacity * proximity * proximity;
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
        if (_headFootprint.Center != headPoint)
            _headFootprint.Center = headPoint;
        double gathering = SmoothStep(0, 0.43, _phraseProgress);
        double pointRadius = 2.4 + (Math.Clamp(0.29 * radius, 4.2, 6.2) - 2.4) * gathering + 0.7 * VocalFlow;
        if (Math.Abs(_headFootprint.RadiusX - pointRadius) > 0.005)
            _headFootprint.RadiusX = _headFootprint.RadiusY = pointRadius;
        _headSpotOpacity = gathering * (0.64 + 0.30 * _pointBeat * VocalFlow);
        if (VocalFlow == 0)
        {
            foreach (var sample in _trail) sample.Opacity = 0;
            if (SurfaceReflectionDrawing.Opacity != 0)
                SurfaceReflectionDrawing.Opacity = 0;
            ClearCometDrawings();
            if (_headSpotOpacity > 0.005)
                RebuildHeadCometDrawing(head, headPoint, straight, radius, vertical);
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
            sample.X = p.X;
            sample.Y = p.Y;
            double tail = Math.Min(1, sample.Lag);
            double reveal = SmoothStep(Math.Max(0, lag - 0.34 * trailScale), lag + 0.16 * trailScale, _wakeLength);
            // The afterglow reaches just the first two feathers of the existing
            // trail. A kick changes the light on the rim, never its width.
            double nearHead = 1 - SmoothStep(0, 0.90, sample.Lag);
            double gain = 1 + 0.22 * _tailLight * nearHead;
            sample.Opacity = VocalFlow * reveal * Math.Min(1.0, sample.BaseOpacity * gain *
                (0.86 + crestLift * crest * (1 - tail) + tailLift * release * tail));
        }

        double counterHead = 0;
        double counterWake = 0;
        double counterGain = 0;
        double counterOpen = 0;
        if (kinetic)
        {
            double counterPhase = _orbitPhase + 0.48 + 0.03 * Math.Sin(_orbitPhase * 2 * Math.PI);
            double counterDistance = home + counterPhase * perimeter;
            double counterScale = trailScale * 0.92;
            counterOpen = SmoothStep(0.35, 1.18, _wakeLength / trailScale);
            counterHead = Travel(counterDistance);
            counterWake = Math.Min(_wakeLength, CounterTrailMaxLag * counterScale);
            counterGain = 0.75 + 0.19 * _kineticTreble;
        }

        RebuildFlowCometDrawings(
            straight, radius, vertical,
            head, headPoint, _wakeLength,
            open, crest, release, kinetic,
            counterHead, counterWake, counterOpen * counterGain * KineticMix);

        // Match the inner reflection to the current span of the trailing light.
        double reflectionSpan = head - Travel(distance - Math.Min(_wakeLength, trailScale));
        PositionSurfaceReflection(radius, straight, head, reflectionSpan);
    }

    private void ClearCometDrawings()
    {
        if (_primaryCometDrawing.Children.Count > 0) using (_primaryCometDrawing.Open()) { }
        if (_counterCometDrawing.Children.Count > 0) using (_counterCometDrawing.Open()) { }
        if (_headCometDrawing.Children.Count > 0) using (_headCometDrawing.Open()) { }
        if (_wireframeCometDrawing.Children.Count > 0) using (_wireframeCometDrawing.Open()) { }
    }

    private Geometry? RebuildHeadCometDrawing(double headAlong, Point headPoint, double straight, double radius, bool vertical)
    {
        double strokeScale = _lastCometStrokeScale;
        double headOpacity = _headSpotOpacity * (IsDarkTheme ? 0.78 : 0.86);
        double span = Math.Clamp(_headFootprint.RadiusX * 1.35, 3.5, 11.0);
        var headArc = _headArc.Update(headAlong - span, headAlong + span * 0.55, straight, radius, vertical);
        if (headArc is not null && headOpacity > 0.005)
        {
            Color headColor = IsDarkTheme ? Colors.FloralWhite : _tint.Color;
            _headComet.Update(headPoint, span * 0.92, headColor);

            using var dc = _headCometDrawing.Open();
            var outerPen = EnsureRoundPen(ref _headOuterPen, _headComet.Brush, 3.0 * strokeScale);
            var corePen = EnsureRoundPen(ref _headCorePen, _headComet.Brush, 1.35 * strokeScale);

            dc.PushOpacity(headOpacity * 0.36);
            dc.DrawGeometry(null, outerPen, headArc);
            dc.Pop();

            dc.PushOpacity(headOpacity * 0.92);
            dc.DrawGeometry(null, corePen, headArc);
            dc.Pop();
            return headArc;
        }

        if (_headCometDrawing.Children.Count > 0)
            using (_headCometDrawing.Open()) { }
        return headArc;
    }

    private static Pen EnsureRoundJoinPen(ref Pen? slot, Brush brush, double thickness)
    {
        if (slot is null || !ReferenceEquals(slot.Brush, brush))
        {
            slot = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round };
            if (brush.IsFrozen && slot.CanFreeze)
                slot.Freeze();
        }
        else if (Math.Abs(slot.Thickness - thickness) > 0.01)
        {
            if (slot.IsFrozen)
            {
                slot = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round };
                if (brush.IsFrozen && slot.CanFreeze)
                    slot.Freeze();
            }
            else
            {
                slot.Thickness = thickness;
            }
        }
        return slot;
    }

    private static Pen EnsureRoundPen(ref Pen? slot, Brush brush, double thickness)
    {
        if (slot is null)
        {
            slot = new Pen(brush, thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
        }
        else if (Math.Abs(slot.Thickness - thickness) > 0.02)
        {
            slot.Thickness = thickness;
        }
        return slot;
    }

    private void RebuildFlowCometDrawings(
        double straight,
        double radius,
        bool vertical,
        double headAlong,
        Point headPoint,
        double wakeLength,
        double open,
        double crest,
        double release,
        bool kinetic,
        double counterHeadAlong,
        double counterWakeLength,
        double counterIntensity)
    {
        double strokeScale = _lastCometStrokeScale;
        double alphaScale = _lastCometAlphaScale;
        double maxOuterWidth = Math.Min(Math.Max(2.2, _lastCometReach * 1.05), 4.6 * strokeScale);
        double baseBoost = Math.Clamp(VocalFlow * (0.86 + 0.28 * crest + 0.18 * release) * (1.0 + 0.18 * _tailLight), 0, 1.22);

        // Single continuous perimeter arc shaded by a unit-space radial gradient transformed to the comet head:
        // completely eliminates stepped sub-segment pill seams, per-frame StreamGeometry allocations, and 40-DP brush churn.
        double maxHalfLoop = straight + Math.PI * radius * 0.82;
        double primarySpan = Math.Clamp(wakeLength * (0.50 + 0.50 * open), 6.0, maxHalfLoop);
        double headLead = Math.Min(7.5, Math.Max(2.5, primarySpan * 0.11));
        var primaryGeo = _primaryArc.Update(headAlong - primarySpan, headAlong + headLead, straight, radius, vertical);
        var tailPoint = SampleShellEdge(headAlong - primarySpan, straight, radius, vertical, out _, out _, out _, out _);
        double tailChord = (headPoint - tailPoint).Length;
        double primaryFadeRadius = Math.Max(4.0, Math.Min(primarySpan * 0.98, Math.Max(12.0, tailChord * 0.96)));

        Color tintColor = _tint.Color;
        _primaryComet.Update(headPoint, primaryFadeRadius, tintColor);
        if (IsDarkTheme)
            _primarySpecComet.Update(headPoint, Math.Max(8.0, primaryFadeRadius * 0.42), Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF));

        using (var dc = _primaryCometDrawing.Open())
        {
            if (primaryGeo is not null)
            {
                double wAlpha = Math.Clamp(baseBoost * alphaScale, 0, 1);
                if (wAlpha > 0.004)
                {
                    // Feathered outer atmospheric mist + mid body + crisp laser core along ONE seamless stroke.
                    dc.PushOpacity(wAlpha * 0.24);
                    dc.DrawGeometry(null, EnsureRoundPen(ref _primaryOuterPen, _primaryComet.Brush, maxOuterWidth), primaryGeo);
                    dc.Pop();

                    dc.PushOpacity(wAlpha * 0.54);
                    dc.DrawGeometry(null, EnsureRoundPen(ref _primaryMidPen, _primaryComet.Brush, Math.Max(1.0, 2.35 * strokeScale)), primaryGeo);
                    dc.Pop();

                    dc.PushOpacity(wAlpha * 0.88);
                    dc.DrawGeometry(null, EnsureRoundPen(ref _primaryCorePen, _primaryComet.Brush, Math.Max(0.7, 1.15 * strokeScale)), primaryGeo);
                    dc.Pop();

                    if (IsDarkTheme)
                    {
                        dc.PushOpacity(wAlpha * 0.52);
                        dc.DrawGeometry(null, EnsureRoundPen(ref _primarySpecPen, _primarySpecComet.Brush, Math.Max(0.45, 0.70 * strokeScale)), primaryGeo);
                        dc.Pop();
                    }
                }
            }
        }

        Geometry? counterGeo = null;
        if (kinetic && counterIntensity > 0.01 && counterWakeLength > 2.0)
        {
            Color secColor = _secondaryTint.Color.A > 0 ? _secondaryTint.Color : tintColor;
            double counterSpan = Math.Clamp(counterWakeLength * (0.48 + 0.52 * open), 5.0, maxHalfLoop);
            double counterLead = Math.Min(6.0, Math.Max(2.0, counterSpan * 0.11));
            counterGeo = _counterArc.Update(counterHeadAlong - counterSpan, counterHeadAlong + counterLead, straight, radius, vertical);
            var counterHeadPt = SampleShellEdge(counterHeadAlong, straight, radius, vertical, out _, out _, out _, out _);
            var counterTailPt = SampleShellEdge(counterHeadAlong - counterSpan, straight, radius, vertical, out _, out _, out _, out _);
            double counterRadius = Math.Max(4.0, Math.Min(counterSpan * 0.98, Math.Max(10.0, (counterHeadPt - counterTailPt).Length * 0.96)));
            _counterComet.Update(counterHeadPt, counterRadius, secColor);

            using (var dc = _counterCometDrawing.Open())
            {
                if (counterGeo is not null)
                {
                    double wAlpha = Math.Clamp(0.68 * VocalFlow * counterIntensity * alphaScale, 0, 1);
                    if (wAlpha > 0.004)
                    {
                        dc.PushOpacity(wAlpha * 0.24);
                        dc.DrawGeometry(null, EnsureRoundPen(ref _counterOuterPen, _counterComet.Brush, maxOuterWidth * 0.85), counterGeo);
                        dc.Pop();

                        dc.PushOpacity(wAlpha * 0.68);
                        dc.DrawGeometry(null, EnsureRoundPen(ref _counterCorePen, _counterComet.Brush, Math.Max(0.85, 1.75 * strokeScale)), counterGeo);
                        dc.Pop();
                    }
                }
            }
        }
        else if (_counterCometDrawing.Children.Count > 0)
        {
            using (_counterCometDrawing.Open()) { }
        }

        var headArc = RebuildHeadCometDrawing(headAlong, headPoint, straight, radius, vertical);

        // Mirror crisp keyline flow into the wireframe overlay reusing the exact same primary, counter, and head arc geometries.
        using (var wdc = _wireframeCometDrawing.Open())
        {
            if (primaryGeo is not null)
            {
                double wAlpha = Math.Clamp(baseBoost, 0, 1);
                if (wAlpha > 0.004)
                {
                    wdc.PushOpacity(wAlpha * 0.36);
                    wdc.DrawGeometry(null, EnsureRoundPen(ref _wirePrimaryOuterPen, _primaryComet.Brush, 1.85), primaryGeo);
                    wdc.Pop();
                    wdc.PushOpacity(wAlpha * 0.74);
                    wdc.DrawGeometry(null, EnsureRoundPen(ref _wirePrimaryCorePen, _primaryComet.Brush, 0.95), primaryGeo);
                    wdc.Pop();
                }
            }

            if (counterGeo is not null)
            {
                double wAlpha = Math.Clamp(0.42 * VocalFlow * counterIntensity, 0, 1);
                if (wAlpha > 0.004)
                {
                    wdc.PushOpacity(wAlpha);
                    wdc.DrawGeometry(null, EnsureRoundPen(ref _wireCounterPen, _counterComet.Brush, 1.10), counterGeo);
                    wdc.Pop();
                }
            }

            double wireHeadAlpha = _headSpotOpacity * (IsDarkTheme ? 0.42 : 0.55);
            if (wireHeadAlpha > 0.005 && headArc is not null)
            {
                wdc.PushOpacity(wireHeadAlpha);
                wdc.DrawGeometry(null, EnsureRoundPen(ref _wireHeadPen, _headComet.Brush, 1.15), headArc);
                wdc.Pop();
            }
        }
    }

    /// <summary>
    /// 单位圆空间（中心 (0,0)、半径 1）的彗星衰减画刷槽位：颜色变化时一次性冻结 <see cref="GradientStopCollection"/>，
    /// 逐帧仅更新单个 <see cref="MatrixTransform.Matrix"/>，把原先 4 只画刷每帧 40 次依赖属性变更缩减至 2–3 次矩阵赋值。
    /// Unit-circle comet fade brush slot: freezes <see cref="GradientStopCollection"/> once per color change and updates
    /// only a single <see cref="MatrixTransform.Matrix"/> per frame instead of mutating 10 brush properties per comet.
    /// </summary>
    private sealed class CometBrushSlot
    {
        public MatrixTransform Transform { get; } = new();
        public RadialGradientBrush Brush { get; }
        private Color? _lastColor;
        private Point _lastCenter = new(double.NaN, double.NaN);
        private double _lastRadius = double.NaN;

        public CometBrushSlot()
        {
            Brush = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(0, 0),
                GradientOrigin = new Point(0, 0),
                RadiusX = 1.0,
                RadiusY = 1.0,
                ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation,
                Transform = Transform
            };
        }

        public void Update(Point headPoint, double radius, Color baseColor)
        {
            if (_lastColor != baseColor)
            {
                _lastColor = baseColor;
                double a = baseColor.A / 255.0;
                var stops = new GradientStopCollection(6)
                {
                    new(Color.FromArgb((byte)Math.Clamp(Math.Round(a * 255.0), 0, 255), baseColor.R, baseColor.G, baseColor.B), 0.00),
                    new(Color.FromArgb((byte)Math.Clamp(Math.Round(a * 218.0), 0, 255), baseColor.R, baseColor.G, baseColor.B), 0.14),
                    new(Color.FromArgb((byte)Math.Clamp(Math.Round(a * 136.0), 0, 255), baseColor.R, baseColor.G, baseColor.B), 0.34),
                    new(Color.FromArgb((byte)Math.Clamp(Math.Round(a * 56.0), 0, 255), baseColor.R, baseColor.G, baseColor.B), 0.58),
                    new(Color.FromArgb((byte)Math.Clamp(Math.Round(a * 14.0), 0, 255), baseColor.R, baseColor.G, baseColor.B), 0.80),
                    new(Color.FromArgb(0, baseColor.R, baseColor.G, baseColor.B), 1.00)
                };
                stops.Freeze();
                Brush.GradientStops = stops;
            }

            double r = Math.Max(4.0, radius);
            if (Math.Abs(headPoint.X - _lastCenter.X) >= 0.04 ||
                Math.Abs(headPoint.Y - _lastCenter.Y) >= 0.04 ||
                Math.Abs(r - _lastRadius) >= 0.05)
            {
                _lastCenter = headPoint;
                _lastRadius = r;
                Transform.Matrix = new Matrix(r, 0, 0, r, headPoint.X, headPoint.Y);
            }
        }
    }

    /// <summary>
    /// 可原地复用的胶囊周长弧段几何缓冲，消除逐帧 4 次 <see cref="StreamGeometry"/> 与 <see cref="Point"/> 数组堆分配。
    /// Reusable in-place capsule perimeter arc buffer that eliminates per-frame <see cref="StreamGeometry"/> and <see cref="Point"/>[] allocations.
    /// </summary>
    private sealed class ReusablePerimeterArc
    {
        private readonly PathFigure _figure;
        private readonly PolyLineSegment _segment;
        private double _lastStart = double.NaN;
        private double _lastEnd = double.NaN;
        private double _lastStraight = double.NaN;
        private double _lastRadius = double.NaN;
        private bool _lastVertical;
        private bool _hasValidArc;

        public PathGeometry Geometry { get; }

        public ReusablePerimeterArc()
        {
            _segment = new PolyLineSegment
            {
                Points = new PointCollection(44),
                IsStroked = true,
                IsSmoothJoin = true
            };
            _figure = new PathFigure
            {
                IsFilled = false,
                IsClosed = false
            };
            _figure.Segments.Add(_segment);
            Geometry = new PathGeometry();
            Geometry.Figures.Add(_figure);
        }

        public Geometry? Update(double startAlong, double endAlong, double straight, double radius, bool vertical)
        {
            double span = endAlong - startAlong;
            if (span <= 0.25 || radius <= 0)
            {
                _hasValidArc = false;
                return null;
            }

            if (_hasValidArc &&
                _lastVertical == vertical &&
                Math.Abs(straight - _lastStraight) < 0.05 &&
                Math.Abs(radius - _lastRadius) < 0.05 &&
                Math.Abs(startAlong - _lastStart) < 0.12 &&
                Math.Abs(endAlong - _lastEnd) < 0.12)
            {
                return Geometry;
            }

            _lastStart = startAlong;
            _lastEnd = endAlong;
            _lastStraight = straight;
            _lastRadius = radius;
            _lastVertical = vertical;
            _hasValidArc = true;

            int steps = Math.Clamp((int)Math.Ceiling(span / 4.0), 3, 44);
            _figure.StartPoint = SampleShellEdge(startAlong, straight, radius, vertical, out _, out _, out _, out _);

            var points = _segment.Points;
            while (points.Count > steps)
                points.RemoveAt(points.Count - 1);
            for (int i = 1; i <= steps; i++)
            {
                double s = startAlong + span * (i / (double)steps);
                var pt = SampleShellEdge(s, straight, radius, vertical, out _, out _, out _, out _);
                if (i - 1 < points.Count)
                    points[i - 1] = pt;
                else
                    points.Add(pt);
            }

            return Geometry;
        }
    }

    private static RadialGradientBrush CreateLiveFalloffBrush()
    {
        var brush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation
        };
        brush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.00));
        brush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.30));
        brush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.66));
        brush.GradientStops.Add(new GradientStop(Colors.Transparent, 1.00));
        return brush;
    }

    private void SyncFalloffBrushColors()
    {
        _falloffCacheValid = false;
        Color tint = _tint.Color;
        ApplyFalloffColors(_haloFalloffBrush, tint, farAlpha: 0.22);
        ApplyFalloffColors(_rimFalloffBrush, tint, farAlpha: 0.05);
        Color coreColor = IsDarkTheme ? Color.FromArgb(0x54, 0xFF, 0xFF, 0xFF) : tint;
        ApplyFalloffColors(_catchlightFalloffBrush, coreColor, farAlpha: 0.00);
        SyncReflectionTint(tint);
    }

    private void UpdateTintedFalloffBrushes(Rect shellBounds, bool vertical)
    {
        double normalizedSource = double.IsFinite(SourcePosition) ? Math.Round(SourcePosition, 4) : -1;
        var key = (shellBounds, vertical, normalizedSource, IsDarkTheme, _tint.Color);
        if (_falloffCacheValid && _falloffCacheKey == key)
            return;

        UpdateFalloffGeometry(_haloFalloffBrush, shellBounds, vertical, SourcePosition, reachFactor: 0.96);
        UpdateFalloffGeometry(_rimFalloffBrush, shellBounds, vertical, SourcePosition, reachFactor: 0.86);
        UpdateFalloffGeometry(_catchlightFalloffBrush, shellBounds, vertical, SourcePosition, reachFactor: 0.52);
        SyncFalloffBrushColors();
        _falloffCacheKey = key;
        _falloffCacheValid = true;
    }

    private static void UpdateFalloffGeometry(
        RadialGradientBrush brush,
        Rect shellBounds,
        bool vertical,
        double sourcePosition,
        double reachFactor)
    {
        double along = double.IsFinite(sourcePosition) ? Math.Clamp(sourcePosition, 0.04, 0.96) : 0.14;
        double cx = vertical ? shellBounds.Width * 0.28 : shellBounds.Width * along;
        double cy = vertical ? shellBounds.Height * along : shellBounds.Height * 0.28;
        double span = Math.Max(shellBounds.Width, shellBounds.Height);
        double rx = Math.Max(28, (vertical ? shellBounds.Width * 1.45 : span * reachFactor));
        double ry = Math.Max(28, (vertical ? span * reachFactor : shellBounds.Height * 1.65));
        var center = new Point(cx, cy);
        brush.Center = center;
        brush.GradientOrigin = center;
        brush.RadiusX = rx;
        brush.RadiusY = ry;
    }

    private static void ApplyFalloffColors(RadialGradientBrush brush, Color baseColor, double farAlpha)
    {
        double baseA = baseColor.A / 255.0;
        byte a0 = (byte)Math.Clamp(Math.Round(baseA * 255), 0, 255);
        byte a1 = (byte)Math.Clamp(Math.Round(baseA * (0.68 + 0.32 * farAlpha) * 255), 0, 255);
        byte a2 = (byte)Math.Clamp(Math.Round(baseA * (0.24 + 0.76 * farAlpha) * 255), 0, 255);
        byte a3 = (byte)Math.Clamp(Math.Round(baseA * farAlpha * 255), 0, 255);
        brush.GradientStops[0].Color = Color.FromArgb(a0, baseColor.R, baseColor.G, baseColor.B);
        brush.GradientStops[1].Color = Color.FromArgb(a1, baseColor.R, baseColor.G, baseColor.B);
        brush.GradientStops[2].Color = Color.FromArgb(a2, baseColor.R, baseColor.G, baseColor.B);
        brush.GradientStops[3].Color = Color.FromArgb(a3, baseColor.R, baseColor.G, baseColor.B);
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
