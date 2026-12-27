using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private bool _solidThemeHooksAttached;
    private Color? _lastSolidSurfaceColor;
    private bool? _lastSolidFollowArtwork;

    private bool HasActivePlayerPalette => _snapshot.Artwork is not null ||
        PanelPreferences.VisualTheme is PlayerVisualTheme.Caustics or PlayerVisualTheme.Aurora &&
        !PanelPreferences.GetMaterial().FollowArtwork;

    private bool UsesFocusPalette => PanelPreferences.UseFocusPalette && !SystemParameters.HighContrast;

    private void ApplyPlayerVisualTheme()
    {
        if (PanelGradFlow is null) return;
        EnsureSolidColorThemeHooks();

        var theme = PanelPreferences.VisualTheme;
        if (SystemParameters.HighContrast || theme == PlayerVisualTheme.SolidColor)
        {
            var targetColor = SystemParameters.HighContrast ? SystemColors.WindowColor : SolidCardThemePalette.ResolveEffectiveSolidColor(_snapshot.Artwork, PanelPreferences, UsesFocusPalette);
            if (_lastSolidSurfaceColor != targetColor ||
                _lastSolidFollowArtwork != PanelPreferences.SolidFollowArtwork ||
                PanelGradFlow.Visibility != Visibility.Collapsed ||
                ColorFieldOrbCanvas?.Visibility != Visibility.Collapsed)
            {
                ApplySolidColorTheme(animate: IsVisible && !_isClosing && ResolvePanelMotion().UseTransitions && PanelMotionStrength > 0);
            }
            return;
        }

        _lastSolidSurfaceColor = null;
        _lastSolidFollowArtwork = null;
        EnsureOrbDynamicHelpers();
        if (_cardTopSheenHost is not null)
            _cardTopSheenHost.Visibility = Visibility.Visible;

        bool isDefault = theme == PlayerVisualTheme.Default;
        if (ColorFieldOrbCanvas is not null)
            ColorFieldOrbCanvas.Visibility = isDefault ? Visibility.Visible : Visibility.Collapsed;

        PanelGradFlow.Configure(theme, HasActivePlayerPalette ? _coverAccent : null, false,
            material: PanelPreferences.GetMaterial(), useFocusPalette: UsesFocusPalette);
    }

    private void EnsureSolidColorThemeHooks()
    {
        if (_solidThemeHooksAttached) return;
        _solidThemeHooksAttached = true;
        SettingsManager.SettingsChanged += OnSolidThemeSettingsChanged;
        Closed += OnSolidThemeWindowClosed;
    }

    private void DisposeSolidColorThemeHooks()
    {
        if (!_solidThemeHooksAttached) return;
        _solidThemeHooksAttached = false;
        SettingsManager.SettingsChanged -= OnSolidThemeSettingsChanged;
        Closed -= OnSolidThemeWindowClosed;
    }

    private void OnSolidThemeWindowClosed(object? sender, EventArgs e) =>
        DisposeSolidColorThemeHooks();

    private void OnSolidThemeSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName is not null and not nameof(AppSettings.FullPanelPresentation))
            return;
        Dispatcher.InvokeAsync(() =>
        {
            if (_isClosing || _surfaceDisposed || _preferencesDisposed)
                return;
            if (PanelPreferences.VisualTheme != PlayerVisualTheme.SolidColor)
                return;

            var nextColor = SystemParameters.HighContrast ? SystemColors.WindowColor : SolidCardThemePalette.ResolveEffectiveSolidColor(_snapshot.Artwork, PanelPreferences, UsesFocusPalette);
            if (_lastSolidSurfaceColor == nextColor &&
                _lastSolidFollowArtwork == PanelPreferences.SolidFollowArtwork &&
                PanelGradFlow?.Visibility == Visibility.Collapsed)
            {
                return;
            }

            ApplySolidColorTheme(animate: IsVisible && ResolvePanelMotion().UseTransitions && PanelMotionStrength > 0);
        });
    }

    private double _translationOpacityFloor;
    private double TranslationRestOpacity => Math.Max(0.84, _translationOpacityFloor);

    private void SetTranslationOpacityFloor(double floor)
    {
        if (_translationOpacityFloor == floor) return;
        _translationOpacityFloor = floor;
        if (PanelTranslationLyric is null || _panelLyricGlide is not null || EmphasizesNextLyric ||
            (ShowsMelody && _melodyMode == PanelMelodyStageMode.Outro)) return;
        Components.GlassControlMotion.Animate(PanelTranslationLyric, OpacityProperty,
            TranslationRestOpacity, TimeSpan.Zero, false);
    }

    private void ApplySolidColorTheme(bool animate)
    {
        if (_isClosing || _surfaceDisposed)
            return;

        var solidColor = SystemParameters.HighContrast ? SystemColors.WindowColor : SolidCardThemePalette.ResolveEffectiveSolidColor(_snapshot.Artwork, PanelPreferences, UsesFocusPalette);
        _lastSolidSurfaceColor = solidColor;
        _lastSolidFollowArtwork = PanelPreferences.SolidFollowArtwork;

        var field = SystemParameters.HighContrast ? SolidCardThemePalette.SystemPalette() : SolidCardThemePalette.BuildColorFieldPalette(solidColor,
            fromArtwork: PanelPreferences.SolidFollowArtwork && _snapshot.Artwork is not null,
            highContrast: SystemParameters.HighContrast);
        bool neutral = field.UsesNeutralSolidInk;
        animate &= !SystemParameters.HighContrast && PanelColorFieldPolicy.CanBlend(_activeColorField, field);
        if (_activeColorField.UsesCloudPink)
            TitleText.Effect = KineticLyricStage.Effect = null;
        _activeColorField = field;
        SetTranslationOpacityFloor(SystemParameters.HighContrast ? 1 :
            SolidCardThemePalette.MinimumTextOpacity(field.LyricContext, field.FieldMid));

        // 关闭 GPU 流体着色器、环境光云与高光薄纱，确保零着色器开销与纯净单色表面。
        // Disable the GPU GradFlow shader, floating ambient orbs, and specular sheen for a clean solid backdrop.
        PanelGradFlow?.Configure(PlayerVisualTheme.Default, null, false);

        StopMusicLight();
        EnsureOrbDynamicHelpers();
        if (ColorFieldOrbCanvas is not null)
            ColorFieldOrbCanvas.Visibility = Visibility.Collapsed;
        if (_cardTopSheenHost is not null)
            _cardTopSheenHost.Visibility = Visibility.Collapsed;
        SyncColorFieldDitherVeil(field, animate: false, TimeSpan.Zero);

        TimeSpan duration = animate ? TimeSpan.FromMilliseconds(220) : TimeSpan.Zero;
        StopArtworkPaletteTransitions(settle: false);

        AnimateColor(ColorFieldGradStart, GradientStop.ColorProperty, solidColor, animate, duration);
        if (ColorFieldGradMid1 is not null)
            AnimateColor(ColorFieldGradMid1, GradientStop.ColorProperty, solidColor, animate, duration);
        AnimateColor(ColorFieldGradMid, GradientStop.ColorProperty, solidColor, animate, duration);
        if (ColorFieldGradMid2 is not null)
            AnimateColor(ColorFieldGradMid2, GradientStop.ColorProperty, solidColor, animate, duration);
        AnimateColor(ColorFieldGradEnd, GradientStop.ColorProperty, solidColor, animate, duration);

        var panoramaShade = solidColor;
        AnimateColor(PanoramaToneTopStop0, GradientStop.ColorProperty, Alpha(panoramaShade, 0x08), animate, duration);
        AnimateColor(PanoramaToneTopStop1, GradientStop.ColorProperty, Alpha(panoramaShade, 0x85), animate, duration);
        AnimateColor(PanoramaToneTopStop2, GradientStop.ColorProperty, Alpha(panoramaShade, 0xC8), animate, duration);
        AnimateColor(PanoramaToneBottomStop0, GradientStop.ColorProperty, Alpha(panoramaShade, 0x00), animate, duration);
        AnimateColor(PanoramaToneBottomStop1, GradientStop.ColorProperty, Alpha(panoramaShade, 0x22), animate, duration);
        AnimateColor(PanoramaToneBottomStop2, GradientStop.ColorProperty, Alpha(panoramaShade, 0xAD), animate, duration);
        AnimateColor(PanoramaToneBottomStop3, GradientStop.ColorProperty, Alpha(panoramaShade, 0xF0), animate, duration);

        // 根据纯色背景相对亮度自动切换深/浅对比度前景、按钮、进度缝与歌词配色。
        // Adapt ink, transport controls, progress slit, and lyrics automatically from the solid color luminance.
        TintSolid("HiFiDockInkBrush", field.DockInk, animate, duration);
        TintSolid("HiFiDockInkStrongBrush", field.DockInkStrong, animate, duration);
        TintSolid("HiFiDockHoverBrush", field.DockHover, animate, duration);
        TintSolid("HiFiDockDividerBrush", field.DockBorder, animate, duration);
        TintSolid("HiFiContextLyricBrush", field.LyricContext, animate, duration);

        TintSolid("HiFiAccent", field.LyricPeak, animate, duration);
        TintSolid("HiFiToggleChecked", Alpha(field.DockInkStrong, 0x22), animate, duration);
        TintSolid("HiFiAccentSoft", field.DockInkStrong, animate, duration);

        TintGradient("HiFiPlayOrbFillBrush", [field.OrbButtonStart, field.OrbButtonEnd], animate, duration);
        TintGradient("HiFiPlayOrbBorderBrush",
            field.IsLightSurface
                ? [Alpha(field.DockInkStrong, 0x2E), Alpha(field.DockInkStrong, 0x1C), Alpha(field.DockInkStrong, 0x14)]
                : [field.OrbButtonBorder, Alpha(field.OrbButtonBorder, (byte)(field.OrbButtonBorder.A / 3)), Alpha(field.OrbButtonBorder, 0x08)],
            animate, duration);
        TintSolid("HiFiPlayOrbInkBrush", field.OrbButtonInk, animate, duration);

        TintGradient("HiFiRailFill", [field.ProgressTail, field.ProgressTip], animate, duration);
        TintGradient("HiFiProgressTrackBrush", [field.ProgressTrack, field.ProgressTrack, field.ProgressTrack], false);
        TintGradient("HiFiProgressFill", [field.ProgressTail, field.ProgressTip, field.ProgressTip], animate, duration);
        TintGradient("HiFiProgressRimBrush", [Alpha(field.ProgressTail, 0x80), Alpha(field.ProgressTip, 0xB8)], animate, duration);
        TintGradient("HiFiProgressGlowBrush",
            [Alpha(field.ProgressGlow, 0x00), Alpha(field.ProgressGlow, 0x22), field.ProgressGlow, Alpha(field.ProgressGlow, 0x22), Alpha(field.ProgressGlow, 0x00)],
            animate, duration);
        TintGradient("HiFiProgressWideGlowBrush",
            [Alpha(field.ProgressGlow, 0x00), Alpha(field.ProgressGlow, 0x10), Alpha(field.ProgressGlow, 0x24), Alpha(field.ProgressGlow, 0x10), Alpha(field.ProgressGlow, 0x00)],
            animate, duration);
        TintGradient("HiFiProgressTrackLightBrush",
            [Alpha(field.ProgressTip, 0x00), Alpha(field.ProgressTip, field.IsLightSurface ? (byte)0x34 : (byte)0x5C), Alpha(field.ProgressTip, 0x00)],
            animate, duration);
        TintGradient("HiFiProgressTipSheenBrush", [Alpha(field.ProgressTip, 0), Alpha(field.ProgressTip, 0x42)], animate, duration);
        TintSolid("HiFiProgressGlow", field.ProgressTip, animate, duration);

        TintSolid("HiFiEdgeTrackBrush", field.ProgressTrack, animate, duration);
        TintGradient("HiFiEdgeProgressFill", [field.ProgressTail, field.ProgressTip, field.ProgressTip], animate, duration);
        TintGradient("HiFiEdgeProgressTipSheen",
            [Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), field.IsLightSurface ? Alpha(field.DockInkStrong, 0x1E) : Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)],
            animate, duration);
        TintSolid("HiFiEdgeProgressGlow", field.ProgressGlow, animate, duration);
        TintGradient("HiFiEdgeProgressGlowBrush",
            [Alpha(field.ProgressGlow, 0x00), Alpha(field.ProgressGlow, (byte)(field.ProgressGlow.A * 0.42)), field.ProgressGlow, Alpha(field.ProgressGlow, (byte)(field.ProgressGlow.A * 0.62))],
            animate, duration);
        TintGradient("HiFiEdgeThumbHaloBrush",
            [field.ProgressGlow, Alpha(field.ProgressGlow, (byte)(field.ProgressGlow.A * 0.40)), Alpha(field.ProgressGlow, 0x00)],
            animate, duration);
        TintSolid("HiFiEdgeHoverPreviewBrush",
            field.IsLightSurface ? Alpha(field.DockInkStrong, 0x18) : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF),
            animate, duration);
        TintSolid("HiFiEdgeHoverTipBrush",
            field.IsLightSurface ? Alpha(field.DockInkStrong, 0x3C) : Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF),
            animate, duration);
        TintSolid("HiFiEdgeThumbBrush", field.DockInkStrong, animate, duration);

        TintGradient("HiFiHeroAuraBrush",
            [Alpha(field.DockInkStrong, field.IsLightSurface ? (byte)0x14 : (byte)0x20),
             Alpha(field.DockInkStrong, 0x08),
             Alpha(field.DockInkStrong, 0x00)],
            animate, duration);
        TintGradient("HiFiThumbFill", field.IsLightSurface ? [field.DockInkStrong, field.DockInkStrong] : [field.LyricPeak, Colors.White], animate, duration);
        TintSolid("HiFiThumbGlow", field.DockInkStrong, animate, duration);

        if (SleeveContactShadow is not null)
        {
            var seamTint = field.IsLightSurface ? field.DockInkStrong : neutral ? Color.FromRgb(8, 8, 8) : Color.FromRgb(6, 8, 13);
            byte[] seamAlphas = [0x26, 0x10, 0x04, 0x00];
            if (_seamShadowStops is { Length: 4 })
            {
                for (int i = 0; i < 4; i++)
                    AnimateColor(_seamShadowStops[i], GradientStop.ColorProperty, Alpha(seamTint, seamAlphas[i]), animate, duration);
            }
            Components.GlassControlMotion.Animate(SleeveContactShadow, UIElement.OpacityProperty, field.IsLightSurface ? 0.24 : 0.65, duration, animate);
        }

        // 左侧封面叠字始终维持柔和暗底渐晕与高对比白字，保证任意明暗封面上的歌名清晰可读。
        // Keep the album-jacket overlay caption dark-scrimmed with crisp white text for legibility over any cover art.
        var jacketShade = neutral ? Color.FromRgb(6, 6, 6) : Color.FromRgb(7, 6, 9);
        byte[] captionAlpha = [0x00, 0x12, 0x44, 0x8C, 0xC8, 0xE6];
        for (int i = 0; i < captionAlpha.Length && i < SleeveCaptionShade.GradientStops.Count; i++)
            AnimateColor(SleeveCaptionShade.GradientStops[i], GradientStop.ColorProperty, Alpha(jacketShade, captionAlpha[i]), animate, duration);
        AnimateColor(SleeveTitleInk, SolidColorBrush.ColorProperty, neutral ? Colors.White : Color.FromRgb(0xFC, 0xFD, 0xFF), animate, duration);
        AnimateColor(SleeveArtistInk, SolidColorBrush.ColorProperty, neutral ? Color.FromRgb(0xE9, 0xE9, 0xE9) : Color.FromRgb(0xE2, 0xE9, 0xF4), animate, duration);

        AnimateColor(CardInnerRimTop, GradientStop.ColorProperty,
            field.IsLightSurface ? Alpha(field.DockInkStrong, 0x26) : Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF), animate, duration);
        AnimateColor(CardInnerRimMid, GradientStop.ColorProperty,
            field.IsLightSurface ? Alpha(field.DockInkStrong, 0x1A) : Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF), animate, duration);
        AnimateColor(CardInnerRimBottom, GradientStop.ColorProperty,
            field.IsLightSurface ? Alpha(field.DockInkStrong, 0x12) : Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF), animate, duration);
        AnimateColor(CardContourBrush, SolidColorBrush.ColorProperty, field.OuterAura, animate, duration);

        KineticLyricStage?.ConfigurePalette(field.LyricSung, field.LyricPeak, field.LyricUnsung, field.LyricHalo,
            UsesFocusPalette, animate, duration);
        ApplyRestingDrumGeometry();
        MelodyStage?.ConfigurePalette(field, animate: false);

        if (_lastFavoriteState is { } favorite)
            ApplyFavoriteState(favorite);
        UpdateRepeatButtonVisual(_snapshot.RepeatMode, animate, duration);
        SyncConnectionOverlayTheme();
        RefreshCardPopupGlass();
    }
}

