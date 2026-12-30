using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Classes.Services;

internal static partial class SettingsGlassPalette
{
    // Glass belongs to the window. Album art, samples and player menus keep
    // their own palettes, independently of the light falling on the controls.
    internal static ResourceDictionary CreateWindowGlass(bool dark, bool solidFallback, bool glassEnabled = true)
    {
        var resources = new ResourceDictionary();
        void Put(string name, Brush brush) => resources["AfSettings" + name + "Brush"] = brush;
        if (solidFallback)
        {
            Put("SceneBase", Brushes.Transparent);
            Put("GlassField", Brushes.Transparent);
            Put("GlassSidebar", Brushes.Transparent);
            return resources;
        }

        Color Ink(int night, int day, byte nightAlpha = 255, byte dayAlpha = 255)
        {
            var rgb = dark ? night : day;
            return Color.FromArgb(dark ? nightAlpha : dayAlpha,
                (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        Brush Face(int night, int day, byte nightAlpha = 255, byte dayAlpha = 255) =>
            Frozen(new SolidColorBrush(Ink(night, day, nightAlpha, dayAlpha)));

        // One silk field runs behind all three columns. The rail and cards
        // transmit a little of it, while player artwork keeps its own colours.
        Put("Canvas", Face(0x000000, 0xF4F6F8));
        const int nightBase = 0x1F2B40, dayBase = 0xC0D1E8;
        Put("SceneBase", Face(nightBase, dayBase));
        var field = new GeometryDrawing(Face(0x03060D, 0xFCFDFE, 153, 164), null,
            new RectangleGeometry(new Rect(0, 0, 1, 1)));
        Put("GlassField", Frozen(new DrawingBrush(field)));
        Put("GlassSidebar", Face(0x080D17, 0xF0F6FC, 78, 76));
        Put("SidebarBorder", Linear(180,
            new(Ink(0xDAE9FD, 0x425568, 8, 11), 0),
            new(Ink(0xDAE9FD, 0x425568, 35, 39), 0.19),
            new(Ink(0xDAE9FD, 0x425568, 22, 31), 0.76),
            new(Ink(0xDAE9FD, 0x425568, 4, 7), 1)));
        Put("GlassPane", Face(0x1D2431, 0xFFFFFF, 128, 167));
        // A single edge catches the light. Avoid a second stroke or a
        // highlight through the centre of large reading surfaces.
        Put("GlassEdge", Linear(151,
            new(Ink(0xE9F5FF, 0x5C748F, 54, 43), 0),
            new(Ink(0xC8D8EE, 0x465D78, 25, 32), 0.33),
            new(Ink(0xC8D8EE, 0x465D78, 21, 29), 0.66),
            new(Ink(0xD9E8FC, 0x4A617B, 35, 46), 1)));
        var sheet = Face(0x2A3341, 0xF5F8FC);
        if (glassEnabled) Put("Sheet", sheet);
        // Let the glass shader's directional edge show through the outer pixel.
        var sheetEdge = Face(0xDEEFFF, 0x527194, 28, 43);
        Put("SheetEdge", sheetEdge);
        // Menus and dialogs share the sheet, including their solid fallback.
        Put("PlayerMenuSurface", sheet);
        Put("DialogSurface", sheet);
        Put("TooltipSurface", sheet);
        Put("TooltipBorder", sheetEdge);
        Put("TooltipText", Face(0xFFFFFF, 0x15202B));
        Put("PopupSheen", Brushes.Transparent);
        Put("PopupRim", sheetEdge);
        Put("PopupText", Face(0xFFFFFF, 0x15202B));
        Put("PopupMutedText", Face(0xDDE8F8, 0x3D526C));
        Put("PopupHoverText", Face(0xFFFFFF, 0x111B26));
        Put("PopupSelected", Face(0x172944, 0xFFFFFF, 182, 239));
        Put("PopupSelectedHover", Face(0x213757, 0xF5F9FF, 198, 248));
        Put("PopupHover", Face(0xDCEBFF, 0x2B486B, 27, 22));
        Put("PopupPressed", Face(0x09192F, 0x2B476A, 94, 40));
        Put("PopupDivider", Face(0xFFFFFF, 0x182634, 26, 30));
        Put("PopupButtonHover", Face(0x4B535C, 0xE5ECEF));
        // The light silk ground doubles as ink on the night surface.
        // Darken the pearl blue for tracks that carry white checks and thumbs.
        var accent = Face(dayBase, 0x3F597D);
        resources["AfAccentBrush"] = accent;
        resources["AfAccentTintBrush"] = Face(dayBase, 0x3F597D, 32, 23);
        Put("PopupAccent", accent);
        Put("PopupAccentHover", Face(0xD6E4F5, 0x344D6E));
        Put("PopupAccentPressed", Face(0xA7C2E3, 0x2B3D59));
        Put("PopupOnAccent", Face(0x152135, 0xFFFFFF));
        Put("SearchSelectionMark", accent);
        Put("SearchEmphasisText", Face(0xEBEEF3, 0x354353));
        Put("UpdateDot", accent);
        Put("Focus", Face(0xCDDEF3, 0x435F83));
        Put("AccentIndicator", accent);
        Put("PreviewHoverStroke", accent);
        Put("Credential", Face(0xE4EAF1, 0x263240));
        Put("ScrollThumb", Face(0xDFEAF7, 0x314860, 68, 75));
        Put("ScrollThumbHover", Face(0xEFF7FF, 0x25384B, 145, 144));
        Put("SearchFill", Face(0x171E29, 0xFFFFFF, 139, 179));
        Put("CardSheen", Brushes.Transparent);
        Put("Divider", Face(0xD3DEEB, 0x354453, 31, 34));
        Put("Stroke", Face(0xD4DEEC, 0x263447, 33, 37));
        Put("StrokeHover", Face(0xD4DEEC, 0x263447, 70, 70));

        // A small pool of light under the active navigation item. Keep it out
        // of the cards, switches and fields so their edges are not doubled.
        var active = Layer(Face(0x324663, 0xFFFFFF, 163, 219),
            Wash(new Point(0.08, 0.15), 0.73, 1.52, new(Ink(dayBase, 0xBCD3EF, 34, 126), 0),
                new(Ink(dayBase, 0xBCD3EF, 0, 0), 1)));
        var rim = Linear(139,
            new(Ink(0xF3F8FF, 0xFFFFFF, 94, 244), 0),
            new(Ink(0xD7E5F7, 0x748FAC, 50, 75), 0.24),
            new(Ink(0xD7E5F7, 0x748FAC, 26, 49), 0.53),
            new(Ink(0xE8F1FD, 0x6B86A5, 61, 97), 1));
        Put("LensTint", active);
        Put("LensEdge", rim);
        Put("NavActiveFill", active);
        Put("NavActiveHoverFill", Face(0x3D536F, 0xF6FAFF, 198, 231));
        Put("NavActiveStroke", rim);
        Put("NavActiveIcon", accent);
        Put("StripFrost", Face(0x252F3D, 0xDBE4EF, 218, 233));
        Put("EditorLensTint", Face(0x0B1524, 0xFFFFFF, 209, 248));
        Put("EditorLensEdge", Face(0xD5E6FB, 0x5E7590, 35, 49));
        Put("GlassShadow", Face(0x000000, 0x233041, 40, 21));

        var hover = Face(0x303E52, 0xE3ECF7);
        Put("Hover", Face(0xC3DBFB, 0x365578, 25, 21));
        Put("Well", Face(0x141B26, 0xE7EDF5));
        Put("Selection", Face(0x2D405B, 0xE1EDFB));
        Put("SelectionHover", Face(0x394F6C, 0xD3E4F9));
        Put("SelectionStroke", Face(0x7794B8, 0x6484AA));
        Put("SelectionSheen", Brushes.Transparent);
        Put("ControlFill", Face(0x0A111E, 0xEEF4FB, 181, 193));
        Put("ButtonFill", Face(0x304159, 0xF8FBFF, 144, 205));
        Put("ButtonStroke", Linear(144,
            new(Ink(0xDFEDFC, 0x657C92, 60, 64), 0),
            new(Ink(0xC1D1E3, 0x526779, 19, 32), 0.54),
            new(Ink(0xDFEDFC, 0x526779, 39, 59), 1)));
        Put("ButtonHoverStroke", Linear(144,
            new(Ink(0xF4FBFF, 0x58748E, 100, 110), 0),
            new(Ink(0xDAEBFF, 0x495D71, 46, 67), 0.60),
            new(Ink(0xEFF7FF, 0x415E77, 82, 105), 1)));
        Put("ButtonHover", hover);
        Put("ControlHover", hover);
        Put("ControlPressed", Face(0x101B2B, 0xD1DEEF));
        // Fixed track colours keep white thumbs legible over the brightest
        // patch of live glass, including the full gradient on hover.
        Put("SwitchOffFill", Face(0x505966, 0x8993A0));
        Put("SwitchOutline", Face(0xE6F1FF, 0x364F6A, 43, 19));
        var switchFill = Face(0x7994B7, 0x405B7F);
        Put("SwitchFill", switchFill);
        Put("SwitchLit", Linear(158,
            new(Ink(0x7F96B6, 0x5679A3), 0),
            new(Ink(0x7793BA, 0x476992), 0.43),
            new(Ink(0x5D789F, 0x354E72), 1)));
        Put("SwitchKnobOn", Brushes.White);
        Put("SwitchKnobOff", Brushes.White);
        Put("SwitchOnStroke", switchFill);
        Put("SliderTrack", Face(0x3E4C60, 0xCAD6E5));
        Put("SliderFill", Face(0xB2C5DF, 0x496486));
        Put("SliderGrip", Face(0xF7FAFF, 0xFFFFFF));
        Put("SliderThumbStroke", Face(0x243653, 0x304865, 124, 152));
        Put("PrimaryText", Face(0xF1F4F8, 0x19212A));
        Put("MutedText", Face(0xBFCBDD, 0x394D65));
        Put("SubtleText", Face(0xB0BFD2, 0x3F526A));
        Put("DisabledText", Face(0x8A9AB0, 0x5A697D));
        Put("SelectedText", Face(0xFFFFFF, 0x111921));
        Put("CaptionHover", Face(0xD1E5FF, 0x324F73, 33, 23));
        Put("CaptionPressed", Face(0xD1E5FF, 0x324F73, 44, 40));

        if (!glassEnabled)
        {
            // No drawing brush or sample source: stop the scene, selection lenses,
            // spring and toolbar joins. Keep the same typography and blue controls.
            Put("SceneBase", Brushes.Transparent);
            Put("GlassField", Brushes.Transparent);
            Put("GlassShadow", Brushes.Transparent);
            Put("Canvas", Face(0x14171D, 0xF1F3F6));
            Put("GlassSidebar", Face(0x191D24, 0xE9EDF2));
            Put("SidebarBorder", Face(0x2D333E, 0xD6DBE2));
            var edge = Face(0x333A45, 0xD9DFE7);
            Put("GlassPane", Face(0x20252E, 0xFFFFFF));
            Put("GlassEdge", edge);
            Put("SheetEdge", edge);
            Put("ButtonFill", Face(0x303743, 0xF4F6FA));
            Put("ButtonStroke", edge);
            Put("ButtonHoverStroke", Face(0x596477, 0xA6B2C1));
            Put("ButtonSheen", Brushes.Transparent);
            Put("ButtonHoverSheen", Brushes.Transparent);
            Put("SearchFill", Face(0x222731, 0xFFFFFF));
            Put("ControlFill", Face(0x141820, 0xEDF1F6));
            Put("NavActiveFill", Face(0x303E52, 0xFFFFFF));
            Put("NavActiveHoverFill", Face(0x374860, 0xF8FBFF));
            Put("NavActiveStroke", Brushes.Transparent);
            Put("StripFrost", Face(0x282E38, 0xE5EAF0));
            Put("SwitchLit", Face(0x6A84AB, 0x4F6F97));
            Put("Popup", sheet);
            Put("MenuSurface", sheet);
        }
        return resources;
    }

    // Hosted settings sheets share the same controls. Their base palette still
    // supplies the real artwork, theme samples and high-contrast system colours.
    internal static ResourceDictionary CreateFlyoutGlass(bool dark, bool highContrast, bool glassEnabled = true)
    {
        if (highContrast) return new ResourceDictionary();
        var glass = CreateWindowGlass(dark, solidFallback: false, glassEnabled);
        glass.Remove("AfSettingsSceneBaseBrush");
        Brush Ink(string name) => (Brush)glass["AfSettings" + name + "Brush"];
        // The track also sits directly on the brighter floating sheet.
        glass["AfSettingsSliderTrackBrush"] = Frozen(new SolidColorBrush(dark
            ? Color.FromRgb(108, 113, 121) : Color.FromRgb(186, 197, 206)));
        glass["AfSettingsSliderFillBrush"] = Frozen(new SolidColorBrush(dark
            ? Color.FromRgb(209, 224, 244) : Color.FromRgb(55, 81, 113)));
        glass["AfSettingsSwitchThumbWidth"] = 23d;
        glass["AfSettingsPopupBrush"] = glass["AfSettingsMenuSurfaceBrush"] = Ink("PlayerMenuSurface");
        glass["AfPanelSheetRimBrush"] = Ink("GlassEdge");
        glass["AfPanelRecessedBrush"] = Ink("Well");
        glass["AfPanelHairlineBrush"] = Ink("Stroke");
        glass["AfPanelThemeCardRimBrush"] = Ink("NavActiveIcon");
        glass["AfPanelAccentRimBrush"] = Ink("SelectionStroke");
        glass["AfPanelSliderFillBrush"] = Ink("SliderFill");
        glass["AfPanelSelectedPillBrush"] = Ink("Selection");
        glass["AfPanelActivePillInkBrush"] = Ink("SelectedText");
        glass["AfPanelPrimaryButtonFillBrush"] = Ink("PopupAccent");
        glass["AfPanelPrimaryButtonHoverBrush"] = Ink("PopupAccentHover");
        glass["AfPanelPrimaryButtonPressedBrush"] = Ink("PopupAccentPressed");
        glass["AfPanelChipCheckInkBrush"] = Ink("PopupOnAccent");
        glass["AfPanelGhostHoverBrush"] = Ink("Hover");
        glass["AfSettingsPrimaryTextBrush"] = Ink("PopupText");
        glass["AfSettingsMutedTextBrush"] = Ink("PopupMutedText");
        glass["AfSettingsSubtleTextBrush"] = Ink("PopupMutedText");
        return glass;
    }
}
