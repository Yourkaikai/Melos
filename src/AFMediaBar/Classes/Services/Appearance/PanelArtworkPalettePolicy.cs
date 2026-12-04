using System.Windows.Media;

namespace AFMediaBar.Classes.Services;

/// <summary>The expanded panel keeps an album's hue while reserving predictable lightness for controls.
/// Shared by the expanded panel and capsule; other consumers retain their legacy extraction.</summary>
public static class PanelArtworkPalettePolicy
{
    private static readonly Color ReadingSurface = Color.FromRgb(0x30, 0x34, 0x3A);
    private static readonly Color MissingArtworkAccent = Color.FromRgb(0xB8, 0xBE, 0xC6);

    /// <summary>Keep the panel dark while carrying the same hue as its artwork-driven controls.</summary>
    public static Color ResolveSurface(Color? accent)
    {
        if (accent is not { A: >= 128 } color)
            return Color.FromRgb(0x1A, 0x1A, 0x1A);

        var ok = OklchColor.FromColor(color);
        if (OpticalColorCurve.IsNeutralChroma(ok.C))
            return Color.FromRgb(0x1A, 0x1A, 0x1A);

        return new OklchColor(0.20, Math.Min(ok.C * 0.28, 0.032), ok.H).ToColor();
    }

    /// <summary>Three related light colors, separate from the neutral reading surface and control contrast.</summary>
    public static PanelAmbientColors ResolveAmbient(Color? accent) => ResolveAmbient(accent, isDarkTheme: true);

    /// <summary>Three related light colors tuned for dark or light glass without inventing chroma for B&amp;W covers.</summary>
    public static PanelAmbientColors ResolveAmbient(Color? accent, bool isDarkTheme)
    {
        if (accent is not { A: >= 128 } color)
        {
            return isDarkTheme
                ? new(Color.FromRgb(0xD8, 0xD8, 0xDA), Color.FromRgb(0xBC, 0xBC, 0xBE), Color.FromRgb(0xEE, 0xEE, 0xF0))
                : new(Color.FromRgb(0x68, 0x6A, 0x6E), Color.FromRgb(0x80, 0x82, 0x86), Color.FromRgb(0x4B, 0x4D, 0x51));
        }

        var ok = OklchColor.FromColor(color);
        if (OpticalColorCurve.IsNeutralChroma(ok.C))
        {
            // Achromatic / monochrome covers stay in liquid moonlight platinum (dark) or graphite silver (light).
            double cOut = Math.Min(ok.C * 0.35, 0.004);
            if (isDarkTheme)
            {
                double lBase = 0.855 + Math.Clamp(ok.L - 0.50, -0.25, 0.25) * 0.12;
                return new(
                    new OklchColor(lBase, cOut, ok.H).ToColor(),
                    new OklchColor(lBase - 0.075, cOut, ok.H).ToColor(),
                    new OklchColor(Math.Min(0.96, lBase + 0.085), cOut * 0.5, ok.H).ToColor());
            }

            return new(
                new OklchColor(0.52, cOut, ok.H).ToColor(),
                new OklchColor(0.60, cOut, ok.H).ToColor(),
                new OklchColor(0.42, cOut * 0.5, ok.H).ToColor());
        }

        double maxC = OklchColor.MaxSrgbChroma(ok.L, ok.H);
        double cRel = maxC > 1e-4 ? Math.Clamp(ok.C / maxC, 0.0, 1.0) : 0.0;
        double h = OpticalColorCurve.RefineOpticalHue(ok.H, ok.L, cRel);
        double c = OpticalColorCurve.MapOpticalChroma(ok.C, cRel, h, isDarkTheme);
        double l = OpticalColorCurve.OpticalRimLightness(h, isDarkTheme);

        return new(
            new OklchColor(l, c, h).ToColor(),
            new OklchColor(isDarkTheme ? l - 0.045 : l + 0.055, c * 0.78, (h + 24.0) % 360.0).ToColor(),
            new OklchColor(isDarkTheme ? Math.Min(0.93, l + 0.13) : Math.Max(0.36, l - 0.12), c * 0.42, (h + 344.0) % 360.0).ToColor());
    }

