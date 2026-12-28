using System.Windows.Media;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services;

// The preference belongs to the current line only. Never recolor the album
// palette: it also supplies progress, playback, captions and the background.
internal static class CardLyricColor
{
    internal static Color? Resolve(string? hex, in PanelColorFieldPolicy.ColorFieldPalette field, bool highContrast)
    {
        if (highContrast || !ColorHex.TryParse(hex, out var color)) return null;
        if (field.ProjectedLight) return PanelColorFieldPolicy.ProjectedInk(color, 4.5);

        // Fit the shade against the least favorable stop on this side of the
        // gradient. Preserve the original hue and the stored RGB across songs.
        bool darkInk = field.IsLightSurface;
        var surface = field.FieldMid;
        surface = Weaker(surface, field.FieldStart, darkInk);
        surface = Weaker(surface, field.FieldEnd, darkInk);
        return Fit(color, surface);
    }

    private static Color Weaker(Color a, Color b, bool darkInk) =>
        (PanelArtworkPalettePolicy.Luminance(a) < PanelArtworkPalettePolicy.Luminance(b)) == darkInk ? a : b;

    internal static Color Fit(Color color, Color surface, double textOpacity = 1)
    {
        bool Readable(Color sample) => PanelArtworkPalettePolicy.ContrastRatio(
            textOpacity == 1 ? sample : CapsuleContrastPolicy.Composite(sample, surface, textOpacity), surface) >= 4.5;
        color = Color.FromRgb(color.R, color.G, color.B);
        if (Readable(color)) return color;
        var original = OklchColor.FromColor(color);
        bool darkInk = SolidCardThemePalette.IsLightSurface(surface);
        double near = original.L, far = darkInk ? 0 : 1;
        var best = darkInk ? Colors.Black : Colors.White;
        for (int i = 0; i < 10; i++)
        {
            double middle = (near + far) / 2;
            var candidate = (original with { L = middle }).ToColor();
            if (Readable(candidate))
            {
                far = middle;
                best = candidate;
            }
            else near = middle;
        }
        return best;
    }
}
