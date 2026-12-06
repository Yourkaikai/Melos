using System.Windows.Media;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    internal void SetExteriorPaintBounds(Rect bounds) => CapsuleRimGlow.AvailablePaintBounds = bounds;

    private (ImageSource? Art, PlayerVisualTheme Theme, bool Follow, Color Accent, PlayerForegroundMode Ink, bool Focus, bool DarkBackdrop)? _capsuleFieldKey;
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
        bool follow = theme == PlayerVisualTheme.Default || preferences.GetMaterial().FollowArtwork;
        if (_currentMode != WindowMode.Taskbar || !_isConnected || SystemParameters.HighContrast ||
            (follow && !BitmapHelper.UseAlbumArtAsAccentColor))
        {
            bool hadField = _capsuleField.HasValue;
            _capsuleFieldKey = null;
            _capsuleField = null;
            _snapFieldColors |= hadField;
            return hadField;
        }

        var art = follow ? _snapshot.Artwork : null;
        var ink = SettingsManager.Current.Appearance.PlayerForegroundMode;
        var manualAccent = follow ? default : GradFlowMaterialSettings.ParseColor(preferences.GetMaterial().Color1);
        bool focus = UsesFocusPalette;
        var key = (art, theme, follow, manualAccent, ink, focus, _taskbarBackdropIsDark);
        if (_capsuleFieldKey == key) return false;
        _capsuleFieldKey = key;
        var accent = !follow ? manualAccent : art is null ? PanelArtworkPalettePolicy.Resolve(null).Accent : GetEffectiveAccentColor();
        var secondary = follow && art is not null ? _displayArtworkProgressColors?.Secondary : null;
        secondary ??= BlendColor(accent, PanelArtworkPalettePolicy.ResolveAccent(accent).Highlight, 0.45);
        var field = PanelColorFieldPolicy.Resolve(art, accent, secondary, follow, useAlbumLights: theme == PlayerVisualTheme.Default);

        // The taskbar shows through the shell, so it determines the ink polarity.
        var pigment = OklchColor.FromColor(field.FieldMid);
        bool lightSurface = ink switch
        {
            PlayerForegroundMode.DarkText => true,
            PlayerForegroundMode.LightText => false,
            _ => !_taskbarBackdropIsDark
        };
        if (lightSurface != field.IsLightSurface)
            field = PanelColorFieldPolicy.BuildFromColor(accent, secondary, lightSurface,
                !OpticalColorCurve.IsNeutralChroma(OklchColor.FromColor(accent).C));
        if (focus)
            field = PanelColorFieldPolicy.Soften(field);
        double chroma = focus ? pigment.C * 0.55 : pigment.C;
        Color Tint(double lightness, double strength, double limit) =>
            new OklchColor(lightness, Math.Min(chroma * strength, limit), pigment.H).ToColor();
        field = field with
        {
            FieldStart = Tint(lightSurface ? 0.82 : 0.48, 1, 0.09),
            FieldMid = Tint(lightSurface ? 0.87 : 0.35, 0.48, 0.035),
            FieldEnd = Tint(lightSurface ? 0.90 : 0.30, 0.25, 0.018)
        };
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
