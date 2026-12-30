using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using Wpf.Ui.Appearance;

namespace AFMediaBar.Classes.Services;

internal static partial class SettingsGlassPalette
{
    internal static bool ResolveAppDarkMode() =>
        ApplicationThemeCoordinator.ResolveApplicationTheme(SettingsManager.Current.Appearance.ApplicationThemeMode) ==
        ApplicationTheme.Dark;

    internal static bool ResolveCardPopupDarkMode(bool cardIsLightSurface) =>
        SettingsManager.Current.Appearance.ApplicationThemeMode switch
        {
            ApplicationThemeMode.Dark => true,
            ApplicationThemeMode.Light => false,
            _ => !cardIsLightSurface
        };

    private static Color ConfiguredAccent()
    {
        var appearance = SettingsManager.Current.Appearance;
        return AccentColorPolicy.ResolveRequested(
            (Application.Current?.TryFindResource("AfAccentBrush") as SolidColorBrush)?.Color ?? SystemColors.HighlightColor,
            appearance.AccentColorMode, appearance.AccentColor);
    }

    internal static Color ResolveAccent(ImageSource? artwork)
    {
        var preferences = SettingsManager.Current.FullPanelPresentation;
        if (preferences.VisualTheme == PlayerVisualTheme.SolidColor)
            return SolidCardThemePalette.ResolveEffectiveSolidColor(
                artwork,
                preferences,
                preferences.UseFocusPalette && !SystemParameters.HighContrast);

        var material = preferences.GetMaterial();
        if (preferences.VisualTheme != PlayerVisualTheme.Default && !material.FollowArtwork)
            return GradFlowMaterialSettings.ParseColor(material.Color1);

        if (BitmapHelper.UseAlbumArtAsAccentColor && artwork != null)
            return PanelArtworkPalettePolicy.Resolve(artwork).Accent;

        if (!BitmapHelper.UseAlbumArtAsAccentColor) return ConfiguredAccent();
        return Color.FromRgb(184, 190, 198);
    }

