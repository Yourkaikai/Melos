using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// Perceptual OKLCH color interpolation and WPF GPU-composited keyframe timeline builder.
/// Eliminates sRGB straight-line gray mud when crossfading across distant album hues (e.g. crimson to teal,
/// amber to cobalt) and prevents neutral-to-chromatic hue flashes by locking hue from the chromatic endpoint.
/// </summary>
internal static class PerceptualColorAnimation
{
    private const double NeutralChromaFloor = 0.022;
    private const double PolarityFlipLightnessDelta = 0.38;
    private const int KeyframeSamples = 12;

    /// <summary>
    /// Interpolates two colors along a perceptually smooth OKLCH path with linear alpha blending.
    /// </summary>
    public static Color Lerp(Color from, Color to, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        if (t <= 0.0) return from;
        if (t >= 1.0) return to;

        byte alpha = (byte)Math.Clamp(Math.Round(from.A + (to.A - from.A) * t), 0, 255);

        // If either endpoint is fully transparent, hold the visible endpoint's pigment so fade-in/out never tints.
        if (from.A == 0 && to.A > 0)
            return Color.FromArgb(alpha, to.R, to.G, to.B);
        if (to.A == 0 && from.A > 0)
            return Color.FromArgb(alpha, from.R, from.G, from.B);

        var a = OklchColor.FromColor(from);
        var b = OklchColor.FromColor(to);
        bool aChromatic = a.C >= NeutralChromaFloor;
        bool bChromatic = b.C >= NeutralChromaFloor;

        double l = a.L + (b.L - a.L) * t;
        double c = a.C + (b.C - a.C) * t;
        double h;

        if (Math.Abs(a.L - b.L) >= PolarityFlipLightnessDelta)
        {
            // Dark <-> bright alabaster polarity flips glide in Cartesian OKLab so cool blues lift
            // cleanly through morning silver-mist into warm linen without a rosy/mauve hue detour.
            double aRad = a.H * Math.PI / 180.0;
            double bRad = b.H * Math.PI / 180.0;
            double labA = a.C * Math.Cos(aRad) * (1.0 - t) + b.C * Math.Cos(bRad) * t;
            double labB = a.C * Math.Sin(aRad) * (1.0 - t) + b.C * Math.Sin(bRad) * t;
            c = Math.Sqrt(labA * labA + labB * labB);
            h = c < 1e-6 ? (bChromatic ? b.H : a.H) : (Math.Atan2(labB, labA) * 180.0 / Math.PI + 360.0) % 360.0;
        }
        else if (!aChromatic && !bChromatic)
        {
            double aRad = a.H * Math.PI / 180.0;
            double bRad = b.H * Math.PI / 180.0;
            double labA = a.C * Math.Cos(aRad) * (1.0 - t) + b.C * Math.Cos(bRad) * t;
            double labB = a.C * Math.Sin(aRad) * (1.0 - t) + b.C * Math.Sin(bRad) * t;
            c = Math.Sqrt(labA * labA + labB * labB);
            h = c < 1e-6 ? a.H : (Math.Atan2(labB, labA) * 180.0 / Math.PI + 360.0) % 360.0;
        }
        else if (!aChromatic)
        {
            // Neutral -> chromatic: lock onto the destination hue so color blooms cleanly out of monochrome.
            h = b.H;
        }
        else if (!bChromatic)
        {
            // Chromatic -> neutral: retain the departing hue as chroma softly drains away.
            h = a.H;
        }
        else
        {
            h = OklchColor.LerpHue(a.H, b.H, t);
            double dist = OklchColor.HueDistance(a.H, b.H);
            // For near-complementary jumps (> 130°), gently inhale mid-arc chroma so the transition
            // glides through an editorial velvet tone instead of flashing an unrelated vivid mid-hue.
            if (dist > 130.0)
            {
                double excess = Math.Clamp((dist - 130.0) / 50.0, 0.0, 1.0);
                double arcDip = 1.0 - 0.28 * excess * Math.Sin(Math.PI * t);
                c *= arcDip;
            }
        }

        var rgb = new OklchColor(l, Math.Max(0.0, c), h).ToColor();
        return Color.FromArgb(alpha, rgb.R, rgb.G, rgb.B);
    }

    /// <summary>
    /// Creates a WPF ColorAnimationBase running natively on the render thread along the OKLCH arc.
    /// </summary>
    public static ColorAnimationBase CreateTimeline(
        Color from,
        Color to,
        TimeSpan duration,
        bool easeInOut = true,
        FillBehavior fillBehavior = FillBehavior.Stop)
    {
        if (duration <= TimeSpan.Zero || from == to)
        {
            return DisplayRefreshRatePolicy.AtCurrentRate(new ColorAnimation(from, to, TimeSpan.Zero) { FillBehavior = fillBehavior });
        }

        // Every brush shares the exact same GPU-composited OKLCH/OKLab fluid Bézier timeline so
        // field washes, lyrics, bevels, and progress rails stay in seamless phase across the whole card.
        var timeline = DisplayRefreshRatePolicy.AtCurrentRate(new ColorAnimationUsingKeyFrames
        {
            Duration = duration,
            FillBehavior = fillBehavior
        });
        timeline.KeyFrames.Add(new DiscreteColorKeyFrame(from, KeyTime.FromPercent(0.0)));
        for (int i = 1; i < KeyframeSamples; i++)
        {
            double raw = i / (double)KeyframeSamples;
            double eased = easeInOut ? EaseFluidCrossfade(raw) : EaseOutCubic(raw);
            timeline.KeyFrames.Add(new LinearColorKeyFrame(Lerp(from, to, eased), KeyTime.FromPercent(raw)));
        }
        timeline.KeyFrames.Add(new LinearColorKeyFrame(to, KeyTime.FromPercent(1.0)));
        return timeline;
    }

    /// <summary>
    /// Responsive yet velvety fluid Bézier (0.30, 0.08, 0.22, 1.00): responds promptly alongside
    /// the album jacket crossfade (no sluggish dead-zone) and settles with a long luxury tail.
    /// </summary>
    public static double EaseFluidCrossfade(double x)
    {
        x = Math.Clamp(x, 0.0, 1.0);
        if (x <= 0.0) return 0.0;
        if (x >= 1.0) return 1.0;

        const double x1 = 0.30, y1 = 0.08, x2 = 0.22, y2 = 1.00;
        double u = x;
        for (int i = 0; i < 6; i++)
        {
            double inv = 1.0 - u;
            double bx = 3.0 * inv * inv * u * x1 + 3.0 * inv * u * u * x2 + u * u * u;
            double dbx = 3.0 * inv * inv * x1 + 6.0 * inv * u * (x2 - x1) + 3.0 * u * u * (1.0 - x2);
            if (Math.Abs(dbx) < 1e-6) break;
            u = Math.Clamp(u - (bx - x) / dbx, 0.0, 1.0);
        }

        double invU = 1.0 - u;
        return 3.0 * invU * invU * u * y1 + 3.0 * invU * u * u * y2 + u * u * u;
    }

    public static double EaseInOutCubic(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0;
    }

    public static double EaseOutCubic(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        double inv = 1.0 - t;
        return 1.0 - inv * inv * inv;
    }
}
