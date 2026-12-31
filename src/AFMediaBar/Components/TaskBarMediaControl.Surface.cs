using System.Windows.Media;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    // BUG-1425: the dock's rectangular hit region has no margin for an outer
    // bloom. Follow the live rounded contour even when a resize reserves more
    // native pixels than this frame uses. Floating instances keep their halo.
    internal void SetExteriorPaintBounds(Rect bounds)
    {
        CapsuleRimGlow.AvailablePaintBounds = bounds;
        var clip = bounds.IsEmpty ? null : CapsuleRimGlow.ShellGeometry;
        CapsuleRimGlow.Clip = clip;
        CapsuleWireframeHost.Clip = clip;
    }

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

    internal bool CornerHidesBackground => IsTaskbarCorner && !SettingsManager.Current.TaskbarExperience.ShowCornerBackground;

    internal Color? MenuPreviewBacking
    {
        get
        {
            if (CurrentInk is not { } ink) return null;
            var mode = SurfaceExperience.CapsuleBackgroundMode;
            if (mode != CapsuleBackgroundMode.Transparent &&
                !(mode == CapsuleBackgroundMode.AlbumColor && _snapshot.Artwork is null)) return null;
            return CapsuleContrastPolicy.ReferenceTaskbar(PanelArtworkPalettePolicy.Luminance(ink.Color) > 0.18);
        }
    }

    private TaskbarExperienceSettings SurfaceExperience => CornerHidesBackground
        ? SettingsManager.Current.TaskbarExperience with
        {
            CapsuleBackgroundMode = CapsuleBackgroundMode.Transparent,
            CapsuleRimLightEnabled = false
        }
        : ActiveSystemStyle is not null
            ? SettingsManager.Current.TaskbarExperience with
            {
                CapsuleBackgroundMode = CapsuleBackgroundMode.SolidColor,
                CapsuleRimLightEnabled = false,
                CapsuleMotionMode = CapsuleMotionMode.Quiet,
                RhythmModeEnabled = false
            }
            : SettingsManager.Current.TaskbarExperience;

    private (ImageSource? Art, PlayerVisualTheme Theme, bool Follow, Color Accent, PlayerForegroundMode Ink, bool Focus, bool DarkBackdrop, CapsuleBackgroundMode BgMode, int AlbumOpacity)? _capsuleFieldKey;
    private bool _taskbarBackdropIsDark;
    private PanelColorFieldPolicy.ColorFieldPalette? _capsuleField;
    private bool _snapFieldColors;
    private bool _capsuleFocusPalette;
    private bool UsesFocusPalette => _currentMode == WindowMode.Taskbar && _isConnected &&
        !SystemParameters.HighContrast && ActiveSystemStyle is null && SettingsManager.Current.FullPanelPresentation.UseFocusPalette;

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
        bool follow = !preferences.HasShaderMaterial || preferences.GetMaterial().FollowArtwork;
        if (_currentMode != WindowMode.Taskbar || !_isConnected || SystemParameters.HighContrast || ActiveSystemStyle is not null ||
            ((follow || bgMode == CapsuleBackgroundMode.AlbumColor) && _snapshot.Artwork is null) ||
            (follow && !BitmapHelper.UseAlbumArtAsAccentColor && bgMode != CapsuleBackgroundMode.AlbumColor))
        {
            bool hadField = _capsuleField.HasValue;
            _capsuleFieldKey = null;
            _capsuleField = null;
            _snapFieldColors |= hadField;
            return hadField;
        }

        // A missing cover must not borrow a stale hue. Explicit material colors still apply.
        bool useArtForCapsule = follow || bgMode == CapsuleBackgroundMode.AlbumColor;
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
        // BUG-1427. A user-selected album surface owns its hue even if the
        // system accent or the expanded player's shader has a fixed color.
        var accent = album ? PanelArtworkPalettePolicy.Resolve(art!).Accent :
            useArtForCapsule ? GetEffectiveAccentColor() : manualAccent;
        var secondary = album ? CapsuleGlowPolicy.ExtractArtworkProgressColors(art)?.Secondary
            : useArtForCapsule && art is not null ? _displayArtworkProgressColors?.Secondary : null;
        secondary ??= BlendColor(accent, PanelArtworkPalettePolicy.ResolveAccent(accent).Highlight, 0.45);
        var field = PanelColorFieldPolicy.Resolve(art, accent, secondary, useArtForCapsule, useAlbumLights: !preferences.HasShaderMaterial);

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
