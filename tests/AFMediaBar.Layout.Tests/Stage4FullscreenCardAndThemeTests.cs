using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// Stage 4 Track 3 回归单测：覆盖自定义纯色卡片主题（<see cref="PlayerVisualTheme.SolidColor"/> /
/// <see cref="SolidCardThemePalette"/> / <see cref="SettingsGlassPalette"/>）与主屏全屏副屏自动弹卡策略
/// （<see cref="FullscreenSecondaryCardPolicy"/>）。
/// Unit tests for custom solid background theme contrast/normalization and primary-monitor fullscreen
/// secondary desktop card auto-pop/auto-retract policy and corner placement.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class Stage4FullscreenCardAndThemeTests
{
    [TestMethod]
    public void SolidColorSettings_NormalizeAndRoundTripHexCleanly()
    {
        var valid = new FullPanelPresentationSettings
        {
            VisualTheme = PlayerVisualTheme.SolidColor,
            SolidBackgroundColor = "  #f2f4f8  "
        }.Normalize();

        Assert.AreEqual(PlayerVisualTheme.SolidColor, valid.VisualTheme);
        Assert.AreEqual("#F2F4F8", valid.SolidBackgroundColor);

        var bare = new FullPanelPresentationSettings
        {
            VisualTheme = PlayerVisualTheme.SolidColor,
            SolidBackgroundColor = "2b1720"
        }.Normalize();
        Assert.AreEqual("#2B1720", bare.SolidBackgroundColor);

        var argb = new FullPanelPresentationSettings
        {
            VisualTheme = PlayerVisualTheme.SolidColor,
            SolidBackgroundColor = "#CC142620"
        }.Normalize();
        Assert.AreEqual("#142620", argb.SolidBackgroundColor);

        foreach (var bad in new[] { "", "   ", "#123", "not-a-hex", "#ZZZZZZ" })
        {
            var normalized = new FullPanelPresentationSettings
            {
                VisualTheme = PlayerVisualTheme.SolidColor,
                SolidBackgroundColor = bad
            }.Normalize();
            Assert.AreEqual(FullPanelPresentationSettings.DefaultSolidBackgroundColorHex, normalized.SolidBackgroundColor, $"Input '{bad}' should fall back to default.");
        }

        string json = JsonSerializer.Serialize(valid);
        var restored = JsonSerializer.Deserialize<FullPanelPresentationSettings>(json).Normalize();
        Assert.AreEqual(PlayerVisualTheme.SolidColor, restored.VisualTheme);
        Assert.AreEqual("#F2F4F8", restored.SolidBackgroundColor);
    }

    [TestMethod]
    public void SolidCardThemePalette_LightAndDarkContrastClassification_PicksHigherContrastInk()
    {
        foreach (var darkHex in new[] { "#171B24", "#0C0D10", "#222938", "#111C2E", "#142620", "#2B1720", "#2B2927" })
        {
            var bg = SolidCardThemePalette.ParseSolidColor(darkHex);
            Assert.IsFalse(SolidCardThemePalette.IsLightSurface(bg), $"{darkHex} should classify as dark surface.");
            Assert.AreEqual(SolidCardThemePalette.DarkSurfaceInk, SolidCardThemePalette.ResolvePrimaryInk(bg));
        }

        foreach (var lightHex in new[] { "#F2F4F8", "#F3F5F9", "#FFFFFF", "#E4E7EE", "#EAE4DC" })
        {
            var bg = SolidCardThemePalette.ParseSolidColor(lightHex);
            Assert.IsTrue(SolidCardThemePalette.IsLightSurface(bg), $"{lightHex} should classify as light surface.");
            Assert.AreEqual(SolidCardThemePalette.LightSurfaceInk, SolidCardThemePalette.ResolvePrimaryInk(bg));
        }

        // Sweep grayscale luminance 0..255: chosen ink must always yield >= contrast of the opposite ink.
        for (int v = 0; v <= 255; v += 15)
        {
            var bg = Color.FromRgb((byte)v, (byte)v, (byte)v);
            var chosen = SolidCardThemePalette.ResolvePrimaryInk(bg);
            var opposite = chosen == SolidCardThemePalette.LightSurfaceInk
                ? SolidCardThemePalette.DarkSurfaceInk
                : SolidCardThemePalette.LightSurfaceInk;
            double chosenContrast = PanelArtworkPalettePolicy.ContrastRatio(chosen, bg);
            double oppositeContrast = PanelArtworkPalettePolicy.ContrastRatio(opposite, bg);
            Assert.IsTrue(chosenContrast >= oppositeContrast - 1e-6,
                $"Gray {v}: chosen contrast {chosenContrast:F2} < opposite {oppositeContrast:F2}");
            Assert.IsTrue(chosenContrast >= 4.0,
                $"Gray {v}: chosen contrast {chosenContrast:F2} fell below readable floor.");
        }
    }

    [TestMethod]
    public void SolidCardThemePalette_AllEightCuratedSwatches_ProduceFlatSurfaceAndHighReadability()
    {
        Assert.AreEqual(8, SolidCardThemePalette.CuratedSwatches.Count);

        foreach (var swatch in SolidCardThemePalette.CuratedSwatches)
        {
            string normalized = SolidCardThemePalette.NormalizeHex(swatch.Hex);
            Assert.AreEqual(swatch.Hex, normalized);

            var solid = SolidCardThemePalette.ParseSolidColor(swatch.Hex);
            var palette = SolidCardThemePalette.BuildColorFieldPalette(solid);

            Assert.AreEqual(solid, palette.FieldStart, $"{swatch.Id}: FieldStart mismatch");
            Assert.AreEqual(solid, palette.FieldMid, $"{swatch.Id}: FieldMid mismatch");
            Assert.AreEqual(solid, palette.FieldEnd, $"{swatch.Id}: FieldEnd mismatch");
            Assert.AreEqual(SolidCardThemePalette.IsLightSurface(solid), palette.IsLightSurface, $"{swatch.Id}: polarity mismatch");

            double lyricContrast = PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, solid);
            double dockStrongContrast = PanelArtworkPalettePolicy.ContrastRatio(palette.DockInkStrong, solid);
            Assert.IsTrue(lyricContrast >= 10.0, $"{swatch.Id}: lyric contrast {lyricContrast:F2} < 10.0");
            Assert.IsTrue(dockStrongContrast >= 10.0, $"{swatch.Id}: dock strong contrast {dockStrongContrast:F2} < 10.0");
        }
    }

    [TestMethod]
    public void SettingsGlassPalette_SolidColorTheme_ResolvesPolarityAndInvalidatesCacheOnColorChange()
    {
        var originalAppearance = SettingsManager.Current.Appearance;
        var originalPresentation = SettingsManager.Current.FullPanelPresentation;
        try
        {
            SettingsManager.SetAppearanceSettings(originalAppearance with { ApplicationThemeMode = ApplicationThemeMode.Automatic });

            SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default with
            {
                VisualTheme = PlayerVisualTheme.SolidColor,
                SolidBackgroundColor = "#171B24"
            });
            var darkTheme = SettingsGlassPalette.ResolveSurfaceTheme(artwork: null, followCardPolarity: true);
            Assert.IsFalse(darkTheme.IsLightCard);
            Assert.IsTrue(darkTheme.IsDark);
            Assert.AreEqual(Color.FromRgb(0x17, 0x1B, 0x24), SettingsGlassPalette.ResolveAccent(null));

            SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default with
            {
                VisualTheme = PlayerVisualTheme.SolidColor,
                SolidBackgroundColor = "#F2F4F8"
            });
            var lightTheme = SettingsGlassPalette.ResolveSurfaceTheme(artwork: null, followCardPolarity: true);
            Assert.IsTrue(lightTheme.IsLightCard);
            Assert.IsFalse(lightTheme.IsDark);
            Assert.AreEqual(Color.FromRgb(0xF2, 0xF4, 0xF8), SettingsGlassPalette.ResolveAccent(null));

            var resources = new ResourceDictionary();
            SettingsGlassPalette.ApplyPanelPreferences(resources, lightTheme, highContrast: false);
            Assert.IsInstanceOfType<SolidColorBrush>(resources["AfSettingsMenuSurfaceBrush"]);
            Assert.IsInstanceOfType<SolidColorBrush>(resources["AfSettingsPrimaryTextBrush"]);
        }
        finally
        {
            SettingsManager.SetAppearanceSettings(originalAppearance);
            SettingsManager.SetFullPanelPresentationSettings(originalPresentation);
        }
    }

    [TestMethod]
    public void SolidCardThemePalette_FollowArtworkByDefault_ExtractsAlbumSolidAndSupportsManualOverride()
    {
        Assert.IsTrue(FullPanelPresentationSettings.Default.SolidFollowArtwork);

        // Missing field in legacy JSON must default to album-following solid color.
        var legacyRestored = JsonSerializer.Deserialize<FullPanelPresentationSettings>(
            """{"VisualTheme":3,"SolidBackgroundColor":"#142620"}""").Normalize();
        Assert.IsTrue(legacyRestored.SolidFollowArtwork);

        var crimsonCover = CreateSolidBitmap(Color.FromRgb(0x9C, 0x1D, 0x35));
        var paperCover = CreateSolidBitmap(Color.FromRgb(0xF0, 0xEC, 0xE4));

        var autoPrefs = FullPanelPresentationSettings.Default with
        {
            VisualTheme = PlayerVisualTheme.SolidColor,
            SolidFollowArtwork = true,
            SolidBackgroundColor = "#142620"
        };

        var crimsonSolid = SolidCardThemePalette.ResolveEffectiveSolidColor(crimsonCover, autoPrefs, useFocusPalette: false);
        var crimsonSoft = SolidCardThemePalette.ResolveEffectiveSolidColor(crimsonCover, autoPrefs, useFocusPalette: true);
        var paperSolid = SolidCardThemePalette.ResolveEffectiveSolidColor(paperCover, autoPrefs, useFocusPalette: false);
        var standbySolid = SolidCardThemePalette.ResolveEffectiveSolidColor(null, autoPrefs, useFocusPalette: false);

        Assert.IsFalse(SolidCardThemePalette.IsLightSurface(crimsonSolid), "Crimson album cover should yield dark velvety solid card.");
        Assert.IsTrue(crimsonSolid.R > crimsonSolid.B + 12, $"Crimson solid {crimsonSolid} should retain genuine warm-crimson hue.");
        Assert.IsTrue(OklchColor.FromColor(crimsonSoft).C <= OklchColor.FromColor(crimsonSolid).C + 0.002,
            "Focus palette should keep or reduce solid album chroma.");

        Assert.IsTrue(SolidCardThemePalette.IsLightSurface(paperSolid), "Bright paper cover should yield airy light paper solid card.");
        Assert.IsTrue(OklchColor.FromColor(paperSolid).L >= 0.87, $"Paper solid {paperSolid} should lift cleanly to airy alabaster.");

        Assert.AreEqual(Color.FromRgb(0x14, 0x26, 0x20), standbySolid, "Missing artwork should fall back to SolidBackgroundColor.");

        var crimsonField = SolidCardThemePalette.BuildColorFieldPalette(crimsonSolid);
        var paperField = SolidCardThemePalette.BuildColorFieldPalette(paperSolid);
        Assert.AreEqual(crimsonSolid, crimsonField.FieldStart);
        Assert.AreEqual(crimsonSolid, crimsonField.FieldMid);
        Assert.AreEqual(crimsonSolid, crimsonField.FieldEnd);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(crimsonField.LyricSung, crimsonSolid) >= 7.0);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(paperField.LyricSung, paperSolid) >= 10.0);

        // Manual override disables album sampling and pins the user's exact custom solid hex.
        var manualPrefs = autoPrefs with { SolidFollowArtwork = false, SolidBackgroundColor = "#111C2E" };
        Assert.AreEqual(
            Color.FromRgb(0x11, 0x1C, 0x2E),
            SolidCardThemePalette.ResolveEffectiveSolidColor(paperCover, manualPrefs, useFocusPalette: false));

        var originalAppearance = SettingsManager.Current.Appearance;
        var originalPresentation = SettingsManager.Current.FullPanelPresentation;
        try
        {
            SettingsManager.SetAppearanceSettings(originalAppearance with { ApplicationThemeMode = ApplicationThemeMode.Automatic });
            SettingsManager.SetFullPanelPresentationSettings(autoPrefs);

            var darkPopup = SettingsGlassPalette.ResolveSurfaceTheme(crimsonCover, followCardPolarity: true);
            var lightPopup = SettingsGlassPalette.ResolveSurfaceTheme(paperCover, followCardPolarity: true);
            Assert.IsFalse(darkPopup.IsLightCard);
            Assert.IsTrue(darkPopup.IsDark);
            Assert.IsTrue(lightPopup.IsLightCard);
            Assert.IsFalse(lightPopup.IsDark);
        }
        finally
        {
            SettingsManager.SetAppearanceSettings(originalAppearance);
            SettingsManager.SetFullPanelPresentationSettings(originalPresentation);
        }
    }

    private static System.Windows.Media.Imaging.WriteableBitmap CreateSolidBitmap(Color color)
    {
        const int size = 32;
        var bitmap = new System.Windows.Media.Imaging.WriteableBitmap(size, size, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[size * size * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = 255;
        }
        bitmap.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
        bitmap.Freeze();
        return bitmap;
    }

    [TestMethod]
    public void FullscreenSecondaryCardPolicy_AutoShowsOnlyWhenAllPreconditionsHold()
    {
        // All preconditions satisfied -> AutoShow
        var show = FullscreenSecondaryCardPolicy.Evaluate(
            featureEnabled: true,
            isPrimaryMonitorFullscreen: true,
            hasSecondaryMonitor: true,
            isPlaying: true,
            userCardOpen: false,
            currentlyAutoShown: false);
        Assert.AreEqual(FullscreenSecondaryCardAction.AutoShow, show.Action);
        Assert.IsTrue(show.NextState.IsAutoShown);
        Assert.IsFalse(show.NextState.DismissedForCurrentFullscreenSession);

        // Disabled -> NoOp
        var disabled = FullscreenSecondaryCardPolicy.Evaluate(
            featureEnabled: false,
            isPrimaryMonitorFullscreen: true,
            hasSecondaryMonitor: true,
            isPlaying: true,
            userCardOpen: false,
            currentlyAutoShown: false);
        Assert.AreEqual(FullscreenSecondaryCardAction.None, disabled.Action);
        Assert.IsFalse(disabled.NextState.IsAutoShown);

        // Single monitor -> NoOp
        var singleMonitor = FullscreenSecondaryCardPolicy.Evaluate(
            featureEnabled: true,
            isPrimaryMonitorFullscreen: true,
            hasSecondaryMonitor: false,
            isPlaying: true,
            userCardOpen: false,
            currentlyAutoShown: false);
        Assert.AreEqual(FullscreenSecondaryCardAction.None, singleMonitor.Action);
        Assert.IsFalse(singleMonitor.NextState.IsAutoShown);

        // Paused -> NoOp
        var paused = FullscreenSecondaryCardPolicy.Evaluate(
            featureEnabled: true,
            isPrimaryMonitorFullscreen: true,
            hasSecondaryMonitor: true,
            isPlaying: false,
            userCardOpen: false,
            currentlyAutoShown: false);
        Assert.AreEqual(FullscreenSecondaryCardAction.None, paused.Action);
        Assert.IsFalse(paused.NextState.IsAutoShown);

        // Not fullscreen on primary -> NoOp
        var notFullscreen = FullscreenSecondaryCardPolicy.Evaluate(
            featureEnabled: true,
            isPrimaryMonitorFullscreen: false,
            hasSecondaryMonitor: true,
            isPlaying: true,
            userCardOpen: false,
            currentlyAutoShown: false);
        Assert.AreEqual(FullscreenSecondaryCardAction.None, notFullscreen.Action);
        Assert.IsFalse(notFullscreen.NextState.IsAutoShown);
    }

    [TestMethod]
    public void FullscreenSecondaryCardPolicy_AutoRetractsOnExitDisableOrMonitorLoss_ButStaysOpenOnPause()
    {
        // Paused mid-fullscreen while already auto-shown -> keep showing (do not yank away while user may press Play)
        var pausedWhileShown = FullscreenSecondaryCardPolicy.Evaluate(
            featureEnabled: true,
            isPrimaryMonitorFullscreen: true,
            hasSecondaryMonitor: true,
            isPlaying: false,
            userCardOpen: false,
            currentlyAutoShown: true);
        Assert.AreEqual(FullscreenSecondaryCardAction.None, pausedWhileShown.Action);
        Assert.IsTrue(pausedWhileShown.NextState.IsAutoShown);

        // Exit fullscreen -> AutoRetract
        var exitFullscreen = FullscreenSecondaryCardPolicy.Evaluate(
            featureEnabled: true,
            isPrimaryMonitorFullscreen: false,
            hasSecondaryMonitor: true,
            isPlaying: true,
            userCardOpen: false,
            currentlyAutoShown: true);
        Assert.AreEqual(FullscreenSecondaryCardAction.AutoRetract, exitFullscreen.Action);
        Assert.IsFalse(exitFullscreen.NextState.IsAutoShown);

        // Feature turned off -> AutoRetract
        var disabledWhileShown = FullscreenSecondaryCardPolicy.Evaluate(
            featureEnabled: false,
            isPrimaryMonitorFullscreen: true,
            hasSecondaryMonitor: true,
            isPlaying: true,
            userCardOpen: false,
            currentlyAutoShown: true);
        Assert.AreEqual(FullscreenSecondaryCardAction.AutoRetract, disabledWhileShown.Action);
        Assert.IsFalse(disabledWhileShown.NextState.IsAutoShown);

        // Secondary monitor disconnected -> AutoRetract
        var secondaryLost = FullscreenSecondaryCardPolicy.Evaluate(
            featureEnabled: true,
            isPrimaryMonitorFullscreen: true,
            hasSecondaryMonitor: false,
            isPlaying: true,
            userCardOpen: false,
            currentlyAutoShown: true);
        Assert.AreEqual(FullscreenSecondaryCardAction.AutoRetract, secondaryLost.Action);
        Assert.IsFalse(secondaryLost.NextState.IsAutoShown);
    }

    [TestMethod]
    public void FullscreenSecondaryCardPolicy_NeverAutoClosesUserOpenedCard()
    {
        foreach (bool featureEnabled in new[] { false, true })
        foreach (bool isPrimaryFullscreen in new[] { false, true })
        foreach (bool hasSecondary in new[] { false, true })
        foreach (bool isPlaying in new[] { false, true })
        foreach (bool currentlyAutoShown in new[] { false, true })
        {
            var decision = FullscreenSecondaryCardPolicy.Evaluate(
                featureEnabled,
                isPrimaryFullscreen,
                hasSecondary,
                isPlaying,
                userCardOpen: true,
                currentlyAutoShown: currentlyAutoShown);

            Assert.AreEqual(FullscreenSecondaryCardAction.None, decision.Action,
                $"User-opened card must never auto-show or auto-retract (enabled={featureEnabled}, fs={isPrimaryFullscreen}, sec={hasSecondary}, play={isPlaying}, auto={currentlyAutoShown}).");
            Assert.IsFalse(decision.NextState.IsAutoShown);
            Assert.IsFalse(decision.NextState.DismissedForCurrentFullscreenSession);
        }
    }

    [TestMethod]
    public void FullscreenSecondaryCardPolicy_DismissedAutoCardStaysSuppressedUntilFullscreenEnds()
    {
        var state = FullscreenSecondaryCardState.Default;

        // 1. Auto-show on fullscreen + playing
        var first = FullscreenSecondaryCardPolicy.Evaluate(true, true, true, true, false, state);
        Assert.AreEqual(FullscreenSecondaryCardAction.AutoShow, first.Action);
        state = first.NextState;

        // 2. User closes the auto-shown card mid-session
        state = FullscreenSecondaryCardPolicy.MarkUserDismissed(state, isPrimaryMonitorFullscreen: true);
        Assert.IsFalse(state.IsAutoShown);
        Assert.IsTrue(state.DismissedForCurrentFullscreenSession);

        // 3. Same fullscreen session continues -> suppressed, does NOT re-pop
        var suppressed = FullscreenSecondaryCardPolicy.Evaluate(true, true, true, true, false, state);
        Assert.AreEqual(FullscreenSecondaryCardAction.None, suppressed.Action);
        Assert.IsFalse(suppressed.NextState.IsAutoShown);
        Assert.IsTrue(suppressed.NextState.DismissedForCurrentFullscreenSession);
        state = suppressed.NextState;

        // 4. Primary exits fullscreen -> dismissal flag clears
        var exited = FullscreenSecondaryCardPolicy.Evaluate(true, false, true, true, false, state);
        Assert.AreEqual(FullscreenSecondaryCardAction.None, exited.Action);
        Assert.IsFalse(exited.NextState.DismissedForCurrentFullscreenSession);
        state = exited.NextState;

        // 5. Next fullscreen session -> auto-pops cleanly again
        var reenter = FullscreenSecondaryCardPolicy.Evaluate(true, true, true, true, false, state);
        Assert.AreEqual(FullscreenSecondaryCardAction.AutoShow, reenter.Action);
        Assert.IsTrue(reenter.NextState.IsAutoShown);
    }

    [TestMethod]
    public void FullscreenSecondaryCardPolicy_SelectsSecondaryMonitorAndComputesNonClippedCornerPlacement()
    {
        var primary = new DisplayMonitorInfo(
            @"\\.\DISPLAY1", "Primary", IsPrimary: true,
            new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1040), 96, 96);
        var rightSecondary = new DisplayMonitorInfo(
            @"\\.\DISPLAY2", "Right", IsPrimary: false,
            new Rect(1920, 0, 1920, 1080), new Rect(1920, 0, 1920, 1040), 96, 96);
        var leftSecondary = new DisplayMonitorInfo(
            @"\\.\DISPLAY3", "Left", IsPrimary: false,
            new Rect(-1920, 0, 1920, 1080), new Rect(-1920, 0, 1920, 1040), 96, 96);

        Assert.IsNull(FullscreenSecondaryCardPolicy.SelectSecondaryMonitor([primary]));
        Assert.IsFalse(FullscreenSecondaryCardPolicy.HasSecondaryMonitor([primary]));
        Assert.AreEqual(rightSecondary, FullscreenSecondaryCardPolicy.SelectSecondaryMonitor([primary, rightSecondary, leftSecondary]));
        Assert.IsTrue(FullscreenSecondaryCardPolicy.HasSecondaryMonitor([primary, rightSecondary]));

        // Standard right secondary monitor with 24 DIP inset
        var rightPos = FullscreenSecondaryCardPolicy.ComputeSecondaryCornerPosition(
            rightSecondary.WorkArea, cardWidth: 340, cardHeight: 580);
        Assert.AreEqual(3476, rightPos.X, 0.01);
        Assert.AreEqual(436, rightPos.Y, 0.01);

        // Negative-coordinate left secondary monitor
        var leftPos = FullscreenSecondaryCardPolicy.ComputeSecondaryCornerPosition(
            leftSecondary.WorkArea, cardWidth: 340, cardHeight: 580);
        Assert.AreEqual(-364, leftPos.X, 0.01);
        Assert.AreEqual(436, leftPos.Y, 0.01);

        // Tiny work area smaller than card -> clamps inside Left/Top without negative overflow outside monitor
        var tinyPos = FullscreenSecondaryCardPolicy.ComputeSecondaryCornerPosition(
            new Rect(1920, 100, 300, 500), cardWidth: 340, cardHeight: 580);
        Assert.AreEqual(1920, tinyPos.X, 0.01);
        Assert.AreEqual(100, tinyPos.Y, 0.01);

        // High-DPI (150% / 144 DPI) physical pixel placement on secondary monitor
        var hiDpiSecondary = new DisplayMonitorInfo(
            @"\\.\DISPLAY4", "4K Secondary", IsPrimary: false,
            new Rect(2560, 0, 3840, 2160), new Rect(2560, 0, 3840, 2100), 144, 144);
        var physical = FullscreenSecondaryCardPolicy.ComputePhysicalSecondaryCornerRect(
            hiDpiSecondary, cardWidthDip: 340, cardHeightDip: 580, insetDip: 24);
        Assert.AreEqual(510, physical.Width, 0.01);
        Assert.AreEqual(870, physical.Height, 0.01);
        Assert.AreEqual(5854, physical.Left, 0.01);
        Assert.AreEqual(1194, physical.Top, 0.01);
    }
}
