using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Components;

/// <summary>
/// Renders 48 ultra-fine 1px precision radial acoustic dial needles tightly arrayed
/// along the exposed luminous crescent rim of the emerging matte vinyl disc.
/// Smoothly interpolates live WASAPI FFT bands across all 48 fine instrument ticks.
/// </summary>
public sealed class RadialVinylSpectrum : FrameworkElement
{
    public const int BandCount = 40;
    private const double StartAngleDeg = -84.0;
    private const double EndAngleDeg = 84.0;

    public static readonly DependencyProperty DiscRadiusProperty = DependencyProperty.Register(
        nameof(DiscRadius), typeof(double), typeof(RadialVinylSpectrum),
        new FrameworkPropertyMetadata(98.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PrimaryColorProperty = DependencyProperty.Register(
        nameof(PrimaryColor), typeof(Color), typeof(RadialVinylSpectrum),
        new FrameworkPropertyMetadata(Color.FromRgb(0xC8, 0xDA, 0xEE), FrameworkPropertyMetadataOptions.AffectsRender, OnColorChanged));

    public static readonly DependencyProperty SecondaryColorProperty = DependencyProperty.Register(
        nameof(SecondaryColor), typeof(Color), typeof(RadialVinylSpectrum),
        new FrameworkPropertyMetadata(Color.FromRgb(0x96, 0xAE, 0xCC), FrameworkPropertyMetadataOptions.AffectsRender, OnColorChanged));

    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(RadialVinylSpectrum),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly (double Cos, double Sin, double EdgeEnvelope, bool Major)[] NeedleGeometry = BuildNeedleGeometry();

    private readonly double[] _levels = new double[BandCount];
    private readonly Pen[] _activePens = new Pen[BandCount];
    private readonly Pen[] _idlePens = new Pen[BandCount];
    private double _cachedStrokeWidth = -1;
    private double _cachedDpiScaleX = -1;
    private bool _pensDirty = true;

    private static (double Cos, double Sin, double EdgeEnvelope, bool Major)[] BuildNeedleGeometry()
    {
        var table = new (double Cos, double Sin, double EdgeEnvelope, bool Major)[BandCount];
        for (int i = 0; i < BandCount; i++)
        {
            double t = i / (double)(BandCount - 1);
            double rad = (StartAngleDeg + (EndAngleDeg - StartAngleDeg) * t) * (Math.PI / 180.0);
            table[i] = (Math.Cos(rad), Math.Sin(rad), Math.Sin(t * Math.PI), i % 4 == 0);
        }
        return table;
    }

    static RadialVinylSpectrum()
    {
        IsHitTestVisibleProperty.OverrideMetadata(typeof(RadialVinylSpectrum), new FrameworkPropertyMetadata(false));
        FocusableProperty.OverrideMetadata(typeof(RadialVinylSpectrum), new FrameworkPropertyMetadata(false));
    }

    public double DiscRadius
    {
        get => (double)GetValue(DiscRadiusProperty);
        set => SetValue(DiscRadiusProperty, value);
    }

    public Color PrimaryColor
    {
        get => (Color)GetValue(PrimaryColorProperty);
        set => SetValue(PrimaryColorProperty, value);
    }

    public Color SecondaryColor
    {
        get => (Color)GetValue(SecondaryColorProperty);
        set => SetValue(SecondaryColorProperty, value);
    }

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    private static void OnColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((RadialVinylSpectrum)d)._pensDirty = true;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _cachedDpiScaleX = newDpi.DpiScaleX > 0 ? newDpi.DpiScaleX : 1.0;
        _pensDirty = true;
        InvalidateVisual();
    }

    /// <summary>Updates damped needle lengths from live WASAPI FFT samples (interpolated cleanly across 48 needles).</summary>
    public bool UpdateLevels(ReadOnlySpan<float> samples, double deltaSeconds, bool active)
    {
        double attack = 1.0 - Math.Exp(-deltaSeconds / 0.042);
        double release = 1.0 - Math.Exp(-deltaSeconds / 0.155);
        bool changed = false;
        int srcCount = samples.Length;

        for (int i = 0; i < BandCount; i++)
        {
            double target = 0.0;
            if (active && srcCount > 0)
            {
                // Symmetric distribution: rich mid/bass peaks gracefully around upper & lower exposed arcs
                double sym = Math.Abs((i / (double)(BandCount - 1)) * 2.0 - 1.0);
                double srcPos = sym * (srcCount - 1);
                int idx0 = Math.Clamp((int)Math.Floor(srcPos), 0, srcCount - 1);
                int idx1 = Math.Clamp(idx0 + 1, 0, srcCount - 1);
                double frac = srcPos - idx0;
                double raw = samples[idx0] * (1.0 - frac) + samples[idx1] * frac;
                if (double.IsFinite(raw) && raw > 0.0)
                {
                    target = Math.Clamp(Math.Pow(raw, 0.76), 0.0, 1.0);
                }
            }

            double prev = _levels[i];
            double next = target > prev
                ? prev + (target - prev) * attack
                : prev + (target - prev) * release;
            if (next < 0.002 && target == 0.0) next = 0.0;
            if (Math.Abs(next - prev) > 0.001) changed = true;
            _levels[i] = next;
        }

        if (changed) InvalidateVisual();
        return changed;
    }

    public void SetStaticPreviewLevels(ReadOnlySpan<double> levels)
    {
        int srcCount = levels.Length;
        for (int i = 0; i < BandCount; i++)
        {
            if (srcCount == 0)
            {
                _levels[i] = 0;
                continue;
            }
            double pos = (i / (double)(BandCount - 1)) * (srcCount - 1);
            int idx0 = Math.Clamp((int)Math.Floor(pos), 0, srcCount - 1);
            int idx1 = Math.Clamp(idx0 + 1, 0, srcCount - 1);
            double frac = pos - idx0;
            _levels[i] = Math.Clamp(levels[idx0] * (1.0 - frac) + levels[idx1] * frac, 0.0, 1.0);
        }
        InvalidateVisual();
    }

    public void ResetLevels()
    {
        Array.Clear(_levels);
        InvalidateVisual();
    }

    private void EnsurePens(double strokeWidth)
    {
        if (!_pensDirty && Math.Abs(_cachedStrokeWidth - strokeWidth) < 0.001)
            return;

        _cachedStrokeWidth = strokeWidth;
        _pensDirty = false;
        Color primary = PrimaryColor;
        Color secondary = SecondaryColor;

        for (int i = 0; i < BandCount; i++)
        {
            double t = i / (double)(BandCount - 1);
            double edgeEnvelope = Math.Sin(t * Math.PI);
            double fade = 0.30 + 0.70 * Math.Pow(edgeEnvelope, 0.55);

            Color blended = Lerp(secondary, primary, edgeEnvelope);
            // Warm desaturated pearl-album tint matching the taskbar capsule's 4-bar spectrum
            Color lifted = Lerp(blended, Colors.White, 0.48);

            bool major = i % 4 == 0;
            byte activeAlpha = (byte)Math.Clamp(Math.Round((major ? 228 : 172) * fade), 54, 240);
            byte idleAlpha = (byte)Math.Clamp(Math.Round((major ? 138 : 92) * fade), 32, 152);

            _activePens[i] = CreateFrozenPen(Color.FromArgb(activeAlpha, lifted.R, lifted.G, lifted.B), strokeWidth);
            _idlePens[i] = CreateFrozenPen(Color.FromArgb(idleAlpha, lifted.R, lifted.G, lifted.B), strokeWidth);
        }
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;

        if (_cachedDpiScaleX <= 0)
        {
            double rawScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            _cachedDpiScaleX = rawScale > 0 ? rawScale : 1.0;
        }
        double strokeWidth = Math.Clamp(1.0 / Math.Max(1.0, _cachedDpiScaleX) * 1.05, 0.72, 1.05);
        EnsurePens(strokeWidth);

        Point center = new(ActualWidth / 2.0, ActualHeight / 2.0);
        double innerBase = DiscRadius + 2.8;
        bool playing = IsPlaying;

        for (int i = 0; i < BandCount; i++)
        {
            ref readonly var g = ref NeedleGeometry[i];
            double level = _levels[i];

            // Soft precision acoustic dial cadence
            double baseTick = g.Major ? 5.2 : 2.6;
            double dynamicReach = playing ? (level * (g.Major ? 10.0 : 7.2) * (0.55 + 0.45 * g.EdgeEnvelope)) : 0.0;
            double length = baseTick + dynamicReach;

            Point p0 = new(center.X + g.Cos * innerBase, center.Y + g.Sin * innerBase);
            Point p1 = new(center.X + g.Cos * (innerBase + length), center.Y + g.Sin * (innerBase + length));

            Pen pen = (playing && level > 0.05) ? _activePens[i] : _idlePens[i];
            drawing.DrawLine(pen, p0, p1);
        }
    }

    private static Pen CreateFrozenPen(Color color, double thickness)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        return pen;
    }

    private static Color Lerp(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));
}
