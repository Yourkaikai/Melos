using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>检查设置搜索与导航的选中、悬停和还原配色。 / Checks settings search and navigation state brushes.</summary>
[TestClass]
public sealed class SettingsContrastStateTests
{
    private static XDocument Shell() => XDocument.Load(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        "../../../../../src/AFMediaBar/Views/Windows/SettingsWindow.xaml")));

    private static XElement Named(XContainer parent, string name) =>
        parent.Descendants().Single(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name));

    private static IEnumerable<XElement> Setters(XContainer parent, string name) =>
        parent.Descendants().Where(e => e.Name.LocalName == "Setter" && (string?)e.Attribute("TargetName") == name);

    [TestMethod]
    public void Bug285_SearchKeepsHighlightTextPairedAndRestoresNormalSubtitle()
    {
        var palette = new ResourceDictionary();
        foreach (bool dark in new[] { false, true })
        {
            SettingsGlassPalette.ApplyWorkspace(palette, Colors.SlateGray, Colors.RoyalBlue, dark, highContrast: true);
            foreach (string state in new[] { "PopupSelected", "PopupHover", "PopupSelectedHover" })
                Assert.AreSame(SystemColors.HighlightBrush, palette[$"AfSettings{state}Brush"]);
            foreach (string state in new[] { "PopupHoverText", "SearchEmphasisText", "SearchSelectionMark" })
                Assert.AreSame(SystemColors.HighlightTextBrush, palette[$"AfSettings{state}Brush"]);
            Assert.AreSame(SystemColors.WindowTextBrush, palette["AfSettingsPopupMutedTextBrush"]);

            SettingsGlassPalette.ApplyWorkspace(palette, Colors.SlateGray, Colors.RoyalBlue, dark, highContrast: false);
            Assert.AreSame(palette["AfSettingsPopupMutedTextBrush"], palette["AfSettingsSearchEmphasisTextBrush"]);
            Assert.AreSame(palette["AfSettingsPopupMutedTextBrush"], palette["AfSettingsSearchSelectionMarkBrush"]);
        }
    }

    [TestMethod]
    public void Bug431_SearchSelectionRemainsDistinctWithOrWithoutHover()
    {
        var palette = new ResourceDictionary();
        foreach (bool dark in new[] { false, true })
        {
            SettingsGlassPalette.ApplyWorkspace(palette, Colors.OrangeRed, Colors.RoyalBlue, dark, highContrast: false);
            var marker = (SolidColorBrush)palette["AfSettingsSearchSelectionMarkBrush"];
            Assert.AreEqual(1d, marker.Opacity);
            Assert.AreEqual(byte.MaxValue, marker.Color.A);
            Assert.AreEqual(marker.Color.R, marker.Color.G);
            Assert.AreEqual(marker.Color.G, marker.Color.B);
            foreach (string state in new[] { "PopupSelected", "PopupSelectedHover" })
            {
                var fill = (SolidColorBrush)palette[$"AfSettings{state}Brush"];
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(marker.Color, fill.Color) >= 3, $"{state}, dark={dark}");
            }
        }
    }

    [TestMethod]
    public void Bug431_DesktopRestoreExplainsTheActionOnceAndKeepsTheSearchTarget()
    {
        var page = XDocument.Load(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Pages/DisplayModesPage.xaml")));
        var button = Named(page, "DesktopCardResetPosButton");
        var group = button.Ancestors().First(x => x.Name.LocalName == "SettingsGroup");
        Assert.AreEqual("{DynamicResource Loc.Settings.Desktop.Restore}", group.Attribute("Header")?.Value);
        var row = button.Ancestors().First(x => x.Name.LocalName == "SettingsRow");
        Assert.AreEqual("{DynamicResource Loc.DesktopCard.Settings.ResetPosition.Description}", row.Attribute("Description")?.Value);
        Assert.AreEqual(1, group.DescendantsAndSelf().Attributes("Description").Count(a => a.Value == row.Attribute("Description")!.Value));
        var hit = SettingsSearchIndex.FindTarget("DesktopCard.Settings.ResetPosition.Title", SettingsSearchMode.DesktopCard);
        Assert.AreEqual("Settings.Desktop.Restore", hit?.GroupKey);
    }

    [TestMethod]
    public void Bug285_OnlySelectionOwnsTheMarkerAndBothEmphasizedRowsUpdateTheirPath()
    {
        var results = Named(Shell(), "SearchResults");
        var mark = Named(results, "SelectionMark");
        Assert.AreEqual("False", (string?)mark.Attribute("IsHitTestVisible"));
        Assert.AreEqual("0", (string?)mark.Attribute("Opacity"));
        Assert.AreEqual("{DynamicResource AfSettingsSearchSelectionMarkBrush}", (string?)mark.Attribute("Background"));
        var selected = Setters(results, "SelectionMark").Single();
        Assert.AreEqual("IsSelected", (string?)selected.Parent!.Attribute("Property"));
        Assert.AreEqual("1", (string?)selected.Attribute("Value"));

        var subtitle = Named(results, "ResultSubtitle");
        Assert.AreEqual("{DynamicResource AfSettingsPopupMutedTextBrush}", (string?)subtitle.Attribute("Foreground"));
        foreach (string property in new[] { "IsSelected", "IsMouseOver" })
        {
            var setter = Setters(results, "ResultSubtitle")
                .Single(s => ((string?)s.Parent!.Attribute("Binding"))?.Contains(property, StringComparison.Ordinal) == true);
            Assert.AreEqual("Foreground", (string?)setter.Attribute("Property"));
            Assert.AreEqual("{DynamicResource AfSettingsSearchEmphasisTextBrush}", (string?)setter.Attribute("Value"));
        }
    }

    [STATestMethod]
    public void Bug286_ActiveIconsAndUpdateDotUseHighlightTextUntilLeavingHighContrast()
    {
        var palette = new ResourceDictionary();
        foreach (bool dark in new[] { false, true })
        {
            SettingsGlassPalette.ApplyWorkspace(palette, Colors.SlateGray, Colors.RoyalBlue, dark, highContrast: true);
            Assert.AreSame(SystemColors.HighlightBrush, palette["AfSettingsNavActiveFillBrush"]);
            Assert.AreSame(SystemColors.HighlightBrush, palette["AfSettingsNavActiveHoverFillBrush"]);
            Assert.AreSame(SystemColors.HighlightTextBrush, palette["AfSettingsNavActiveIconBrush"]);
            Assert.AreSame(SystemColors.HighlightBrush, palette["AfSettingsUpdateDotBrush"]);

            SettingsGlassPalette.ApplyWorkspace(palette, Colors.SlateGray, Colors.RoyalBlue, dark, highContrast: false);
            Assert.AreSame(palette["AfSettingsPopupAccentBrush"], palette["AfSettingsNavActiveIconBrush"]);
            Assert.AreSame(palette["AfSettingsNavActiveIconBrush"], palette["AfSettingsUpdateDotBrush"]);
            var ink = ((SolidColorBrush)palette["AfSettingsUpdateDotBrush"]).Color;
            Assert.AreEqual(ink.R, ink.G);
            Assert.AreEqual(ink.G, ink.B);
        }
    }

    [TestMethod]
    public void Bug286_ActiveNavigationPairsIconsAndUpdateDotWithTheSelectedBackground()
    {
        var template = Named(Shell(), "NavIcon").Ancestors().First(e => e.Name.LocalName == "ControlTemplate");
        var active = template.Descendants().Single(e => e.Name.LocalName == "Trigger" &&
            (string?)e.Attribute("Property") == "IsActive" && (string?)e.Attribute("Value") == "True");
        Assert.AreEqual("{DynamicResource AfSettingsNavActiveIconBrush}",
            (string?)Setters(active, "NavIcon").Single().Attribute("Value"));
        Assert.AreEqual("{DynamicResource AfSettingsNavActiveIconBrush}",
            (string?)Setters(active, "UpdateBadgeDot").Single().Attribute("Value"));
        Assert.AreEqual("{DynamicResource AfSettingsUpdateDotBrush}",
            (string?)Named(template, "UpdateBadgeDot").Attribute("Fill"));
        Assert.IsFalse(Shell().Descendants().Attributes().Any(a => a.Name.LocalName.Contains("IsWarmAccent")));
    }

    [TestMethod]
    public void Bug349_VividArtworkKeepsSettingsAndPopupControlsNeutral()
    {
        var palette = new ResourceDictionary();
        foreach (bool dark in new[] { false, true })
        foreach (var accent in new[] { Colors.OrangeRed, Colors.Gold, Colors.RoyalBlue, Colors.LawnGreen })
        {
            SettingsGlassPalette.ApplyWorkspace(palette, Colors.SlateBlue, accent, dark, highContrast: false);
            foreach (string key in new[] { "Canvas", "CardFill", "CardHoverFill", "PrimaryText", "SubtleText",
                "NavActiveFill", "NavActiveIcon", "UpdateDot", "PopupAccent", "PopupAccentHover",
                "PopupSelected", "PopupText", "MenuSurface", "Focus", "AccentIndicator",
                "CaptionHover", "CaptionPressed", "ScrollThumb", "ScrollThumbHover" })
            {
                var ink = ((SolidColorBrush)palette[$"AfSettings{key}Brush"]).Color;
                Assert.IsTrue(ink.R == ink.G && ink.G == ink.B, $"{key} = {ink} (dark={dark}, accent={accent})");
            }
        }
    }

    [TestMethod]
    public void Bug349_SettingsMarksUseTheIconAsAMaskAndThePopupUsesGrayscale()
    {
        var popup = Named(Shell(), "SearchPopup");
        var grid = popup.Elements().Single();
        Assert.AreEqual("Grayscale", grid.Attributes().Single(a => a.Name.LocalName.EndsWith("TextRenderingMode")).Value);
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar"));
        var diagrams = XDocument.Load(Path.Combine(root, "Resources", "SettingsDiagrams.xaml"));
        var about = XDocument.Load(Path.Combine(root, "Views", "Pages", "AboutPage.xaml"));
        var caption = XDocument.Load(Path.Combine(root, "Resources", "SettingsCaption.xaml"));
        var close = Named(caption, "PART_CloseButton");
        Assert.IsNull(close.Attribute("MouseOverBackground"));
        Assert.IsNull(close.Attribute("PressedBackground"));
        Assert.AreEqual(Named(caption, "PART_MinimizeButton").Attribute("Style")?.Value, close.Attribute("Style")?.Value);
        var mask = diagrams.Descendants().Single(e => e.Name.LocalName == "Style" &&
            e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == "AfSettingsBrandMark"));
        Assert.IsTrue(mask.Descendants().Any(e => (string?)e.Attribute("Property") == "OpacityMask"));
        Assert.AreEqual("{x:Static services:AppIconService.BrandMask}",
            (string?)mask.Descendants().Single(e => e.Name.LocalName == "ImageBrush").Attribute("ImageSource"));
        foreach (var view in new[] { diagrams, about })
            Assert.IsTrue(view.Descendants().Any(e => (string?)e.Attribute("Style") == "{StaticResource AfSettingsBrandMark}"));
    }
}
