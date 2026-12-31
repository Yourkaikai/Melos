using System.IO;
using System.Windows.Media;

namespace AFMediaBar.Components;

// Read only the four local Windows transport symbols, using the existing 24-DIP
// viewport. Keep the regular transport artwork if a font or symbol is missing.
internal static class SystemTransportGlyphs
{
    private static readonly Geometry? Play = Read(0xE768);
    private static readonly Geometry? Pause = Read(0xE769);
    private static readonly Geometry? Previous = Read(0xE892);
    private static readonly Geometry? Next = Read(0xE893);

    internal static Geometry? Find(HiFiTransportGlyph glyph, bool playing) => glyph switch
    {
        HiFiTransportGlyph.Playback => playing ? Pause : Play,
        HiFiTransportGlyph.Previous => Previous,
        HiFiTransportGlyph.Next => Next,
        _ => null
    };

    private static Geometry? Read(int code)
    {
        foreach (string name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
        {
            try
            {
                if (!new Typeface(name).TryGetGlyphTypeface(out var font) ||
                    !font.CharacterToGlyphMap.TryGetValue(code, out var index) || index == 0) continue;
                var glyph = font.GetGlyphOutline(index, 20, 20);
                var bounds = glyph.Bounds;
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) continue;
                var result = new GeometryGroup
                {
                    Children = { glyph },
                    Transform = new TranslateTransform(12 - bounds.X - bounds.Width / 2, 12 - bounds.Y - bounds.Height / 2)
                };
                result.Freeze();
                return result;
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException)
            {
                // Continue to the Windows 10 fallback if the local font cannot be read.
            }
        }
        return null;
    }
}
