using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

public static partial class PanelColorFieldPolicy
{
    internal const double FocusLyricLightScale = 0.40;

    // Match the standard card even when Focus opens directly from the capsule.
    // Read the original frozen image, not the smaller JPEG sent to the page.
    internal static ColorFieldPalette ResolveFocusAlbum(BitmapSource source, CardAlbum album,
        (Color Primary, Color Secondary, bool IsChromatic)? rail, bool soften, bool highContrast)
    {
        var palette = PanelArtworkPalettePolicy.Resolve(source);
        var secondary = rail?.Secondary ?? Mix(palette.Accent, palette.Highlight, .45);
        var field = ResolveCardStage(source, palette.Accent, secondary, PlayerVisualTheme.Default, highContrast, album);
        if (highContrast) return field;
        Color? ink = rail is { IsChromatic: true } colors ? colors.Primary : null;
        if (rail.HasValue && field.PrintInk is { } print) ink = print;
        field = FinishAlbumSurface(field, ink);
        return soften ? Soften(field) : field;
    }

    internal static ColorFieldPalette Soften(ColorFieldPalette field)
    {
        bool paper = field.IsLightSurface;
        Color Ground(Color color) => SoftenColor(color, 0.67, paper ? 0.035 : 0.046, maxLightness: paper ? 1 : 0.36);
        Color Light(Color color) => SoftenColor(color, 0.56, paper ? 0.052 : 0.042, maxLightness: paper ? 0.96 : 0.40);
        Color Wash(Color color) => SoftenColor(color, 0.52, paper ? 0.048 : 0.046, maxLightness: paper ? 0.94 : 0.48);
        Color Ink(Color color, double maxLightness = 1, double minLightness = 0)
        {
            if (color == Colors.White || color == Colors.Black)
                return color;
            return SoftenColor(color, 0.58, paper ? 0.042 : 0.067, minLightness, maxLightness);
        }

        // The album play button is opaque. The low lightness cap on translucent
        // background washes would put its dark glyph on a dark gray disc.
        Color ButtonFace(Color color) => color.A == 255 ? Ink(color, maxLightness: .86) : Wash(color);

        var start = Ground(field.FieldStart);
        var mid = Ground(field.FieldMid);
        var end = Ground(field.FieldEnd);
        var orb1 = Light(field.Orb1Core);
        var orb2 = Light(field.Orb2Core);
        var orb3 = Light(field.Orb3Core);
        var poleForContrast = paper ? Colors.Black : Colors.White;
        var limitingSurface = start;
        double lowestContrast = PanelArtworkPalettePolicy.ContrastRatio(poleForContrast, start);
        ConsiderSurface(mid);
        ConsiderSurface(end);
        ConsiderSurface(orb1);
        ConsiderSurface(orb2);
        ConsiderSurface(orb3);

        void ConsiderSurface(Color candidate)
        {
            double ratio = PanelArtworkPalettePolicy.ContrastRatio(poleForContrast, candidate);
            if (ratio < lowestContrast)
            {
                lowestContrast = ratio;
                limitingSurface = candidate;
            }
        }
        Color KeepReadable(Color ink)
        {
            var pole = paper ? Colors.Black : Colors.White;
            for (double strength = 0; strength <= 1; strength += 0.05)
            {
                var candidate = Alpha(Mix(ink, pole, strength), ink.A);
                var composite = Mix(limitingSurface, candidate, candidate.A / 255d);
                if (PanelArtworkPalettePolicy.ContrastRatio(composite, limitingSurface) >= 4.5)
                    return candidate;
            }
            return pole;
        }

        var sung = KeepReadable(Ink(field.LyricSung, paper ? 1 : 0.73));
        var peak = KeepReadable(Ink(field.LyricPeak, paper ? 1 : 0.84));
        var unsung = Alpha(Ink(field.LyricUnsung, minLightness: paper ? 0 : 0.78),
            Math.Max(field.LyricUnsung.A, (byte)0xC0));
        var softened = field with
        {
            // Focus has already refitted opaque ink against its softer paper.
            UsesCloudPink = false,
            FieldStart = start,
            FieldMid = mid,
            FieldEnd = end,
            SeamColor = Ground(field.SeamColor),
            Orb1Core = orb1,
            Orb2Core = orb2,
            Orb3Core = orb3,
            OuterAura = Wash(field.OuterAura),
            CardTopSheen = Wash(field.CardTopSheen),
            LyricSung = sung,
            LyricPeak = peak,
            LyricUnsung = KeepReadable(unsung),
            LyricContext = KeepReadable(Ink(field.LyricContext)),
            LyricHalo = Alpha(SoftenColor(paper ? peak : sung, 0.70, 0.046,
                maxLightness: paper ? 1 : 0.74), 0x26),
            DockInk = KeepReadable(Ink(field.DockInk)),
            OrbButtonStart = ButtonFace(field.OrbButtonStart),
            OrbButtonEnd = ButtonFace(field.OrbButtonEnd)
        };
        return field.ProjectedLight ? ForProjectedLight(softened, softened.FieldMid) : softened;
    }

    internal static Color SoftenColor(Color color, double chromaScale, double maxChroma,
        double minLightness = 0, double maxLightness = 1)
    {
        var tone = OklchColor.FromColor(color);
        var lightness = Math.Clamp(tone.L, minLightness, maxLightness);
        var chroma = Math.Min(tone.C * chromaScale, maxChroma);
        return Alpha(new OklchColor(lightness, chroma, tone.H).ToColor(), color.A);
    }
}
