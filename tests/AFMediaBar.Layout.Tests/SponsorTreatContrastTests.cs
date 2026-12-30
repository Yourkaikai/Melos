using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>赞助页口味选项的高对比度选中状态。 / High-contrast selection on the Tip Jar page.</summary>
[TestClass]
public sealed class SponsorTreatContrastTests
{
    private static XDocument View() => XDocument.Load(Path.Combine(AppContext.BaseDirectory,
        "../../../../../src/AFMediaBar/Views/Pages/SponsorPage.xaml"));

    private static XElement Style(XDocument view, string key) => view.Descendants().Single(e =>
        e.Name.LocalName == "Style" && e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == key));

    [TestMethod]
    public void Bug641_SponsorCopyUsesBundledWeightsAndWholeSizesOnGlass()
    {
        var page = View().Root!;
        Assert.AreEqual("True", (string?)page.Attribute("UseLayoutRounding"));
        Assert.AreEqual("Ideal", (string?)page.Attribute("TextOptions.TextFormattingMode"));
        Assert.AreEqual("Grayscale", (string?)page.Attribute("TextOptions.TextRenderingMode"));
        Assert.AreEqual("Animated", (string?)page.Attribute("TextOptions.TextHintingMode"));
        var copy = page.Descendants().Where(e => e.Name.LocalName == "TextBlock" &&
            ((string?)e.Attribute("Text") is { } text &&
             (text.Contains("Loc.Sponsor.", StringComparison.Ordinal) || text == "{Binding ViewModel.ActiveWhisper}")));
        Assert.IsTrue(copy.Any());
        foreach (var block in copy)
        {
            if (block.Attribute("FontSize") is { } size)
                Assert.IsTrue(int.TryParse(size.Value, out int value) && value >= 12, block.ToString());
            Assert.IsTrue((string?)block.Attribute("FontWeight") is null or "Normal" or "Medium" or "Bold" or "{DynamicResource AppTextMediumFontWeight}" or "{DynamicResource AppTextStrongFontWeight}", block.ToString());
        }
    }

    [TestMethod]
    public void Bug289_AllFourTreatButtonsKeepTheirDetailStylesAndNoLocalForeground()
    {
        var view = View();
        var buttons = view.Descendants().Where(e => e.Name.LocalName == "Button" &&
            (string?)e.Attribute("Style") == "{StaticResource SponsorTreatButtonStyle}").ToArray();
        Assert.AreEqual(4, buttons.Length);
        foreach (var button in buttons)
        {
            var icon = button.Descendants().Single(e => e.Name.LocalName == "SymbolIcon");
            var caption = button.Descendants().Single(e => e.Name.LocalName == "TextBlock" &&
                ((string?)e.Attribute("Text"))?.EndsWith(".Sub}", StringComparison.Ordinal) == true);
            Assert.AreEqual("{StaticResource SponsorTreatIconStyle}", (string?)icon.Attribute("Style"));
            Assert.AreEqual("{StaticResource SponsorTreatSubtitleStyle}", (string?)caption.Attribute("Style"));
            Assert.IsNull(icon.Attribute("Foreground"));
            Assert.IsNull(caption.Attribute("Foreground"));
        }

        foreach (var (style, brush) in new[] {
            ("SponsorTreatIconStyle", "SponsorEmblemFgBrush"),
            ("SponsorTreatSubtitleStyle", "AfSettingsMutedTextBrush") })
        {
            var detail = Style(view, style);
            Assert.AreEqual("{StaticResource SponsorTreatDetailStyle}", (string?)detail.Attribute("BasedOn"));
            var foreground = detail.Elements().Single(e => (string?)e.Attribute("Property") == "Foreground");
            Assert.AreEqual("{DynamicResource " + brush + "}", (string?)foreground.Attribute("Value"));
        }
    }

    [STATestMethod]
    public void Bug289_OnlyHighContrastSelectionUsesHighlightTextForTheIconAndSubtitle()
    {
        var trigger = Style(View(), "SponsorTreatDetailStyle").Descendants()
            .Single(e => e.Name.LocalName == "MultiDataTrigger");
        var required = trigger.Descendants().Where(e => e.Name.LocalName == "Condition" &&
            (string?)e.Attribute("Value") == "True").Select(e => (string?)e.Attribute("Binding")).ToArray();
        Assert.IsTrue(required.Any(s => s?.Contains(nameof(SponsorPage.TreatHighContrast), StringComparison.Ordinal) == true));
        Assert.IsTrue(required.Any(s => s?.Contains("(pages:SponsorPage.IsSelected)", StringComparison.Ordinal) == true));
        var setter = trigger.Elements().Single(e => (string?)e.Attribute("Property") == "TextElement.Foreground");
        Assert.AreEqual("{DynamicResource AfSettingsSelectedTextBrush}", (string?)setter.Attribute("Value"));

        var palette = new ResourceDictionary();
        SettingsGlassPalette.ApplyWorkspace(palette, Colors.Black, Colors.Yellow, dark: true, highContrast: true);
        Assert.AreSame(SystemColors.HighlightBrush, palette["AfSettingsSelectionBrush"]);
        Assert.AreSame(SystemColors.HighlightBrush, palette["AfSettingsSelectionHoverBrush"]);
        Assert.AreSame(SystemColors.HighlightTextBrush, palette["AfSettingsSelectedTextBrush"]);
    }

    [STATestMethod]
    public void Bug353_TreatCaptionsStayReadableInBothThemesAndAllFourStates()
    {
        foreach (bool dark in new[] { true, false })
        {
            var palette = new ResourceDictionary();
            SettingsGlassPalette.ApplyWorkspace(palette, Colors.Gray, Colors.Gray, dark, highContrast: false);
            Color Ink(string state) => ((SolidColorBrush)palette[$"AfSettings{state}Brush"]).Color;

            foreach (string state in new[] { "Well", "ControlHover", "Selection", "SelectionHover" })
            {
                double ratio = PanelArtworkPalettePolicy.ContrastRatio(Ink("MutedText"), Ink(state));
                Assert.IsTrue(ratio >= 4.5, $"{state} dark={dark} ratio={ratio:F2}");
            }
        }
    }

    [TestMethod]
    public void Bug353_TreatDecorationsStartNeutralWithoutASelectionOverlay()
    {
        var view = View();
        var resources = view.Root!.Elements().Single(e => e.Name.LocalName == "Page.Resources");
        var brushes = resources.Elements().Where(e => e.Name.LocalName == "SolidColorBrush");
        Assert.IsFalse(view.Descendants().Attributes().Any(a => a.Value.Contains("SponsorHeroWashBrush", StringComparison.Ordinal)));
        foreach (string name in new[] { "HeroChipBg", "HeroChipBorder", "HeroChipFg", "EmblemBg",
                     "EmblemBorder", "EmblemFg", "TreatActiveBorder", "WhisperBorder" })
        {
            var brush = brushes.Single(e => e.Attributes().Any(a =>
                a.Name.LocalName == "Key" && a.Value == $"Sponsor{name}Brush"));
            var color = (Color)ColorConverter.ConvertFromString((string)brush.Attribute("Color")!);
            Assert.IsTrue(color.R == color.G && color.G == color.B, name);
        }
        var surface = Style(view, "SponsorTreatButtonStyle").Descendants().Single(e =>
            e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "PillSurface"));
        Assert.IsFalse(surface.HasElements, "Only the glass surface moves when pressed.");
        CollectionAssert.AreEqual(new[] { "Border", "ContentPresenter" },
            surface.Parent!.Elements().Select(e => e.Name.LocalName).ToArray());
    }
}
