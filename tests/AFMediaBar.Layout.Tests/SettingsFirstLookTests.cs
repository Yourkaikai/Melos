using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>歌词示意、默认主题色与 Spotify 连接说明。/ Lyric sample, default accent and Spotify setup copy.</summary>
[TestClass]
public sealed class SettingsFirstLookTests
{
    private static XDocument Page(string name) => XDocument.Load(Path.Combine(
        AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Pages", name + ".xaml"));

    [TestMethod]
    public void QuickAppearanceKeepsTheDisplayedThemeWhenLeavingSystemMode()
    {
        foreach (var dark in new[] { false, true })
        {
            Assert.AreEqual(ApplicationThemeMode.Automatic, Views.Windows.SettingsWindow.QuickThemeMode(true, dark));
            Assert.AreEqual(dark ? ApplicationThemeMode.Dark : ApplicationThemeMode.Light,
                Views.Windows.SettingsWindow.QuickThemeMode(false, dark));
        }
    }

    [STATestMethod]
    public void SettingsUseSilkBluesForControlsAndRespectContrastOverrides()
    {
        foreach (var dark in new[] { false, true })
        {
            var layer = SettingsGlassPalette.CreateWindowGlass(dark, solidFallback: false);
            Color Ink(string key) => ((SolidColorBrush)layer["AfSettings" + key + "Brush"]).Color;
            if (dark) Assert.AreEqual(Colors.Black, Ink("Canvas"));
            var track = Ink("SwitchFill");
            var accent = Ink("NavActiveIcon");
            foreach (var ink in new[] { track, accent, Ink("SliderFill") })
                Assert.IsTrue(ink.B > ink.G && ink.G > ink.R, ink.ToString());
            if (dark)
            {
                var day = SettingsGlassPalette.CreateWindowGlass(dark: false, solidFallback: false);
                Assert.AreEqual(((SolidColorBrush)day["AfSettingsSceneBaseBrush"]).Color, accent);
            }
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(track, Ink("SwitchKnobOn")) >= 3);
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(accent, Ink("Selection")) >= 4.5);
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(Ink("SliderFill"), Ink("SliderTrack")) >= 3);
            Assert.AreEqual(byte.MaxValue, track.A);
            foreach (string key in new[] { "SearchSelectionMark", "UpdateDot", "AccentIndicator", "PopupAccent" })
                Assert.AreEqual(accent, Ink(key), key);
            Assert.AreSame(layer["AfAccentBrush"], layer["AfSettingsNavActiveIconBrush"]);
            Assert.AreEqual(Colors.White, Ink("SwitchKnobOn"));
            Assert.AreEqual(Colors.White, Ink("SwitchKnobOff"));
            var fallback = SettingsGlassPalette.CreateWindowGlass(dark, solidFallback: true);
            Assert.IsFalse(fallback.Contains("AfAccentBrush"));
            Assert.IsFalse(fallback.Contains("AfSettingsSwitchFillBrush"));
            Assert.IsFalse(fallback.Contains("AfSettingsCanvasBrush"));
        }
    }

    [STATestMethod]
    public void Bug1408_SwitchThumbRemainsDistinctAtEveryHoverStopAndOnSolidSurfaces()
    {
        foreach (bool dark in new[] { false, true })
        foreach (bool glass in new[] { false, true })
        foreach (var resources in new[] { SettingsGlassPalette.CreateWindowGlass(dark, false, glass),
                                          SettingsGlassPalette.CreateFlyoutGlass(dark, false, glass) })
        {
            Brush Ink(string key) => (Brush)resources["AfSettings" + key + "Brush"];
            Color Solid(string key) => ((SolidColorBrush)Ink(key)).Color;
            void Check(Color track, Color thumb)
            {
                Assert.AreEqual(byte.MaxValue, track.A);
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(track, thumb) >= 3,
                    $"Track {track} against thumb {thumb}, dark={dark}, glass={glass}");
            }

            Check(Solid("SwitchOffFill"), Solid("SwitchKnobOff"));
            Check(Solid("SwitchFill"), Solid("SwitchKnobOn"));
            if (Ink("SwitchLit") is GradientBrush lit)
            {
                foreach (var stop in lit.GradientStops) Check(stop.Color, Solid("SwitchKnobOn"));
            }
            else Check(Solid("SwitchLit"), Solid("SwitchKnobOn"));
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(Solid("SwitchOffFill"), Solid("SwitchFill")) >= 2);
            foreach (var surface in new[] { "Selection", "SelectionHover", "ControlHover", "ControlPressed" })
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(Solid(surface), Solid("PrimaryText")) >= 4.5, surface);
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(Solid("Well"), Solid("DisabledText")) >= 4.5);
        }
    }

    [STATestMethod]
    public void QuickSettingsAndWindowCommandsShareTheSameVisibleFrameAtEveryScale()
    {
        _ = Application.ResourceAssembly;
        var window = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/SettingsWindow.xaml"));
        XName name = XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");
        XElement Part(string id) => window.Descendants().Single(e => (string?)e.Attribute(name) == id);
        var quick = Part("QuickAnchor");
        Part("QuickAppearance").Attribute("Click")!.Remove();
        foreach (double scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0 })
        {
            var row = (Grid)XamlReader.Parse($"""
                <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" UseLayoutRounding="True">
                    <Grid.Resources>
                        <ResourceDictionary Source="/AFMediaBar;component/Resources/SettingsCaption.xaml" />
                    </Grid.Resources>
                    {Part("TitleBar")}
                    {quick}
                </Grid>
                """);
            var title = (Wpf.Ui.Controls.TitleBar)row.FindName("TitleBar");
            var options = (Wpf.Ui.Controls.Button)row.FindName("QuickAppearance");
            var anchor = (Border)row.FindName("QuickAnchor");
            // Materialize the nested title button templates before assigning
            // the synthetic DPI. Detached templates otherwise keep the system DPI.
            var area = new Size(640, 84);
            row.Measure(area);
            VisualTreeHelper.SetRootDpi(row, new DpiScale(scale, scale));
            row.Measure(area);
            row.Arrange(new Rect(area));
            row.UpdateLayout();
            var frame = (FrameworkElement)title.Template.FindName("CaptionGlass", title);
            var close = (Control)title.Template.FindName("PART_CloseButton", title);
            double Top(FrameworkElement el) => el.TranslatePoint(default, row).Y * scale;
            FrameworkElement Glyph(Control button) =>
                (FrameworkElement)button.Template.FindName("Glyph", button);
            Assert.AreEqual(34d, anchor.Height);
            Assert.AreEqual(anchor.ActualWidth, anchor.ActualHeight, 0.01, $"Width at {scale} {anchor.Width}");
            Assert.AreEqual(scale, VisualTreeHelper.GetDpi(frame).DpiScaleX);
            Assert.AreEqual(frame.ActualHeight, anchor.ActualHeight, 0.01, $"Height at {scale}");
            Assert.AreEqual(Top(frame), Top(anchor), 1.001, $"Frame at {scale}");
            Assert.AreEqual(Top(Glyph(close)), Top(Glyph(options)), 1.001, $"Icon at {scale}");
            Assert.IsTrue(options.ActualWidth * scale >= 48 * scale - 1.01);
            Assert.IsTrue(options.ActualHeight * scale >= 48 * scale - 1.01);
            double gap = frame.TranslatePoint(default, row).X - anchor.TranslatePoint(new Point(anchor.ActualWidth, 0), row).X;
            Assert.AreEqual(10d, gap, 1.5, $"Gap at {scale}");
        }
    }

    [TestMethod]
    public void MaterialAndWidthAreBothReachableBeforeFullscreenOptions()
    {
        var section = Page("DisplayModesPage").Descendants()
            .Single(item => (string?)item.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "TaskbarModeSection");
        var rows = section.Descendants().Where(item => item.Name.LocalName == "SettingsRow")
            .Select(item => (string?)item.Attribute("Title")).ToList();
        var material = rows.IndexOf("{DynamicResource Loc.DisplayModes.CapsuleBackground.Title}");
        var width = rows.IndexOf("{DynamicResource Loc.Common.Group.MediaBarWidth}");
        var fullscreen = rows.IndexOf("{DynamicResource Loc.DisplayModes.GameCapsule.Title}");
        Assert.IsTrue(material >= 0 && material < width && width < fullscreen);
    }

    [TestMethod]
    public void Bug324_LyricSampleUsesPairedHighlightInkAndRestoresBothOrdinaryTones()
    {
        var page = Page("LyricsPage");
        var samples = page.Descendants()
            .Where(e => (string?)e.Attribute("Style") == "{StaticResource LyricCapsuleSampleStyle}")
            .ToArray();
        Assert.AreEqual(2, samples.Length);
        var lines = samples.SelectMany(e => e.Descendants().Where(child => child.Name.LocalName == "TextBlock")).ToArray();
        Assert.AreEqual(3, lines.Length);
        var second = lines.Single(e => (string?)e.Attribute("Text") == "{Binding ViewModel.Example.SecondRow}");
        StringAssert.Contains((string?)second.Attribute("Visibility"), "Example.ShowSecondRow");
        foreach (var sample in lines)
            Assert.AreEqual("{StaticResource LyricCapsuleTextStyle}", (string?)sample.Attribute("Style"));
        var style = page.Descendants().Single(e => e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == "LyricCapsuleTextStyle"));
        var ink = style.Elements().Single(e => (string?)e.Attribute("Property") == "Foreground");
        Assert.AreEqual("{DynamicResource AfSettingsCapsuleTextBrush}", (string?)ink.Attribute("Value"));
        var hint = lines.SelectMany(e => e.Elements()).Single(e => ((string?)e.Attribute("Text"))?.Contains("InlinePreview") == true);
        Assert.AreEqual("{DynamicResource AfSettingsCapsuleHintBrush}", (string?)hint.Attribute("Foreground"));

        var resources = new ResourceDictionary();
        foreach (bool dark in new[] { false, true })
        {
            SettingsGlassPalette.ApplyWorkspace(resources, Colors.Gray, Colors.Gold, dark, highContrast: true);
            Assert.AreSame(SystemColors.HighlightBrush, resources["AfSettingsCapsuleBrush"]);
            Assert.AreSame(SystemColors.HighlightTextBrush, resources["AfSettingsCapsuleTextBrush"]);
            Assert.AreSame(SystemColors.HighlightTextBrush, resources["AfSettingsCapsuleHintBrush"]);

            SettingsGlassPalette.ApplyWorkspace(resources, Colors.Gray, Colors.Gold, dark, highContrast: false);
            Assert.AreSame(resources["AfSettingsPrimaryTextBrush"], resources["AfSettingsCapsuleTextBrush"]);
            Assert.AreSame(resources["AfSettingsSubtleTextBrush"], resources["AfSettingsCapsuleHintBrush"]);
        }
    }

    [TestMethod]
    public void Bug325_AccentHelpDescribesTheArtworkDefaultAndSystemFallback()
    {
        var mode = AppearanceSettings.Default.AccentColorMode;
        Assert.AreEqual(AccentColorMode.FollowArtwork, mode);
        Assert.AreEqual(Colors.Gold, AccentColorPolicy.ResolveRequested(Colors.Blue, mode, null, Colors.Gold));
        Assert.AreEqual(Colors.Blue, AccentColorPolicy.ResolveRequested(Colors.Blue, mode, null));

        foreach (var (language, artwork, system) in new[]
        {
            (LocalizationLanguage.SimplifiedChinese, "专辑封面", "系统色"),
            (LocalizationLanguage.TraditionalChinese, "專輯封面", "系統色"),
            (LocalizationLanguage.English, "album artwork", "system accent")
        })
        {
            string description = Translations.Get("Appearance.Row.Accent.Description", language);
            StringAssert.Contains(description, artwork);
            StringAssert.Contains(description, system);
            Assert.IsTrue(description.IndexOf(artwork, StringComparison.Ordinal) < description.IndexOf(system, StringComparison.Ordinal));
            StringAssert.Contains(description, "Melos");
        }
    }

    [TestMethod]
    public void Bug326_SpotifySummaryAndStepsRemainDistinctAndUseTheVisibleActions()
    {
        var group = Page("ExtraFeaturesPage").Descendants()
            .Single(e => (string?)e.Attribute("Header") == "{DynamicResource Loc.Media.Spotify.Title}");
        Assert.AreEqual("{DynamicResource Loc.Media.Spotify.Setup}", (string?)group.Attribute("Description"));
        var row = group.Descendants().First(e => e.Name.LocalName == "SettingsRow");
        Assert.AreEqual("{DynamicResource Loc.Media.Spotify.GetClientId}", (string?)row.Attribute("Title"));

        foreach (var language in new[] { LocalizationLanguage.SimplifiedChinese, LocalizationLanguage.TraditionalChinese, LocalizationLanguage.English })
        {
            string Label(string name) => Translations.Get("Media.Spotify." + name, language);
            var summary = Label("Setup");
            StringAssert.Contains(summary, "Premium");
            Assert.AreNotEqual(summary, Label("GetClientId"));
            Assert.AreNotEqual(summary, Label("AuthorizeAndBind"));
            foreach (var help in new[] { Label("SetupHelp"), Label("BundledHelp") })
                Assert.IsFalse(help.Contains("Premium", StringComparison.Ordinal));
            StringAssert.Contains(Label("SetupHelp"), "Web API");
            StringAssert.Contains(Label("BundledHelp"), Label("Connect"));
            StringAssert.Contains(Label("BundledHelp"), Label("Bind"));
            var entries = SettingsSearchIndex.Build(language);
            var first = SettingsSearchPolicy.Search(summary, entries).First();
            Assert.AreEqual("Media.Spotify.Title", first.GroupKey);
            var heading = Label(SpotifyAuthorization.BundledClientId is null ? "GetClientId" : "AuthorizeAndBind");
            var steps = SettingsSearchPolicy.Search(heading, entries).First();
            Assert.AreEqual("Media.Spotify.GetClientId", steps.TargetKey);
            Assert.AreEqual(heading, steps.Title);
        }
    }
}
