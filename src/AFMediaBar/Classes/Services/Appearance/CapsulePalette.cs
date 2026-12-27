using System.Windows.Media;
using AFMediaBar.Classes.Settings;
using Field = AFMediaBar.Classes.Services.PanelColorFieldPolicy.ColorFieldPalette;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 统一任务栏与预览的封面色、文字明暗和播放状态下的透明度。
/// Shared capsule colors, text polarity and playback-dependent opacity for the player and its preview.
/// </summary>
internal static class CapsulePalette
{
    internal static double AlbumOpacity(bool lightSurface, bool darkTaskbar, int percent, bool playing, bool engaged)
    {
        double baseOpacity = lightSurface && darkTaskbar
            ? (playing ? 0.94 : 0.90) + (engaged ? 0.04 : 0)
            : (playing ? 0.89 : 0.82) + (engaged ? 0.06 : 0);
        return Math.Clamp(baseOpacity * percent / 100d, 0.22, 0.98);
    }

    internal static Field Resolve(Field source, Color accent, Color secondary, bool focus,
        bool darkTaskbar, PlayerForegroundMode mode, bool album, int opacityPercent)
    {
        bool light = mode switch
        {
            PlayerForegroundMode.DarkText => true,
            PlayerForegroundMode.LightText => false,
            _ => album ? source.IsLightSurface : !darkTaskbar
        };
        var field = Tint(source, accent, secondary, focus, album, light);
        if (mode != PlayerForegroundMode.Automatic)
            return field with { DockInk = light ? CapsuleContrastPolicy.DarkText : Colors.White };

        if (!album) return field;

        // Pause is the least opaque state. Keep the same ink when playback resumes
        // or the pointer enters. Opposite backgrounds need a readable transition, too.
        bool opposite = light == darkTaskbar;
        var backdrop = opposite ? (darkTaskbar ? Colors.Black : Colors.White) : PlayerForegroundPolicy.BackdropEdge(darkTaskbar);
        if (TryReadableInk(field, backdrop, darkTaskbar, opacityPercent, out var ink))
            return ValidateLyrics(field with { DockInk = ink }, backdrop, darkTaskbar, opacityPercent);

        // A nearly clear light cover on a dark taskbar would put dark text on dark
        // glass. Keep the hue and the requested opacity, and match the taskbar's tone.
        if (opposite)
        {
            field = Tint(source, accent, secondary, focus, true, !darkTaskbar);
            TryReadableInk(field, PlayerForegroundPolicy.BackdropEdge(darkTaskbar), darkTaskbar, opacityPercent, out ink);
        }
        return ValidateLyrics(field with { DockInk = ink }, PlayerForegroundPolicy.BackdropEdge(darkTaskbar),
            darkTaskbar, opacityPercent);
    }

    private static Field ValidateLyrics(Field field, Color backdrop, bool darkTaskbar, int percent)
    {
        double opacity = AlbumOpacity(field.IsLightSurface, darkTaskbar, percent, playing: false, engaged: false);
        bool Legible(Color ink, Color fill) => CapsuleContrastPolicy.Legible(ink, fill, backdrop, opacity);
        Color Safe(Color ink) => Legible(ink, field.FieldStart) && Legible(ink, field.FieldMid) &&
            Legible(ink, field.FieldEnd) ? ink : field.DockInk;
        return field with { LyricSung = Safe(field.LyricSung), LyricUnsung = Safe(field.LyricUnsung),
            LyricPeak = Safe(field.LyricPeak) };
    }

    private static bool TryReadableInk(Field field, Color backdrop, bool darkTaskbar, int percent, out Color ink)
    {
        double opacity = AlbumOpacity(field.IsLightSurface, darkTaskbar, percent, playing: false, engaged: false);
        bool Legible(Color text, Color fill) => CapsuleContrastPolicy.Legible(text, fill, backdrop, opacity);
        bool Passes(Color text) => Legible(text, field.FieldStart) && Legible(text, field.FieldMid) && Legible(text, field.FieldEnd);
        ink = field.DockInk;
        if (Passes(ink)) return true;
        ink = field.IsLightSurface ? Colors.Black : Colors.White;
        return Passes(ink);
    }

    private static Field Tint(Field source, Color accent, Color secondary, bool focus, bool album, bool light)
    {
        var tone = OklchColor.FromColor(accent);
        var field = light == source.IsLightSurface ? source :
            PanelColorFieldPolicy.BuildFromColor(accent, secondary, light, !OpticalColorCurve.IsNeutralChroma(tone.C));
        if (focus) field = PanelColorFieldPolicy.Soften(field);

        var pigment = OklchColor.FromColor(field.FieldMid);
        if (album)
        {
            var second = OklchColor.FromColor(secondary);
            double chroma = focus ? tone.C * 0.55 : Math.Max(pigment.C, tone.C * 0.82);
            Color Rich(double l, double strength, double limit, double hue) =>
                new OklchColor(l, Math.Min(chroma * strength, limit), hue).ToColor();
            return field with
            {
                FieldStart = Rich(light ? 0.87 : 0.33, 1.0, light ? 0.11 : 0.13, tone.H),
                FieldMid = Rich(light ? 0.90 : 0.26, 0.78, light ? 0.08 : 0.10, pigment.H),
                FieldEnd = Rich(light ? 0.93 : 0.21, 0.60, light ? 0.055 : 0.075, second.H)
            };
        }

        double strength = focus ? pigment.C * 0.55 : pigment.C;
        Color Soft(double l, double scale, double limit) =>
            new OklchColor(l, Math.Min(strength * scale, limit), pigment.H).ToColor();
        return field with
        {
            FieldStart = Soft(light ? 0.82 : 0.48, 1, 0.09),
            FieldMid = Soft(light ? 0.87 : 0.35, 0.48, 0.035),
            FieldEnd = Soft(light ? 0.90 : 0.30, 0.25, 0.018)
        };
    }
}