    internal static void Apply(ResourceDictionary palette, bool dark, Color accent, bool highContrast)
    {
        Color Neutral(string darkHex, string lightHex) => (Color)ColorConverter.ConvertFromString(dark ? darkHex : lightHex);
        Brush Tone(string darkHex, string lightHex) => Frozen(new SolidColorBrush(Neutral(darkHex, lightHex)));
        Brush Glass(double angle, string darkTop, string darkBottom, string lightTop, string lightBottom) =>
            Linear(angle, new(Neutral(darkTop, lightTop), 0), new(Neutral(darkBottom, lightBottom), 1));
        void Put(string name, Brush brush, Brush accessible) =>
            palette["AfSettings" + name + "Brush"] = highContrast ? accessible : brush;

        var pane = Layer(
            Glass(154, "#5C0D1018", "#78080A10", "#C4FFFFFF", "#94F1F3F6"),
            Wash(new Point(0.10, -0.18), 0.88, 1.18,
                new(Neutral("#10FFFFFF", "#2AFFFFFF"), 0), new(Neutral("#00FFFFFF", "#00FFFFFF"), 0.62)));
        var paneHover = Layer(
            Glass(154, "#68111622", "#840C0F17", "#D8FFFFFF", "#A8ECEEF2"),
            Wash(new Point(0.10, -0.18), 0.88, 1.18,
                new(Neutral("#16FFFFFF", "#34FFFFFF"), 0), new(Neutral("#00FFFFFF", "#00FFFFFF"), 0.64)));
        var paneBevel = Linear(134,
            new(Neutral("#46FFFFFF", "#ECFFFFFF"), 0),
            new(Neutral("#1CCED4E0", "#6884868A"), 0.26),
            new(Neutral("#0C9098A8", "#22484B51"), 0.54),
            new(Neutral("#1ACED4E0", "#3C60646B"), 0.80),
            new(Neutral("#34F4F7FC", "#D4FFFFFF"), 1));
        var selected = Layer(
            Linear(148,
                new(Neutral("#48161C28", "#D6FFFFFF"), 0),
                new(Neutral("#300E131D", "#A8E2E5EC"), 0.56),
                new(Neutral("#3E141924", "#C8EEF0F4"), 1)),
            Wash(new Point(0.12, 0.48), 0.86, 1.45,
                new(Neutral("#1EFFFFFF", "#3CFFFFFF"), 0),
                new(Neutral("#08EEF2FA", "#12FFFFFF"), 0.48), new(Neutral("#00EEF2FA", "#00FFFFFF"), 0.76)));
        var selectedHover = Layer(
            Linear(148,
                new(Neutral("#541C2332", "#E6FFFFFF"), 0),
                new(Neutral("#3A131824", "#B8DCE0E8"), 0.56),
                new(Neutral("#4819202D", "#D4ECEFF4"), 1)),
            Wash(new Point(0.13, 0.48), 0.88, 1.45,
                new(Neutral("#26FFFFFF", "#44FFFFFF"), 0),
                new(Neutral("#0AF2F6FE", "#14FFFFFF"), 0.50), new(Neutral("#00F2F6FE", "#00FFFFFF"), 0.78)));
        var activeBevel = Linear(132,
            new(Neutral("#7CFFFFFF", "#F8FFFFFF"), 0),
            new(Neutral("#2ED6DCE8", "#7C777B82"), 0.24),
            new(Neutral("#149AA2B2", "#2C525760"), 0.50),
            new(Neutral("#2EDAE0EC", "#54727780"), 0.76),
            new(Neutral("#5CFAFCFF", "#ECFFFFFF"), 1));
        var controlBevel = Linear(132,
            new(Neutral("#50FFFFFF", "#ECFFFFFF"), 0),
            new(Neutral("#1ED2D8E4", "#5E747880"), 0.26),
            new(Neutral("#0E949CAC", "#26484B51"), 0.52),
            new(Neutral("#1ED2D8E4", "#4A666A72"), 0.78),
            new(Neutral("#38F6F9FF", "#C8FFFFFF"), 1));
        var restingControlBevel = controlBevel.Clone();
        restingControlBevel.Opacity = 0.84;
        restingControlBevel.Freeze();
        var control = Linear(154,
            new(Neutral("#18FFFFFF", "#B2FFFFFF"), 0),
            new(Neutral("#3A0C1018", "#78E4E7EC"), 0.56),
            new(Neutral("#10FFFFFF", "#98F8F9FB"), 1));
        var controlHover = Linear(154,
            new(Neutral("#24FFFFFF", "#CEFFFFFF"), 0),
            new(Neutral("#44121722", "#94DCE0E6"), 0.56),
            new(Neutral("#18FFFFFF", "#B4F7F8FA"), 1));
        var controlPressed = Tone("#52000000", "#263B4048");
        var subtleLine = Tone("#24E1EAF8", "#2B4B4F56");
        var field = Glass(166, "#660A0D14", "#7C06080E", "#58DADDE2", "#88CFD3DA");
        var switchKnob = Glass(180, "#FFFFFFFF", "#FFD8E0EC", "#FFFFFFFF", "#FFECEFF4");
        var capsuleAccent = PanelArtworkPalettePolicy.ResolveAmbient(accent, dark).Primary;
        Color AlbumTint(byte alpha) => Color.FromArgb(alpha, capsuleAccent.R, capsuleAccent.G, capsuleAccent.B);
        var previewStage = Layer(
            Glass(155, "#B8141C27", "#BC08101A", "#B2DCE3EC", "#B4C2CDD8"),
            Wash(new Point(0.44, 0.74), 0.58, 0.92,
                new(AlbumTint(dark ? (byte)71 : (byte)49), 0), new(AlbumTint(0), 1)));
        var capsule = Layer(
            Glass(150, "#FF39444F", "#FF141922", "#FFF4F6F7", "#FFCDD4DB"),
            Wash(new Point(0.05, 0.16), 0.86, 1.65,
                new(AlbumTint(dark ? (byte)161 : (byte)99), 0), new(AlbumTint(0), 1)));

        Put("Canvas", Glass(180, "#FF13161E", "#FF0A0C10", "#FFF4F5F7", "#FFEAECEF"), SystemColors.WindowBrush);
        Put("Atmosphere", Brushes.Transparent, Brushes.Transparent);
        Put("Reflection", Brushes.Transparent, Brushes.Transparent);
        Put("Sidebar", Glass(180, "#47070A11", "#6105080E", "#B6F9F9FA", "#7FDFE1E4"), SystemColors.WindowBrush);
        Put("SidebarBorder", Brushes.Transparent, SystemColors.WindowTextBrush);
        Put("CardFill", pane, SystemColors.WindowBrush);
        Put("CardHoverFill", paneHover, SystemColors.ControlBrush);
        Put("CardSheen", Tone("#12FFFFFF", "#1FFFFFFF"), Brushes.Transparent);
        Put("Preview", previewStage, SystemColors.ControlBrush);
        Put("Capsule", capsule, SystemColors.HighlightBrush);
        Put("Stroke", paneBevel, SystemColors.WindowTextBrush);
        Put("StrokeHover", controlBevel, SystemColors.HighlightBrush);
        Put("Divider", subtleLine, SystemColors.GrayTextBrush);
        Put("Validation", Tone("#FFADB7", "#922037"), SystemColors.WindowTextBrush);
        Put("Credential", Tone("#DCF0F4FA", "#484D56"), SystemColors.ControlTextBrush);
        palette["AfPopupShadowVisibility"] = highContrast ? Visibility.Collapsed : Visibility.Visible;
        Put("PrimaryText", Tone("#F3F6FC", "#181A1F"), SystemColors.WindowTextBrush);
        Put("MutedText", Tone("#C4CEDF", "#464B55"), SystemColors.WindowTextBrush);
        Put("SubtleText", Tone("#9DA8BA", "#5B616C"), SystemColors.WindowTextBrush);
        Put("DisabledText", Tone("#9DA8BA", "#5B616C"), SystemColors.GrayTextBrush);
        Put("Selection", selected, SystemColors.HighlightBrush);
        Put("SelectionHover", selectedHover, SystemColors.HighlightBrush);
        Put("SelectionStroke", activeBevel, SystemColors.HighlightBrush);
        Put("SelectionSheen", Tone("#24FFFFFF", "#20FFFFFF"), Brushes.Transparent);
        Put("SelectionHoverSheen", Tone("#24FFFFFF", "#24FFFFFF"), Brushes.Transparent);
        Put("NavActiveFill", selected, SystemColors.HighlightBrush);
        Put("NavActiveHoverFill", selectedHover, SystemColors.HighlightBrush);
        Put("NavActiveStroke", paneBevel, SystemColors.HighlightBrush);
        Put("SearchFill", field, SystemColors.ControlBrush);
        Put("SelectedText", Tone("#FFFFFF", "#15181D"), SystemColors.HighlightTextBrush);
        Put("AccentIndicator", Tone("#DCF0F4FA", "#484D56"), SystemColors.HighlightTextBrush);
        Put("Focus", Tone("#D6ECF0F8", "#4D5663"), SystemColors.HighlightBrush);
        Put("Well", field, SystemColors.ControlBrush);
        Put("Hover", Tone("#18FFFFFF", "#12484B51"), SystemColors.ControlBrush);
        Put("ControlFill", control, SystemColors.ControlBrush);
        Put("ControlHover", controlHover, SystemColors.ControlLightBrush);
        Put("ControlPressed", controlPressed, SystemColors.WindowBrush);
        Put("PopupPressed", controlPressed, SystemColors.HighlightBrush);
        Put("PopupButtonHover", controlHover, SystemColors.HighlightBrush);
        Put("CaptionHover", Glass(158, "#514F6D7B", "#41546572", "#5CAABAC1", "#367B929D"), SystemColors.HighlightBrush);
        Put("CaptionPressed", Glass(158, "#A842606D", "#96485F6A", "#AF8FABB6", "#9E7C959F"), SystemColors.HighlightBrush);
        Put("ButtonFill", control, SystemColors.ControlBrush);
        Put("ButtonHover", controlHover, SystemColors.ControlLightBrush);
        Put("ButtonStroke", restingControlBevel, SystemColors.ControlTextBrush);
        Put("ButtonHoverStroke", controlBevel, SystemColors.HighlightBrush);
        Put("ButtonSheen", Tone("#14FFFFFF", "#1FFFFFFF"), Brushes.Transparent);
        Put("ButtonHoverSheen", Tone("#21FFFFFF", "#24FFFFFF"), Brushes.Transparent);
        Put("SwitchOffFill", Layer(Tone("#7A06080D", "#52B4B9C2"),
            Linear(155, new(Neutral("#1AFFFFFF", "#34FFFFFF"), 0), new(Neutral("#00FFFFFF", "#00FFFFFF"), 0.70))), SystemColors.ControlBrush);
        Put("SwitchFill", Layer(Tone("#7AAFBCD0", "#B86D7685"),
            Linear(155, new(Neutral("#1FFFFFFF", "#38FFFFFF"), 0), new(Neutral("#00FFFFFF", "#00FFFFFF"), 0.70))), SystemColors.HighlightBrush);
        Put("SwitchOnStroke", Tone("#85FFFFFF", "#777E89"), SystemColors.HighlightBrush);
        Put("SwitchLit", Brushes.Transparent, Brushes.Transparent);
        Put("SwitchKnobOn", switchKnob, SystemColors.HighlightTextBrush);
        Put("SwitchKnobOff", switchKnob, SystemColors.WindowTextBrush);
        Put("SwitchOutline", Tone("#3CFFFFFF", "#5C5D6672"), SystemColors.WindowTextBrush);
        Put("SliderTrack", Tone("#5C6474", "#8B9099"), SystemColors.GrayTextBrush);
        Put("SliderFill", Tone("#EDF1F7", "#5C626C"), SystemColors.HighlightBrush);
        Put("SliderThumbFill", Tone("#FFFFFF", "#FFFFFF"), SystemColors.HighlightTextBrush);
        Put("SliderThumbStroke", Tone("#BF080A10", "#7C838D"), SystemColors.WindowTextBrush);
        Put("BadgeNeutralBg", Tone("#14FFFFFF", "#98F4F5F7"), SystemColors.ControlBrush);
        palette["AfSettingsScrollThumbColor"] = highContrast ? SystemColors.WindowTextColor : Neutral("#2AFFFFFF", "#3B464646");
        palette["AfSettingsTrackHoverColor"] = highContrast ? SystemColors.HighlightColor : Neutral("#52FFFFFF", "#72464646");
        Put("ScrollThumb", Tone("#2AFFFFFF", "#3B464646"), SystemColors.WindowTextBrush);
        Put("ScrollThumbHover", Tone("#52FFFFFF", "#72464646"), SystemColors.HighlightBrush);
        palette["AfSettingsSceneBaseBrush"] = Brushes.Transparent;
        palette["AfSettingsSliderGripBrush"] = Brushes.Transparent;
    }

