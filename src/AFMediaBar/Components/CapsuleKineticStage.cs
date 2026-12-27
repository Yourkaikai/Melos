using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Components;

/// <summary>
/// 多频声光剧场光学舞台层：以无硬边的羽化光学潮汐、低/中/高频玻璃光池与自适应歌词护眼底衬呈现克制而灵动的声光流动。
/// Optical stage layer for the Acoustic Kinetic Stage: renders edge-less Gaussian-feathered optical light tides,
/// 3-band ambient frequency pools, and an adaptive lyric-legibility scrim inside the clipped capsule glass.
/// </summary>
public sealed class CapsuleKineticStage : FrameworkElement
{
    private const int WaveBandCount = 12;

    private readonly float[] _smoothedBands = new float[WaveBandCount];
    private readonly KineticShockwave[] _shockwaves = new KineticShockwave[4];
    private readonly PoolPaint[] _waveBrushes = [new(), new(), new(), new()];
    private readonly PoolPaint _lowBrush = new();
    private readonly PoolPaint _midBrush = new();
    private readonly PoolPaint _highBrush = new();
    private readonly PoolPaint _scrimBrush = new(0.38, 0.72, 0.68, 0.24);
    private KineticStageSnapshot _snapshot;
    private double _entrance;
    private double _intensity = 1.0;

    private readonly SolidColorBrush _primaryTint = new(Color.FromRgb(0xC8, 0xCE, 0xD8));
    private Color Primary => _primaryTint.Color;
    private readonly SolidColorBrush _secondaryTint = new(Color.FromRgb(0xE6, 0xEC, 0xF5));
    private Color Secondary => _secondaryTint.Color;
    private readonly SolidColorBrush _coreTint = new(Color.FromRgb(0xF8, 0xFA, 0xFD));
    private Color Core => _coreTint.Color;
    private readonly SolidColorBrush _scrimTint = new(Color.FromRgb(0x0B, 0x0E, 0x16));
    private Color Scrim => _scrimTint.Color;
    private bool _isDarkTheme = true;

    private Point _discCenter = new(22, 22);
    private double _discRadius = 15;
    private Rect _readingRect = Rect.Empty;

    static CapsuleKineticStage()
    {
        IsHitTestVisibleProperty.OverrideMetadata(typeof(CapsuleKineticStage), new FrameworkPropertyMetadata(false));
        FocusableProperty.OverrideMetadata(typeof(CapsuleKineticStage), new FrameworkPropertyMetadata(false));
    }

    private readonly CapsuleColorTransitions _palette = new();

    public void SetPalette(Color primary, Color secondary, Color core, Color scrim, bool isDarkTheme, bool animate = false)
    {
        _isDarkTheme = isDarkTheme;
        _palette.Set(_primaryTint, primary, animate);
        _palette.Set(_secondaryTint, secondary, animate);
        _palette.Set(_coreTint, core, animate);
        _palette.Set(_scrimTint, scrim, animate);
        // While visible the stage paints the current palette on every music or release frame.
        InvalidateVisual();
    }

    internal void FinishPaletteTransition() => _palette.FinishAll();

    /// <summary>同步唱片几何中心、半径与歌词阅读区边界。 / Syncs the disc center, radius, and lyric reading region.</summary>
    public void SetStageGeometry(Point discCenter, double discRadius, Rect readingRect)
    {
        if (!double.IsFinite(discCenter.X) || !double.IsFinite(discCenter.Y) || !double.IsFinite(discRadius))
        {
            return;
        }

        if (_discCenter == discCenter && Math.Abs(_discRadius - discRadius) < 0.05 && _readingRect == readingRect)
        {
            return;
        }

        _discCenter = discCenter;
        _discRadius = Math.Max(4, discRadius);
        _readingRect = readingRect;
        InvalidateVisual();
    }

