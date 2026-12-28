using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Xml.Linq;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class DesktopSecondaryLyricTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;

    [STATestMethod]
    public void CustomLineColorTracksTheBackgroundButNotTheTitleOrControls()
    {
        var previous = SettingsManager.Current;
        var card = CreateCard();
        var type = typeof(DesktopMusicCardWindow);
        var presentation = new FullPanelPresentationSettings
        {
            VisualTheme = PlayerVisualTheme.SolidColor, SolidFollowArtwork = false, SolidBackgroundColor = "#101010"
        };
        foreach (string name in new[] { "CurrentLyricText", "WideCurrentLyricText", "BarPrimaryText", "SquareLyricText" })
            type.GetField(name, Members)!.SetValue(card, ReadText(card, name));
        Color Ink(TextBlock text) => ((SolidColorBrush)text.Foreground).Color;
        void Apply(string? chosen, string surface = "#101010")
        {
            SettingsManager.Current.FullPanelPresentation = presentation with { CardLyricColor = chosen, SolidBackgroundColor = surface };
            type.GetMethod("ApplyColorFieldAppearance", Members)!.Invoke(card, [false]);
        }
        try
        {
            SettingsManager.Current = new AppSettings();
            Apply(null);
            var title = Ink(card.BarPrimaryText);
            var controls = ((SolidColorBrush)card.Resources["HiFiDockInkStrongBrush"]).Color;
            Apply("#FFD281");
            Assert.AreEqual(title, Ink(card.BarPrimaryText));
            type.GetField("_hasCurrentLyric", Members)!.SetValue(card, true);
            type.GetMethod("UpdateCustomLyricInk", Members)!.Invoke(card, null);
            var expected = SystemParameters.HighContrast ? title : Color.FromRgb(255, 210, 129);
            foreach (var text in new[] { card.CurrentLyricText, card.WideCurrentLyricText, card.BarPrimaryText })
                Assert.AreEqual(expected, Ink(text));
            Assert.AreEqual(controls, ((SolidColorBrush)card.Resources["HiFiDockInkStrongBrush"]).Color);
            Apply("#FFD281", "#FFFFFF");
            if (!SystemParameters.HighContrast)
            {
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(Ink(card.CurrentLyricText), Colors.White) >= 4.5);
                Assert.AreEqual(expected, Ink(card.SquareLyricText));
                Apply("#000000", "#FFFFFF");
                var scrim = Color.FromRgb(84, 84, 84);
                var painted = CapsuleContrastPolicy.Composite(Ink(card.SquareLyricText), scrim, card.SquareLyricText.Opacity);
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(painted, scrim) >= 4.5);
            }
            Apply("#FFD281");
            Assert.AreEqual(expected, Ink(card.BarPrimaryText));
            Apply(null);
            Assert.AreEqual(title, Ink(card.BarPrimaryText));
        }
        finally { SettingsManager.Current = previous; }
    }

    [TestMethod]
    public void CustomInkOnAllSolidGraysPreservesReadableChoicesAndHonorsHighContrast()
    {
        for (int gray = 0; gray <= 255; gray++)
        {
            var bg = Color.FromRgb((byte)gray, (byte)gray, (byte)gray);
            var field = SolidCardThemePalette.BuildColorFieldPalette(bg, false, false);
            Assert.IsNull(CardLyricColor.Resolve(null, field, false));
            Assert.IsNull(CardLyricColor.Resolve("#FFC0A0", field, true));
            foreach (var hex in new[] { "#000000", "#FFFFFF", "#FBC082", "#026555", "#3F39EA" })
            {
                var chosen = SolidCardThemePalette.ParseSolidColor(hex);
                var ink = CardLyricColor.Resolve(hex, field, false)!.Value;
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(ink, bg) >= 4.5, $"{gray} / {hex} / {ink}");
                if (PanelArtworkPalettePolicy.ContrastRatio(chosen, bg) >= 4.5) Assert.AreEqual(chosen, ink);
            }
        }
    }

    private static TextBlock ReadText(DesktopMusicCardWindow card, string name)
    {
        // Read the real text element, including its resource reference and local opacity.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar.slnx")))
            root = root.Parent;
        var doc = XDocument.Load(Path.Combine(root!.FullName, "src", "AFMediaBar", "Views", "Windows", "DesktopMusicCardWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var node = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
        node.Add(new XAttribute(XNamespace.Xmlns + "x", x.NamespaceName));
        var text = (TextBlock)XamlReader.Parse(node.ToString());
        text.Resources = card.Resources;
        return text;
    }

    private static DesktopMusicCardWindow CreateCard()
    {
        // Apply the production card palette without opening a window or creating any services.
        var type = typeof(DesktopMusicCardWindow);
        var card = (DesktopMusicCardWindow)RuntimeHelpers.GetUninitializedObject(type);
        typeof(FrameworkElement).GetConstructor(Type.EmptyTypes)!.Invoke(card, null);
        DesktopCardAvailabilityTests.AttachMaterialLayers(card);
        foreach (var f in type.GetFields(Members))
            if (f.FieldType == typeof(TextBlock) || f.FieldType == typeof(GradientStop) || f.FieldType == typeof(SolidColorBrush) ||
                typeof(System.Windows.Controls.Primitives.ButtonBase).IsAssignableFrom(f.FieldType) && f.Name.StartsWith("Pop", StringComparison.Ordinal))
                f.SetValue(card, Activator.CreateInstance(f.FieldType));
        type.GetField("_snapshot", Members)!.SetValue(card, MediaSnapshot.Disconnected);
        return card;
    }

    [STATestMethod]
    public void Bug460_DesktopLyricBrushTracksTheArtworkWhenChangingSongs()
    {
        var card = CreateCard();
        var type = typeof(DesktopMusicCardWindow);
        foreach (var f in type.GetFields(Members).Where(f => f.FieldType == typeof(RadialGradientBrush)))
            f.SetValue(card, new RadialGradientBrush());
        var original = Brushes.AliceBlue;
        card.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            ["CardJacketTitleInk"] = Brushes.White,
            ["CardSquareLyricInk"] = original,
            ["CardSquareProgressBrush"] = Brushes.White
        });
        var square = ReadText(card, "SquareLyricText");
        var lines = new[] { "BarPrimaryText", "WideCurrentLyricText", "CurrentLyricText" }
            .Select(name => ReadText(card, name)).ToArray();
        var previous = SettingsManager.Current;
        try
        {
            SettingsManager.Replace(new AppSettings());
            foreach (int rgb in new[] { 0xA6442C, 0x0B1D2F })
            {
                var pixels = Enumerable.Repeat(rgb | unchecked((int)0xFF000000), 36 * 36).ToArray();
                var art = System.Windows.Media.Imaging.BitmapSource.Create(36, 36, 96, 96, PixelFormats.Bgra32, null, pixels, 36 * 4);
                art.Freeze();
                type.GetField("_snapshot", Members)!.SetValue(card, MediaSnapshot.Disconnected with { Artwork = art });
                type.GetMethod("ApplyColorFieldAppearance", Members)!.Invoke(card, [false]);
                var field = (PanelColorFieldPolicy.ColorFieldPalette)type.GetField("_activeColorField", Members)!.GetValue(card)!;
                var expected = SystemParameters.HighContrast ? field.DockInkStrong : field.LyricSung;
                foreach (var line in lines)
                    Assert.AreEqual(expected, ((SolidColorBrush)line.Foreground).Color, line.Name);
                if (!SystemParameters.HighContrast)
                {
                    Assert.AreEqual(rgb == 0xA6442C, expected.R > expected.B);
                    Assert.AreEqual(expected, ((SolidColorBrush)square.Foreground).Color);
                    var fill = (LinearGradientBrush)card.Resources["CardSquareProgressBrush"];
                    Assert.IsTrue(fill.IsFrozen);
                    Assert.AreEqual(field.LyricContext, ((SolidColorBrush)card.Resources["CardNeighborLyricBrush"]).Color);
                }
            }
            type.GetField("_snapshot", Members)!.SetValue(card, MediaSnapshot.Disconnected);
            type.GetMethod("ApplyColorFieldAppearance", Members)!.Invoke(card, [false]);
            // Standby uses a neutral copy of each jacket brush. Artwork overrides
            // must be gone before that copy is created.
            byte gray = original.Color.G;
            Assert.AreEqual(SystemParameters.HighContrast ? original.Color : Color.FromRgb(gray, gray, gray),
                ((SolidColorBrush)square.Foreground).Color);
            Assert.AreEqual(Colors.White, ((SolidColorBrush)card.Resources["CardSquareProgressBrush"]).Color);
        }
        finally { SettingsManager.Replace(previous); }
    }

    [STATestMethod]
    [DataRow("BarSecondaryText")]
    [DataRow("WideCurrentSubText")]
    [DataRow("CurrentSubLyricText")]
    public void Bug413_CurrentLineKeepsItsOwnHierarchyWithoutFadingTwice(string name)
    {
        var card = CreateCard();
        var text = ReadText(card, name);
        var previous = SettingsManager.Current;
        try
        {
            foreach (var hex in new[] { "#DDDDDD", "#DDDDDE", "#254A6E", "#232323", "#DDDDDD" })
            {
                SettingsManager.Replace(new AppSettings { FullPanelPresentation = new FullPanelPresentationSettings
                    { VisualTheme = PlayerVisualTheme.SolidColor, SolidFollowArtwork = false, SolidBackgroundColor = hex } });
                typeof(DesktopMusicCardWindow).GetMethod("ApplyColorFieldAppearance", Members)!.Invoke(card, [false]);
                var bg = SolidCardThemePalette.ParseSolidColor(hex);
                var field = SolidCardThemePalette.BuildColorFieldPalette(bg, false, SystemParameters.HighContrast);
                Assert.AreEqual(field.LyricContext, ((SolidColorBrush)card.Resources["HiFiContextLyricBrush"]).Color);
                var ink = (SolidColorBrush)text.Foreground;
                if (!field.UsesNeutralSolidInk)
                {
                    Assert.AreEqual(field.LyricContext, ink.Color, hex);
                    continue;
                }

                var ratio = Contrast(text, bg);
                Assert.IsTrue(ratio >= 4.5 && ratio < PanelArtworkPalettePolicy.ContrastRatio(field.DockInkStrong, bg),
                    $"{name} on {hex} has a contrast ratio of {ratio:F2}.");
            }
        }
        finally { SettingsManager.Replace(previous); }
    }

    [STATestMethod]
    public void Bug416_ManualGrayLyricsStayReadableAndRestoreTheColoredPalette()
    {
        var card = CreateCard();
        var lines = new[]
        {
            (ReadText(card, "BarPrimaryText"), ReadText(card, "BarSecondaryText"), 0.72),
            (ReadText(card, "WideCurrentLyricText"), ReadText(card, "WideCurrentSubText"), 0.82),
            (ReadText(card, "CurrentLyricText"), ReadText(card, "CurrentSubLyricText"), 0.78)
        };
        var apply = typeof(DesktopMusicCardWindow).GetMethod("ApplyColorFieldAppearance", Members)!;
        var previous = SettingsManager.Current;
        try
        {
            SettingsManager.Replace(new AppSettings());
            var grays = Enumerable.Range(0, 256).Select(x => $"#{x:X2}{x:X2}{x:X2}");
            foreach (string hex in grays.Concat(["#757575", "#757576", "#254A6E", "#767676", "#232323", "#DDDDDD"]))
            {
                SettingsManager.Current.FullPanelPresentation = new FullPanelPresentationSettings
                    { VisualTheme = PlayerVisualTheme.SolidColor, SolidFollowArtwork = false, SolidBackgroundColor = hex };
                apply.Invoke(card, [false]);
                var bg = SolidCardThemePalette.ParseSolidColor(hex);
                var field = SolidCardThemePalette.BuildColorFieldPalette(bg, false, SystemParameters.HighContrast);
                Assert.AreEqual(field.DockInkStrong, ((SolidColorBrush)card.Resources["HiFiDockInkStrongBrush"]).Color);
                foreach (var (primary, secondary, opacity) in lines)
                {
                    if (!field.UsesNeutralSolidInk || hex is "#232323" or "#DDDDDD")
                    {
                        Assert.AreEqual(field.DockInkStrong, ((SolidColorBrush)primary.Foreground).Color);
                        var expected = field.UsesNeutralSolidInk && field.IsLightSurface ? field.DockInkStrong : field.LyricContext;
                        Assert.AreEqual(expected, ((SolidColorBrush)secondary.Foreground).Color);
                        if (field.UsesNeutralSolidInk)
                            Assert.AreEqual(opacity, secondary.Opacity);
                        else
                        {
                            // Preserve the style opacity whenever readable. Mid tones can require opaque ink.
                            double Ratio(double value)
                            {
                                var ink = Color.FromArgb((byte)Math.Round(expected.A * value), expected.R, expected.G, expected.B);
                                return PanelArtworkPalettePolicy.ContrastRatio(CapsuleContrastPolicy.Composite(ink, bg), bg);
                            }
                            if (Ratio(opacity) >= 4.5)
                                Assert.AreEqual(opacity, secondary.Opacity);
                            else
                            {
                                Assert.IsTrue(secondary.Opacity > opacity && Ratio(secondary.Opacity) >= 4.5, hex);
                                Assert.IsTrue(Ratio(secondary.Opacity - 1d / expected.A) < 4.5, hex);
                            }
                        }
                    }
                    if (!field.UsesNeutralSolidInk) continue;
                    double main = Contrast(primary, bg), sub = Contrast(secondary, bg);
                    Assert.IsTrue(main > sub && sub >= 4.5, $"{hex} {secondary.Name} main={main:F3} secondary={sub:F3}");
                }
            }
        }
        finally { SettingsManager.Replace(previous); }
    }

    private static double Contrast(TextBlock text, Color bg)
    {
        var brush = (SolidColorBrush)text.Foreground;
        Assert.IsTrue(brush.Color.R == brush.Color.G && brush.Color.G == brush.Color.B);
        var alpha = brush.Color.A / 255d * brush.Opacity * text.Opacity;
        var level = (byte)Math.Round(bg.R + (brush.Color.R - bg.R) * alpha);
        return PanelArtworkPalettePolicy.ContrastRatio(Color.FromRgb(level, level, level), bg);
    }
}
