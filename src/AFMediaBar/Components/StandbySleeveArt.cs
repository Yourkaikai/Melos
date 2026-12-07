using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Components;

/// <summary>
/// Sculpted 3D Hi-Fi vinyl turntable deck rendered inside <c>ArtworkPlaceholder</c> when a track
/// has no cover artwork yet or when no media session is active.
/// Features a recessed obsidian plinth, stepped anodized aluminum platter with stroboscope bevel,
/// micro-grooved LP disc with silky cosine-feathered anisotropic luster, blank audiophile center
/// label with 3D machined steel spindle, and an articulated 3D metallic tonearm + headshell + stylus
/// with floating cast shadows that swings onto the record while playing and parks on the rest when idle.
/// </summary>
public sealed class StandbySleeveArt : FrameworkElement
{
    public static readonly DependencyProperty IsConnectedProperty = DependencyProperty.Register(
        nameof(IsConnected), typeof(bool), typeof(StandbySleeveArt),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnStaticStateChanged));

    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(StandbySleeveArt),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnStaticStateChanged));

    public static readonly DependencyProperty UseFocusPaletteProperty = DependencyProperty.Register(
        nameof(UseFocusPalette), typeof(bool), typeof(StandbySleeveArt),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnStaticStateChanged));

    public static readonly DependencyProperty HighContrastModeProperty = DependencyProperty.Register(
        nameof(HighContrastMode), typeof(bool), typeof(StandbySleeveArt),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnStaticStateChanged));

    /// <summary>0 = parked on tonearm rest, ~0.35 = poised at outer rim (paused), 1 = dropped on vinyl grooves (playing).</summary>
    public static readonly DependencyProperty TonearmEngagementProperty = DependencyProperty.Register(
        nameof(TonearmEngagement), typeof(double), typeof(StandbySleeveArt),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnTonearmEngagementChanged));

    /// <summary>Subtle live rotation angle (degrees) for platter luster and label orientation while playing.</summary>
    public static readonly DependencyProperty SheenAngleProperty = DependencyProperty.Register(
        nameof(SheenAngle), typeof(double), typeof(StandbySleeveArt),
        new FrameworkPropertyMetadata(0.0, OnSheenAngleChanged));

    // Cached static layers rebuilt only on size/state change (zero per-frame allocations in OnRender).
    private DrawingGroup? _plinthAndPlatter;
    private DrawingGroup? _anisotropicSheen;
    private DrawingGroup? _labelStatic;
    private DrawingGroup? _spindleStatic;
    private DrawingGroup? _gimbalBaseStatic;
    private DrawingGroup? _tonearmShadow;
    private DrawingGroup? _tonearmBody;
    private DrawingGroup? _stylusGlow;
    private Geometry? _grooveClip;
    private Point _platterCenter;
    private Point _pivotCenter;
    private double _platterRadius;
    private double _vinylRadius;
    private double _labelRadius;
    private Size _cachedSize;
    private bool _dirty = true;
    private readonly RotateTransform _sheenRotate = new();
    private readonly RotateTransform _labelRotate = new();
    private readonly TranslateTransform _armShadowTranslate = new();
    private readonly RotateTransform _armRotate = new();

    private static readonly Brush PlinthBaseBrush = CreatePlinthBaseBrush();
    private static readonly Brush PlinthTopLightBrush = CreatePlinthTopLightBrush();
    private static readonly Brush PlinthVignetteBrush = CreatePlinthVignetteBrush();
    private static readonly Brush PlatterWellBrush = CreatePlatterWellBrush();
    private static readonly Brush PlatterCastShadowBrush = CreateSoftShadowBrush(0x88, 0x58, 0x22);
    private static readonly Brush PlatterSidewallBrush = CreatePlatterSidewallBrush();
    private static readonly Brush PlatterRimBrush = CreatePlatterRimBrush();
    private static readonly Brush VinylBodyBrush = CreateVinylBodyBrush();
    private static readonly Brush LabelPaperBrush = CreateLabelPaperBrush();
    private static readonly Brush SpindleBodyBrush = CreateSpindleBodyBrush();
    private static readonly Brush GimbalFlangeBrush = CreateGimbalFlangeBrush();
    private static readonly Brush GimbalInnerBrush = CreateGimbalInnerBrush();
    private static readonly Brush GimbalCapBrush = CreateGimbalCapBrush();
    private static readonly Brush CounterweightBrush = CreateCounterweightBrush();
    private static readonly Brush HeadshellSideBrush = CreateSolidBrush(Color.FromRgb(0x0B, 0x0D, 0x13));
    private static readonly Brush HeadshellTopBrush = CreateHeadshellTopBrush();
    private static readonly Brush CartridgeBrassBrush = CreateCartridgeBrassBrush();
    private static readonly Brush RestPostBrush = CreateRestPostBrush();
    private static readonly Brush StylusWarmGlowBrush = CreateRadialGlow(Color.FromArgb(0x3C, 0xF0, 0xCC, 0x88), Color.FromArgb(0x14, 0xDC, 0xAE, 0x62));
    private static readonly Brush StylusCoreBrush = CreateSolidBrush(Color.FromRgb(0xF6, 0xE6, 0xC4));
    private static readonly Brush SpindleSpecBrush = CreateSolidBrush(Color.FromArgb(0xF2, 0xFA, 0xFC, 0xFF));

    private static readonly Pen PlatterWellBevelPen = CreateDirectionalBevelPen(Color.FromArgb(0x52, 0x00, 0x00, 0x00), Color.FromArgb(0x1E, 0xE6, 0xEE, 0xFA), 1.0);
    private static readonly Pen PlatterEdgeHighlightPen = CreateDirectionalBevelPen(Color.FromArgb(0x58, 0xF2, 0xF6, 0xFF), Color.FromArgb(0x16, 0xE8, 0xC8, 0x8A), 0.9);
    private static readonly Pen StrobeTickPen = CreatePen(Color.FromArgb(0x24, 0xE8, 0xF0, 0xFC), 0.72);
    private static readonly Pen VinylOuterRimPen = CreateDirectionalBevelPen(Color.FromArgb(0x38, 0xEA, 0xF2, 0xFF), Color.FromArgb(0x12, 0xE8, 0xC8, 0x8A), 0.8);
    private static readonly Pen GrooveDarkPen = CreatePen(Color.FromArgb(0x58, 0x00, 0x00, 0x00), 0.56);
    private static readonly Pen GrooveLightPen = CreatePen(Color.FromArgb(0x18, 0xE8, 0xF0, 0xFC), 0.44);
    private static readonly Pen GrooveFinePen = CreatePen(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF), 0.36);
    private static readonly Pen TrackGapPen = CreatePen(Color.FromArgb(0x94, 0x04, 0x05, 0x09), 1.25);
    private static readonly Pen LeadOutPen = CreatePen(Color.FromArgb(0x24, 0xE8, 0xF0, 0xFC), 0.55);
    private static readonly Pen LabelSeatShadowPen = CreatePen(Color.FromArgb(0x9C, 0x00, 0x00, 0x00), 1.45);
    private static readonly Pen LabelInnerBevelPen = CreateDirectionalBevelPen(Color.FromArgb(0x28, 0xF0, 0xF5, 0xFF), Color.FromArgb(0x14, 0xE6, 0xC6, 0x8A), 0.7);
    private static readonly Pen LabelAccentRingPen = CreatePen(Color.FromArgb(0x46, 0xE6, 0xC6, 0x8A), 0.65);
    private static readonly Pen LabelInnerRulePen = CreatePen(Color.FromArgb(0x1E, 0xDC, 0xE4, 0xF2), 0.5);
    private static readonly Pen LabelPressingMarkPen = CreatePen(Color.FromArgb(0x2C, 0xE6, 0xC6, 0x8A), 0.85, roundCaps: true);
    private static readonly Pen SleeveRightHairlinePen = CreateSleeveRightHairlinePen();

    // 3D Tonearm layered coaxial pens (ambient occlusion silhouette -> brushed titanium core -> top-left specular wire)
    private static readonly Pen ArmShadowWidePen = CreatePen(Color.FromArgb(0x26, 0x00, 0x00, 0x00), 7.2, roundCaps: true);
    private static readonly Pen ArmShadowCorePen = CreatePen(Color.FromArgb(0x4E, 0x00, 0x00, 0x00), 3.8, roundCaps: true);
    private static readonly Pen ArmAoOutlinePen = CreatePen(Color.FromArgb(0xC8, 0x05, 0x07, 0x0C), 4.3, roundCaps: true);
    private static readonly Pen ArmTubeCorePen = CreateMetallicTubePen(2.9);
    private static readonly Pen ArmTubeHighlightPen = CreateMetallicHighlightPen(0.95);
    private static readonly Pen ArmTubeWarmRimPen = CreatePen(Color.FromArgb(0x34, 0xEB, 0xCC, 0x90), 0.55, roundCaps: true);
    private static readonly Pen HeadshellRibPen = CreatePen(Color.FromArgb(0x46, 0xE8, 0xF0, 0xFC), 0.85, roundCaps: true);
    private static readonly Pen HeadshellGroovePen = CreatePen(Color.FromArgb(0x78, 0x05, 0x07, 0x0C), 0.8, roundCaps: true);
    private static readonly Pen FingerLiftPen = CreatePen(Color.FromArgb(0xC0, 0xDC, 0xE4, 0xF2), 1.05, roundCaps: true);
    private static readonly Pen FingerLiftShadowPen = CreatePen(Color.FromArgb(0x52, 0x00, 0x00, 0x00), 1.8, roundCaps: true);
    private static readonly Pen CantileverPen = CreatePen(Color.FromArgb(0xE8, 0xF5, 0xE2, 0xBC), 0.85, roundCaps: true);
    private static readonly Pen HeadshellRimPen = CreateDirectionalBevelPen(Color.FromArgb(0x52, 0xF0, 0xF5, 0xFF), Color.FromArgb(0x1E, 0xE6, 0xC6, 0x8A), 0.68);
    private static readonly Pen GimbalOuterRimPen = CreateDirectionalBevelPen(Color.FromArgb(0x4C, 0xEE, 0xF4, 0xFF), Color.FromArgb(0x16, 0xE6, 0xC6, 0x8A), 0.85);
    private static readonly Pen GimbalInnerRimPen = CreateDirectionalBevelPen(Color.FromArgb(0x3E, 0xF2, 0xF6, 0xFF), Color.FromArgb(0x24, 0x00, 0x00, 0x00), 0.72);
    private static readonly Pen BrassAccentRingPen = CreatePen(Color.FromArgb(0x8E, 0xE6, 0xC4, 0x84), 0.9);
    private static readonly Pen GimbalPivotYokePen = CreatePen(Color.FromArgb(0x82, 0xB8, 0xC4, 0xD6), 1.2, roundCaps: true);

    static StandbySleeveArt()
    {
        IsHitTestVisibleProperty.OverrideMetadata(typeof(StandbySleeveArt), new FrameworkPropertyMetadata(false));
        FocusableProperty.OverrideMetadata(typeof(StandbySleeveArt), new FrameworkPropertyMetadata(false));
    }

    /// <summary>宿主面板关闭时释放保留的 3D 黑胶唱机矢量图组缓存。 / Releases retained 3D turntable vector DrawingGroup layers when the host panel closes.</summary>
    internal void ReleaseResources()
    {
        _plinthAndPlatter = null;
        _anisotropicSheen = null;
        _labelStatic = null;
        _spindleStatic = null;
        _gimbalBaseStatic = null;
        _tonearmShadow = null;
        _tonearmBody = null;
        _stylusGlow = null;
        _grooveClip = null;
        _cachedSize = default;
        _dirty = true;
    }

    public bool IsConnected
    {
        get => (bool)GetValue(IsConnectedProperty);
        set => SetValue(IsConnectedProperty, value);
    }

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public bool UseFocusPalette
    {
        get => (bool)GetValue(UseFocusPaletteProperty);
        set => SetValue(UseFocusPaletteProperty, value);
    }

    public bool HighContrastMode
    {
        get => (bool)GetValue(HighContrastModeProperty);
        set => SetValue(HighContrastModeProperty, value);
    }

    public double TonearmEngagement
    {
        get => (double)GetValue(TonearmEngagementProperty);
        set => SetValue(TonearmEngagementProperty, value);
    }

    public double SheenAngle
    {
        get => (double)GetValue(SheenAngleProperty);
        set => SetValue(SheenAngleProperty, value);
    }

    private static void OnStaticStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StandbySleeveArt)d)._dirty = true;
    }

    private static void OnSheenAngleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StandbySleeveArt)d).SyncSpinTransforms();
    }

    private static void OnTonearmEngagementChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StandbySleeveArt)d).SyncTonearmTransforms();
    }

    private void SyncSpinTransforms()
    {
        double spin = double.IsFinite(SheenAngle) ? SheenAngle : 0.0;
        double sheenDrift = Math.Sin(spin * Math.PI / 180.0) * 9.0;
        if (_sheenRotate.Angle != sheenDrift)
            _sheenRotate.Angle = sheenDrift;
        if (_labelRotate.Angle != spin)
            _labelRotate.Angle = spin;
    }

    private void SyncTonearmTransforms()
    {
        double engagement = Math.Clamp(double.IsFinite(TonearmEngagement) ? TonearmEngagement : 0.0, 0.0, 1.0);
        double armSweepDeg = engagement * 27.5;
        if (_armRotate.Angle != armSweepDeg)
            _armRotate.Angle = armSweepDeg;

        double liftScale = 1.0 - 0.24 * engagement;
        double shadowX = 4.8 * liftScale;
        double shadowY = 6.2 * liftScale;
        if (_armShadowTranslate.X != shadowX)
            _armShadowTranslate.X = shadowX;
        if (_armShadowTranslate.Y != shadowY)
            _armShadowTranslate.Y = shadowY;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (!double.IsFinite(w) || !double.IsFinite(h) || w < 48 || h < 48)
            return;

        if (_dirty || _cachedSize != RenderSize || _plinthAndPlatter is null)
            RebuildVisualLayers(w, h);

        // 1. Plinth, recessed well, stepped aluminum platter, and vinyl groove disc
        if (_plinthAndPlatter is not null)
            dc.DrawDrawing(_plinthAndPlatter);

        // 2. Silky polar anisotropic luster across the vinyl grooves (live MIL RotateTransform — zero OnRender on spin)
        if (!HighContrastMode && _anisotropicSheen is not null && _grooveClip is not null)
        {
            dc.PushClip(_grooveClip);
            dc.PushTransform(_sheenRotate);
            dc.DrawDrawing(_anisotropicSheen);
            dc.Pop();
            dc.Pop();
        }

        // 3. Blank audiophile center label (revolves slowly with platter while playing) + stationary 3D spindle
        if (_labelStatic is not null)
        {
            dc.PushTransform(_labelRotate);
            dc.DrawDrawing(_labelStatic);
            dc.Pop();
        }

        if (_spindleStatic is not null)
            dc.DrawDrawing(_spindleStatic);

        // 4. Articulated 3D tonearm: swings smoothly from parked rest (0 deg) -> poised beside rim (~7 deg) -> vinyl groove (~27.5 deg)
        double engagement = Math.Clamp(double.IsFinite(TonearmEngagement) ? TonearmEngagement : 0.0, 0.0, 1.0);

        // Floating cast shadow of the arm & headshell onto the vinyl grooves and plinth beneath
        if (!HighContrastMode && _tonearmShadow is not null)
        {
            dc.PushTransform(_armShadowTranslate);
            dc.PushTransform(_armRotate);
            dc.DrawDrawing(_tonearmShadow);
            dc.Pop();
            dc.Pop();
        }

        // Stationary 3D gimbal turret base & tonearm rest post
        if (_gimbalBaseStatic is not null)
            dc.DrawDrawing(_gimbalBaseStatic);

        // Rotating 3D metallic tonearm assembly (counterweight + S-curve tube + headshell + brass cartridge + stylus)
        if (_tonearmBody is not null)
        {
            dc.PushTransform(_armRotate);
            dc.DrawDrawing(_tonearmBody);

            // Subtle warm optical contact glint right at the diamond stylus tip when playing on the grooves
            if (!HighContrastMode && !UseFocusPalette && IsPlaying && engagement > 0.72 && _stylusGlow is not null)
            {
                double contactAlpha = Math.Clamp((engagement - 0.72) / 0.28, 0.0, 1.0);
                dc.PushOpacity(contactAlpha);
                dc.DrawDrawing(_stylusGlow);
                dc.Pop();
            }

            dc.Pop();
        }
    }

    private void RebuildVisualLayers(double w, double h)
    {
        _cachedSize = RenderSize;
        _dirty = false;

        double side = Math.Min(w, h);
        // Classic Hi-Fi turntable layout: raised platter sits cleanly above the bottom title/artist caption
        // with balanced plinth margin on top/left, and precision gimbal turret anchored upper-right.
        _platterCenter = new Point(w * 0.428, h * 0.402);
        _pivotCenter = new Point(w * 0.838, h * 0.186);
        _platterRadius = side * 0.314;
        _vinylRadius = _platterRadius - 4.0;
        _labelRadius = _vinylRadius * 0.352;

        if (_sheenRotate.CenterX != _platterCenter.X) _sheenRotate.CenterX = _platterCenter.X;
        if (_sheenRotate.CenterY != _platterCenter.Y) _sheenRotate.CenterY = _platterCenter.Y;
        if (_labelRotate.CenterX != _platterCenter.X) _labelRotate.CenterX = _platterCenter.X;
        if (_labelRotate.CenterY != _platterCenter.Y) _labelRotate.CenterY = _platterCenter.Y;
        if (_armRotate.CenterX != _pivotCenter.X) _armRotate.CenterX = _pivotCenter.X;
        if (_armRotate.CenterY != _pivotCenter.Y) _armRotate.CenterY = _pivotCenter.Y;
        SyncSpinTransforms();
        SyncTonearmTransforms();

        if (HighContrastMode)
        {
            RebuildHighContrastLayers(w, h);
            return;
        }

        bool connected = IsConnected;
        bool playing = connected && IsPlaying;
        bool focus = UseFocusPalette;

        BuildPlinthAndPlatterLayer(w, h, playing, connected, focus);
        BuildAnisotropicSheenLayer(playing, connected, focus);
        BuildLabelAndSpindleLayers(playing, focus);
        BuildGimbalAndRestLayer(w, h, playing, connected, focus);
        BuildTonearmLayers(side, playing, focus);
    }

    private void BuildPlinthAndPlatterLayer(double w, double h, bool playing, bool connected, bool focus)
    {
        var group = new DrawingGroup();
        using (var ctx = group.Open())
        {
            // 1. Unified deep brushed obsidian turntable plinth matching the right color field
            ctx.DrawRectangle(PlinthBaseBrush, null, new Rect(0, 0, w, h));
            ctx.DrawRectangle(PlinthTopLightBrush, null, new Rect(0, 0, w, h));
            ctx.DrawRectangle(PlinthVignetteBrush, null, new Rect(0, 0, w, h));

            // 2. Subtle recessed circular platter well carved into the obsidian plinth
            double wellR = _platterRadius + 4.4;
            ctx.DrawEllipse(PlatterWellBrush, PlatterWellBevelPen, _platterCenter, wellR, wellR);

            // 3. 3D directional cast shadow of the raised aluminum platter onto the well & plinth
            ctx.DrawEllipse(PlatterCastShadowBrush, null,
                new Point(_platterCenter.X + 4.4, _platterCenter.Y + 6.4),
                _platterRadius * 1.08, _platterRadius * 1.07);

            // 4. Stepped 3D aluminum platter sidewall extrusion (shifted +2.0,+3.2 down-right for tactile 3D height)
            ctx.DrawEllipse(PlatterSidewallBrush, null,
                new Point(_platterCenter.X + 2.0, _platterCenter.Y + 3.2),
                _platterRadius, _platterRadius);

            // 5. Machined anodized aluminum platter top lip + micro-stroboscope ticks along the chamfer
            ctx.DrawEllipse(PlatterRimBrush, PlatterEdgeHighlightPen, _platterCenter, _platterRadius, _platterRadius);

            double strobeR = _platterRadius - 1.9;
            const int strobeCount = 52;
            for (int i = 0; i < strobeCount; i++)
            {
                double rad = (i / (double)strobeCount) * Math.PI * 2.0;
                double c = Math.Cos(rad);
                double s = Math.Sin(rad);
                ctx.DrawLine(StrobeTickPen,
                    new Point(_platterCenter.X + c * (strobeR - 0.55), _platterCenter.Y + s * (strobeR - 0.55)),
                    new Point(_platterCenter.X + c * (strobeR + 0.55), _platterCenter.Y + s * (strobeR + 0.55)));
            }

            // 6. Raised 180g vinyl record disc resting on the aluminum platter mat
            ctx.DrawEllipse(PlatterCastShadowBrush, null,
                new Point(_platterCenter.X + 1.1, _platterCenter.Y + 1.6),
                _vinylRadius + 1.0, _vinylRadius + 1.0);
            ctx.DrawEllipse(VinylBodyBrush, VinylOuterRimPen, _platterCenter, _vinylRadius, _vinylRadius);

            // 7. Dense concentric LP micro-grooves + two authentic track-band valleys
            double grooveStart = _labelRadius + 4.4;
            double grooveEnd = _vinylRadius - 3.0;
            double band1 = grooveStart + (grooveEnd - grooveStart) * 0.36;
            double band2 = grooveStart + (grooveEnd - grooveStart) * 0.69;

            int idx = 0;
            for (double r = grooveStart; r < grooveEnd; r += 1.62)
            {
                if (Math.Abs(r - band1) < 1.0 || Math.Abs(r - band2) < 1.0)
                {
                    ctx.DrawEllipse(null, TrackGapPen, _platterCenter, r, r);
                }
                else
                {
                    ctx.DrawEllipse(null, GrooveDarkPen, _platterCenter, r, r);
                    ctx.DrawEllipse(null, (idx % 3 == 0) ? GrooveLightPen : GrooveFinePen, _platterCenter, r + 0.50, r + 0.50);
                }
                idx++;
            }

            // Whisper-warm atmospheric ambient bounce over the vinyl deck when playing
            if (!focus && (playing || connected))
            {
                byte auraAlpha = playing ? (byte)0x10 : (byte)0x08;
                var warmBounce = CreateRadialGlow(Color.FromArgb(auraAlpha, 0xE6, 0xC6, 0x8A));
                ctx.DrawEllipse(warmBounce, null, new Point(_platterCenter.X + 12, _platterCenter.Y + 6), _vinylRadius * 1.15, _vinylRadius * 1.05);
            }

            // Corner-faded right architectural hairline uniting the turntable deck cleanly with the right stage
            ctx.DrawLine(SleeveRightHairlinePen, new Point(w - 0.5, 0), new Point(w - 0.5, h));
        }
        group.Freeze();
        _plinthAndPlatter = group;
    }

    private void BuildAnisotropicSheenLayer(bool playing, bool connected, bool focus)
    {
        var ringClip = new CombinedGeometry(
            GeometryCombineMode.Exclude,
            new EllipseGeometry(_platterCenter, _vinylRadius - 0.8, _vinylRadius - 0.8),
            new EllipseGeometry(_platterCenter, _labelRadius + 1.4, _labelRadius + 1.4));
        ringClip.Freeze();
        _grooveClip = ringClip;

        var group = new DrawingGroup();
        using (var ctx = group.Open())
        {
            double sheenOpacity = focus ? 0.56 : (playing ? 1.0 : (connected ? 0.84 : 0.72));
            ctx.PushOpacity(sheenOpacity);
            DrawSoftAnisotropicFan(ctx, _platterCenter, _vinylRadius * 1.02, centerDeg: -128, halfSpanDeg: 38,
                color: Color.FromRgb(0xEE, 0xF4, 0xFF), peakAlpha: 0.25, steps: 18);
            DrawSoftAnisotropicFan(ctx, _platterCenter, _vinylRadius * 1.02, centerDeg: 52, halfSpanDeg: 38,
                color: Color.FromRgb(0xE6, 0xEE, 0xFA), peakAlpha: 0.20, steps: 18);
            if (!focus)
            {
                DrawSoftAnisotropicFan(ctx, _platterCenter, _vinylRadius * 1.02, centerDeg: 60, halfSpanDeg: 26,
                    color: Color.FromRgb(0xEB, 0xCC, 0x90), peakAlpha: 0.11, steps: 12);
            }
            ctx.Pop();
        }
        group.Freeze();
        _anisotropicSheen = group;
    }

    private void BuildLabelAndSpindleLayers(bool playing, bool focus)
    {
        // Clean blank audiophile center label (zero logo!) with delicate debossed foil rings + subtle pressing index arc
        var labelGroup = new DrawingGroup();
        using (var ctx = labelGroup.Open())
        {
            ctx.DrawEllipse(null, LeadOutPen, _platterCenter, _labelRadius + 2.1, _labelRadius + 2.1);
            ctx.DrawEllipse(null, LabelSeatShadowPen, _platterCenter, _labelRadius + 0.5, _labelRadius + 0.5);
            ctx.DrawEllipse(LabelPaperBrush, LabelInnerBevelPen, _platterCenter, _labelRadius, _labelRadius);

            // Fine debossed metallic champagne outer rule & inner quiet ring (minimalist collector pressing look)
            double accentR = _labelRadius * 0.78;
            ctx.PushOpacity(focus ? 0.45 : (playing ? 0.92 : 0.68));
            ctx.DrawEllipse(null, LabelAccentRingPen, _platterCenter, accentR, accentR);
            ctx.Pop();
            ctx.DrawEllipse(null, LabelInnerRulePen, _platterCenter, _labelRadius * 0.44, _labelRadius * 0.44);

            // Tiny subtle radial orientation hairline on the matte label so slow vinyl rotation reads tangibly while playing
            double markR0 = _labelRadius * 0.52;
            double markR1 = _labelRadius * 0.70;
            ctx.PushOpacity(focus ? 0.35 : 0.65);
            ctx.DrawLine(LabelPressingMarkPen,
                new Point(_platterCenter.X + markR0 * 0.707, _platterCenter.Y - markR0 * 0.707),
                new Point(_platterCenter.X + markR1 * 0.707, _platterCenter.Y - markR1 * 0.707));
            ctx.Pop();
        }
        labelGroup.Freeze();
        _labelStatic = labelGroup;

        // Stationary 3D machined brushed-steel center spindle with directional cast shadow + specular dome glint
        var spindleGroup = new DrawingGroup();
        using (var ctx = spindleGroup.Open())
        {
            double holeR = Math.Max(4.2, _labelRadius * 0.19);
            double pinR = holeR * 0.70;

            // Cast shadow thrown down-right by the protruding metal spindle onto the record label
            var spindleShadow = CreateSoftShadowBrush(0x8E, 0x48, 0x10);
            ctx.DrawEllipse(spindleShadow, null, new Point(_platterCenter.X + 2.2, _platterCenter.Y + 3.0), holeR * 1.15, holeR * 1.05);

            // Recessed dark collar around the spindle hole
            ctx.DrawEllipse(HeadshellSideBrush, LabelInnerBevelPen, _platterCenter, holeR, holeR);

            // 3D protruding brushed titanium/chrome spindle cylinder + specular top catchlight
            ctx.DrawEllipse(SpindleBodyBrush, PlatterEdgeHighlightPen,
                new Point(_platterCenter.X - 0.35, _platterCenter.Y - 0.45), pinR, pinR);
            ctx.DrawEllipse(SpindleSpecBrush, null,
                new Point(_platterCenter.X - pinR * 0.42, _platterCenter.Y - pinR * 0.46),
                pinR * 0.34, pinR * 0.30);
        }
        spindleGroup.Freeze();
        _spindleStatic = spindleGroup;
    }

    private void BuildGimbalAndRestLayer(double w, double h, bool playing, bool connected, bool focus)
    {
        double side = Math.Min(w, h);
        double flangeR = side * 0.080; // ~17.9 DIP
        double innerR = flangeR * 0.67;
        double capR = flangeR * 0.34;

        var group = new DrawingGroup();
        using (var ctx = group.Open())
        {
            // 1. Arm rest cradle post sitting quietly on the right plinth margin (where the parked arm rests)
            Point restPos = new(_pivotCenter.X - side * 0.020, _pivotCenter.Y + side * 0.255);
            ctx.DrawEllipse(CreateSoftShadowBrush(0x78, 0x36, 0x0C), null,
                new Point(restPos.X + 1.8, restPos.Y + 2.4), 5.6, 5.2);
            ctx.DrawEllipse(RestPostBrush, GimbalInnerRimPen, restPos, 4.0, 4.0);
            ctx.DrawLine(ArmTubeHighlightPen, new Point(restPos.X - 2.6, restPos.Y - 1.2), new Point(restPos.X + 1.4, restPos.Y - 1.2));

            // 2. Subtle precision status cue indicator tucked below the gimbal flange
            Point ledPos = new(_pivotCenter.X + flangeR * 0.35, _pivotCenter.Y + flangeR * 1.18);
            ctx.DrawEllipse(HeadshellSideBrush, LabelInnerRulePen, ledPos, 2.3, 2.3);
            Color ledColor = playing
                ? (focus ? Color.FromRgb(0xC6, 0xB8, 0x9C) : Color.FromRgb(0xF2, 0xCE, 0x88))
                : (connected ? Color.FromRgb(0x9C, 0xAE, 0xC8) : Color.FromRgb(0x4E, 0x56, 0x66));
            if (playing && !focus)
                ctx.DrawEllipse(CreateRadialGlow(Color.FromArgb(0x66, ledColor.R, ledColor.G, ledColor.B)), null, ledPos, 6.2, 6.2);
            ctx.DrawEllipse(CreateSolidBrush(ledColor), null, ledPos, 1.35, 1.35);

            // 3. 3D Tonearm Gimbal Turret Base (layered cylindrical housing with directional shadow & metallic chamfers)
            ctx.DrawEllipse(CreateSoftShadowBrush(0x8A, 0x50, 0x18), null,
                new Point(_pivotCenter.X + 3.0, _pivotCenter.Y + 4.4), flangeR * 1.18, flangeR * 1.14);

            // Stepped lower cylindrical base wall
            ctx.DrawEllipse(PlatterSidewallBrush, null,
                new Point(_pivotCenter.X + 1.1, _pivotCenter.Y + 1.8), flangeR, flangeR);

            // Outer brushed gunmetal gimbal deck flange + 4 micro mounting rivets
            ctx.DrawEllipse(GimbalFlangeBrush, GimbalOuterRimPen, _pivotCenter, flangeR, flangeR);
            double rivetR = flangeR * 0.80;
            for (int i = 0; i < 4; i++)
            {
                double a = (45 + i * 90) * Math.PI / 180.0;
                Point rp = new(_pivotCenter.X + Math.Cos(a) * rivetR, _pivotCenter.Y + Math.Sin(a) * rivetR);
                ctx.DrawEllipse(HeadshellSideBrush, null, rp, 1.05, 1.05);
                ctx.DrawEllipse(SpindleSpecBrush, null, new Point(rp.X - 0.3, rp.Y - 0.3), 0.38, 0.38);
            }

            // Raised inner gimbal bearing housing + horizontal bearing yoke pins
            ctx.DrawEllipse(CreateSoftShadowBrush(0x78, 0x38, 0x0A), null,
                new Point(_pivotCenter.X + 1.2, _pivotCenter.Y + 1.8), innerR * 1.08, innerR * 1.08);
            ctx.DrawEllipse(GimbalInnerBrush, GimbalInnerRimPen, _pivotCenter, innerR, innerR);
            ctx.DrawLine(GimbalPivotYokePen,
                new Point(_pivotCenter.X - innerR * 0.78, _pivotCenter.Y - innerR * 0.20),
                new Point(_pivotCenter.X + innerR * 0.78, _pivotCenter.Y + innerR * 0.20));

            // Raised top machined aluminum gimbal cap with crisp upper-left keylight glint
            ctx.DrawEllipse(GimbalCapBrush, PlatterEdgeHighlightPen,
                new Point(_pivotCenter.X - 0.4, _pivotCenter.Y - 0.6), capR, capR);
            ctx.DrawEllipse(SpindleSpecBrush, null,
                new Point(_pivotCenter.X - capR * 0.38, _pivotCenter.Y - capR * 0.44), capR * 0.30, capR * 0.26);
        }
        group.Freeze();
        _gimbalBaseStatic = group;
    }

    private void BuildTonearmLayers(double side, bool playing, bool focus)
    {
        // Geometry authored in the PARKED resting orientation (TonearmEngagement == 0),
        // then smoothly rotated clockwise around _pivotCenter in OnRender so the headshell drops onto the LP grooves!
        double px = _pivotCenter.X;
        double py = _pivotCenter.Y;

        // Rear counterweight stub extending cleanly upward-right behind the pivot
        Point rearEnd = new(px + side * 0.016, py - side * 0.088);

        // Graceful classic S-shaped Hi-Fi tonearm shaft curving gently down the right margin,
        // then canting slightly inward at the headshell locking collar so it sweeps tangent to the vinyl grooves!
        Point armStart = new(px - side * 0.004, py + side * 0.022);
        Point armCtrl1 = new(px - side * 0.008, py + side * 0.195);
        Point armCtrl2 = new(px - side * 0.022, py + side * 0.300);
        Point collarPos = new(px - side * 0.056, py + side * 0.376);

        // Headshell axis angled slightly more inward (~25 deg from vertical) matching real turntable offset angle
        double shellAngleRad = 25.0 * Math.PI / 180.0;
        double dirX = -Math.Sin(shellAngleRad);
        double dirY = Math.Cos(shellAngleRad);
        double perpX = dirY;   // points right-downward (outward side of headshell)
        double perpY = -dirX;

        double shellLen = side * 0.112;   // ~25.1 DIP
        double shellHalfW = side * 0.025; // ~5.6 DIP half-width (11.2 DIP total)

        Point shellMid = new(collarPos.X + dirX * (shellLen * 0.46), collarPos.Y + dirY * (shellLen * 0.46));
        Point shellTip = new(collarPos.X + dirX * shellLen, collarPos.Y + dirY * shellLen);
        Point stylusTip = new(collarPos.X + dirX * (shellLen + 4.0), collarPos.Y + dirY * (shellLen + 4.0));

        // Build S-curve shaft path + specular offset path
        var shaftGeo = BuildBezierPath(armStart, armCtrl1, armCtrl2, collarPos);
        var shaftHighlightGeo = BuildBezierPath(
            new Point(armStart.X - 0.65, armStart.Y - 0.35),
            new Point(armCtrl1.X - 0.65, armCtrl1.Y - 0.35),
            new Point(armCtrl2.X - 0.65, armCtrl2.Y - 0.35),
            new Point(collarPos.X - 0.65, collarPos.Y - 0.35));
        var shaftWarmRimGeo = BuildBezierPath(
            new Point(armStart.X + 0.75, armStart.Y + 0.35),
            new Point(armCtrl1.X + 0.75, armCtrl1.Y + 0.35),
            new Point(armCtrl2.X + 0.75, armCtrl2.Y + 0.35),
            new Point(collarPos.X + 0.75, collarPos.Y + 0.35));

        // Build 3D chamfered headshell polygon (top face + 3D extruded dark side wall)
        var shellTopGeo = BuildHeadshellPolygon(collarPos, dirX, dirY, perpX, perpY, shellLen, shellHalfW);
        var shellSideGeo = BuildHeadshellPolygon(
            new Point(collarPos.X + 1.2, collarPos.Y + 1.8), dirX, dirY, perpX, perpY, shellLen, shellHalfW);

        // Curved finger-lift lever jutting cleanly from the outer (right) flank of the headshell
        Point liftBase = new(shellMid.X + perpX * (shellHalfW * 0.85), shellMid.Y + perpY * (shellHalfW * 0.85));
        Point liftCtrl = new(liftBase.X + perpX * 6.5 + dirX * 1.5, liftBase.Y + perpY * 6.5 + dirY * 1.5);
        Point liftEnd = new(liftBase.X + perpX * 8.6 + dirX * 5.2, liftBase.Y + perpY * 8.6 + dirY * 5.2);
        var fingerLiftGeo = BuildQuadPath(liftBase, liftCtrl, liftEnd);

        // 1. Floating cast shadow group (rendered underneath the arm onto the vinyl grooves!)
        var shadowGroup = new DrawingGroup();
        using (var ctx = shadowGroup.Open())
        {
            ctx.DrawLine(ArmShadowCorePen, _pivotCenter, rearEnd);
            ctx.DrawGeometry(null, ArmShadowWidePen, shaftGeo);
            ctx.DrawGeometry(null, ArmShadowCorePen, shaftGeo);
            ctx.DrawGeometry(CreateSolidBrush(Color.FromArgb(0x52, 0x00, 0x00, 0x00)), null, shellTopGeo);
            ctx.DrawGeometry(null, FingerLiftShadowPen, fingerLiftGeo);
        }
        shadowGroup.Freeze();
        _tonearmShadow = shadowGroup;

        // 2. Main 3D metallic tonearm body group
        var bodyGroup = new DrawingGroup();
        using (var ctx = bodyGroup.Open())
        {
            // Rear counterweight stub + 3D cylindrical counterweight drum with champagne tracking-force ring
            ctx.DrawLine(ArmAoOutlinePen, _pivotCenter, rearEnd);
            ctx.DrawLine(ArmTubeCorePen, _pivotCenter, rearEnd);

            Point cwCenter = new(px + side * 0.011, py - side * 0.060);
            double cwAngleDeg = Math.Atan2(rearEnd.Y - py, rearEnd.X - px) * 180.0 / Math.PI + 90.0;
            ctx.PushTransform(new RotateTransform(cwAngleDeg, cwCenter.X, cwCenter.Y));
            var cwRect = new Rect(cwCenter.X - 5.4, cwCenter.Y - 6.8, 10.8, 13.6);
            ctx.DrawRoundedRectangle(HeadshellSideBrush, null, new Rect(cwRect.X + 0.9, cwRect.Y + 1.2, cwRect.Width, cwRect.Height), 2.4, 2.4);
            ctx.DrawRoundedRectangle(CounterweightBrush, HeadshellRimPen, cwRect, 2.2, 2.2);
            ctx.DrawLine(BrassAccentRingPen, new Point(cwRect.Left + 0.8, cwRect.Bottom - 3.0), new Point(cwRect.Right - 0.8, cwRect.Bottom - 3.0));
            ctx.Pop();

            // S-shaped 3D brushed titanium tonearm tube (ambient occlusion edge -> metallic core -> offset keylight wire)
            ctx.DrawGeometry(null, ArmAoOutlinePen, shaftGeo);
            ctx.DrawGeometry(null, ArmTubeCorePen, shaftGeo);
            ctx.DrawGeometry(null, ArmTubeHighlightPen, shaftHighlightGeo);
            if (!focus)
                ctx.DrawGeometry(null, ArmTubeWarmRimPen, shaftWarmRimGeo);

            // Machined knurled locking collar joining arm tube to headshell
            double collarAngleDeg = Math.Atan2(dirY, dirX) * 180.0 / Math.PI - 90.0;
            ctx.PushTransform(new RotateTransform(collarAngleDeg, collarPos.X, collarPos.Y));
            ctx.DrawRoundedRectangle(CounterweightBrush, PlatterEdgeHighlightPen,
                new Rect(collarPos.X - 3.0, collarPos.Y - 2.6, 6.0, 5.2), 1.2, 1.2);
            ctx.Pop();

            // Finger-lift wire lever
            ctx.DrawGeometry(null, FingerLiftShadowPen, fingerLiftGeo);
            ctx.DrawGeometry(null, FingerLiftPen, fingerLiftGeo);

            // 3D beveled headshell housing (dark extruded lower wall -> brushed gunmetal top plate + machined center spine rib)
            ctx.DrawGeometry(HeadshellSideBrush, null, shellSideGeo);
            ctx.DrawGeometry(HeadshellTopBrush, HeadshellRimPen, shellTopGeo);

            // Precision longitudinal machined spine ridge + recessed mounting channels (authentic B&O/Ortofon industrial craft)
            Point ribStart = new(collarPos.X + dirX * (shellLen * 0.18), collarPos.Y + dirY * (shellLen * 0.18));
            Point ribEnd = new(collarPos.X + dirX * (shellLen * 0.72), collarPos.Y + dirY * (shellLen * 0.72));
            ctx.DrawLine(HeadshellGroovePen,
                new Point(ribStart.X + perpX * 1.15, ribStart.Y + perpY * 1.15),
                new Point(ribEnd.X + perpX * 1.15, ribEnd.Y + perpY * 1.15));
            ctx.DrawLine(HeadshellRibPen,
                new Point(ribStart.X - perpX * 0.35, ribStart.Y - perpY * 0.35),
                new Point(ribEnd.X - perpX * 0.35, ribEnd.Y - perpY * 0.35));

            // Machined brushed-champagne cartridge nose + diamond stylus cantilever & needle tip
            Point cartCenter = new(collarPos.X + dirX * (shellLen * 0.87), collarPos.Y + dirY * (shellLen * 0.87));
            ctx.PushTransform(new RotateTransform(collarAngleDeg, cartCenter.X, cartCenter.Y));
            ctx.DrawRoundedRectangle(HeadshellSideBrush, null,
                new Rect(cartCenter.X - shellHalfW * 0.56 + 0.7, cartCenter.Y - 1.7 + 1.0, shellHalfW * 1.12, 4.6), 1.0, 1.0);
            ctx.DrawRoundedRectangle(CartridgeBrassBrush, null,
                new Rect(cartCenter.X - shellHalfW * 0.56, cartCenter.Y - 1.9, shellHalfW * 1.12, 4.6), 1.0, 1.0);
            ctx.Pop();

            ctx.DrawLine(CantileverPen, shellTip, stylusTip);
            ctx.DrawEllipse(StylusCoreBrush, null, stylusTip, 0.95, 0.95);

            // Tiny metallic pivot hub overlay cap so the arm cleanly passes under the top bearing finial
            double finialR = side * 0.022;
            ctx.DrawEllipse(GimbalCapBrush, PlatterEdgeHighlightPen,
                new Point(px - 0.35, py - 0.50), finialR, finialR);
            ctx.DrawEllipse(SpindleSpecBrush, null,
                new Point(px - finialR * 0.36, py - finialR * 0.44), finialR * 0.32, finialR * 0.28);
        }
        bodyGroup.Freeze();
        _tonearmBody = bodyGroup;

        // 3. Whisper-soft warm studio reflection right at the stylus contact point when playing
        var glowGroup = new DrawingGroup();
        using (var ctx = glowGroup.Open())
        {
            ctx.DrawEllipse(StylusWarmGlowBrush, null, stylusTip, 4.4, 4.4);
            ctx.DrawEllipse(StylusCoreBrush, null, stylusTip, 1.0, 1.0);
        }
        glowGroup.Freeze();
        _stylusGlow = glowGroup;
    }

    private void RebuildHighContrastLayers(double w, double h)
    {
        double side = Math.Min(w, h);
        var fgPen = new Pen(SystemColors.WindowTextBrush, 1.1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        fgPen.Freeze();
        var mutedPen = new Pen(SystemColors.GrayTextBrush, 0.8);
        mutedPen.Freeze();
        var accentPen = new Pen(SystemColors.HighlightBrush, 2.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        accentPen.Freeze();

        var platter = new DrawingGroup();
        using (var ctx = platter.Open())
        {
            ctx.DrawRectangle(SystemColors.WindowBrush, null, new Rect(0, 0, w, h));
            ctx.DrawEllipse(null, fgPen, _platterCenter, _platterRadius, _platterRadius);
            ctx.DrawEllipse(null, mutedPen, _platterCenter, _vinylRadius * 0.72, _vinylRadius * 0.72);
            ctx.DrawEllipse(null, fgPen, _platterCenter, _labelRadius, _labelRadius);
            ctx.DrawEllipse(SystemColors.WindowTextBrush, null, _platterCenter, 3.2, 3.2);
            ctx.DrawLine(mutedPen, new Point(w - 0.5, 0), new Point(w - 0.5, h));
        }
        platter.Freeze();
        _plinthAndPlatter = platter;
        _anisotropicSheen = null;
        _grooveClip = null;
        _labelStatic = null;
        _spindleStatic = null;
        _tonearmShadow = null;
        _stylusGlow = null;

        var gimbal = new DrawingGroup();
        using (var ctx = gimbal.Open())
        {
            ctx.DrawEllipse(SystemColors.WindowBrush, fgPen, _pivotCenter, side * 0.072, side * 0.072);
        }
        gimbal.Freeze();
        _gimbalBaseStatic = gimbal;

        Point collar = new(_pivotCenter.X - side * 0.056, _pivotCenter.Y + side * 0.415);
        Point tip = new(collar.X - side * 0.052, collar.Y + side * 0.115);
        var arm = new DrawingGroup();
        using (var ctx = arm.Open())
        {
            ctx.DrawLine(accentPen, _pivotCenter, collar);
            ctx.DrawLine(accentPen, collar, tip);
        }
        arm.Freeze();
        _tonearmBody = arm;
    }

    private static Geometry BuildBezierPath(Point p0, Point c1, Point c2, Point p1)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, isFilled: false, isClosed: false);
            ctx.BezierTo(c1, c2, p1, isStroked: true, isSmoothJoin: true);
        }
        geo.Freeze();
        return geo;
    }

    private static Geometry BuildQuadPath(Point p0, Point c, Point p1)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, isFilled: false, isClosed: false);
            ctx.QuadraticBezierTo(c, p1, isStroked: true, isSmoothJoin: true);
        }
        geo.Freeze();
        return geo;
    }

    private static Geometry BuildHeadshellPolygon(
        Point origin, double dx, double dy, double px, double py, double length, double halfW)
    {
        double rearHalfW = halfW * 0.62;
        double frontHalfW = halfW * 0.90;
        double shoulder = length * 0.22;

        Point P(double along, double across) => new(
            origin.X + dx * along + px * across,
            origin.Y + dy * along + py * across);

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(P(0, -rearHalfW), isFilled: true, isClosed: true);
            ctx.LineTo(P(0, rearHalfW), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(P(shoulder, halfW), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(P(length * 0.86, frontHalfW), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(P(length, frontHalfW * 0.62), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(P(length, -frontHalfW * 0.62), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(P(length * 0.86, -frontHalfW), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(P(shoulder, -halfW), isStroked: true, isSmoothJoin: true);
        }
        geo.Freeze();
        return geo;
    }

    private static void DrawSoftAnisotropicFan(
        DrawingContext ctx,
        Point center,
        double radius,
        double centerDeg,
        double halfSpanDeg,
        Color color,
        double peakAlpha,
        int steps)
    {
        double prevWeight = 0.0;
        for (int i = steps; i >= 1; i--)
        {
            double u = i / (double)steps;
            double currentWeight = Math.Pow(Math.Cos((u - 1.0 / (steps * 2.0)) * (Math.PI * 0.5)), 2.35);
            double deltaAlpha = Math.Clamp((currentWeight - prevWeight) * peakAlpha, 0.0, 0.35);
            prevWeight = currentWeight;
            if (deltaAlpha <= 0.001)
                continue;

            double span = halfSpanDeg * u;
            byte a = (byte)Math.Clamp(Math.Round(deltaAlpha * 255.0), 1, 255);
            var brush = CreateRadialSheenBrush(color, a);
            ctx.DrawGeometry(brush, null, BuildSheenWedge(center, radius, centerDeg - span, centerDeg + span));
        }
    }

    private static Geometry BuildSheenWedge(Point center, double radius, double startDeg, double endDeg)
    {
        Point At(double deg) => new(
            center.X + Math.Cos(deg * Math.PI / 180.0) * radius,
            center.Y + Math.Sin(deg * Math.PI / 180.0) * radius);

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(center, isFilled: true, isClosed: true);
            ctx.LineTo(At(startDeg), isStroked: false, isSmoothJoin: false);
            ctx.ArcTo(At(endDeg), new Size(radius, radius), 0, Math.Abs(endDeg - startDeg) > 180,
                SweepDirection.Clockwise, isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static Brush CreateRadialSheenBrush(Color color, byte peakAlpha)
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, color.R, color.G, color.B), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(peakAlpha * 0.55), color.R, color.G, color.B), 0.52));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(peakAlpha, color.R, color.G, color.B), 0.84));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(peakAlpha * 0.35), color.R, color.G, color.B), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreatePlinthBaseBrush()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.06, 0.0),
            EndPoint = new Point(1.0, 1.0),
            ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x18, 0x1C, 0x26), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x12, 0x15, 0x1E), 0.54));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x0D, 0x10, 0x17), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreatePlinthTopLightBrush()
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.18, 0.14),
            GradientOrigin = new Point(0.14, 0.10),
            RadiusX = 0.82,
            RadiusY = 0.74
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, 0xDE, 0xE8, 0xFC), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x07, 0xDE, 0xE8, 0xFC), 0.48));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xDE, 0xE8, 0xFC), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreatePlinthVignetteBrush()
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.45, 0.44),
            GradientOrigin = new Point(0.45, 0.44),
            RadiusX = 0.76,
            RadiusY = 0.76
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 0.58));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x30, 0x03, 0x04, 0x08), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreatePlatterWellBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.15, 0.1), EndPoint = new Point(0.85, 0.9) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x09, 0x0B, 0x10), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x0E, 0x11, 0x18), 0.65));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x15, 0x19, 0x22), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreatePlatterSidewallBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.15, 0.1), EndPoint = new Point(0.85, 0.9) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x2A, 0x30, 0x3C), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x14, 0x18, 0x21), 0.55));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x09, 0x0B, 0x11), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreatePlatterRimBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.12, 0.08), EndPoint = new Point(0.88, 0.92) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x4C, 0x55, 0x67), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x28, 0x2E, 0x3B), 0.36));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x18, 0x1C, 0x25), 0.68));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x36, 0x3A, 0x45), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateVinylBodyBrush()
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.48, 0.48),
            GradientOrigin = new Point(0.30, 0.24),
            RadiusX = 0.74,
            RadiusY = 0.74
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x23, 0x28, 0x34), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x14, 0x18, 0x21), 0.55));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x0D, 0x10, 0x17), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateLabelPaperBrush()
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.48, 0.48),
            GradientOrigin = new Point(0.32, 0.26),
            RadiusX = 0.75,
            RadiusY = 0.75
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x27, 0x2A, 0x35), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x19, 0x1C, 0x25), 0.60));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x11, 0x14, 0x1C), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateSpindleBodyBrush()
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.28, 0.24),
            RadiusX = 0.65,
            RadiusY = 0.65
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xF0, 0xF4, 0xFC), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x8D, 0x98, 0xAC), 0.48));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x2C, 0x32, 0x40), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateGimbalFlangeBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.14, 0.08), EndPoint = new Point(0.86, 0.92) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x36, 0x3D, 0x4D), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x1C, 0x20, 0x2A), 0.52));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x10, 0x13, 0x1A), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateGimbalInnerBrush()
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.32, 0.26),
            RadiusX = 0.70,
            RadiusY = 0.70
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x46, 0x4E, 0x60), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x23, 0x28, 0x34), 0.56));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x13, 0x16, 0x1F), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateGimbalCapBrush()
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.28, 0.24),
            RadiusX = 0.68,
            RadiusY = 0.68
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xD8, 0xE0, 0xEE), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x74, 0x7E, 0x92), 0.48));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x26, 0x2B, 0x38), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateCounterweightBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x26, 0x2C, 0x38), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x9E, 0xA8, 0xBC), 0.30));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x52, 0x5B, 0x6E), 0.62));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x1E, 0x23, 0x2E), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateHeadshellTopBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.08, 0.05), EndPoint = new Point(0.92, 0.95) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x4C, 0x55, 0x67), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x2A, 0x30, 0x3E), 0.45));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x18, 0x1C, 0x26), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateCartridgeBrassBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x8C, 0x70, 0x42), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xF0, 0xD2, 0x98), 0.36));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xC6, 0xA2, 0x66), 0.72));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x6C, 0x54, 0x30), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateRestPostBrush()
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.30, 0.26),
            RadiusX = 0.70,
            RadiusY = 0.70
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x5A, 0x63, 0x76), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x26, 0x2B, 0x36), 0.58));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x12, 0x15, 0x1D), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Pen CreateMetallicTubePen(double thickness)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.1, 0.0), EndPoint = new Point(0.9, 1.0) };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xC6, 0xD0, 0xE0), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x7E, 0x89, 0x9C), 0.44));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xA8, 0xB2, 0xC4), 0.76));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x58, 0x62, 0x74), 1.0));
        brush.Freeze();
        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    private static Pen CreateMetallicHighlightPen(double thickness)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.2, 0.0), EndPoint = new Point(0.8, 1.0) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 0xF4, 0xF8, 0xFF), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xDC, 0xFA, 0xFC, 0xFF), 0.36));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x9C, 0xE8, 0xF0, 0xFC), 0.74));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x54, 0xDC, 0xE4, 0xF4), 1.0));
        brush.Freeze();
        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    private static Pen CreateDirectionalBevelPen(Color topLeft, Color bottomRight, double thickness)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.12, 0.06), EndPoint = new Point(0.88, 0.94) };
        brush.GradientStops.Add(new GradientStop(topLeft, 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 0.50));
        brush.GradientStops.Add(new GradientStop(bottomRight, 1.0));
        brush.Freeze();
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private static Pen CreateSleeveRightHairlinePen()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x1A, 0xE6, 0xEE, 0xFA), 0.16));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, 0xE6, 0xEE, 0xFA), 0.84));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
        brush.Freeze();
        var pen = new Pen(brush, 0.75);
        pen.Freeze();
        return pen;
    }

    private static Brush CreateSoftShadowBrush(byte innerAlpha, byte midAlpha, byte outerAlpha)
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(innerAlpha, 0x00, 0x00, 0x00), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(midAlpha, 0x00, 0x00, 0x00), 0.68));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(outerAlpha, 0x00, 0x00, 0x00), 0.88));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateRadialGlow(Color core, Color? mid = null)
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(core, 0.0));
        if (mid is { } m)
            brush.GradientStops.Add(new GradientStop(m, 0.55));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, core.R, core.G, core.B), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateSolidBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(Color color, double thickness, bool roundCaps = false)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness);
        if (roundCaps)
        {
            pen.StartLineCap = PenLineCap.Round;
            pen.EndLineCap = PenLineCap.Round;
        }
        pen.Freeze();
        return pen;
    }
}