    /// <summary>推进一帧分频光池平滑并刷新舞台渲染。 / Smooths the 12-band frequency levels and invalidates the optical stage for rendering.</summary>
    public void UpdateFrame(
        in KineticStageSnapshot snapshot,
        ReadOnlySpan<KineticShockwave> shockwaves,
        ReadOnlySpan<float> waveBands,
        double dt,
        double entrance,
        double intensity)
    {
        _snapshot = snapshot;
        _entrance = double.IsFinite(entrance) ? Math.Clamp(entrance, 0, 1) : 1;
        _intensity = double.IsFinite(intensity) ? Math.Clamp(intensity, 0.3, 1.5) : 1;

        double safeDt = double.IsFinite(dt) ? Math.Clamp(dt, 0, 0.1) : 0;
        double attack = safeDt > 0 ? 1 - Math.Exp(-safeDt / 0.048) : 0;
        double release = safeDt > 0 ? 1 - Math.Exp(-safeDt / 0.240) : 0;

        for (int i = 0; i < WaveBandCount; i++)
        {
            float target = i < waveBands.Length && float.IsFinite(waveBands[i])
                ? Math.Clamp(waveBands[i], 0f, 1f)
                : 0f;
            float prev = _smoothedBands[i];
            double rate = target > prev ? attack : release;
            float next = (float)(prev + (target - prev) * rate);
            if (next < 0.002f && target == 0f) next = 0f;
            _smoothedBands[i] = next;
        }

        int count = Math.Min(_shockwaves.Length, shockwaves.Length);
        for (int i = 0; i < count; i++)
        {
            _shockwaves[i] = shockwaves[i];
        }
        for (int i = count; i < _shockwaves.Length; i++)
        {
            _shockwaves[i] = default;
        }

        InvalidateVisual();
    }

    /// <summary>清空当前流光潮汐与频谱光池状态。 / Clears active optical light tides and ambient frequency pools.</summary>
    public void Reset()
    {
        Array.Clear(_smoothedBands);
        Array.Clear(_shockwaves);
        _snapshot = default;
        _entrance = 0;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 4 || ActualHeight <= 4 || _entrance <= 0.005)
        {
            return;
        }