    public static PanelArtworkPalette Resolve(ImageSource? artwork, Color? sharedAccent = null)
    {
        if (!ArtworkColorSampler.TrySample(artwork, out var sample))
            return Create(MissingArtworkAccent);

        var rawOk = OklchColor.FromColor(sample.RawPrimary);
        if (!sample.IsChromatic)
        {
            // Pure black, white and gray stay pearl/silver; faint tint remains restrained.
            double targetL = 0.72 + Math.Clamp(sample.CoverLightness, 0.0, 1.0) * 0.11;
            double targetC = Math.Min(rawOk.C * 0.35, 0.004);
            return Create(new OklchColor(targetL, targetC, rawOk.H).ToColor());
        }

        double hue = rawOk.H;
        double maxC = OklchColor.MaxSrgbChroma(rawOk.L, rawOk.H);
        double cRel = maxC > 1e-4 ? Math.Clamp(rawOk.C / maxC, 0.0, 1.0) : 0.0;

        if (sharedAccent is { A: >= 128 } shared)
        {
            var sharedOk = OklchColor.FromColor(shared);
            if (rawOk.C >= 0.035 && sharedOk.C >= 0.025 && OklchColor.HueDistance(rawOk.H, sharedOk.H) <= 36.0)
                hue = sharedOk.H;
        }

        double targetLightness = Math.Clamp(rawOk.L, 0.62, 0.76);
        double targetChroma = OpticalColorCurve.MapOpticalChroma(rawOk.C, cRel, hue, isDarkTheme: true);
        return Create(new OklchColor(targetLightness, targetChroma, hue).ToColor());
    }

    public static PanelArtworkPalette ResolveAccent(Color accent) => Create(accent);

    private static PanelArtworkPalette Create(Color accent)
    {
        var ink = LiftContrast(Mix(accent, Colors.White, 0.22), 4.5);
        var highlight = LiftContrast(Mix(accent, Colors.White, 0.50), 7.0);
        return new(accent, ink, highlight,
            LiftContrast(Mix(accent, Colors.White, 0.38), 5.0),
            LiftContrast(Mix(accent, Colors.White, 0.72), 7.0));
    }

    private static Color LiftContrast(Color color, double minimum)
    {
        if (ContrastRatio(color, ReadingSurface) >= minimum) return color;
        double low = 0, high = 1;
        for (int index = 0; index < 12; index++)
        {
            double amount = (low + high) / 2;
            if (ContrastRatio(Mix(color, Colors.White, amount), ReadingSurface) >= minimum) high = amount;
            else low = amount;
        }
        return Mix(color, Colors.White, high);
    }

    /// <summary>WCAG relative-luminance contrast, also used by the palette regression tests.</summary>
    public static double ContrastRatio(Color first, Color second)
    {
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    private static Color Mix(Color first, Color second, double amount) => Color.FromRgb(
        (byte)Math.Round(first.R + (second.R - first.R) * amount),
        (byte)Math.Round(first.G + (second.G - first.G) * amount),
        (byte)Math.Round(first.B + (second.B - first.B) * amount));
}

/// <summary>从专辑封面导出的控件强调色、前景色、高光和进度条渐变。 / Artwork-derived colors for accents, foregrounds, highlights, and the progress gradient.</summary>
public readonly record struct PanelArtworkPalette(Color Accent, Color Ink, Color Highlight, Color ProgressStart, Color ProgressEnd);

/// <summary>面板环境光的主色、辅色和反光色。 / Primary, secondary, and sheen colors for the panel's ambient lighting.</summary>
public readonly record struct PanelAmbientColors(Color Primary, Color Secondary, Color Sheen);