    internal static void ApplyWorkspace(ResourceDictionary palette, Color surface, Color accent, bool highContrast) =>
        ApplyWorkspace(palette, surface, accent, ResolveAppDarkMode(), highContrast);

    internal static void ApplyWorkspace(ResourceDictionary palette, Color surface, Color accent, bool dark, bool highContrast)
    {
        // 设置控件只取感知明度。原始封面、材质预览和播放器菜单保留各自的颜色。
        // Keep lightness in settings. Artwork, material previews and player menus own their colors.
        static Color Grayscale(Color color) => (OklchColor.FromColor(color) with { C = 0 }).ToColor();

        surface = Grayscale(surface);
        accent = Grayscale(accent);
        Apply(palette, dark, accent, highContrast);
        ApplyPopup(palette, surface, accent, dark, highContrast);
        ApplyPopupControls(palette, surface, accent, dark, highContrast);

        palette["AfSettingsGlassShadowBrush"] = highContrast ? Brushes.Transparent : palette["AfSettingsSelectionBrush"];

        // 高对比主题下悬停和选中共用高亮底色。副标题、键盘标记和当前页图标使用配套前景。
        // Hover and selection share the system highlight. Use its paired foreground on both.
        palette["AfSettingsSearchEmphasisTextBrush"] = highContrast ? SystemColors.HighlightTextBrush : palette["AfSettingsPopupMutedTextBrush"];
        palette["AfSettingsSearchSelectionMarkBrush"] = palette["AfSettingsSearchEmphasisTextBrush"];
        palette["AfSettingsNavActiveIconBrush"] = highContrast ? SystemColors.HighlightTextBrush : palette["AfSettingsPopupAccentBrush"];
        palette["AfSettingsUpdateDotBrush"] = highContrast ? SystemColors.HighlightBrush : palette["AfSettingsPopupAccentBrush"];
        palette["AfSettingsCheckedFocusBrush"] = highContrast ? SystemColors.HighlightTextBrush : Brushes.Transparent;
        palette["AfSettingsCapsuleTextBrush"] = highContrast ? SystemColors.HighlightTextBrush : palette["AfSettingsPrimaryTextBrush"];
        palette["AfSettingsCapsuleHintBrush"] = highContrast ? SystemColors.HighlightTextBrush : palette["AfSettingsSubtleTextBrush"];

        // 预览的明暗独立于系统主题。悬停时只描边，保留示意本身的前景和底色。
        // A high-contrast preview may simulate either backdrop. Outline the part without covering its sample.
        palette["AfSettingsPreviewHoverFillBrush"] = highContrast ? Brushes.Transparent : palette["AfSettingsHoverBrush"];
        palette["AfSettingsPreviewHoverStrokeBrush"] = highContrast ? SystemColors.WindowTextBrush : palette["AfSettingsAccentIndicatorBrush"];
        palette["AfSettingsPreviewHoverInsetBrush"] = highContrast ? SystemColors.WindowBrush : Brushes.Transparent;

        if (highContrast)
        {
            palette["AfSettingsGlassPaneBrush"] = SystemColors.WindowBrush;
            palette["AfSettingsSheetEdgeBrush"] = palette["AfSettingsGlassEdgeBrush"] = SystemColors.WindowTextBrush;
            palette["AfSettingsWorkspaceSurfaceBrush"] = SystemColors.WindowBrush;
            palette["AfSettingsCalloutFillBrush"] = SystemColors.ControlBrush;
            return;
        }

        var dye = OklchColor.FromColor(surface);
        var tint = CurateWorkspaceTint(dye, dark);
        palette["AfSettingsWorkspaceSurfaceBrush"] = Brushes.Transparent;

        if (dark)
        {
            double neutralC = tint.C * 0.48;
            palette["AfSettingsCanvasBrush"] = SolidOklch(0.175, tint.C, tint.H);
            palette["AfSettingsCardFillBrush"] = SolidOklch(0.222, tint.C * 0.92, tint.H);
            palette["AfSettingsCardHoverFillBrush"] = SolidOklch(0.244, tint.C * 0.95, tint.H);
            // Dry architectural matte hairline — zero greasy top specular glare or pinched corner sheen.
            palette["AfSettingsStrokeBrush"] = SolidOklch(0.95, neutralC * 0.20, tint.H, 16);
            palette["AfSettingsStrokeHoverBrush"] = SolidOklch(0.96, neutralC * 0.20, tint.H, 30);
            palette["AfSettingsCardSheenBrush"] = Brushes.Transparent;
            palette["AfSettingsCalloutFillBrush"] = SolidOklch(0.194, tint.C * 0.85, tint.H);
            palette["AfSettingsPreviewBrush"] = SolidOklch(0.150, tint.C * 0.85, tint.H);
            palette["AfSettingsCapsuleBrush"] = CreateDarkCapsulePreviewSurface(dye);
        }
        else
        {
            double neutralC = tint.C * 0.50;
            palette["AfSettingsCanvasBrush"] = SolidOklch(0.958, tint.C, tint.H);
            palette["AfSettingsCardFillBrush"] = SolidOklch(0.994, tint.C * 0.30, tint.H);
            palette["AfSettingsCardHoverFillBrush"] = SolidOklch(0.999, tint.C * 0.18, tint.H);
            palette["AfSettingsStrokeBrush"] = SolidOklch(0.20, neutralC * 0.45, tint.H, 19);
            palette["AfSettingsStrokeHoverBrush"] = SolidOklch(0.20, neutralC * 0.55, tint.H, 34);
            palette["AfSettingsCardSheenBrush"] = Brushes.Transparent;
            palette["AfSettingsCalloutFillBrush"] = SolidOklch(0.956, tint.C * 0.72, tint.H);
            palette["AfSettingsPreviewBrush"] = SolidOklch(0.918, tint.C * 0.85, tint.H);
            palette["AfSettingsCapsuleBrush"] = CreateLightCapsulePreviewSurface(dye);
        }
        // Neutral fallback for group controls hosted outside the main settings window.
        palette["AfSettingsGlassPaneBrush"] = palette["AfSettingsCardFillBrush"];
        palette["AfSettingsSheetEdgeBrush"] = palette["AfSettingsGlassEdgeBrush"] = palette["AfSettingsStrokeBrush"];
    }

