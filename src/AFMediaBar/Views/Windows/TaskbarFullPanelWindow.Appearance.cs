using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using System.Runtime.CompilerServices;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private ImageSource? _paletteArtwork;
    private PanelColorFieldPolicy.CardAlbum _paletteAlbum;
    private bool _hasArtworkPalette;

    internal void RefreshAccent()
    {
        _hasArtworkPalette = false;
        if (IsVisible && !_isClosing) ApplyCapsuleGlassAppearance();
    }
    private Color _coverAccent = Color.FromRgb(0xB3, 0xC0, 0xCD);
    private Color _coverSecondary = Color.FromRgb(0x96, 0xA8, 0xC2);
    private Color _coverInk = Color.FromRgb(0xC4, 0xCE, 0xD8);
    private Color _coverHighlight = Color.FromRgb(0xD9, 0xDF, 0xE5);
    private bool _coverIsChromatic;
    private bool? _palettePlaying;
    private bool _focusPalette;
    private PanelColorFieldPolicy.ColorFieldPalette _activeColorField =
        PanelColorFieldPolicy.BuildFromColor(Color.FromRgb(0x88, 0x24, 0x38), null, isLightCover: false, isChromatic: true);
    private double _colorOrb1BaseOpacity = 0.78;
    private double _colorOrb2BaseOpacity = 0.78;
    private double _colorOrb3BaseOpacity = 0.67;
    private double _colorOrbSilkBaseOpacity = 0.28;
    private double _targetOrb1BaseOpacity = 0.78;
    private double _targetOrb2BaseOpacity = 0.78;
    private double _targetOrb3BaseOpacity = 0.67;
    private double _targetOrbSilkBaseOpacity = 0.28;
    private double _cardContourBaseOpacity = 0.55;
    private bool _orbBrushesUpgraded;
    private GradientStop[]? _orb1Stops;
    private GradientStop[]? _orb2Stops;
    private GradientStop[]? _orb3Stops;
    private GradientStop[]? _orbSilkStops;
    private GradientStop[]? _seamShadowStops;
    private GradientStop[]? _topSheenStops;
    private (Color Surface, Color Accent, bool Dark, bool HighContrast)? _appliedCardPopupPalette;
    private static readonly byte[] SeamShadowAlphas = [0x36, 0x15, 0x05, 0x00];
    private static readonly byte[] CaptionShadeAlphas = [0x00, 0x12, 0x44, 0x8C, 0xC8, 0xE6];
    private static readonly byte[] PaperCaptionShadeAlphas = [0x00, 0x22, 0x85, 0xB8, 0xD6, 0xE6];
    private static readonly double[] Orb1Falloff = [1.00, 0.94, 0.81, 0.62, 0.42, 0.24, 0.11, 0.03, 0.00];
    private static readonly double[] Orb2BroadWashFalloff = [1.00, 0.95, 0.84, 0.67, 0.48, 0.29, 0.14, 0.04, 0.00];
    private static readonly double[] Orb3Falloff = [1.00, 0.94, 0.82, 0.64, 0.44, 0.26, 0.12, 0.03, 0.00];
    private static readonly double[] SilkFalloff = [1.00, 0.92, 0.76, 0.55, 0.35, 0.18, 0.08, 0.02, 0.00];
    private static readonly double[] TopSheenFalloff = [1.00, 0.76, 0.42, 0.14, 0.00];
    private static readonly double[] CosineOrbOffsets = [0.00, 0.125, 0.25, 0.375, 0.50, 0.625, 0.75, 0.875, 1.00];
    private static readonly CubicEase PointEaseInOut = CreateFrozenPointEase();
    private static readonly ConditionalWeakTable<Animatable, Dictionary<DependencyProperty, long>> PaletteColorVersions = new();
    private readonly Dictionary<(Animatable Target, DependencyProperty Property), Color> _paletteDestinations = new();
    private readonly HashSet<string> _ownedPaletteResourceKeys = new(StringComparer.Ordinal);

    private static CubicEase CreateFrozenPointEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        ease.Freeze();
        return ease;
    }

    /// <summary>
    /// Unified Rectangular Album Color-Field appearance model:
    /// Extracts the album cover's genuine chromatic field (or luminous warm alabaster for bright gallery covers)
    /// and harmonises the living 3-orb aurora, feathered jacket melt seam, kinetic lyric wave colors,
    /// inset translucent micro-controls, Play orb, and bottom-edge optical progress slit.
    /// </summary>
    private void ApplyCapsuleGlassAppearance()
    {
        var playing = _snapshot.IsConnected && (_toggleLatched ? _latchedPlaying : _snapshot.IsPlaying);
        bool focus = UsesFocusPalette;
        if (SystemParameters.HighContrast || PanelPreferences.VisualTheme == PlayerVisualTheme.SolidColor)
        {
            EnsureSolidColorThemeHooks();
            PanelGradFlow?.Configure(PlayerVisualTheme.Default, null, false);

            var targetSolidColor = SystemParameters.HighContrast ? SystemColors.WindowColor : SolidCardThemePalette.ResolveEffectiveSolidColor(_snapshot.Artwork, PanelPreferences, focus);
            bool solidNeedsApply = !_hasArtworkPalette ||
                !ReferenceEquals(_paletteArtwork, _snapshot.Artwork) ||
                _lastSolidSurfaceColor != targetSolidColor ||
                _lastSolidFollowArtwork != PanelPreferences.SolidFollowArtwork ||
                focus != _focusPalette ||
                ColorFieldOrbCanvas?.Visibility != Visibility.Collapsed;

            _paletteArtwork = _snapshot.Artwork;
            _hasArtworkPalette = true;
            _focusPalette = focus;
            _palettePlaying = playing;

            if (solidNeedsApply)
            {
                bool animateSolid = IsVisible && !_isClosing && ResolvePanelMotion().UseTransitions && PanelMotionStrength > 0;
                ApplySolidColorTheme(animate: animateSolid);
            }
            else
            {
                UpdateRepeatButtonVisual(_snapshot.RepeatMode, animate: false);
            }
            return;
        }

        _lastSolidSurfaceColor = null;
        _lastSolidFollowArtwork = null;
        EnsureOrbDynamicHelpers();
        if (_cardTopSheenHost is not null && _cardTopSheenHost.Visibility != Visibility.Visible)
            _cardTopSheenHost.Visibility = Visibility.Visible;

        bool focusChanged = focus != _focusPalette;
        var album = PanelColorFieldPolicy.CardAlbum.From(_snapshot);
        bool coverChanged = !_hasArtworkPalette || !ReferenceEquals(_paletteArtwork, _snapshot.Artwork) || focusChanged ||
            _paletteAlbum.ChangesPalette(album);
        bool stateChanged = _palettePlaying != playing;
        if (!coverChanged && !stateChanged)
            return;

        bool animate = _hasArtworkPalette && !focusChanged && IsVisible && !_isClosing &&
            ResolvePanelMotion().UseDecorativeEffects && PanelMotionStrength > 0;
        bool hadPalette = _hasArtworkPalette;
        double scale = .65 + .35 * Math.Clamp(PanelMotionStrength, 0, 1);
        var fieldDuration = TimeSpan.FromMilliseconds(460 * scale);
        var detailDuration = TimeSpan.FromMilliseconds(420 * scale);

        if (coverChanged)
        {
            EnsureSmoothCosineOrbBrushes();
            StopArtworkPaletteTransitions(settle: false);
            _paletteAlbum = album;
            _paletteArtwork = _snapshot.Artwork;
            _hasArtworkPalette = true;
            _focusPalette = focus;
            var material = PanelPreferences.GetMaterial();
            bool followArtwork = PanelPreferences.VisualTheme == PlayerVisualTheme.Default || material.FollowArtwork;
            var palette = !followArtwork
                ? PanelArtworkPalettePolicy.ResolveAccent(GradFlowMaterialSettings.ParseColor(material.Color1))
                : PanelArtworkPalettePolicy.Resolve(_snapshot.Artwork);
            _coverAccent = palette.Accent;
            _coverHighlight = palette.Highlight;
            _coverInk = palette.Ink;

            bool useArtworkProgress = BitmapHelper.UseAlbumArtAsAccentColor && followArtwork;
            var extractedRail = useArtworkProgress && _snapshot.Artwork is not null
                ? CapsuleGlowPolicy.ExtractArtworkProgressColors(_snapshot.Artwork)
                : null;
            Color primaryForRail = extractedRail?.Primary ?? _coverAccent;
            if (followArtwork && !useArtworkProgress && TryFindResource("AfAccentBrush") is SolidColorBrush configured)
                primaryForRail = configured.Color;
            Color? secondary = extractedRail?.Secondary;
            bool isChromatic = extractedRail?.IsChromatic
                ?? !OpticalColorCurve.IsNeutralChroma(OklchColor.FromColor(primaryForRail).C);
            _coverSecondary = secondary ?? Mix(_coverAccent, _coverHighlight, 0.45);
            _coverIsChromatic = isChromatic;

            var field = PanelPreferences.VisualTheme != PlayerVisualTheme.Default
                ? ResolveMelodyColorField(default)
                : PanelColorFieldPolicy.ResolveCardStage(_snapshot.Artwork, _coverAccent, _coverSecondary,
                    PanelPreferences.VisualTheme, SystemParameters.HighContrast, album);
            Color? artworkInk = null;
            if (_snapshot.Artwork is not null && PanelPreferences.VisualTheme == PlayerVisualTheme.Default && !SystemParameters.HighContrast)
            {
                if (useArtworkProgress && field.PrintInk is { } print)
                {
                    artworkInk = primaryForRail = print;
                    secondary = print;
                    isChromatic = true;
                }
                else
                    artworkInk = extractedRail is { IsChromatic: true } ? primaryForRail : null;
                field = PanelColorFieldPolicy.FinishAlbumSurface(field, artworkInk);
            }
            if (focus)
                field = PanelColorFieldPolicy.Soften(field);
            // Cross-fading light text on dark into dark text on light necessarily
            // passes through equal luminance. Commit both together on a polarity flip.
            if (hadPalette && !PanelColorFieldPolicy.CanBlend(_activeColorField, field)) animate = false;
            field = PanelColorFieldPolicy.EnsureActiveHeart(field);
            if (field.UsesCloudPink || TitleText.Effect is Components.AlbumInkContour)
            {
                var contour = Components.AlbumInkContour.Resolve(this, field.UsesCloudPink, field.DockInkStrong);
                TitleText.Effect = contour;
                KineticLyricStage.Effect = contour;
            }
            _activeColorField = field;
            SetTranslationOpacityFloor(0);
            var panoramaShade = field.IsLightSurface
                ? Mix(field.FieldEnd, Colors.White, 0.72)
                : Mix(field.FieldMid, Color.FromRgb(10, 8, 13), 0.68);
            AnimateColor(PanoramaToneTopStop0, GradientStop.ColorProperty, Alpha(panoramaShade, 0x08), animate, fieldDuration);
            AnimateColor(PanoramaToneTopStop1, GradientStop.ColorProperty, Alpha(panoramaShade, 0x85), animate, fieldDuration);
            AnimateColor(PanoramaToneTopStop2, GradientStop.ColorProperty, Alpha(panoramaShade, 0xC8), animate, fieldDuration);
            AnimateColor(PanoramaToneBottomStop0, GradientStop.ColorProperty, Alpha(panoramaShade, 0x00), animate, fieldDuration);
            AnimateColor(PanoramaToneBottomStop1, GradientStop.ColorProperty, Alpha(panoramaShade, 0x22), animate, fieldDuration);
            AnimateColor(PanoramaToneBottomStop2, GradientStop.ColorProperty, Alpha(panoramaShade, 0xAD), animate, fieldDuration);
            AnimateColor(PanoramaToneBottomStop3, GradientStop.ColorProperty, Alpha(panoramaShade, 0xF0), animate, fieldDuration);
            if (MediaControlsSection.Width > 0 && HeroDeck.Height > 0)
                PositionAlbumAccents(MediaControlsSection.Width, HeroDeck.Height, animate);

            // With shared album ink the rail already has the chosen hue. Only reconcile
            // fallback colors when no chromatic artwork sample reached the lyrics.
            Color alignedRailPrimary = useArtworkProgress ? field.PaperRailInk ?? primaryForRail : primaryForRail;
            Color? alignedRailSecondary = useArtworkProgress ? field.PaperRailInk ?? secondary : secondary;
            bool alignedChromatic = isChromatic;
            if (artworkInk is null && PanelPreferences.VisualTheme == PlayerVisualTheme.Default && useArtworkProgress && _snapshot.Artwork is not null)
            {
                if (!field.IsLightSurface)
                {
                    var fieldOk = OklchColor.FromColor(field.FieldMid);
                    var railOk = OklchColor.FromColor(primaryForRail);
                    if (fieldOk.C >= 0.015)
                    {
                        if (!isChromatic || OklchColor.HueDistance(fieldOk.H, railOk.H) > 42.0)
                        {
                            alignedRailPrimary = field.LyricSung;
                            alignedRailSecondary = isChromatic ? primaryForRail : secondary;
                            alignedChromatic = true;
                        }
                    }
                }
                else
                {
                    // On sunlit paper covers with a gentle focal accent (e.g. terracotta vase on alabaster),
                    // let the progress rail echo the paper/accent family cleanly.
                    var peakOk = OklchColor.FromColor(field.LyricPeak);
                    var railOk = OklchColor.FromColor(primaryForRail);
                    if (peakOk.C >= 0.030 && (!isChromatic || OklchColor.HueDistance(peakOk.H, railOk.H) > 48.0))
                    {
                        alignedRailPrimary = field.LyricPeak;
                        alignedRailSecondary = secondary;
                        alignedChromatic = true;
                    }
                }
            }

            // Exact same OKLCH progress-rail pipeline as TaskBarMediaControl.SyncProgressRailColors
            var rail = CapsuleGlowPolicy.ResolveProgressRailPalette(alignedRailPrimary, alignedRailSecondary, isDarkTheme: true,
                isChromatic: alignedChromatic, useFocusPalette: focus);
            var edgeRail = field.IsLightSurface
                ? CapsuleGlowPolicy.ResolveProgressRailPalette(alignedRailPrimary, alignedRailSecondary, isDarkTheme: false,
                    isChromatic: alignedChromatic, useFocusPalette: focus)
                : rail;

            // Shared player controls and volume slider resources.
            Color Detail(Color color, double maxLightness) => field.OverlayInk(focus
                ? PanelColorFieldPolicy.SoftenColor(color, 0.62, 0.065, maxLightness: maxLightness)
                : color);
            var accent = Detail(_coverAccent, 0.69);
            var highlight = Detail(_coverHighlight, 0.86);
            TintSolid("HiFiAccent", Detail(_coverInk, 0.82), animate, detailDuration);
            TintSolid("HiFiToggleChecked", Alpha(accent, 0x2C), animate, detailDuration);
            TintSolid("HiFiAccentSoft", highlight, animate, detailDuration);

            var slitTail = focus ? rail.Tail : Mix(rail.Tail, Colors.White, 0.24);
            var slitBody = focus ? rail.Body : Mix(rail.Body, Colors.White, 0.44);
            var slitTip = focus ? rail.Tip : Mix(rail.Tip, Colors.White, 0.72);
            TintGradient("HiFiRailFill", [rail.Tail, rail.Tip], animate, detailDuration);
            TintGradient("HiFiProgressTrackBrush", [rail.TrackStart, rail.TrackStart, rail.TrackEnd], false);
            TintGradient("HiFiProgressFill", [Alpha(slitTail, 0xEC), Alpha(slitBody, 0xF6), Alpha(slitTip, 0xFF)], animate, detailDuration);
            TintGradient("HiFiProgressRimBrush", focus ? [rail.RimStart, rail.RimEnd]
                : [Alpha(slitBody, 0xD0), Alpha(Colors.White, 0xF0)], animate, detailDuration);
            var glowOuter = focus ? rail.GlowStart : Mix(rail.Tail, Colors.White, 0.28);
            var glowPeak = focus ? rail.GlowEnd : Alpha(Mix(rail.Tip, Colors.White, 0.56), 0xB8);
            TintGradient("HiFiProgressGlowBrush",
                [Alpha(glowOuter, 0x00), Alpha(glowOuter, focus ? (byte)0x38 : (byte)0x56), glowPeak, Alpha(glowOuter, focus ? (byte)0x38 : (byte)0x56), Alpha(glowOuter, 0x00)],
                animate, detailDuration);
            var wideOuter = focus ? rail.Tail : Mix(rail.Tail, Colors.White, 0.16);
            var widePeak = focus ? Alpha(rail.Tip, 0x26) : Alpha(Mix(rail.Tip, Colors.White, 0.40), 0x6C);
            TintGradient("HiFiProgressWideGlowBrush",
                [Alpha(wideOuter, 0x00), Alpha(wideOuter, focus ? (byte)0x12 : (byte)0x26), widePeak, Alpha(wideOuter, focus ? (byte)0x12 : (byte)0x26), Alpha(wideOuter, 0x00)],
                animate, detailDuration);
            TintGradient("HiFiProgressTrackLightBrush",
                [Alpha(slitTip, 0x00), Alpha(slitTip, focus ? (byte)0x58 : (byte)0x92), Alpha(slitTip, 0x00)],
                animate, detailDuration);
            var sheen = focus ? rail.TipSheen : Alpha(Colors.White, 0x88);
            TintGradient("HiFiProgressTipSheenBrush", [Alpha(sheen, 0), sheen], animate, detailDuration);
            TintSolid("HiFiProgressGlow", slitTip, animate, detailDuration);

            var heroLight = PanelArtworkPalettePolicy.ResolveAmbient(HasActivePlayerPalette ? _coverAccent : null);
            TintGradient("HiFiHeroAuraBrush",
                [Alpha(field.IsLightSurface ? field.FieldEnd : Detail(heroLight.Primary, 0.54), 0x36),
                    Alpha(Detail(heroLight.Secondary, 0.49), 0x10), Alpha(Detail(heroLight.Secondary, 0.49), 0)], animate, fieldDuration);
            TintGradient("HiFiThumbFill", field.IsLightSurface ? [field.DockInkStrong, field.DockInkStrong] : [Mix(highlight, Colors.White, 0.42), Colors.White], animate, detailDuration);
            TintSolid("HiFiThumbStroke", field.DockInkStrong, animate, detailDuration);
            TintSolid("HiFiThumbGlow", accent, animate, detailDuration);

            // Adaptive Color-Field UI Resources (Dark Chromatic vs Light Alabaster)
            TintSolid("HiFiDockInkBrush", field.DockInk, animate, detailDuration);
            TintSolid("HiFiDockInkStrongBrush", field.DockInkStrong, animate, detailDuration);
            TintSolid("HiFiDockHoverBrush", field.DockHover, animate, detailDuration);
            TintSolid("HiFiDockDividerBrush", field.DockBorder, animate, detailDuration);
            TintSolid("HiFiContextLyricBrush", field.LyricContext, animate, detailDuration);

            // Album-tinted velvet ambient occlusion cast rightward from the physical sleeve seam.
            // Lightens gracefully on luminous daylight stages (e.g. bright cerulean/coral) so the cover flows cleanly across the join.
            if (SleeveContactShadow is not null)
            {
                var midTone = OklchColor.FromColor(field.FieldMid);
                double stageBrightness = field.IsLightSurface ? 1.0 : Math.Clamp((midTone.L - 0.26) / 0.17, 0.0, 1.0);
                var seamTint = field.IsLightSurface
                    ? new OklchColor(0.30, Math.Min(0.018, midTone.C * 0.55), midTone.H).ToColor()
                    : new OklchColor(0.055 + 0.115 * stageBrightness, Math.Min(0.048, midTone.C * (0.45 + 0.28 * stageBrightness)), midTone.H).ToColor();
                if (_seamShadowStops is { Length: 4 })
                {
                    for (int i = 0; i < 4; i++)
                        AnimateColor(_seamShadowStops[i], GradientStop.ColorProperty, Alpha(seamTint, SeamShadowAlphas[i]), animate, fieldDuration);
                }
                double seamOpacity = field.IsLightSurface ? 0.28 : (0.96 - 0.38 * stageBrightness);
                Components.GlassControlMotion.Animate(SleeveContactShadow, UIElement.OpacityProperty,
                    seamOpacity, fieldDuration, animate);
            }

            // Pearl-tinted architectural 1px top-lit inner bevel separating dark cards cleanly & keeping light paper crisp.
            var darkBevelPearl = Mix(field.LyricPeak, Colors.White, 0.52);
            AnimateColor(CardInnerRimTop, GradientStop.ColorProperty,
                field.IsLightSurface ? Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF) : Alpha(darkBevelPearl, 0x32), animate, detailDuration);
            AnimateColor(CardInnerRimMid, GradientStop.ColorProperty,
                field.IsLightSurface ? Color.FromArgb(0x1E, 0x18, 0x16, 0x14) : Alpha(darkBevelPearl, 0x13), animate, detailDuration);
            AnimateColor(CardInnerRimBottom, GradientStop.ColorProperty,
                field.IsLightSurface ? Color.FromArgb(0x14, 0x18, 0x16, 0x14) : Alpha(darkBevelPearl, 0x09), animate, detailDuration);

            TintGradient("HiFiPlayOrbFillBrush", [field.OrbButtonStart, field.OrbButtonEnd], animate, detailDuration);
            TintGradient("HiFiPlayOrbBorderBrush",
                field.IsLightSurface
                    ? [Color.FromArgb(0x72, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x18, 0x18, 0x16, 0x14), Color.FromArgb(0x14, 0x18, 0x16, 0x14)]
                    : [field.OrbButtonBorder, Alpha(field.OrbButtonBorder, (byte)(field.OrbButtonBorder.A / 3)), Alpha(field.OrbButtonBorder, 0x06)],
                animate, detailDuration);
            TintSolid("HiFiPlayOrbInkBrush", field.OrbButtonInk, animate, detailDuration);

            // Bottom-edge optical progress slit mirrors the taskbar capsule's OKLCH progress rail
            TintSolid("HiFiEdgeTrackBrush", edgeRail.TrackStart, animate, detailDuration);
            TintGradient("HiFiEdgeProgressFill", [edgeRail.Tail, edgeRail.Body, edgeRail.Tip], animate, detailDuration);
            TintGradient("HiFiEdgeProgressTipSheen",
                focus ? [Alpha(edgeRail.Tip, 0), edgeRail.TipSheen] : field.IsLightSurface
                    ? [Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)]
                    : [Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x4C, 0xFF, 0xFF, 0xFF)],
                animate, detailDuration);
            var edgeGlowBase = focus ? edgeRail.GlowEnd : edgeRail.Tip;
            byte edgeGlowPeakA = focus ? edgeRail.GlowEnd.A : (field.IsLightSurface ? (byte)0x38 : (byte)0x84);
            TintSolid("HiFiEdgeProgressGlow", Alpha(edgeGlowBase, edgeGlowPeakA), animate, detailDuration);
            TintGradient("HiFiEdgeProgressGlowBrush",
                [Alpha(edgeGlowBase, 0x00), Alpha(edgeGlowBase, (byte)(edgeGlowPeakA * 0.42)), Alpha(edgeGlowBase, edgeGlowPeakA), Alpha(edgeGlowBase, (byte)(edgeGlowPeakA * 0.62))],
                animate, detailDuration);
            TintGradient("HiFiEdgeThumbHaloBrush",
                [Alpha(edgeGlowBase, edgeGlowPeakA), Alpha(edgeGlowBase, (byte)(edgeGlowPeakA * 0.40)), Alpha(edgeGlowBase, 0x00)],
                animate, detailDuration);
            TintSolid("HiFiEdgeHoverPreviewBrush",
                field.IsLightSurface ? Color.FromArgb(0x18, 0x16, 0x14, 0x13) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF),
                animate, detailDuration);
            TintSolid("HiFiEdgeHoverTipBrush",
                field.IsLightSurface ? Color.FromArgb(0x3C, 0x16, 0x14, 0x13) : Color.FromArgb(0x4C, 0xFF, 0xFF, 0xFF),
                animate, detailDuration);
            TintSolid("HiFiEdgeThumbBrush",
                field.IsLightSurface ? field.DockInkStrong : Mix(edgeRail.Tip, Colors.White, focus ? 0.45 : 0.72),
                animate, detailDuration);

            bool paperCaptions = field.IsLightSurface && PanelPreferences.VisualTheme == PlayerVisualTheme.Default;
            var shade = field.UsesCloudPink ? field.FieldMid
                : paperCaptions ? Mix(field.FieldStart, Colors.White, 0.42) : field.OverlayInk(Color.FromRgb(7, 6, 9));
            var caption = paperCaptions && !focus && !field.UsesCloudPink
                ? PanelColorFieldPolicy.ResolvePaperCaption(field, artworkInk, secondary, shade)
                : null;
            var captionAlphas = caption.HasValue || field.UsesCloudPink ? PaperCaptionShadeAlphas : CaptionShadeAlphas;
            for (int i = 0; i < captionAlphas.Length; i++)
                AnimateColor(SleeveCaptionShade.GradientStops[i], GradientStop.ColorProperty, Alpha(shade, captionAlphas[i]), animate, fieldDuration);
            AnimateColor(SleeveTitleInk, SolidColorBrush.ColorProperty, paperCaptions
                ? caption?.Title ?? field.LyricSung : field.OverlayInk(Color.FromRgb(0xFC, 0xFD, 0xFF)), animate, detailDuration);
            AnimateColor(SleeveArtistInk, SolidColorBrush.ColorProperty, paperCaptions
                ? caption?.Artist ?? field.DockInkStrong : field.OverlayInk(Color.FromRgb(0xE2, 0xE9, 0xF4)), animate, detailDuration);

            bool tonal = PanelPreferences.VisualTheme == PlayerVisualTheme.Default && !field.IsLightSurface;
            var targetStartPt = tonal ? new Point(0.55, 0) : new Point(0.30, 0);
            var targetEndPt = tonal ? new Point(0.61, 1) : new Point(1, 1);
            AnimatePoint(ColorFieldBaseBrush, LinearGradientBrush.StartPointProperty, targetStartPt, fieldDuration, animate);
            AnimatePoint(ColorFieldBaseBrush, LinearGradientBrush.EndPointProperty, targetEndPt, fieldDuration, animate);
            AnimateColorFieldBaseGradient(field, animate, fieldDuration);

            var orb1Color = field.Orb1Core;
            var colorLight = field.Orb2Core;
            var reflectedShade = field.Orb3Core;
            var silkColor = field.IsLightSurface ? Colors.White : Mix(field.Orb1Core, field.LyricPeak, focus ? 0.16 : tonal ? 0.22 : 0.24);
            var reflectedLight = Mix(field.AccentHighlight ?? field.Orb1Core, field.CardTopSheen, 0.42);
            bool richAlbumLight = !field.UsesSilverLight && (tonal || paperCaptions) && !focus && _snapshot.Artwork is not null && !SystemParameters.HighContrast;

            double orb1BaseOpacity = field.IsLightSurface ? 0.86 : (tonal && !focus ? 0.78 : 0.74);
            double orb2BaseOpacity = field.IsLightSurface ? 0.78 : (tonal && !focus ? 0.84 : 0.76);
            double orb3BaseOpacity = field.IsLightSurface ? .66 : tonal ? (focus ? .48 : .575) : .67;
            double silkBaseOpacity = field.IsLightSurface ? (richAlbumLight ? 0.48 : 0.30) : (tonal && !focus ? 0.42 : 0.28);

            byte orb1Alpha = field.IsLightSurface ? (byte)0xD4 : (tonal && !focus ? (byte)0xD8 : (byte)0xDC);
            byte colorLightAlpha = field.IsLightSurface ? (byte)0x8A : (byte)0xDE;
            byte shadeAlpha = field.IsLightSurface ? (byte)0x8E : (tonal && !focus ? (byte)0xDE : (byte)0xC4);
            byte silkAlpha = field.IsLightSurface ? (byte)0x8C : (tonal && !focus ? (byte)0x84 : (byte)0x68);
            byte sheenAlpha = field.UsesSilverLight ? (byte)0 : tonal ? (byte)0x26 : (byte)0x76;
            // Opposite colors cancel to gray when two broad translucent lights overlap.
            // Keep the smaller pigment as a local reflection over a dominant sleeve.
            if (richAlbumLight)
            {
                double separation = field.AccentSeparation;
                orb1BaseOpacity *= 1 - .64 * separation;
                // Keep a cool edge saturated enough not to blend to khaki with amber.
                if (HasCoolReflection(field)) orb1BaseOpacity = .96;
                silkBaseOpacity *= 1 - .72 * separation;
            }
            bool broadWash = false;
            if (richAlbumLight)
            {
                if (tonal)
                {
                    // Evaluate legibility at peak breath+bass opacity modulation so lyrics never lose contrast mid-orbit.
                    double o1PeakOp = Math.Min(1.0, orb1BaseOpacity * 1.24 * orb1Alpha / 255.0);
                    double o2PeakOp = Math.Min(1.0, orb2BaseOpacity * 1.24 * colorLightAlpha / 255.0);
                    double silkPeakOp = Math.Min(1.0, silkBaseOpacity * 1.30 * silkAlpha / 255.0);
                    (orb1Color, colorLight, reflectedShade, silkColor) = GradeDarkAlbumWashes(field, o1PeakOp, o2PeakOp, silkPeakOp);
                    broadWash = colorLight != field.Orb2Core || orb1Color != field.Orb1Core;
                }
                else
                {
                    static Color CompositeOver(Color fg, Color bg) => Mix(bg, fg, fg.A / 255.0);
                    var tone = OklchColor.FromColor(colorLight);
                    var shapedLight = (tone with { L = Math.Max(0.69, tone.L - 0.018) }).ToColor();
                    if (PanelArtworkPalettePolicy.ContrastRatio(field.LyricSung, shapedLight) >= 6.00 &&
                        PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(field.LyricUnsung, shapedLight), shapedLight) >= 4.50)
                        colorLight = shapedLight;
                    var shadeTone = OklchColor.FromColor(reflectedShade);
                    var deeperShade = (shadeTone with { L = Math.Max(0.68, shadeTone.L - 0.012) }).ToColor();
                    if (PanelArtworkPalettePolicy.ContrastRatio(field.LyricSung, deeperShade) >= 5.60 &&
                        PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(field.LyricUnsung, deeperShade), deeperShade) >= 4.50)
                        reflectedShade = deeperShade;
                }
            }
            else if (tonal && focus && _snapshot.Artwork is not null && !SystemParameters.HighContrast)
            {
                var shadeTone = OklchColor.FromColor(reflectedShade);
                reflectedShade = (shadeTone with { L = Math.Max(0.13, shadeTone.L - 0.055) }).ToColor();
            }

            _targetOrb1BaseOpacity = orb1BaseOpacity;
            _targetOrb2BaseOpacity = orb2BaseOpacity;
            _targetOrb3BaseOpacity = orb3BaseOpacity;
            _targetOrbSilkBaseOpacity = broadWash || field.IsLightSurface ? silkBaseOpacity : 0.28;
            var perfBudget = HardwarePerformanceTierPolicy.CurrentBudget;
            bool willDriveOpacityInMusicLight = animate &&
                PanelPreferences.VisualTheme == PlayerVisualTheme.Default &&
                perfBudget.AllowAmbientOrbDrift &&
                perfBudget.AmbientOrbTargetFps > 0 &&
                ResolvePanelMotion().UseContinuousMotion &&
                PanelMotionStrength > 0 &&
                !SystemParameters.HighContrast;
            if (!willDriveOpacityInMusicLight && !_musicLightSubscribed)
            {
                _colorOrb1BaseOpacity = _targetOrb1BaseOpacity;
                _colorOrb2BaseOpacity = _targetOrb2BaseOpacity;
                _colorOrb3BaseOpacity = _targetOrb3BaseOpacity;
                _colorOrbSilkBaseOpacity = _targetOrbSilkBaseOpacity;
                Components.GlassControlMotion.Animate(ColorOrb1, UIElement.OpacityProperty, _colorOrb1BaseOpacity, fieldDuration, animate);
                Components.GlassControlMotion.Animate(ColorOrb2, UIElement.OpacityProperty, _colorOrb2BaseOpacity, fieldDuration, animate);
                Components.GlassControlMotion.Animate(ColorOrb3, UIElement.OpacityProperty, _colorOrb3BaseOpacity, fieldDuration, animate);
                Components.GlassControlMotion.Animate(ColorOrbSilk, UIElement.OpacityProperty, _colorOrbSilkBaseOpacity, fieldDuration, animate);
            }

            // 9-stop smootherstep-squared cosine ScRGB washes paired with the blue-noise dither veil
            // eliminate Mach-band stop creases and 8-bit radial contour rings across dark & light surfaces.
            double[] orb2Falloff = !field.IsLightSurface && broadWash ? Orb2BroadWashFalloff : Orb1Falloff;

            AnimateOrbStops(_orb1Stops, orb1Color, orb1Alpha, Orb1Falloff, animate, fieldDuration);
            AnimateOrbStops(_orb2Stops, colorLight, colorLightAlpha, orb2Falloff, animate, fieldDuration);
            AnimateOrbStops(_orb3Stops, reflectedShade, shadeAlpha, Orb3Falloff, animate, fieldDuration);
            AnimateOrbStops(_orbSilkStops, silkColor, silkAlpha, SilkFalloff, animate, fieldDuration);

            if (_topSheenStops is { Length: 5 })
                AnimateOrbStops(_topSheenStops, reflectedLight, sheenAlpha, TopSheenFalloff, animate, fieldDuration);
            else
                AnimateColor(CardTopSheenStop, GradientStop.ColorProperty, Alpha(reflectedLight, sheenAlpha), animate, fieldDuration);

            // Sync kinetic lyric stage, 3D optical lyric drum geometry, & melody stage palettes along the same perceptual OKLCH curve.
            ApplyCurrentLyricColor(focus, animate, detailDuration);
            ApplyRestingDrumGeometry();
            bool animateMelodyPalette = animate && ResolvePanelMotion().UseContinuousMotion &&
                !SystemParameters.HighContrast && ShowsMelody && (playing || !EmphasizesNextLyric);
            MelodyStage?.ConfigurePalette(field, animateMelodyPalette);
            UpdateMelodyStageRendering();

            if (animate)
                TriggerColorFieldTrackSwell();

            if (_lastFavoriteState is { } favorite)
                ApplyFavoriteState(favorite);

            RefreshCardPopupGlass();
        }

        _palettePlaying = playing;

        // Breathing outer halo & live orb presence between Playing vs Paused
        bool showRim = ResolvePanelMotion().UseDecorativeEffects && !SystemParameters.HighContrast;
        double strength = showRim ? Math.Clamp(PanelMotionStrength, 0, 1) : 0;
        var auraColor = Alpha(_activeColorField.OuterAura,
            focus ? (playing ? (byte)0x44 : (byte)0x20) : (playing ? (byte)0x78 : (byte)0x3E));
        AnimateColor(CardContourBrush, SolidColorBrush.ColorProperty, auraColor, animate, coverChanged ? fieldDuration : TimeSpan.FromMilliseconds(320));

        double haloOpacity = (playing ? 0.58 : 0.28) * strength;
        _cardContourBaseOpacity = haloOpacity;
        if (!_musicLightSubscribed)
        {
            _cardContourCurrentOpacity = haloOpacity;
            Components.GlassControlMotion.Animate(CardContourGlow, UIElement.OpacityProperty, haloOpacity, TimeSpan.FromMilliseconds(300), animate);
        }

        if (ColorFieldOrbCanvas is not null)
            ColorFieldOrbCanvas.Visibility = PanelPreferences.VisualTheme == PlayerVisualTheme.Default ? Visibility.Visible : Visibility.Collapsed;
        SyncColorFieldDitherVeil(_activeColorField, animate, coverChanged ? fieldDuration : TimeSpan.FromMilliseconds(260));
        PanelGradFlow.Configure(PanelPreferences.VisualTheme, HasActivePlayerPalette ? _coverAccent : null, false,
            animate, PanelPreferences.GetMaterial(), focus);
        UpdateRepeatButtonVisual(_snapshot.RepeatMode, animate, detailDuration);
    }


    private void EnsureSmoothCosineOrbBrushes()
    {
        if (_orbBrushesUpgraded) return;
        _orbBrushesUpgraded = true;

        static GradientStop[] UpgradeBrush(RadialGradientBrush? brush, Color seed)
        {
            if (brush is null) return [];
            brush.ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation;
            var stops = new GradientStop[CosineOrbOffsets.Length];
            brush.GradientStops.Clear();
            for (int i = 0; i < CosineOrbOffsets.Length; i++)
            {
                byte a = (byte)Math.Clamp(Math.Round(seed.A * Orb1Falloff[i]), 0, 255);
                var stop = new GradientStop(Alpha(seed, a), CosineOrbOffsets[i]);
                stops[i] = stop;
                brush.GradientStops.Add(stop);
            }
            return stops;
        }

        _orb1Stops = UpgradeBrush(ColorOrb1.Fill as RadialGradientBrush, ColorOrb1Stop0.Color);
        _orb2Stops = UpgradeBrush(ColorOrb2Brush, ColorOrb2Stop0.Color);
        _orb3Stops = UpgradeBrush(ColorOrb3Brush, ColorOrb3Stop0.Color);
        _orbSilkStops = UpgradeBrush(ColorOrbSilk.Fill as RadialGradientBrush, ColorOrbSilkStop0.Color);

        if (SleeveContactShadow?.Background is LinearGradientBrush seamBrush && seamBrush.GradientStops.Count == 4)
        {
            seamBrush.ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation;
            _seamShadowStops =
            [
                seamBrush.GradientStops[0],
                seamBrush.GradientStops[1],
                seamBrush.GradientStops[2],
                seamBrush.GradientStops[3]
            ];
        }

        if (SleeveCaptionShade is not null)
            SleeveCaptionShade.ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation;

        if (PanelBackgroundLayer is not null)
        {
            foreach (var child in PanelBackgroundLayer.Children)
            {
                if (child is System.Windows.Controls.Border border &&
                    border.Background is RadialGradientBrush sheenBrush &&
                    sheenBrush.GradientStops.Contains(CardTopSheenStop))
                {
                    sheenBrush.ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation;
                    Color seed = CardTopSheenStop.Color;
                    CardTopSheenStop.Offset = 0.0;
                    var s1 = new GradientStop(Alpha(seed, (byte)Math.Round(seed.A * 0.76)), 0.25);
                    var s2 = new GradientStop(Alpha(seed, (byte)Math.Round(seed.A * 0.42)), 0.50);
                    var s3 = new GradientStop(Alpha(seed, (byte)Math.Round(seed.A * 0.14)), 0.75);
                    var s4 = new GradientStop(Alpha(seed, 0), 1.0);
                    sheenBrush.GradientStops.Clear();
                    sheenBrush.GradientStops.Add(CardTopSheenStop);
                    sheenBrush.GradientStops.Add(s1);
                    sheenBrush.GradientStops.Add(s2);
                    sheenBrush.GradientStops.Add(s3);
                    sheenBrush.GradientStops.Add(s4);
                    _topSheenStops = [CardTopSheenStop, s1, s2, s3, s4];
                    break;
                }
            }
        }
    }

    private void AnimateOrbStops(GradientStop[]? stops, Color rgb, byte peakAlpha, double[] weights, bool animate, TimeSpan duration)
    {
        if (stops is null || stops.Length != weights.Length) return;
        for (int i = 0; i < stops.Length; i++)
        {
            byte a = (byte)Math.Clamp(Math.Round(peakAlpha * weights[i]), 0, 255);
            AnimateColor(stops[i], GradientStop.ColorProperty, Alpha(rgb, a), animate, duration);
        }
    }

    private static void AnimatePoint(Animatable target, DependencyProperty property, Point destination, TimeSpan duration, bool animate)
    {
        var current = (Point)target.GetValue(property);
        target.BeginAnimation(property, null);
        if (!animate || current == destination || duration <= TimeSpan.Zero)
        {
            target.SetValue(property, destination);
            return;
        }
        target.SetValue(property, current);
        var anim = DisplayRefreshRatePolicy.AtCurrentRate(new PointAnimation(current, destination, duration)
        {
            EasingFunction = PointEaseInOut,
            FillBehavior = FillBehavior.Stop
        });
        anim.Completed += (_, _) =>
        {
            target.SetValue(property, destination);
            target.BeginAnimation(property, null);
        };
        target.BeginAnimation(property, anim, HandoffBehavior.SnapshotAndReplace);
    }

    internal void RefreshCardPopupGlass()
    {
        if (_isClosing) return;

        var theme = SettingsGlassPalette.ResolveSurfaceTheme(_snapshot.Artwork, followCardPolarity: true);
        var highContrast = SystemParameters.HighContrast;
        var key = (theme.Surface, theme.Accent, theme.IsDark, highContrast);
        if (_appliedCardPopupPalette == key) return;

        _appliedCardPopupPalette = key;
        SettingsGlassPalette.Apply(Resources, theme.IsDark, theme.Accent, highContrast);
        SettingsGlassPalette.ApplyPopup(Resources, theme.Surface, theme.Accent, theme.IsDark, highContrast);
        SettingsGlassPalette.ApplyPopupControls(Resources, theme.Surface, theme.Accent, theme.IsDark, highContrast);
    }

    private void TintSolid(string key, Color color, bool animate, TimeSpan? duration = null)
    {
        if (_ownedPaletteResourceKeys.Contains(key) && Resources[key] is SolidColorBrush owned && !owned.IsFrozen)
        {
            AnimateColor(owned, SolidColorBrush.ColorProperty, color, animate, duration);
            return;
        }

        var brush = ((SolidColorBrush)FindResource(key)).CloneCurrentValue();
        AnimateColor(brush, SolidColorBrush.ColorProperty, color, animate, duration);
        Resources[key] = brush;
        _ownedPaletteResourceKeys.Add(key);
    }

    private void TintGradient(string key, Color[] colors, bool animate, TimeSpan? duration = null)
    {
        if (_ownedPaletteResourceKeys.Contains(key) && Resources[key] is GradientBrush owned && !owned.IsFrozen)
        {
            int ownedCount = Math.Min(colors.Length, owned.GradientStops.Count);
            for (int index = 0; index < ownedCount; index++)
                AnimateColor(owned.GradientStops[index], GradientStop.ColorProperty, colors[index], animate, duration);
            return;
        }

        var brush = ((GradientBrush)FindResource(key)).CloneCurrentValue();
        int count = Math.Min(colors.Length, brush.GradientStops.Count);
        for (int index = 0; index < count; index++)
            AnimateColor(brush.GradientStops[index], GradientStop.ColorProperty, colors[index], animate, duration);
        Resources[key] = brush;
        _ownedPaletteResourceKeys.Add(key);
    }

    private void AnimateColor(Animatable target, DependencyProperty property, Color color, bool animate, TimeSpan? duration = null)
    {
        var previous = (Color)target.GetValue(property);
        var versions = PaletteColorVersions.GetOrCreateValue(target);
        long version = versions.TryGetValue(property, out var last) ? last + 1 : 1;
        versions[property] = version;
        _paletteDestinations.Remove((target, property));
        target.BeginAnimation(property, null);
        target.SetValue(property, color);
        if (animate && previous != color)
        {
            _paletteDestinations[(target, property)] = color;
            var animation = PerceptualColorAnimation.CreateTimeline(previous, color, duration ?? TrackTransitionDuration, easeInOut: true);
            animation.Completed += (_, _) =>
            {
                if (versions[property] != version) return;
                target.SetValue(property, color);
                target.BeginAnimation(property, null);
                _paletteDestinations.Remove((target, property));
            };
            target.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
        }
    }

    private void StopArtworkPaletteTransitions(bool settle = true)
    {
        foreach (var ((target, property), destination) in _paletteDestinations)
        {
            var versions = PaletteColorVersions.GetOrCreateValue(target);
            versions[property] = versions.TryGetValue(property, out long version) ? version + 1 : 1;
            Color current = (Color)target.GetValue(property);
            target.SetValue(property, settle ? destination : current);
            target.BeginAnimation(property, null);
        }
        _paletteDestinations.Clear();
        if (settle)
            KineticLyricStage?.SettlePaletteTransition();
    }

    private static Color Alpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static bool HasCoolReflection(PanelColorFieldPolicy.ColorFieldPalette field) =>
        field.ShadowUndertone is { } reflection && field.AccentHighlight is { } highlight &&
        OklchColor.FromColor(field.Orb2Core) is { H: >= 35 and <= 80, C: > .02 } &&
        OklchColor.FromColor(highlight) is { H: >= 90 and <= 145 } &&
        OklchColor.FromColor(reflection) is { H: >= 150 and <= 210, C: >= .018 };

    private static (Color Secondary, Color Primary, Color Shadow, Color Silk) GradeDarkAlbumWashes(
        PanelColorFieldPolicy.ColorFieldPalette field,
        double orb1PeakOpacity,
        double orb2PeakOpacity,
        double silkPeakOpacity)
    {
        static double RelativeLuminance(Color c) => PanelArtworkPalettePolicy.ContrastRatio(c, Colors.Black);
        static Color CompositeOver(Color fg, Color bg) => Mix(bg, fg, fg.A / 255.0);

        bool IsLegible(Color surface, double minSungContrast, double minUnsungContrast) =>
            PanelArtworkPalettePolicy.ContrastRatio(field.LyricSung, surface) >= minSungContrast &&
            PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(field.LyricUnsung, surface), surface) >= minUnsungContrast;

        Color ground = field.FieldMid;
        if (RelativeLuminance(field.FieldStart) > RelativeLuminance(ground)) ground = field.FieldStart;
        if (RelativeLuminance(field.FieldEnd) > RelativeLuminance(ground)) ground = field.FieldEnd;

        var baseTone = OklchColor.FromColor(field.Orb2Core);
        var orb1Tone = OklchColor.FromColor(field.Orb1Core);
        var shadeTone = OklchColor.FromColor(field.Orb3Core);
        bool chromatic = baseTone.C >= 0.015;
        bool hasAccentHighlight = field.AccentHighlight.HasValue;
        var accentTone = hasAccentHighlight ? OklchColor.FromColor(field.AccentHighlight!.Value) : default;

        // A small yellow-green highlight over warm skin can turn the whole
        // photograph khaki. Use a real cool reflection at the far edge if present.
        if (HasCoolReflection(field))
        {
            var cool = OklchColor.FromColor(field.ShadowUndertone!.Value);
            accentTone = accentTone with { H = OklchColor.LerpHue(cool.H, 188, .5), C = .10 };
        }

        // Preserve genuine multi-pigment temperature harmony from the artwork (such as a warm
        // tungsten lamp against deep twilight moss, or moonlight against warm amber). For
        // single-hue covers, apply painterly chiaroscuro warm-key / cool-shadow separation tailored
        // to each hue family so dark olive/green covers never collapse into flat murky khaki.
        bool hasNaturalDualHue = chromatic && orb1Tone.C >= 0.015 && OklchColor.HueDistance(orb1Tone.H, baseTone.H) >= 6.0;
        bool coolBlueViolet = chromatic && baseTone.H >= 215 && baseTone.H <= 300;
        bool mossOliveZone = chromatic && baseTone.H >= 75 && baseTone.H <= 135;

        double primaryHue;
        if (!chromatic || hasNaturalDualHue || hasAccentHighlight)
        {
            primaryHue = baseTone.H;
        }
        else if (baseTone.H is >= 105 and <= 165)
        {
            primaryHue = (baseTone.H + 3.0) % 360.0;
        }
        else if (coolBlueViolet)
        {
            primaryHue = (baseTone.H - 9.0 + 360.0) % 360.0;
        }
        else
        {
            primaryHue = (baseTone.H + 7.0) % 360.0;
        }

        double secondaryHue;
        if (hasAccentHighlight)
        {
            double gap = OklchColor.HueDistance(baseTone.H, accentTone.H);
            // Keep complementary pigments apart instead of rotating them through unrelated hues.
            double pull = 1.0 - Math.Min(0.06, 4.0 / Math.Max(gap, 1.0));
            secondaryHue = OklchColor.LerpHue(baseTone.H, accentTone.H, pull);
        }
        else if (!chromatic)
        {
            secondaryHue = orb1Tone.H;
        }
        else if (hasNaturalDualHue)
        {
            secondaryHue = orb1Tone.H;
        }
        else if (baseTone.H is >= 105 and <= 165)
        {
            secondaryHue = (baseTone.H - 14.0 + 360.0) % 360.0;
        }
        else if (baseTone.H is >= 45 and < 105)
        {
            secondaryHue = (baseTone.H - 11.0 + 360.0) % 360.0;
        }
        else if (baseTone.H is > 165 and <= 320)
        {
            secondaryHue = (baseTone.H + (baseTone.H is >= 255 and <= 300 ? 12.0 : -13.0) + 360.0) % 360.0;
        }
        else
        {
            secondaryHue = (baseTone.H + 11.0) % 360.0;
        }

        double primaryTargetL = Math.Min(0.59, baseTone.L + 0.115);
        double secondaryTargetL = hasAccentHighlight
            ? Math.Clamp(Math.Max(baseTone.L + 0.115, accentTone.L + 0.075), 0.36, 0.57)
            : Math.Min(0.56, baseTone.L + 0.105);
        double silkTargetL = Math.Min(0.65, baseTone.L + 0.165);

        double primaryWallScale = mossOliveZone ? 0.82 : (coolBlueViolet ? 0.86 : 0.92);
        double primaryChroma = chromatic
            ? Math.Min(baseTone.C * (mossOliveZone ? 1.02 : 1.08), OklchColor.MaxSrgbChroma(primaryTargetL, primaryHue) * primaryWallScale)
            : 0;
        double secondaryChroma = hasAccentHighlight
            ? Math.Min(Math.Clamp(accentTone.C * 0.96, 0.035, 0.100), OklchColor.MaxSrgbChroma(secondaryTargetL, secondaryHue) * 0.84)
            : chromatic
                ? Math.Min(Math.Max(orb1Tone.C, baseTone.C * 0.88), OklchColor.MaxSrgbChroma(secondaryTargetL, secondaryHue) * (coolBlueViolet || mossOliveZone ? 0.80 : 0.86))
                : 0;

        // A broad complementary wash would turn the sleeve gray under the words.
        // Leave that pigment in the localized reflection and keep the silk on the body hue.
        bool accentSilk = hasAccentHighlight && OklchColor.HueDistance(primaryHue, accentTone.H) < 75;
        double silkHue = accentSilk
            ? OklchColor.LerpHue(primaryHue, accentTone.H, 0.94)
            : chromatic && !hasAccentHighlight
                ? OklchColor.LerpHue(primaryHue, secondaryHue, 0.65)
                : baseTone.H;
        double silkChroma = accentSilk
            ? Math.Min(Math.Min(accentTone.C * 0.66, 0.052), OklchColor.MaxSrgbChroma(silkTargetL, silkHue) * 0.62)
            : chromatic
                ? Math.Min(baseTone.C * 0.82, OklchColor.MaxSrgbChroma(silkTargetL, silkHue) * 0.60)
                : 0;

        Color fullPrimary = new OklchColor(primaryTargetL, primaryChroma, primaryHue).ToColor();

        // Deep shadow pocket (ColorOrb3): use genuine artwork shadow undertone when available,
        // otherwise apply a subtle atmospheric cool-shadow rotation for painterly three-dimensional depth.
        Color shadow;
        if (field.ShadowUndertone is { } shadowUndertone)
        {
            var shadowOk = OklchColor.FromColor(shadowUndertone);
            double shadowL = Math.Clamp(Math.Min(shadowOk.L, shadeTone.L - 0.055), 0.15, 0.28);
            double shadowC = Math.Min(shadowOk.C * 0.92, OklchColor.MaxSrgbChroma(shadowL, shadowOk.H) * 0.80);
            shadow = new OklchColor(shadowL, shadowC, shadowOk.H).ToColor();
        }
        else
        {
            double shadeDip = shadeTone.L >= 0.36 ? 0.065 : 0.085;
            double shadowL = Math.Max(0.15, shadeTone.L - shadeDip);
            double shadowShift = shadeTone.C < 0.015 ? 0.0
                : shadeTone.H is >= 75 and <= 165 ? 16.0
                : shadeTone.H is >= 45 and < 75 ? -14.0
                : shadeTone.H is > 165 and <= 320 ? 12.0
                : -13.0;
            double shadowHue = (shadeTone.H + shadowShift + 360.0) % 360.0;
            double shadowC = Math.Min(
                shadeTone.C * (shadeTone.L >= 0.36 ? 0.92 : 0.86),
                OklchColor.MaxSrgbChroma(shadowL, shadowHue) * 0.84);
            shadow = new OklchColor(shadowL, shadowC, shadowHue).ToColor();
        }

        Color primary = field.Orb2Core;
        for (int step = 12; step > 0; step--)
        {
            Color candidate = Mix(field.Orb2Core, fullPrimary, step / 12.0);
            // Leave headroom for the brighter ScRGB overlap and top sheen.
            if (IsLegible(Mix(ground, candidate, orb2PeakOpacity), 5.20, 4.85))
            {
                primary = candidate;
                break;
            }
        }

        // Step lightness in OKLCH rather than RGB-blending back to Orb1Core so contrast-gating
        // preserves the genuine secondary highlight hue (e.g. warm tungsten amber over twilight moss).
        double minSecondaryL = Math.Max(0.24, baseTone.L - 0.02);
        Color secondary = field.Orb1Core;
        for (int step = 12; step >= 0; step--)
        {
            double t = step / 12.0;
            double candL = minSecondaryL + (secondaryTargetL - minSecondaryL) * t;
            double candC = (chromatic || hasAccentHighlight)
                ? Math.Min(secondaryChroma * (0.78 + 0.22 * t), OklchColor.MaxSrgbChroma(candL, secondaryHue) * 0.84)
                : 0.0;
            Color candidate = new OklchColor(candL, candC, secondaryHue).ToColor();
            Color single = Mix(ground, candidate, orb1PeakOpacity);
            Color overlap = Mix(Mix(ground, primary, orb2PeakOpacity * 0.65), candidate, orb1PeakOpacity * 0.65);
            if (IsLegible(single, 5.00, 4.75) && IsLegible(overlap, 4.85, 4.75))
            {
                secondary = candidate;
                break;
            }
        }

        Color underSilk = Mix(Mix(ground, primary, orb2PeakOpacity * 0.65), secondary, orb1PeakOpacity * 0.55);
        double minSilkL = Math.Max(0.28, baseTone.L + 0.02);
        Color silk = Mix(field.Orb1Core, primary, 0.50);
        for (int step = 12; step >= 0; step--)
        {
            double t = step / 12.0;
            double candL = minSilkL + (silkTargetL - minSilkL) * t;
            double candC = (chromatic || hasAccentHighlight)
                ? Math.Min(silkChroma * (0.75 + 0.25 * t), OklchColor.MaxSrgbChroma(candL, silkHue) * 0.62)
                : 0.0;
            Color candidate = new OklchColor(candL, candC, silkHue).ToColor();
            Color peak = Mix(underSilk, candidate, silkPeakOpacity);
            if (IsLegible(peak, 4.85, 4.75))
            {
                silk = candidate;
                break;
            }
        }

        return (secondary, primary, shadow, silk);
    }

    internal Color AutomaticCardLyricColor => _activeColorField.LyricSung;

    private void ApplyCurrentLyricColor(bool focus, bool animate, TimeSpan duration)
    {
        var field = _activeColorField;
        var custom = CardLyricColor.Resolve(PanelPreferences.CardLyricColor, field, SystemParameters.HighContrast);
        var peak = custom is { } ink
            ? Mix(ink, field.IsLightSurface && !field.ProjectedLight ? Colors.Black : Colors.White, .44)
            : field.LyricPeak;
        var halo = custom is not null ? Alpha(peak, field.LyricHalo.A) : field.LyricHalo;
        KineticLyricStage?.ConfigurePalette(custom ?? field.LyricSung, peak, field.LyricUnsung, halo, focus, animate, duration);
    }

    private static Color Mix(Color first, Color second, double amount) => Color.FromRgb(
        (byte)Math.Round(first.R + (second.R - first.R) * amount),
        (byte)Math.Round(first.G + (second.G - first.G) * amount),
        (byte)Math.Round(first.B + (second.B - first.B) * amount));
}
