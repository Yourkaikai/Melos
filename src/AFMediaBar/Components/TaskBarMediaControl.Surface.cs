using System.Windows.Media;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    internal void SetExteriorPaintBounds(Rect bounds) => CapsuleRimGlow.AvailablePaintBounds = bounds;

    private (ImageSource? Art, PlayerVisualTheme Theme, bool Follow, Color Accent, PlayerForegroundMode Ink, bool Focus, bool DarkBackdrop, CapsuleBackgroundMode BgMode)? _capsuleFieldKey;
    private bool _taskbarBackdropIsDark;
    private PanelColorFieldPolicy.ColorFieldPalette? _capsuleField;
    private bool _snapFieldColors;
    private bool _capsuleFocusPalette;
    private bool UsesFocusPalette => _currentMode == WindowMode.Taskbar && _isConnected &&
        !SystemParameters.HighContrast && SettingsManager.Current.FullPanelPresentation.UseFocusPalette;

    private bool RefreshCapsuleAlbumField()
    {
        var preferences = SettingsManager.Current.FullPanelPresentation;
        var theme = preferences.VisualTheme;
        var bgMode = SettingsManager.Current.TaskbarExperience.CapsuleBackgroundMode;
        bool follow = theme == PlayerVisualTheme.Default || preferences.GetMaterial().FollowArtwork;
        if (_currentMode != WindowMode.Taskbar || !_isConnected || SystemParameters.HighContrast ||
            (follow && !BitmapHelper.UseAlbumArtAsAccentColor && bgMode != CapsuleBackgroundMode.AlbumColor))
        {
            bool hadField = _capsuleField.HasValue;
            _capsuleFieldKey = null;
            _capsuleField = null;
            _snapFieldColors |= hadField;
            return hadField;
        }

        bool useArtForCapsule = follow || bgMode == CapsuleBackgroundMode.AlbumColor;
        var art = useArtForCapsule ? _snapshot.Artwork : null;
        var ink = SettingsManager.Current.Appearance.PlayerForegroundMode;
        var manualAccent = useArtForCapsule ? default : GradFlowMaterialSettings.ParseColor(preferences.GetMaterial().Color1);
        bool focus = UsesFocusPalette;
        var key = (art, theme, useArtForCapsule, manualAccent, ink, focus, _taskbarBackdropIsDark, bgMode);
        if (_capsuleFieldKey == key) return false;
        _capsuleFieldKey = key;
        var accent = !useArtForCapsule ? manualAccent : art is null ? PanelArtworkPalettePolicy.Resolve(null).Accent : GetEffectiveAccentColor();
        var secondary = useArtForCapsule && art is not null ? _displayArtworkProgressColors?.Secondary : null;
        secondary ??= BlendColor(accent, PanelArtworkPalettePolicy.ResolveAccent(accent).Highlight, 0.45);
        var field = PanelColorFieldPolicy.Resolve(art, accent, secondary, useArtForCapsule, useAlbumLights: theme == PlayerVisualTheme.Default);

        // 透明模式下文字极性跟任务栏底色走；跟随封面取色模式下胶囊自带不透明质感底色，文字极性可跟封面明暗自然匹配。
        // Transparent mode follows the taskbar backdrop polarity; AlbumColor mode provides its own tinted pill ground so automatic ink can follow the cover's natural luminance.
        bool lightSurface = ink switch
        {
            PlayerForegroundMode.DarkText => true,
            PlayerForegroundMode.LightText => false,
            _ => bgMode == CapsuleBackgroundMode.AlbumColor && art is not null
                ? field.IsLightSurface
                : !_taskbarBackdropIsDark
        };
        if (lightSurface != field.IsLightSurface)
            field = PanelColorFieldPolicy.BuildFromColor(accent, secondary, lightSurface,
                !OpticalColorCurve.IsNeutralChroma(OklchColor.FromColor(accent).C));
        if (focus)
            field = PanelColorFieldPolicy.Soften(field);
        var pigment = OklchColor.FromColor(field.FieldMid);
        double chroma = focus ? pigment.C * 0.55 : pigment.C;
        Color Tint(double lightness, double strength, double limit) =>
            new OklchColor(lightness, Math.Min(chroma * strength, limit), pigment.H).ToColor();
        if (bgMode == CapsuleBackgroundMode.AlbumColor && art is not null)
        {
            var accentOklch = OklchColor.FromColor(accent);
            var secondaryOklch = OklchColor.FromColor(secondary ?? accent);
            double richChroma = focus ? accentOklch.C * 0.55 : Math.Max(pigment.C, accentOklch.C * 0.82);
            Color RichTint(double lightness, double strength, double limit, double hue) =>
                new OklchColor(lightness, Math.Min(richChroma * strength, limit), hue).ToColor();
            field = field with
            {
                // 暗底胶囊压低主色起点明度至 L<=0.34，保证主词与 68% 透明次行歌词均满足 >=4.5:1 对比度；
                // 浅底胶囊保持清透浅调，避免在深色任务栏上发灰。
                FieldStart = RichTint(lightSurface ? 0.87 : 0.33, 1.0, lightSurface ? 0.11 : 0.13, accentOklch.H),
                FieldMid = RichTint(lightSurface ? 0.90 : 0.26, 0.78, lightSurface ? 0.08 : 0.10, pigment.H),
                FieldEnd = RichTint(lightSurface ? 0.93 : 0.21, 0.60, lightSurface ? 0.055 : 0.075, secondaryOklch.H)
            };
        }
        else
        {
            field = field with
            {
                FieldStart = Tint(lightSurface ? 0.82 : 0.48, 1, 0.09),
                FieldMid = Tint(lightSurface ? 0.87 : 0.35, 0.48, 0.035),
                FieldEnd = Tint(lightSurface ? 0.90 : 0.30, 0.25, 0.018)
            };
        }
        if (ink != PlayerForegroundMode.Automatic)
        {
            var forced = lightSurface ? Color.FromRgb(0x1C, 0x1C, 0x1C) : Colors.White;
            field = field with { DockInk = forced };
        }

        // The small line keeps the user's unsung opacity. Push its pigment toward the
        // same pearl crest on velvet and deeper ink on paper so the strokes hold up.
        var unsung = BlendColor(field.LyricUnsung, lightSurface ? Colors.Black : field.LyricPeak, 0.82);
        unsung.A = field.LyricUnsung.A;
        field = field with { LyricUnsung = unsung, LyricHalo = lightSurface && !focus ? field.LyricPeak : field.LyricHalo };

        // Switch paper/ink polarity in one frame; cross-fading opposite grounds
        // would briefly leave near-white letters on paper or dark letters on velvet.
        _snapFieldColors |= _capsuleField?.IsLightSurface != field.IsLightSurface;
        _capsuleField = field;
        return true;
    }
}
