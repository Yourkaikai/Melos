using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class SettingsOverlayTests
{
    [TestMethod]
    public void BackdropUsesActualPlacementAndScalesTheBlurMarginAcrossDisplays()
    {
        // A menu flipped above the trigger, partly over a neighbouring display.
        var size = new Size(200, 120);
        var view = new Rect(-64, -30, 300, 180);
        var result = SettingsOverlay.SampleBounds(view, size, new Vector(10, 32));
        Assert.AreEqual(new Rect(-90, -34, 372, 252), result);

        // The page offset belongs to the VisualBrush only once.
        Assert.AreEqual(new Rect(655, 374, 248, 171), SettingsOverlay.SampleBounds(
            new Rect(679, 334, 200, 123), new Size(200, 123), new Vector(0, 64)));
    }

    [STATestMethod]
    public void PopupsInheritOnlyTheirOwningSettingsWindowAndDropGlassOnFallback()
    {
        var page = new Grid();
        var local = new ResourceDictionary();
        SettingsOverlay.Register(local, page);
        var face = new Border { Resources = local };
        face.SetResourceReference(SettingsOverlay.MaterialProperty, "AfSettingsSheetBrush");

        foreach (bool dark in new[] { true, false })
        {
            var normal = SettingsGlassPalette.CreateWindowGlass(dark, solidFallback: false);
            local.MergedDictionaries.Add(normal);
            Assert.AreSame(normal["AfSettingsSheetBrush"], SettingsOverlay.GetMaterial(face));
            Assert.AreEqual(new CornerRadius(18), face.FindResource("AfPopupMenuRadius"));
            Assert.AreEqual(0d, face.FindResource("AfSelectOffsetX"));
            Assert.AreEqual(4d, face.FindResource("AfSelectOffsetY"));
            Assert.IsFalse(SettingsOverlay.CanSample(face), "A detached element cannot borrow a live page.");
            local.MergedDictionaries.Clear();
            Assert.IsNull(SettingsOverlay.GetMaterial(face));
        }
        local.MergedDictionaries.Add(SettingsGlassPalette.CreateWindowGlass(true, solidFallback: true));
        Assert.IsNull(SettingsOverlay.GetMaterial(face));
        Assert.IsFalse(SettingsOverlay.CanSample(face));
        Assert.IsNull(SettingsOverlay.GetMaterial(new Border()));
    }

    [STATestMethod]
    public void PlainSettingsUseOpaqueSurfacesAndReleaseEveryGlassSource()
    {
        foreach (bool dark in new[] { true, false })
        {
            var window = SettingsGlassPalette.CreateWindowGlass(dark, solidFallback: false, glassEnabled: false);
            var flyout = SettingsGlassPalette.CreateFlyoutGlass(dark, highContrast: false, glassEnabled: false);
            foreach (var layer in new[] { window, flyout })
            {
                Assert.AreSame(Brushes.Transparent, layer["AfSettingsGlassFieldBrush"]);
                Assert.IsFalse(layer.Contains("AfSettingsSheetBrush"));
                foreach (string token in new[] { "Canvas", "GlassSidebar", "GlassPane", "ButtonFill",
                             "PlayerMenuSurface", "MenuSurface", "NavActiveFill", "StripFrost", "ControlFill" })
                    Assert.AreEqual(byte.MaxValue, ((SolidColorBrush)layer["AfSettings" + token + "Brush"]).Color.A, token);
                var host = new Border();
                host.Resources.MergedDictionaries.Add(layer);
                Assert.IsFalse(SettingsOverlay.CanSample(host));
            }
            Assert.AreSame(Brushes.Transparent, window["AfSettingsSceneBaseBrush"]);
            var restored = SettingsGlassPalette.CreateWindowGlass(dark, solidFallback: false);
            Assert.IsInstanceOfType<DrawingBrush>(restored["AfSettingsGlassFieldBrush"]);
            Assert.IsTrue(restored.Contains("AfSettingsSheetBrush"));
        }
    }

    [STATestMethod]
    public void MenusAndIndependentSettingsUseTheSameInkWithoutTintingArtwork()
    {
        foreach (bool dark in new[] { true, false })
        {
            var glass = SettingsGlassPalette.CreateFlyoutGlass(dark, highContrast: false);
            var main = SettingsGlassPalette.CreateWindowGlass(dark, solidFallback: false);
            Color Read(string token) => ((SolidColorBrush)glass["AfSettings" + token + "Brush"]).Color;
            double Contrast(string a, string b) => PanelArtworkPalettePolicy.ContrastRatio(Read(a), Read(b));
            foreach (var key in new[] { "Sheet", "SwitchFill", "SwitchKnobOn", "SwitchKnobOff", "PopupAccent" })
                Assert.AreEqual(((SolidColorBrush)main["AfSettings" + key + "Brush"]).Color, Read(key), key);
            Assert.IsTrue(Contrast("SwitchFill", "SwitchKnobOn") >= 3);
            Assert.AreEqual(Read("NavActiveIcon"), Read("PopupAccent"));
            Assert.AreEqual(Colors.White, Read("SwitchKnobOn"));
            Assert.AreEqual(Read("Sheet"), Read("MenuSurface"));
            Assert.AreEqual(Read("Sheet"), Read("TooltipSurface"));
            Assert.AreEqual(Read("Sheet"), Read("DialogSurface"));
            Assert.IsTrue(Contrast("Sheet", "PopupText") >= 7);
            Assert.IsTrue(Contrast("Sheet", "PopupMutedText") >= 7);
            Assert.IsTrue(Contrast("Sheet", "Focus") >= 3);
            foreach (var key in new[] { "PopupAccent", "PopupAccentHover", "PopupAccentPressed" })
                Assert.IsTrue(Contrast(key, "PopupOnAccent") >= 4.5, key);
            Assert.IsTrue(Contrast("SliderTrack", "SliderFill") >= 3);
            Assert.IsTrue(Contrast("SliderTrack", "Sheet") >= 1.6);
            Assert.IsFalse(glass.Contains("AfSettingsPreviewBrush"));
            Assert.IsFalse(glass.Contains("AfSettingsCapsuleBrush"));
            Assert.AreSame(glass["AfSettingsSliderFillBrush"], glass["AfPanelSliderFillBrush"]);
            Assert.AreSame(glass["AfSettingsPopupOnAccentBrush"], glass["AfPanelChipCheckInkBrush"]);
        }
    }

    [STATestMethod]
    public void PanelHighContrastRestoresSystemColorsIncludingButtonsAndSelection()
    {
        var player = new ResourceDictionary();
        var theme = new SettingsGlassPalette.SurfaceTheme(Colors.Navy, Colors.Coral, true, false);
        SettingsGlassPalette.ApplyPanelPreferences(player, theme, highContrast: true);
        var scope = new ResourceDictionary();
        scope.MergedDictionaries.Add(player);
        scope.MergedDictionaries.Add(SettingsGlassPalette.CreateFlyoutGlass(true, highContrast: true));
        Assert.AreSame(SystemColors.WindowBrush, scope["AfSettingsMenuSurfaceBrush"]);
        Assert.AreSame(SystemColors.WindowTextBrush, scope["AfSettingsPopupTextBrush"]);
        Assert.AreSame(SystemColors.HighlightBrush, scope["AfPanelPrimaryButtonFillBrush"]);
        Assert.AreSame(SystemColors.HighlightTextBrush, scope["AfPanelActivePillInkBrush"]);
        Assert.IsFalse(scope.Contains("AfSettingsSheetBrush"));
        Assert.IsFalse(scope.Contains("AfSettingsGlassFieldBrush"));
    }
}
