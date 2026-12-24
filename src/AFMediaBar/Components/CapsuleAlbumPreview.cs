using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

/// <summary>设置和升级提示共用同一套封面配色预览。 / Shared album-color preview for settings and onboarding.</summary>
internal static class CapsuleAlbumPreview
{
    internal static (Brush Backdrop, Brush Border, Brush Ink, Brush Bar, bool IsLightSurface, double Opacity) Create(
        ImageSource? artwork,
        bool appIsDark,
        int opacityPercent)
    {
        var presentation = SettingsManager.Current.FullPanelPresentation;
        var experience = SettingsManager.Current.TaskbarExperience;
        var mode = experience.ResolveInkMode(SettingsManager.Current.Appearance.PlayerForegroundMode);
        if (!experience.FollowAlbumInk && mode == PlayerForegroundMode.Automatic)
            mode = appIsDark ? PlayerForegroundMode.LightText : PlayerForegroundMode.DarkText;
        var material = presentation.GetMaterial();
        bool useAlbumLights = presentation.VisualTheme == PlayerVisualTheme.Default;
        bool followArtwork = useAlbumLights || material.FollowArtwork;
        // The onboarding page and the small material chip keep a sample when
        // no artwork is available. The taskbar itself stays transparent then.
        var accent = !followArtwork ? GradFlowMaterialSettings.ParseColor(material.Color1) :
            artwork is null ? CapsuleContrastPolicy.CoverlessAccent : PanelArtworkPalettePolicy.Resolve(artwork).Accent;
        var secondary = CapsuleGlowPolicy.ExtractArtworkProgressColors(artwork)?.Secondary ?? accent;
        var source = artwork is null
            ? PanelColorFieldPolicy.BuildFromColor(accent, secondary, !appIsDark, isChromatic: !followArtwork)
            : PanelColorFieldPolicy.Resolve(artwork, accent, secondary, followArtwork: true, useAlbumLights: useAlbumLights);
        var field = CapsulePalette.Resolve(source, accent, secondary, presentation.UseFocusPalette, appIsDark,
            mode, album: true, opacityPercent);
        // With no cover, the demo should convey opacity and tone without inventing a track color.
        bool sample = artwork is null && followArtwork;
        Color PreviewColor(Color color)
        {
            if (!sample) return color;
            byte gray = (byte)Math.Round(.2126 * color.R + .7152 * color.G + .0722 * color.B);
            return Color.FromArgb(color.A, gray, gray, gray);
        }
        var backdrop = new RadialGradientBrush(
            new GradientStopCollection
            {
                new(PreviewColor(field.FieldStart), 0),
                new(PreviewColor(field.FieldMid), 0.55),
                new(PreviewColor(field.FieldEnd), 1)
            })
        {
            Center = new Point(0.12, 0.12),
            GradientOrigin = new Point(0.12, 0.12),
            RadiusX = 0.98,
            RadiusY = 1.35
        };
        backdrop.Freeze();
        var border = new SolidColorBrush(CapsuleGlowPolicy.ResolveBorderGradientStops(true, true, false, appIsDark).Mid);
        border.Freeze();
        var ink = new SolidColorBrush(PreviewColor(field.DockInk));
        ink.Freeze();
        var bar = new SolidColorBrush(PreviewColor(PlayerForegroundPolicy.ToSpectrumForeground(field.DockInk)));
        bar.Freeze();
        double opacity = CapsulePalette.AlbumOpacity(field.IsLightSurface, appIsDark, opacityPercent, playing: true, engaged: false);
        return (backdrop, border, ink, bar, field.IsLightSurface, opacity);
    }
}
