using System.Windows.Media;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    internal void SetExteriorPaintBounds(Rect bounds) => CapsuleRimGlow.AvailablePaintBounds = bounds;

    internal bool IsTaskbarCorner { get; private set; }

    // Only the docked instance can claim a verified free corner. Detached and fullscreen
    // copies keep the user's chosen material and rim.
    internal void SetTaskbarCorner(bool active)
    {
        if (IsTaskbarCorner == active) return;
        IsTaskbarCorner = active;
        SyncTaskbarBorderThickness();
        ApplyAppearanceSettings();
        ApplyTaskbarSectionGeometry(ResolveCurrentPrimaryLength());
    }

    internal PlayerForegroundMode EffectiveInkMode => _currentMode == WindowMode.Taskbar
        ? SurfaceExperience.ResolveInkMode(SettingsManager.Current.Appearance.PlayerForegroundMode)
        : SettingsManager.Current.Appearance.PlayerForegroundMode;

    internal event EventHandler? InkChanged;
    internal (string Basis, bool Light, Color Color)? CurrentInk { get; private set; }

    private TaskbarExperienceSettings SurfaceExperience => SettingsManager.Current.TaskbarExperience;

    private (ImageSource? Art, PlayerVisualTheme Theme, bool Follow, Color Accent, PlayerForegroundMode Ink, bool Focus, bool DarkBackdrop, CapsuleBackgroundMode BgMode, int AlbumOpacity)? _capsuleFieldKey;
    private bool _taskbarBackdropIsDark;
    private PanelColorFieldPolicy.ColorFieldPalette? _capsuleField;
    private bool _snapFieldColors;
    private bool _capsuleFocusPalette;
    private bool UsesFocusPalette => _currentMode == WindowMode.Taskbar && _isConnected &&
        !SystemParameters.HighContrast && SettingsManager.Current.FullPanelPresentation.UseFocusPalette;

    private CapsuleContrastPolicy.ClearSurface? ResolveClearSurface(PlayerForegroundDecision? sample)
    {
        if (sample is not { } decision || _currentMode != WindowMode.Taskbar || !_isConnected ||
            SystemParameters.HighContrast ||
            EffectiveInkMode != PlayerForegroundMode.Automatic) return null;

        var mode = SurfaceExperience.CapsuleBackgroundMode;
        bool transparent = mode == CapsuleBackgroundMode.Transparent ||
                           (mode == CapsuleBackgroundMode.AlbumColor && _snapshot.Artwork is null);
        return transparent ? CapsuleContrastPolicy.SampleClearSurface(decision) : null;
    }

    private bool RefreshCapsuleAlbumField()
    {
        var preferences = SettingsManager.Current.FullPanelPresentation;
        var theme = preferences.VisualTheme;
        var experience = SurfaceExperience;
        var bgMode = experience.CapsuleBackgroundMode;
        bool follow = theme == PlayerVisualTheme.Default || preferences.GetMaterial().FollowArtwork;
        if (_currentMode != WindowMode.Taskbar || !_isConnected || SystemParameters.HighContrast ||
            (follow && _snapshot.Artwork is null) ||
            (follow && !BitmapHelper.UseAlbumArtAsAccentColor && bgMode != CapsuleBackgroundMode.AlbumColor))
        {
            bool hadField = _capsuleField.HasValue;
            _capsuleFieldKey = null;
            _capsuleField = null;
            _snapFieldColors |= hadField;
            return hadField;
        }

        // A missing cover must not borrow a stale hue. Explicit material colors still apply.
        bool useArtForCapsule = follow || (bgMode == CapsuleBackgroundMode.AlbumColor && _snapshot.Artwork is not null);
        var art = useArtForCapsule ? _snapshot.Artwork : null;
        var ink = EffectiveInkMode;
        if (ink == PlayerForegroundMode.Automatic && !experience.FollowAlbumInk && bgMode == CapsuleBackgroundMode.AlbumColor)
            ink = _taskbarBackdropIsDark ? PlayerForegroundMode.LightText : PlayerForegroundMode.DarkText;
        var manualAccent = follow ? default : GradFlowMaterialSettings.ParseColor(preferences.GetMaterial().Color1);
        bool focus = UsesFocusPalette;
        bool album = bgMode == CapsuleBackgroundMode.AlbumColor && art is not null;
        int opacity = album ? experience.CapsuleAlbumOpacityPercent : 0;
        var key = (art, theme, useArtForCapsule, manualAccent, ink, focus, _taskbarBackdropIsDark, bgMode, opacity);
        if (_capsuleFieldKey == key) return false;
        _capsuleFieldKey = key;
        var accent = useArtForCapsule ? GetEffectiveAccentColor() : manualAccent;
        var secondary = album ? CapsuleGlowPolicy.ExtractArtworkProgressColors(art)?.Secondary
            : useArtForCapsule && art is not null ? _displayArtworkProgressColors?.Secondary : null;
        secondary ??= BlendColor(accent, PanelArtworkPalettePolicy.ResolveAccent(accent).Highlight, 0.45);
        var field = PanelColorFieldPolicy.Resolve(art, accent, secondary, useArtForCapsule, useAlbumLights: theme == PlayerVisualTheme.Default);

        field = CapsulePalette.Resolve(field, accent, secondary.Value, focus, _taskbarBackdropIsDark, ink, album, opacity);
        bool lightSurface = field.IsLightSurface;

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
