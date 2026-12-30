using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class SettingsGlassPaletteTests
{
    private static readonly (string Name, Color Cover)[] TenHues =
    [
        ("Crimson", Color.FromRgb(0xB8, 0x26, 0x38)),
        ("Orange", Color.FromRgb(0xC6, 0x58, 0x1D)),
        ("Gold", Color.FromRgb(0xB5, 0x89, 0x1D)),
        ("Emerald", Color.FromRgb(0x28, 0x7E, 0x4E)),
        ("Cyan", Color.FromRgb(0x1B, 0x87, 0x8C)),
        ("Blue", Color.FromRgb(0x2B, 0x5B, 0xB5)),
        ("Purple", Color.FromRgb(0x6D, 0x3C, 0xA8)),
        ("Pink", Color.FromRgb(0xB5, 0x4B, 0x7A)),
        ("Graphite", Color.FromRgb(0x52, 0x54, 0x58)),
        ("Silver", Color.FromRgb(0xD6, 0xD8, 0xDC))
    ];

    private static readonly string[] RequiredSurfaceAndControlKeys =
    [
        "AfSettingsCanvasBrush",
        "AfSettingsWorkspaceSurfaceBrush",
        "AfSettingsMenuSurfaceBrush",
        "AfSettingsPlayerMenuSurfaceBrush",
        "AfSettingsCompactSurfaceBrush",
        "AfSettingsDialogSurfaceBrush",
        "AfSettingsCalloutFillBrush",
        "AfSettingsCardFillBrush",
        "AfSettingsCardHoverFillBrush",
        "AfSettingsCardSheenBrush",
        "AfSettingsPreviewBrush",
        "AfSettingsCapsuleBrush",
        "AfSettingsPopupRimBrush",
        "AfSettingsPopupOuterFrameBrush",
        "AfSettingsPopupSheenBrush",
        "AfSettingsPopupTextBrush",
        "AfSettingsPopupMutedTextBrush",
        "AfSettingsPopupAccentBrush",
        "AfSettingsPopupAccentHoverBrush",
        "AfSettingsPopupAccentPressedBrush",
        "AfSettingsPopupOnAccentBrush",
        "AfSettingsPopupHoverBrush",
        "AfSettingsPopupHoverTextBrush",
        "AfSettingsPopupSelectedBrush",
        "AfSettingsPopupSelectedHoverBrush",
        "AfSettingsPopupDividerBrush",
        "AfSettingsPopupControlFillBrush",
        "AfSettingsPopupControlHoverBrush",
        "AfSettingsButtonFillBrush",
        "AfSettingsButtonHoverBrush",
        "AfSettingsButtonStrokeBrush",
        "AfSettingsButtonHoverStrokeBrush",
        "AfSettingsSelectionBrush",
        "AfSettingsSelectionHoverBrush",
        "AfSettingsSelectionStrokeBrush",
        "AfSettingsSelectionSheenBrush",
        "AfSettingsNavActiveFillBrush",
        "AfSettingsNavActiveHoverFillBrush",
        "AfSettingsNavActiveStrokeBrush",
        "AfSettingsSearchFillBrush",
        "AfSettingsWellBrush",
        "AfSettingsSliderTrackBrush",
        "AfSettingsSliderFillBrush",
        "AfSettingsSliderThumbFillBrush",
        "AfSettingsSliderThumbStrokeBrush",
        "AfSettingsScrollThumbBrush",
        "AfSettingsScrollThumbHoverBrush",
        "AfSettingsTooltipSurfaceBrush",
        "AfSettingsTooltipBorderBrush",
        "AfSettingsTooltipTextBrush",
        "AppMenuBackgroundBrush",
        "ContextMenuBackground"
    ];

    [TestMethod]
    public void AllTenHues_BothPolarities_PopulateEveryTokenAndMaintainReadableContrast()
    {
        var originalAppearance = SettingsManager.Current.Appearance;
        var originalPresentation = SettingsManager.Current.FullPanelPresentation;
        try
        {
            SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default);
            foreach (var dark in new[] { false, true })
            {
                SettingsManager.SetAppearanceSettings(originalAppearance with
                {
                    ApplicationThemeMode = dark ? ApplicationThemeMode.Dark : ApplicationThemeMode.Light
                });

                foreach (var (name, cover) in TenHues)
                {
                    var art = SolidArtwork(cover);
                    var theme = SettingsGlassPalette.ResolveSurfaceTheme(art, followCardPolarity: false);
                    Assert.AreEqual(dark, theme.IsDark, $"{name} dark={dark}");

                    var resources = new ResourceDictionary();
                    SettingsGlassPalette.ApplyWorkspace(resources, theme.Surface, theme.Accent, dark, highContrast: false);

                    foreach (var key in RequiredSurfaceAndControlKeys)
                        Assert.IsInstanceOfType<Brush>(resources[key], $"Missing brush '{key}' for {name} (dark={dark})");

                    Assert.AreSame(Brushes.Transparent, resources["AfSettingsSceneBaseBrush"],
                        "The application palette must not apply a window-specific background.");
                    Assert.IsInstanceOfType<SolidColorBrush>(resources["AfSettingsCanvasBrush"]);
                    Assert.IsInstanceOfType<SolidColorBrush>(resources["AfSettingsCardFillBrush"]);
                    Assert.IsInstanceOfType<SolidColorBrush>(resources["AfSettingsMenuSurfaceBrush"]);
                    Assert.IsInstanceOfType<SolidColorBrush>(resources["AfSettingsPlayerMenuSurfaceBrush"]);
                    Assert.IsInstanceOfType<SolidColorBrush>(resources["AfSettingsDialogSurfaceBrush"]);
                    Assert.AreSame(Brushes.Transparent, resources["AfSettingsPopupSheenBrush"]);
                    Assert.AreSame(Brushes.Transparent, resources["AfSettingsSelectionSheenBrush"]);
                    Assert.AreSame(Brushes.Transparent, resources["AfSettingsCardSheenBrush"]);
                    Assert.IsInstanceOfType<SolidColorBrush>(resources["AfSettingsTooltipSurfaceBrush"]);
                    Assert.IsInstanceOfType<SolidColorBrush>(resources["AfSettingsPopupSelectedBrush"]);
                    Assert.IsInstanceOfType<SolidColorBrush>(resources["AfSettingsPopupSelectedHoverBrush"]);
                    var canvasOk = OklchColor.FromColor(((SolidColorBrush)resources["AfSettingsCanvasBrush"]).Color);
                    var cardOk = OklchColor.FromColor(((SolidColorBrush)resources["AfSettingsCardFillBrush"]).Color);
                    var menuColor = ((SolidColorBrush)resources["AfSettingsMenuSurfaceBrush"]).Color;
                    var tooltipOk = OklchColor.FromColor(((SolidColorBrush)resources["AfSettingsTooltipSurfaceBrush"]).Color);
                    var selectedOk = OklchColor.FromColor(((SolidColorBrush)resources["AfSettingsPopupSelectedBrush"]).Color);
                    var menuOk = OklchColor.FromColor(menuColor);
                    Assert.AreEqual(255, menuColor.A, $"Popup/menu surface must be opaque solid for {name} (dark={dark})");
                    Assert.IsTrue(canvasOk.C <= 0.014, $"Settings canvas tint too heavy for {name} (dark={dark}): C={canvasOk.C:F4}");
                    Assert.IsTrue(cardOk.L > canvasOk.L + 0.025, $"Settings card lacks elevation over canvas for {name} (dark={dark})");
                    Assert.IsTrue(tooltipOk.C <= 0.008, $"Tooltip surface should stay clean dry matte for {name} (dark={dark}): C={tooltipOk.C:F4}");
                    Assert.IsTrue(selectedOk.C <= 0.010, $"Popup selected pill should remain refined neutral gray for {name} (dark={dark}): C={selectedOk.C:F4}");
                    Assert.IsTrue(Math.Abs(selectedOk.L - menuOk.L) >= 0.055, $"Popup selected pill needs clear lightness separation from menu surface for {name} (dark={dark})");
                    var focusOk = OklchColor.FromColor(((SolidColorBrush)resources["AfSettingsFocusBrush"]).Color);
                    Assert.IsTrue(focusOk.C <= 0.015, $"Focus brush chroma too loud for {name} (dark={dark}): C={focusOk.C:F4}");

                    var text = ((SolidColorBrush)resources["AfSettingsPopupTextBrush"]).Color;
                    var muted = ((SolidColorBrush)resources["AfSettingsPopupMutedTextBrush"]).Color;
                    var accent = ((SolidColorBrush)resources["AfSettingsPopupAccentBrush"]).Color;
                    var onAccent = ((SolidColorBrush)resources["AfSettingsPopupOnAccentBrush"]).Color;

                    double primaryContrast = PanelArtworkPalettePolicy.ContrastRatio(text, theme.Surface);
                    double mutedContrast = PanelArtworkPalettePolicy.ContrastRatio(muted, theme.Surface);
                    double ctaContrast = PanelArtworkPalettePolicy.ContrastRatio(onAccent, accent);

                    Assert.IsTrue(primaryContrast >= 7.5,
                        $"{name} dark={dark} primary text contrast {primaryContrast:F2} < 7.5");
                    Assert.IsTrue(mutedContrast >= 4.5,
                        $"{name} dark={dark} muted text contrast {mutedContrast:F2} < 4.5");
                    Assert.IsTrue(ctaContrast >= 5.0,
                        $"{name} dark={dark} primary button contrast {ctaContrast:F2} < 5.0");
                }
            }
        }
        finally
        {
            SettingsManager.SetAppearanceSettings(originalAppearance);
            SettingsManager.SetFullPanelPresentationSettings(originalPresentation);
        }
    }

    [TestMethod]
    public void NeutralCovers_StayChromaFreeInBothPolarities()
    {
        var originalAppearance = SettingsManager.Current.Appearance;
        var originalPresentation = SettingsManager.Current.FullPanelPresentation;
        try
        {
            SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default);
            foreach (var dark in new[] { false, true })
            {
                SettingsManager.SetAppearanceSettings(originalAppearance with
                {
                    ApplicationThemeMode = dark ? ApplicationThemeMode.Dark : ApplicationThemeMode.Light
                });
                foreach (var gray in new[] { Color.FromRgb(0x4A, 0x4A, 0x4A), Color.FromRgb(0xDC, 0xDC, 0xDC) })
                {
                    var theme = SettingsGlassPalette.ResolveSurfaceTheme(SolidArtwork(gray), followCardPolarity: false);
                    var surfaceOk = OklchColor.FromColor(theme.Surface);
                    var accentOk = OklchColor.FromColor(theme.Accent);
                    Assert.IsTrue(surfaceOk.C <= 0.005, $"Gray surface drifted to C={surfaceOk.C:F4} (dark={dark})");
                    Assert.IsTrue(accentOk.C <= 0.005, $"Gray accent drifted to C={accentOk.C:F4} (dark={dark})");
                }
            }
        }
        finally
        {
            SettingsManager.SetAppearanceSettings(originalAppearance);
            SettingsManager.SetFullPanelPresentationSettings(originalPresentation);
        }
    }

    [TestMethod]
    public void CardPolarityMode_FollowsCardInAutomaticAndHonorsExplicitTheme()
    {
        var originalAppearance = SettingsManager.Current.Appearance;
        var originalPresentation = SettingsManager.Current.FullPanelPresentation;
        try
        {
            SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default);
            var darkCover = SolidArtwork(Color.FromRgb(0xB8, 0x26, 0x38));
            var brightPaperCover = SolidArtwork(Color.FromRgb(0xF4, 0xF2, 0xEE));

            SettingsManager.SetAppearanceSettings(originalAppearance with { ApplicationThemeMode = ApplicationThemeMode.Automatic });
            Assert.IsTrue(SettingsGlassPalette.ResolveSurfaceTheme(darkCover, followCardPolarity: true).IsDark);
            Assert.IsFalse(SettingsGlassPalette.ResolveSurfaceTheme(brightPaperCover, followCardPolarity: true).IsDark);

            SettingsManager.SetAppearanceSettings(originalAppearance with { ApplicationThemeMode = ApplicationThemeMode.Light });
            Assert.IsFalse(SettingsGlassPalette.ResolveSurfaceTheme(darkCover, followCardPolarity: true).IsDark);

            SettingsManager.SetAppearanceSettings(originalAppearance with { ApplicationThemeMode = ApplicationThemeMode.Dark });
            Assert.IsTrue(SettingsGlassPalette.ResolveSurfaceTheme(brightPaperCover, followCardPolarity: true).IsDark);
        }
        finally
        {
            SettingsManager.SetAppearanceSettings(originalAppearance);
            SettingsManager.SetFullPanelPresentationSettings(originalPresentation);
        }
    }

    [TestMethod]
    public void FocusPalette_SoftensSurfaceChromaInBothPolarities()
    {
        var originalAppearance = SettingsManager.Current.Appearance;
        var originalPresentation = SettingsManager.Current.FullPanelPresentation;
        try
        {
            var art = SolidArtwork(Color.FromRgb(0xB8, 0x26, 0x38));
            foreach (var dark in new[] { false, true })
            {
                SettingsManager.SetAppearanceSettings(originalAppearance with
                {
                    ApplicationThemeMode = dark ? ApplicationThemeMode.Dark : ApplicationThemeMode.Light
                });
                SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default with { UseFocusPalette = false });
                var vivid = OklchColor.FromColor(SettingsGlassPalette.ResolveSurfaceTheme(art, followCardPolarity: false).Surface);

                SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default with { UseFocusPalette = true });
                var focused = OklchColor.FromColor(SettingsGlassPalette.ResolveSurfaceTheme(art, followCardPolarity: false).Surface);

                Assert.IsTrue(focused.C < vivid.C * 0.72,
                    $"Focus palette did not soften chroma enough (dark={dark}): vivid={vivid.C:F4}, focus={focused.C:F4}");
            }
        }
        finally
        {
            SettingsManager.SetAppearanceSettings(originalAppearance);
            SettingsManager.SetFullPanelPresentationSettings(originalPresentation);
        }
    }

    [TestMethod]
    public void WarmDarkCovers_RestrainMuddyChromaAndStayAiry()
    {
        var originalAppearance = SettingsManager.Current.Appearance;
        var originalPresentation = SettingsManager.Current.FullPanelPresentation;
        try
        {
            SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default);
            SettingsManager.SetAppearanceSettings(originalAppearance with { ApplicationThemeMode = ApplicationThemeMode.Dark });

            foreach (var cover in new[]
            {
                Color.FromRgb(0xC6, 0x58, 0x1D), // Orange
                Color.FromRgb(0xA8, 0x5A, 0x28), // Warm amber/terracotta
                Color.FromRgb(0xB5, 0x89, 0x1D), // Gold
                Color.FromRgb(0x88, 0x94, 0x24)  // Chartreuse/olive
            })
            {
                var theme = SettingsGlassPalette.ResolveSurfaceTheme(SolidArtwork(cover), followCardPolarity: false);
                var ok = OklchColor.FromColor(theme.Surface);
                Assert.IsTrue(ok.L >= 0.268, $"Warm dark surface too dark/heavy: L={ok.L:F3}");
                Assert.IsTrue(ok.C <= 0.028, $"Warm dark surface chroma too muddy: C={ok.C:F4}");
            }
        }
        finally
        {
            SettingsManager.SetAppearanceSettings(originalAppearance);
            SettingsManager.SetFullPanelPresentationSettings(originalPresentation);
        }
    }

    [TestMethod]
    public void HighContrast_UsesSystemBrushesAndDisablesDecorativeScene()
    {
        var resources = new ResourceDictionary();
        SettingsGlassPalette.ApplyWorkspace(resources, Colors.Crimson, Colors.Crimson, dark: true, highContrast: true);
        Assert.AreSame(SystemColors.WindowBrush, resources["AfSettingsWorkspaceSurfaceBrush"]);
        Assert.AreSame(SystemColors.WindowBrush, resources["AfSettingsMenuSurfaceBrush"]);
        Assert.AreSame(SystemColors.WindowBrush, resources["AfSettingsPlayerMenuSurfaceBrush"]);
        Assert.AreSame(SystemColors.WindowBrush, resources["AfSettingsDialogSurfaceBrush"]);
        Assert.AreSame(SystemColors.WindowTextBrush, resources["AfSettingsPopupTextBrush"]);
        Assert.AreSame(SystemColors.WindowBrush, resources["AfSettingsTooltipSurfaceBrush"]);
        Assert.AreSame(SystemColors.WindowTextBrush, resources["AfSettingsTooltipBorderBrush"]);
        Assert.AreSame(SystemColors.WindowTextBrush, resources["AfSettingsTooltipTextBrush"]);
        Assert.AreSame(SystemColors.HighlightBrush, resources["AfSettingsPopupSelectedBrush"]);
        Assert.AreSame(Brushes.Transparent, resources["AfSettingsPopupSheenBrush"]);
        Assert.AreSame(Brushes.Transparent, resources["AfSettingsCardSheenBrush"]);
        Assert.AreSame(Brushes.Transparent, resources["AfSettingsSceneBaseBrush"]);
    }

    [TestMethod]
    public void CapsuleAndPanel_ChecksStayLegibleWithoutInvertingTheWholeRow()
    {
        foreach (bool dark in new[] { true, false })
        foreach (var (name, cover) in TenHues)
        {
            var resources = new ResourceDictionary();
            var theme = new SettingsGlassPalette.SurfaceTheme(dark ? Colors.Black : Colors.White, cover, dark, !dark);
            SettingsGlassPalette.ApplyPanelPreferences(resources, theme, highContrast: false);
            Color Read(string key) => ((SolidColorBrush)resources[key]).Color;
            var surface = Read("AfSettingsCapsuleMenuSurfaceBrush");
            var track = Read("AfSettingsActionInkBrush");
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(track, surface) >= 4.5, name);
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(track, Read("AfSettingsActionKnobBrush")) >= 4.5, name);
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(track, Read("AfSettingsSwitchKnobOnBrush")) >= 4.5, name);
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(Read("AfPanelSelectedPillBrush"),
                Read("AfSettingsMenuSurfaceBrush")) < 2, name);
            SettingsGlassPalette.ApplyPanelPreferences(resources, theme, highContrast: true);
            Assert.AreSame(SystemColors.WindowTextBrush, resources["AfSettingsSelectedTextBrush"]);
            Assert.AreSame(SystemColors.HighlightTextBrush, resources["AfPanelActivePillInkBrush"]);
        }
    }

    [TestMethod]
    public void PanelPreferences_ObsidianHierarchy_PopulatesAllTokensAndPreservesContrast()
    {
        string[] panelKeys =
        [
            "AfPanelSheetRimBrush",
            "AfPanelHeaderAuraBrush",
            "AfPanelRecessedBrush",
            "AfPanelHairlineBrush",
            "AfPanelSelectedPillBrush",
            "AfPanelActivePillInkBrush",
            "AfPanelThemeCardSelectedBrush",
            "AfPanelThemeCardRimBrush",
            "AfPanelPrimaryButtonFillBrush",
            "AfPanelPrimaryButtonHoverBrush",
            "AfPanelPrimaryButtonPressedBrush",
            "AfPanelAccentRimBrush",
            "AfPanelAccentWashBrush",
            "AfPanelAccentBadgeBgBrush",
            "AfPanelSliderFillBrush",
            "AfPanelControlTopSheenBrush",
            "AfPanelGhostFillBrush",
            "AfPanelGhostHoverBrush",
            "AfPanelChipCheckInkBrush"
        ];

        string[] drySolidKeys =
        [
            "AfPanelSelectedPillBrush",
            "AfSettingsSwitchFillBrush",
            "AfPanelSliderFillBrush",
            "AfPanelSheetRimBrush",
            "AfPanelAccentRimBrush",
            "AfPanelThemeCardRimBrush"
        ];

        var originalAppearance = SettingsManager.Current.Appearance;
        var originalPresentation = SettingsManager.Current.FullPanelPresentation;
        try
        {
            foreach (var focus in new[] { false, true })
            {
                SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default with { UseFocusPalette = focus });
                foreach (var dark in new[] { false, true })
                {
                    SettingsManager.SetAppearanceSettings(originalAppearance with
                    {
                        ApplicationThemeMode = dark ? ApplicationThemeMode.Dark : ApplicationThemeMode.Light
                    });

                    foreach (var (name, cover) in TenHues)
                    {
                        var theme = SettingsGlassPalette.ResolveSurfaceTheme(SolidArtwork(cover), followCardPolarity: false);
                        Assert.AreEqual(dark, theme.IsDark);

                        var resources = new ResourceDictionary();
                        SettingsGlassPalette.ApplyPanelPreferences(resources, theme, highContrast: false);

                        foreach (var key in panelKeys)
                            Assert.IsInstanceOfType<Brush>(resources[key], $"Missing '{key}' for {name} (dark={dark}, focus={focus})");
                        foreach (var key in drySolidKeys)
                            Assert.IsInstanceOfType<SolidColorBrush>(resources[key], $"'{key}' must be dry SolidColorBrush (dark={dark})");

                        Assert.AreSame(Brushes.Transparent, resources["AfPanelHeaderAuraBrush"]);
                        Assert.AreSame(Brushes.Transparent, resources["AfPanelControlTopSheenBrush"]);
                        Assert.AreSame(Brushes.Transparent, resources["AfPanelAccentWashBrush"]);

                        var ground = ((SolidColorBrush)resources["AfSettingsMenuSurfaceBrush"]).Color;
                        var chamber = ((SolidColorBrush)resources["AfSettingsWellBrush"]).Color;
                        var recessed = ((SolidColorBrush)resources["AfPanelRecessedBrush"]).Color;
                        var primary = ((SolidColorBrush)resources["AfSettingsPrimaryTextBrush"]).Color;
                        var muted = ((SolidColorBrush)resources["AfSettingsMutedTextBrush"]).Color;
                        var subtle = ((SolidColorBrush)resources["AfSettingsSubtleTextBrush"]).Color;
                        var accent = ((SolidColorBrush)resources["AfSettingsPopupAccentBrush"]).Color;
                        var knobOn = ((SolidColorBrush)resources["AfSettingsSwitchKnobOnBrush"]).Color;
                        var selectedPill = ((SolidColorBrush)resources["AfPanelSelectedPillBrush"]).Color;
                        var activePillInk = ((SolidColorBrush)resources["AfPanelActivePillInkBrush"]).Color;

                        foreach (var (tokenName, color) in new[]
                        {
                            ("AfSettingsMenuSurfaceBrush", ground),
                            ("AfSettingsWellBrush", chamber),
                            ("AfPanelRecessedBrush", recessed),
                            ("AfSettingsPopupAccentBrush", accent),
                            ("AfSettingsPrimaryTextBrush", primary),
                            ("AfSettingsMutedTextBrush", muted),
                            ("AfSettingsSubtleTextBrush", subtle),
                            ("AfPanelSelectedPillBrush", selectedPill),
                            ("AfPanelActivePillInkBrush", activePillInk)
                        })
                        {
                            var ok = OklchColor.FromColor(color);
                            Assert.IsTrue(ok.C <= 0.015, $"{name} (dark={dark}) {tokenName} chroma too high: C={ok.C:F4}");
                            Assert.IsTrue(color.B >= color.R, $"{name} (dark={dark}) {tokenName} must be cool/neutral (B >= R), got #{color.R:X2}{color.G:X2}{color.B:X2}");
                        }

                        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(activePillInk, selectedPill) >= 14.0,
                            $"{name} (dark={dark}): active pill ink contrast too low");

                        if (dark)
                        {
                            var groundOk = OklchColor.FromColor(ground);
                            var chamberOk = OklchColor.FromColor(chamber);
                            var recessedOk = OklchColor.FromColor(recessed);

                            Assert.AreEqual(255, ground.A);
                            Assert.IsTrue(groundOk.L <= 0.15, $"{name}: obsidian ground too bright L={groundOk.L:F3}");
                            Assert.IsTrue(chamberOk.L >= groundOk.L + 0.030, $"{name}: chamber lacks elevation over ground");
                            Assert.IsTrue(recessedOk.L < chamberOk.L, $"{name}: recessed groove must sit below chamber");

                            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(primary, ground) >= 12.0, $"{name}: primary contrast too low");
                            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(muted, ground) >= 6.0, $"{name}: muted contrast too low");
                            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(subtle, ground) >= 4.5, $"{name}: subtle contrast too low");
                            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(knobOn, accent) >= 14.0, $"{name}: switch knob contrast too low");
                        }
                    }
                }
            }

            var hcResources = new ResourceDictionary();
            SettingsGlassPalette.ApplyPanelPreferences(
                hcResources,
                new SettingsGlassPalette.SurfaceTheme(Colors.Black, Colors.White, IsDark: true, IsLightCard: false),
                highContrast: true);
            foreach (var key in panelKeys)
                Assert.IsInstanceOfType<Brush>(hcResources[key], $"Missing '{key}' in highContrast");
            Assert.AreSame(SystemColors.HighlightBrush, hcResources["AfPanelSelectedPillBrush"]);
        }
        finally
        {
            SettingsManager.SetAppearanceSettings(originalAppearance);
            SettingsManager.SetFullPanelPresentationSettings(originalPresentation);
        }
    }

    [TestMethod]
    public void CustomSelectComboBoxes_StretchToggleButtonAcrossFullHitAreaUnderWpfUi()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // Ensure WPF registers the pack:// URI scheme without spinning up a global Application instance.
                _ = Application.ResourceAssembly;
                var resources = new ResourceDictionary();
                resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Wpf.Ui;component/Resources/Theme/Dark.xaml")
                });
                resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Wpf.Ui;component/Resources/Wpf.Ui.xaml")
                });
                resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/AFMediaBar;component/Resources/SettingsAppearanceResources.xaml")
                });
                resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/AFMediaBar;component/Resources/HiFiPanelResources.xaml")
                });

                foreach (var styleKey in new[] { "AfSettingsSelectStyle", "HiFiDeviceCombo", "NocturneDeviceCombo" })
                {
                    var combo = new ComboBox
                    {
                        Width = 220,
                        Height = 32,
                        Style = (Style)resources[styleKey]
                    };
                    combo.Items.Add("Auto");
                    combo.SelectedIndex = 0;

                    var host = new Window
                    {
                        Width = 240,
                        Height = 60,
                        Left = -3200,
                        Top = -3200,
                        WindowStyle = WindowStyle.None,
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        Resources = resources,
                        Content = new Grid { Children = { combo } }
                    };
                    try
                    {
                        host.Show();
                        host.UpdateLayout();

                        var toggle = FindVisualChild<ToggleButton>(combo);
                        Assert.IsNotNull(toggle, $"{styleKey}: ToggleButton missing from template");
                        Assert.IsTrue(toggle.ActualWidth >= 216,
                            $"{styleKey}: ToggleButton collapsed horizontally ({toggle.ActualWidth}px)");
                        Assert.IsTrue(toggle.ActualHeight >= 28,
                            $"{styleKey}: ToggleButton collapsed vertically ({toggle.ActualHeight}px)");

                        foreach (var x in new[] { 12d, 110d, 204d })
                        {
                            var hit = combo.InputHitTest(new Point(x, 16)) as DependencyObject;
                            Assert.IsNotNull(FindVisualAncestor<ToggleButton>(hit),
                                $"{styleKey}: click at x={x} missed ToggleButton (hit {hit?.GetType().Name ?? "null"})");
                        }
                    }
                    finally
                    {
                        host.Close();
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw new AssertFailedException($"CustomSelectComboBoxes STA check failed: {failure}", failure);
    }

    [TestMethod]
    public void PopupScrollViewer_ReservesDedicatedNonOverlappingScrollbarColumn()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                _ = Application.ResourceAssembly;
                var resources = new ResourceDictionary();
                resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Wpf.Ui;component/Resources/Theme/Dark.xaml")
                });
                resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Wpf.Ui;component/Resources/Wpf.Ui.xaml")
                });
                resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/AFMediaBar;component/Resources/SettingsAppearanceResources.xaml")
                });
                SettingsGlassPalette.ApplyWorkspace(resources, Color.FromRgb(0x2B, 0x5B, 0xB5), Color.FromRgb(0x6D, 0x8F, 0xC4), dark: true, highContrast: false);

                var stack = new StackPanel();
                for (int i = 0; i < 12; i++)
                    stack.Children.Add(new Border { Height = 34, Margin = new Thickness(0, 1.5, 0, 1.5) });

                var sv = new ScrollViewer
                {
                    Width = 180,
                    Height = 160,
                    Style = (Style)resources["AfPopupScrollViewerStyle"],
                    Content = stack
                };

                var host = new Window
                {
                    Width = 220,
                    Height = 200,
                    Left = -3200,
                    Top = -3200,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Resources = resources,
                    Content = sv
                };
                try
                {
                    host.Show();
                    host.UpdateLayout();

                    var presenter = FindVisualChild<ScrollContentPresenter>(sv);
                    var bar = FindVisualChild<ScrollBar>(sv);
                    Assert.IsNotNull(presenter, "ScrollContentPresenter missing from AfPopupScrollViewerStyle");
                    Assert.IsNotNull(bar, "Vertical ScrollBar missing from AfPopupScrollViewerStyle");
                    Assert.AreEqual(Visibility.Visible, bar.Visibility, "ScrollBar should appear when content overflows");
                    var presenterRight = presenter.TranslatePoint(new Point(presenter.ActualWidth, 0), sv).X;
                    var barLeft = bar.TranslatePoint(new Point(0, 0), sv).X;
                    Assert.IsTrue(presenterRight <= barLeft + 0.5,
                        $"Popup scrollbar overlaps content rows: content right={presenterRight:F1}, scrollbar left={barLeft:F1}");
                }
                finally
                {
                    host.Close();
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw new AssertFailedException($"PopupScrollViewer STA check failed: {failure}", failure);
    }

    [STATestMethod]
    public void WindowGlass_OnlyTintsTheMainSettingsWindowAndClearsOnFallback()
    {
        var theme = new SettingsGlassPalette.SurfaceTheme(Colors.MidnightBlue, Colors.Teal, true, false);
        var window = SettingsGlassPalette.CreateWindowGlass(theme.IsDark, solidFallback: false);
        foreach (Brush brush in window.Values)
            Assert.IsTrue(brush.IsFrozen);
        Assert.IsFalse(window.Contains("AfSettingsMenuSurfaceBrush"));
        Assert.IsFalse(window.Contains("AfSettingsPreviewBrush"));
        Assert.IsFalse(window.Contains("AfSettingsCapsuleBrush"));

        var layers = new ResourceDictionary();
        SettingsGlassPalette.ApplyWorkspace(layers, theme.Surface, theme.Accent, dark: true, highContrast: true);
        var overlay = new ResourceDictionary();
        overlay.MergedDictionaries.Add(window);
        layers.MergedDictionaries.Add(overlay);
        overlay.MergedDictionaries[0] = SettingsGlassPalette.CreateWindowGlass(theme.IsDark, solidFallback: true);
        Assert.AreSame(Brushes.Transparent, layers["AfSettingsGlassFieldBrush"]);
        Assert.AreSame(Brushes.Transparent, layers["AfSettingsGlassSidebarBrush"]);
        Assert.AreSame(SystemColors.WindowBrush, layers["AfSettingsGlassPaneBrush"]);
        Assert.AreSame(SystemColors.WindowTextBrush, layers["AfSettingsGlassEdgeBrush"]);
        Assert.AreSame(SystemColors.WindowTextBrush, layers["AfSettingsSheetEdgeBrush"]);
        Assert.AreSame(SystemColors.WindowTextBrush, layers["AfSettingsPrimaryTextBrush"]);
    }

    [STATestMethod]
    public void WindowGlass_CompositedRailAndPaneKeepTextReadableOnBrightAndDarkDesktops()
    {
        foreach (bool dark in new[] { false, true })
        {
            var glass = SettingsGlassPalette.CreateWindowGlass(dark, solidFallback: false);
            Brush Get(string key) => (Brush)glass["AfSettings" + key + "Brush"];
            var tones = SettingsScene.Tones(!dark);
            var still = SettingsScene.RenderStill(!dark);
            var flat = new Rect(0, 0, 100, 76);
            var pane = new Rect(25, 9, 72, 65);

            // The shader and still use only convex interpolation. These colours bound
            // even peaks between sampled frames, on the most adverse desktop.
            foreach (var tone in new[] { tones.Blue, tones.Shade, tones.Pearl })
            foreach (double opacity in new[] { 1d, new SettingsBackdrop(ApplicationBackdropMode.Acrylic).CanvasOpacity })
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(dark ? Brushes.White : Brushes.Black, null, flat);
                    dc.PushOpacity(opacity);
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)tone.X, (byte)tone.Y, (byte)tone.Z)), null, flat);
                    dc.Pop();
                    dc.DrawRectangle(Get("GlassField"), null, flat);
                    dc.DrawRectangle(Get("GlassSidebar"), null, new Rect(0, 0, 23, 76));
                    dc.DrawRectangle(Get("GlassPane"), null, pane);
                }
                var pixels = RenderPixels(visual);
                // No extra sheen on a flat input. A change in hue comes solely
                // from the scene underneath, never from a highlight on the card.
                var rail = Read(pixels, 12, 7);
                var gap = Read(pixels, 24, 7);
                var panel = Read(pixels, 48, 10);
                Assert.AreEqual(rail, Read(pixels, 6, 71));
                Assert.AreEqual(gap, Read(pixels, 65, 7));
                Assert.AreEqual(panel, Read(pixels, 90, 62));
                foreach (var key in new[] { "PrimaryText", "MutedText", "SubtleText" })
                foreach (var behind in new[] { rail, gap, panel })
                {
                    var ink = ((SolidColorBrush)Get(key)).Color;
                    double contrast = PanelArtworkPalettePolicy.ContrastRatio(ink, behind);
                    Assert.IsTrue(contrast >= 4.5,
                        $"dark={dark}, {key} on {behind}, opacity={opacity:F2}, tone={tone}: {contrast:F2}");
                }
            }

            byte[]? reference = null;
            foreach (var (name, cover) in TenHues)
            {
                var workspace = new ResourceDictionary();
                SettingsGlassPalette.ApplyWorkspace(workspace, cover, cover, dark, highContrast: false);
                workspace.MergedDictionaries.Add(glass);
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(Get("Canvas"), null, flat);
                    dc.DrawImage(still, new Rect(-6, -6, 112, 88));
                    dc.DrawRectangle(Get("GlassField"), null, flat);
                    dc.DrawRectangle(Get("GlassSidebar"), null, new Rect(0, 0, 23, 76));
                    dc.DrawRectangle((Brush)workspace["AfSettingsGlassPaneBrush"], null, pane);
                }
                var pixels = RenderPixels(visual);
                if (reference != null) CollectionAssert.AreEqual(reference, pixels, $"Unexpected artwork tint from {name}.");
                reference = pixels;
            }

            static Color Read(byte[] pixels, int x, int y)
            {
                int i = 4 * (100 * y + x);
                return Color.FromArgb(pixels[i + 3], pixels[i + 2], pixels[i + 1], pixels[i]);
            }

            static byte[] RenderPixels(DrawingVisual visual)
            {
                var bitmap = new RenderTargetBitmap(100, 76, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var pixels = new byte[100 * 76 * 4];
                bitmap.CopyPixels(pixels, 400, 0);
                return pixels;
            }
        }
    }

    [STATestMethod]
    public void SilkOpeningFrameHasSoftFoldsAndKeepsTheLowerReadingAreaQuiet()
    {
        foreach (bool light in new[] { false, true })
        {
            var still = SettingsScene.RenderStill(light);
            Assert.IsTrue(still.IsFrozen);
            var width = still.PixelWidth;
            var height = still.PixelHeight;
            var data = new byte[width * height * 4];
            still.CopyPixels(data, width * 4, 0);
            var next = new byte[data.Length];
            SettingsScene.RenderStill(light, SettingsScene.OpeningPhase + 0.0045).CopyPixels(next, width * 4, 0);
            int min = 255, max = 0, largestStep = 0, change = 0;
            long top = 0, bottom = 0;
            for (int y = 0; y < height; ++y)
            for (int x = 0; x < width; ++x)
            {
                int i = (y * width + x) * 4 + 1;
                int value = data[i];
                if (y < height / 3) top += value;
                if (y >= height - height / 3) bottom += value;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
                if (x > 0) largestStep = Math.Max(largestStep, Math.Abs(value - data[i - 4]));
                if (y > 0) largestStep = Math.Max(largestStep, Math.Abs(value - data[i - width * 4]));
                change = Math.Max(change, Math.Abs(value - next[i]));
            }

            Assert.IsTrue(max - min >= 25, "The silk field disappeared.");
            Assert.IsTrue(light ? top < bottom : top > bottom, "The bottom must fade into the window ground.");
            Assert.IsTrue(largestStep <= 12, $"Abrupt reflection edge: {largestStep}.");
            Assert.IsTrue(change is >= 1 and <= 5, $"Unstable or fixed adjacent frames: {change}.");
        }
    }

    [STATestMethod]
    public void SilkIsScopedToSettingsAndNeverReplacesAForcedSolidSurface()
    {
        foreach (bool dark in new[] { false, true })
        {
            var scene = SettingsGlassPalette.CreateWindowGlass(dark, false);
            var ground = (SolidColorBrush)scene["AfSettingsSceneBaseBrush"];
            Assert.AreEqual(dark, ground.Color.R < 128);
            foreach (string name in new[] { "GlassSidebar", "GlassPane" })
            {
                var brush = (SolidColorBrush)scene["AfSettings" + name + "Brush"];
                Assert.IsTrue(brush.Color.A is > 0 and < 255, name);
            }
            Assert.AreSame(Brushes.Transparent, SettingsGlassPalette.CreateWindowGlass(dark, true)["AfSettingsSceneBaseBrush"]);
            Assert.IsFalse(SettingsGlassPalette.CreateFlyoutGlass(dark, false).Contains("AfSettingsSceneBaseBrush"));
        }
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindVisualChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private static T? FindVisualAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        for (var current = node; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        return null;
    }

    private static BitmapSource SolidArtwork(Color color)
    {
        const int size = 36;
        var pixels = new byte[size * size * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = 255;
        }
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
