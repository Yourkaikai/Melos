using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Components;

/// <summary>
/// Dry matte obsidian vinyl record surface for the Sleeved Vinyl Monolith panel.
/// Renders dense, finely etched concentric LP grooves and a crisp luminous Melos
/// crescent edge light along the exposed arc — zero oily plastic dome glare.
/// </summary>
public sealed class MatteVinylDisc : FrameworkElement
{
    public static readonly DependencyProperty RimColorProperty = DependencyProperty.Register(
        nameof(RimColor), typeof(Color), typeof(MatteVinylDisc),
        new FrameworkPropertyMetadata(Color.FromRgb(0xC8, 0xDA, 0xEE), FrameworkPropertyMetadataOptions.AffectsRender, OnVisualChanged));

    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(MatteVinylDisc),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnVisualChanged));

    private DrawingGroup? _staticBody;
    private Size _cachedSize;
    private Pen? _rimBloomWidePen;
    private Pen? _rimBloomMidPen;
    private Pen? _rimCorePen;
    private Geometry? _crescentArc;
    private bool _rimDirty = true;

    private static readonly Brush DiscFill = CreateDiscFill();
    private static readonly Brush DryAnisotropicSheen = CreateDryAnisotropicSheen();
    private static readonly Pen OuterOutlinePen = CreatePen(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF), 0.8);
    private static readonly Pen GrooveDarkPen = CreatePen(Color.FromArgb(0x98, 0x00, 0x00, 0x00), 0.62);
    private static readonly Pen GrooveLightPen = CreatePen(Color.FromArgb(0x32, 0xEB, 0xF2, 0xFC), 0.46);
    private static readonly Pen GrooveFinePen = CreatePen(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF), 0.36);
    private static readonly Pen TrackGapPen = CreatePen(Color.FromArgb(0xC0, 0x03, 0x04, 0x07), 1.45);
    private static readonly Pen LeadOutPen = CreatePen(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF), 0.65);
    private static readonly Pen LabelSeatShadowPen = CreatePen(Color.FromArgb(0xB8, 0x00, 0x00, 0x00), 1.6);

    static MatteVinylDisc()
    {
        IsHitTestVisibleProperty.OverrideMetadata(typeof(MatteVinylDisc), new FrameworkPropertyMetadata(false));
        FocusableProperty.OverrideMetadata(typeof(MatteVinylDisc), new FrameworkPropertyMetadata(false));
    }

    public Color RimColor
    {
        get => (Color)GetValue(RimColorProperty);
        set => SetValue(RimColorProperty, value);
    }

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((MatteVinylDisc)d)._rimDirty = true;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double diameter = Math.Min(ActualWidth, ActualHeight);
        if (!double.IsFinite(diameter) || diameter < 32) return;

        if (_staticBody is null || _cachedSize != RenderSize)
        {
            BuildStaticGeometry(diameter);
            _rimDirty = true;
        }

        if (_rimDirty)
        {
            RebuildRimPens();
        }

        drawing.DrawDrawing(_staticBody);

        // Crisp luminous Melos crescent edge light (layered soft bloom + razor-sharp luminous core)
        if (_crescentArc is not null)
        {
            if (_rimBloomWidePen is not null) drawing.DrawGeometry(null, _rimBloomWidePen, _crescentArc);
            if (_rimBloomMidPen is not null) drawing.DrawGeometry(null, _rimBloomMidPen, _crescentArc);
            if (_rimCorePen is not null) drawing.DrawGeometry(null, _rimCorePen, _crescentArc);
        }
    }

    private void BuildStaticGeometry(double diameter)
    {
        _cachedSize = RenderSize;
        double radius = diameter / 2.0;
        double labelRadius = radius * 0.32;
        Point center = new(ActualWidth / 2.0, ActualHeight / 2.0);

        var group = new DrawingGroup();
        using (var ctx = group.Open())
        {
            // Deep dry matte anodized graphite LP body
            ctx.DrawEllipse(DiscFill, OuterOutlinePen, center, radius - 0.5, radius - 0.5);

            // Subtle dry diagonal groove-catch gradient (pure machined graphite, zero plastic dome)
            ctx.DrawEllipse(DryAnisotropicSheen, null, center, radius - 1.5, radius - 1.5);

            // Dense, authentic concentric LP micro-grooves with quiet track-band separators
            double grooveStart = labelRadius + 5.0;
            double grooveEnd = radius - 3.2;
            double band1 = labelRadius + (grooveEnd - labelRadius) * 0.36;
            double band2 = labelRadius + (grooveEnd - labelRadius) * 0.69;

            int ringIndex = 0;
            for (double r = grooveStart; r < grooveEnd; r += 1.65)
            {
                if (Math.Abs(r - band1) < 1.1 || Math.Abs(r - band2) < 1.1)
                {
                    ctx.DrawEllipse(null, TrackGapPen, center, r, r);
                }
                else
                {
                    ctx.DrawEllipse(null, GrooveDarkPen, center, r, r);
                    ctx.DrawEllipse(null, (ringIndex % 3 == 0) ? GrooveLightPen : GrooveFinePen, center, r + 0.55, r + 0.55);
                }
                ringIndex++;
            }

            ctx.DrawEllipse(null, LeadOutPen, center, labelRadius + 2.6, labelRadius + 2.6);
            ctx.DrawEllipse(null, LabelSeatShadowPen, center, labelRadius + 0.6, labelRadius + 0.6);
        }
        group.Freeze();
        _staticBody = group;

        _crescentArc = BuildArc(center, radius - 1.1, -82, 82);
    }

    private void RebuildRimPens()
    {
        _rimDirty = false;
        Color accent = RimColor;
        // Warm pearlescent album-tinted crescent light matching the taskbar capsule's glow temperature
        Color coreColor = Lerp(accent, Colors.White, 0.62);
        Color glowColor = Lerp(accent, Colors.White, 0.28);

        double playScale = IsPlaying ? 1.0 : 0.60;

        _rimCorePen = CreateCrescentPen(coreColor,
            (byte)Math.Round(226 * playScale),
            (byte)Math.Round(154 * playScale),
            1.45);

        _rimBloomMidPen = CreateCrescentPen(glowColor,
            (byte)Math.Round(98 * playScale),
            (byte)Math.Round(58 * playScale),
            5.2);

        _rimBloomWidePen = CreateCrescentPen(glowColor,
            (byte)Math.Round(44 * playScale),
            (byte)Math.Round(24 * playScale),
            11.5);
    }

    private static Pen CreateCrescentPen(Color color, byte peakAlpha, byte midAlpha, double thickness)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1)
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, color.R, color.G, color.B), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(peakAlpha, color.R, color.G, color.B), 0.22));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(midAlpha, color.R, color.G, color.B), 0.50));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(peakAlpha, color.R, color.G, color.B), 0.78));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, color.R, color.G, color.B), 1.0));
        brush.Freeze();

        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        return pen;
    }

    private static Brush CreateDiscFill()
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.46, 0.48),
            GradientOrigin = new Point(0.38, 0.34),
            RadiusX = 0.74,
            RadiusY = 0.74
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x27, 0x2B, 0x33), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x17, 0x1A, 0x21), 0.52));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x0C, 0x0E, 0x13), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateDryAnisotropicSheen()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.15, 0.05),
            EndPoint = new Point(0.85, 0.95)
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x16, 0xDF, 0xE8, 0xF5), 0.32));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.52));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x12, 0xDF, 0xE8, 0xF5), 0.76));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(Color color, double width)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }

    private static Color Lerp(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static Geometry BuildArc(Point center, double radius, double startDeg, double endDeg)
    {
        Point At(double deg) => new(
            center.X + Math.Cos(deg * Math.PI / 180.0) * radius,
            center.Y + Math.Sin(deg * Math.PI / 180.0) * radius);

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(At(startDeg), false, false);
            ctx.ArcTo(At(endDeg), new Size(radius, radius), 0, Math.Abs(endDeg - startDeg) > 180,
                SweepDirection.Clockwise, true, false);
        }
        geom.Freeze();
        return geom;
    }
}