        if (Vertical) dc.PushTransform(new MatrixTransform(0, 1, 1, 0, 0, 0));
        DrawOpticalLightTides(dc);
        DrawAmbientFrequencyPools(dc);
        DrawAdaptiveLyricScrim(dc);
        if (Vertical) dc.Pop();
    }

    private bool Vertical => ActualHeight > ActualWidth;
    private double StageLength => Vertical ? ActualHeight : ActualWidth;
    private double StageThickness => Vertical ? ActualWidth : ActualHeight;
    private double DiscOrigin => Vertical ? _discCenter.Y : _discCenter.X;
    private Rect ReadingZone => !Vertical || _readingRect.IsEmpty ? _readingRect :
        new Rect(_readingRect.Y, _readingRect.X, _readingRect.Height, _readingRect.Width);

    private void DrawOpticalLightTides(DrawingContext dc)
    {
        double startX = DiscOrigin + _discRadius * 0.45;
        double maxTravel = Math.Max(StageLength * 0.72, 120.0);
        double maxAlpha = _isDarkTheme ? 0.25 : 0.14;
        double intensityGain = Math.Clamp(0.75 + 0.25 * _intensity, 0.55, 1.15);

        for (int i = 0; i < _shockwaves.Length; i++)
        {
            var wave = _shockwaves[i];
            if (wave.Strength <= 0.01 || wave.Progress <= 0 || wave.Progress >= 1)
            {
                continue;
            }

            double p = wave.Progress;
            double eased = 1.0 - Math.Pow(1.0 - p, 1.85);
            double envelope = Math.Pow(Math.Sin(Math.PI * p), 1.35);
            double alpha = Math.Min(maxAlpha * _entrance, envelope * wave.Strength * maxAlpha * _entrance * intensityGain);
            if (alpha <= 0.004)
            {
                continue;
            }

            double xCenter = startX + eased * maxTravel;
            double yCenter = StageThickness * 0.54;
            double rx = Math.Max(StageThickness * 1.45, 58.0) * (0.90 + 0.28 * eased);
            double ry = StageThickness * 0.92;
            Color tint = wave.IsSecondary ? Lerp(Secondary, Core, 0.14) : Lerp(Primary, Core, 0.22);

            DrawFeatheredPool(dc, _waveBrushes[i], new Point(xCenter, yCenter), rx, ry, tint, alpha);
        }
    }

    private void DrawAmbientFrequencyPools(DrawingContext dc)
    {
        double lowAvg = AverageBandRange(0, 4);
        double midAvg = AverageBandRange(4, 8);
        double highAvg = AverageBandRange(8, 12);

        double intensityGain = Math.Clamp(0.72 + 0.28 * _intensity, 0.50, 1.14);
        double low = Math.Clamp((0.65 * lowAvg + 0.35 * _snapshot.BassPulse) * intensityGain, 0, 1);
        double mid = Math.Clamp((0.65 * midAvg + 0.35 * _snapshot.MidSwell) * intensityGain, 0, 1);
        double high = Math.Clamp((0.65 * highAvg + 0.35 * _snapshot.TrebleSpark) * intensityGain, 0, 1);

        double maxAlpha = _isDarkTheme ? 0.16 : 0.09;
        double idleFloor = _snapshot.AudioPresent ? 0.06 * _snapshot.Energy : 0;
        double y = StageThickness + 2.0;

        double aLow = Math.Min(maxAlpha, Math.Max(low, idleFloor) * maxAlpha) * _entrance;
        if (aLow > 0.004)
        {
            double xLow = Math.Clamp(DiscOrigin + _discRadius + StageLength * 0.10, StageLength * 0.22, StageLength * 0.36);
            DrawFeatheredPool(dc, _lowBrush, new Point(xLow, y), Math.Max(StageLength * 0.28, 72.0), StageThickness * 0.72, Lerp(Primary, Core, 0.12), aLow);
        }

        double aMid = Math.Min(maxAlpha, Math.Max(mid, idleFloor) * maxAlpha) * _entrance;
        if (aMid > 0.004)
        {
            DrawFeatheredPool(dc, _midBrush, new Point(StageLength * 0.56, y), Math.Max(StageLength * 0.30, 76.0), StageThickness * 0.68, Lerp(Primary, Secondary, 0.55), aMid);
        }

        double aHigh = Math.Min(maxAlpha, Math.Max(high, idleFloor * 0.85) * maxAlpha) * _entrance;
        if (aHigh > 0.004)
        {
            DrawFeatheredPool(dc, _highBrush, new Point(StageLength * 0.82, y), Math.Max(StageLength * 0.26, 68.0), StageThickness * 0.64, Lerp(Secondary, Core, 0.22), aHigh);
        }
    }

    private void DrawAdaptiveLyricScrim(DrawingContext dc)
    {
        if (ReadingZone.IsEmpty || ReadingZone.Width <= 8 || ReadingZone.Height <= 8)
        {
            return;
        }

        double energyMix = Math.Clamp(0.45 * _snapshot.Energy + 0.35 * _snapshot.MidSwell + 0.20 * _snapshot.BassPulse, 0, 1);
        double alpha = Math.Clamp(0.10 + 0.14 * energyMix, 0, 0.26) * _entrance * (_isDarkTheme ? 1.0 : 0.72);
        if (alpha <= 0.004)
        {
            return;
        }

        var center = new Point(ReadingZone.Left + ReadingZone.Width * 0.5, ReadingZone.Top + ReadingZone.Height * 0.5);
        double rx = ReadingZone.Width * 0.72;
        double ry = Math.Max(StageThickness * 0.68, ReadingZone.Height * 1.15);

        DrawFeatheredPool(dc, _scrimBrush, center, rx, ry, Scrim, alpha);
    }

    private sealed class PoolPaint(double inner = 0.32, double outer = 0.68, double innerAlpha = 0.54, double outerAlpha = 0.16)
    {
        private Color _color;
        private RadialGradientBrush? _brush;

        public RadialGradientBrush Get(Color color)
        {
            if (_brush is not null && color == _color) return _brush;
            _color = color;
            Color Ink(byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
            _brush = new RadialGradientBrush
            {
                GradientStops =
                [
                    new(Ink(255), 0),
                    new(Ink(ToAlpha(innerAlpha)), inner),
                    new(Ink(ToAlpha(outerAlpha)), outer),
                    new(Ink(0), 1)
                ]
            };
            _brush.Freeze();
            return _brush;
        }
    }

    private static void DrawFeatheredPool(DrawingContext dc, PoolPaint paint, Point center,
        double rx, double ry, Color color, double peakAlpha)
    {
        double clamped = Math.Clamp(peakAlpha, 0, 1);
        if (clamped <= 0.002) return;
        dc.PushOpacity(clamped);
        dc.DrawEllipse(paint.Get(color), null, center, rx, ry);
        dc.Pop();
    }

    private double AverageBandRange(int startInclusive, int endExclusive)
    {
        double sum = 0;
        int count = endExclusive - startInclusive;
        for (int i = startInclusive; i < endExclusive; i++)
        {
            sum += _smoothedBands[i];
        }
        return count > 0 ? sum / count : 0;
    }

    private static byte ToAlpha(double fraction) =>
        (byte)Math.Clamp(Math.Round(fraction * 255.0), 0, 255);

    private static Color Lerp(Color a, Color b, double t)
    {
        double f = Math.Clamp(t, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * f),
            (byte)Math.Round(a.G + (b.G - a.G) * f),
            (byte)Math.Round(a.B + (b.B - a.B) * f));
    }
}