    private static LinearGradientBrush Linear(double angle, params GradientStop[] stops)
    {
        // CSS angles start at twelve o'clock on the normalized rectangle.
        var radians = angle * Math.PI / 180;
        var x = Math.Sin(radians);
        var y = -Math.Cos(radians);
        var halfLength = (Math.Abs(x) + Math.Abs(y)) / 2;
        return Frozen(new LinearGradientBrush
        {
            StartPoint = new Point(0.5 - x * halfLength, 0.5 - y * halfLength),
            EndPoint = new Point(0.5 + x * halfLength, 0.5 + y * halfLength),
            GradientStops = new GradientStopCollection(stops)
        });
    }

    private static RadialGradientBrush Wash(Point center, double radiusX, double radiusY, params GradientStop[] stops) =>
        Frozen(new RadialGradientBrush
        {
            Center = center,
            GradientOrigin = center,
            RadiusX = radiusX,
            RadiusY = radiusY,
            GradientStops = new GradientStopCollection(stops)
        });

    private static DrawingBrush Layer(Brush fill, Brush highlight)
    {
        var bounds = new RectangleGeometry(new Rect(0, 0, 1, 1));
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(fill, null, bounds));
        drawing.Children.Add(new GeometryDrawing(highlight, null, bounds));
        return Frozen(new DrawingBrush(drawing));
    }

    private static T Frozen<T>(T resource) where T : Freezable
    {
        resource.Freeze();
        return resource;
    }
}
