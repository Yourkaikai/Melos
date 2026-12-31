using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QuickPanelTests
{
    private static readonly string Source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar"));
    private static readonly string Windows = Path.Combine(Source, "Views", "Windows");
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [TestMethod]
    public void Bug660_QuickLyricsAndMotionUseSeparatePagesWithContextualDotOptions()
    {
        var sheet = XElement.Load(Path.Combine(Windows, "FullPanelPreferencesWindow.xaml"));
        XElement Named(string name) => sheet.Descendants().Single(x => (string?)x.Attribute(Xaml + "Name") == name);
        foreach (string key in new[] { "LyricTimingControl", "LyricDrumCheckBox", "CapsuleNextLineCheckBox", "LyricColorPicker", "AutoLyricColor" })
            Assert.IsTrue(Named(key).Ancestors().Contains(Named("LyricsPage")), key);
        foreach (string key in new[] { "SectionPicker", "MotionSlider", "InterludeChoices", "MelodyChoices", "DotsInLyricLineCheckBox" })
            Assert.IsTrue(Named(key).Ancestors().Contains(Named("ControlsPage")), key);

        foreach (var interlude in Enum.GetValues<PanelMelodyStyle>())
        foreach (var melody in Enum.GetValues<PanelMelodyStyle>())
        {
            var settings = FullPanelPresentationSettings.Default with { InterludeStyle = interlude, MelodyStyle = melody };
            Assert.AreEqual(interlude == PanelMelodyStyle.Dots || melody == PanelMelodyStyle.Dots,
                FullPanelPreferencesWindow.ShowDotPlacement(settings), $"{interlude}, {melody}");
        }
    }

    [STATestMethod]
    public void CapsuleFullscreenClickDoesNotExpandTheCardOrActivateTheSource()
    {
        var control = (TaskBarMediaControl)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(TaskBarMediaControl));
        var fullscreen = 0;
        var expanded = 0;
        var source = 0;
        control.OpenFullscreenLyricsRequested += (_, _) => fullscreen++;
        control.OpenFullPanelRequested += (_, _) => expanded++;
        control.ActivateSourceRequested += (_, _) => source++;
        var execute = typeof(TaskBarMediaControl).GetMethod("ExecutePlayerClickAction",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        foreach (bool cover in new[] { true, false })
        {
            var settings = cover
                ? GlobalInteractionSettings.Default with { ArtworkClickAction = PlayerClickAction.OpenFullscreenLyrics }
                : GlobalInteractionSettings.Default with { TextClickAction = PlayerClickAction.OpenFullscreenLyrics };
            var action = Classes.Services.PlayerClickBindingPolicy.Resolve(settings, artwork: cover);
            Assert.AreEqual(PlayerClickAction.OpenFullPanel, Classes.Services.PlayerClickBindingPolicy.Resolve(settings, artwork: !cover));
            execute.Invoke(control, [action]);
        }
        Assert.AreEqual(2, fullscreen);
        Assert.AreEqual(0, expanded);
        Assert.AreEqual(0, source);

        var taskbar = (TaskbarWindow)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(TaskbarWindow));
        taskbar.MediaControl = control;
        taskbar.PlayerMenu = new ContextMenu();
        typeof(TaskbarWindow).GetMethod("FullscreenLyricsMenuItem_Click",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(taskbar, [taskbar, new RoutedEventArgs()]);
        Assert.AreEqual(3, fullscreen);
        Assert.AreEqual(0, expanded);
        Assert.AreEqual(0, source);
    }

    [STATestMethod]
    public void Bug1416_AppliedCornerExplainsHiddenFinishesAndOnlyAnExplicitExitMovesIt()
    {
        var original = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    TaskbarCornerEnabled = true, CapsuleSolidOpacityPercent = 72,
                    CapsuleRimLightEnabled = true
                }
            };
            var window = (TaskbarWindow)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(TaskbarWindow));
            var bar = window.MediaControl = new TaskBarMediaControl();
            window.PlayerMenu = new ContextMenu();
            window.GameModeMenuItem = new();
            window.CapsuleSpectrumMenuItem = new();
            window.CapsuleFavoriteMenuItem = new();
            window.CapsuleStageMenuItem = new();
            window.LeaveCornerMenuItem = new();
            window.CornerBackgroundMenuItem = new();
            var choice = new Wpf.Ui.Controls.MenuItem();
            window.PlayerMenu.Items.Add(choice);
            void Call(string name, params object[] args) => typeof(TaskbarWindow).GetMethod(name,
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(window, args);
            Call("RefreshCapsuleChoices");
            Assert.AreEqual(Visibility.Collapsed, window.LeaveCornerMenuItem.Visibility,
                "There is no override when the corner is occupied.");
            Call("LeaveCornerMenuItem_Click", window.LeaveCornerMenuItem, new RoutedEventArgs());
            Assert.IsTrue(SettingsManager.Current.TaskbarExperience.TaskbarCornerEnabled);
            bar.SetTaskbarCorner(true);
            foreach (var material in Enum.GetValues<CapsuleBackgroundMode>())
            {
                choice.Tag = material.ToString();
                Call("CapsuleMaterial_Click", choice, new RoutedEventArgs());
                Assert.IsTrue(SettingsManager.Current.TaskbarExperience.TaskbarCornerEnabled);
                Assert.AreEqual(material, SettingsManager.Current.TaskbarExperience.CapsuleBackgroundMode);
                Assert.IsTrue(choice.IsChecked);
                Assert.AreEqual(Visibility.Visible, window.LeaveCornerMenuItem.Visibility);
            }
            var hidden = SettingsManager.Current.TaskbarExperience;
            Assert.IsFalse(window.CornerBackgroundMenuItem.IsChecked);
            window.CornerBackgroundMenuItem.IsChecked = true;
            Call("CornerBackgroundMenuItem_Click", window.CornerBackgroundMenuItem, new RoutedEventArgs());
            Assert.AreEqual(hidden with { ShowCornerBackground = true }, SettingsManager.Current.TaskbarExperience);
            Assert.IsFalse(bar.CornerHidesBackground);
            var saved = SettingsManager.Current.TaskbarExperience;
            Call("LeaveCornerMenuItem_Click", window.LeaveCornerMenuItem, new RoutedEventArgs());
            Assert.AreEqual(saved with { TaskbarCornerEnabled = false }, SettingsManager.Current.TaskbarExperience);
            Call("RefreshCapsuleChoices");
            Assert.AreEqual(Visibility.Collapsed, window.LeaveCornerMenuItem.Visibility);
            Assert.AreEqual(Visibility.Collapsed, window.CornerBackgroundMenuItem.Visibility);
        }
        finally { SettingsManager.Current = original; }
    }

    [TestMethod]
    public void Bug595_OnlyShiftAndPointerBypassTheCapsuleMenu()
    {
        const System.Windows.Input.ModifierKeys shift = System.Windows.Input.ModifierKeys.Shift;
        Assert.IsTrue(TaskbarWindow.OpensSettingsDirectly(false, shift));
        Assert.IsFalse(TaskbarWindow.OpensSettingsDirectly(false, shift, useMenu: true));
        Assert.IsFalse(TaskbarWindow.OpensSettingsDirectly(false, System.Windows.Input.ModifierKeys.None));
        Assert.IsFalse(TaskbarWindow.OpensSettingsDirectly(true, shift));
        Assert.IsFalse(TaskbarWindow.OpensSettingsDirectly(false, shift | System.Windows.Input.ModifierKeys.Control));
    }

    [TestMethod]
    public void Bug599_RecognitionHasItsOwnSlotAndOnlyOpensThePublicSite()
    {
        var menu = XElement.Load(Path.Combine(Windows, "TaskbarWindow.xaml"));
        XElement Item(string name) => menu.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == name);
        var action = Item("IdentifySongMenuItem");
        Assert.AreEqual("ContextMenu", action.Parent!.Name.LocalName);
        Assert.AreEqual("2", (string?)action.Attribute("Grid.Column"));
        Assert.AreEqual("2", (string?)Item("FullscreenLyricsMenuItem").Attribute("Grid.ColumnSpan"));
        Assert.AreNotEqual((string?)action.Attribute("Grid.Row"), (string?)Item("QuickOpenMenuItem").Attribute("Grid.Row"));
        var source = File.ReadAllText(Path.Combine(Windows, "TaskbarWindow.xaml.cs"));
        var start = source.IndexOf("private async void IdentifySongMenuItem_Click(", StringComparison.Ordinal);
        var handler = source[start..source.IndexOf("private void OpenFullPanelMenuItem_Click", start, StringComparison.Ordinal)];
        StringAssert.Contains(handler, "ExternalLinkLauncher.TryOpen(\"https://www.shazam.com/zh\")");
        Assert.IsFalse(handler.Contains("Capture", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void GameModeIsOneCheckableActionInBothContextMenus()
    {
        foreach (var (window, item) in new[] { ("TaskbarWindow", "GameModeMenuItem"), ("MainWindow", "TrayGameModeMenuItem") })
        {
            var markup = XElement.Load(Path.Combine(Windows, window + ".xaml"));
            var entry = markup.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == item);
            Assert.AreEqual("ContextMenu", entry.Parent!.Name.LocalName);
            Assert.AreEqual("True", (string?)entry.Attribute("IsCheckable"));
            Assert.AreEqual(item + "_Click", (string?)entry.Attribute("Click"));
            Assert.AreEqual("{DynamicResource Loc.DisplayModes.GameCapsule.Mode.Title}", (string?)entry.Attribute("Header"));
            var source = File.ReadAllText(Path.Combine(Windows, window + ".xaml.cs"));
            StringAssert.Contains(source, $"SettingsManager.SetGameMode({item}.IsChecked)");
        }
    }

    [TestMethod]
    public void CapsuleFullscreenIsAvailableOnBothClickTargetsAndTheQuickMenu()
    {
        var settings = XElement.Load(Path.Combine(Source, "Views", "Pages", "InteractionPage.xaml"));
        foreach (var key in new[] { "ArtworkClickPicker", "TextClickPicker" })
        {
            var picker = settings.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == key);
            Assert.AreEqual(1, picker.Elements().Count(e => (string?)e.Attribute("Tag") == "{x:Static settings:PlayerClickAction.OpenFullscreenLyrics}"));
        }
        var menu = XElement.Load(Path.Combine(Windows, "TaskbarWindow.xaml"));
        var item = menu.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == "FullscreenLyricsMenuItem");
        Assert.AreEqual("ContextMenu", item.Parent!.Name.LocalName);
        Assert.AreEqual("FullscreenLyricsMenuItem_Click", (string?)item.Attribute("Click"));
    }

    [TestMethod]
    public void Bug466_WindowsAndPopupTemplatesUseGrayAntialiasing()
    {
        foreach (var path in Directory.GetFiles(Windows, "*.xaml"))
        {
            var root = XElement.Load(path);
            Assert.AreEqual("Grayscale", (string?)root.Attribute("TextOptions.TextRenderingMode"), path);
            Assert.AreEqual("Ideal", (string?)root.Attribute("TextOptions.TextFormattingMode"), path);
            Assert.IsFalse(root.DescendantsAndSelf().Attributes("RenderOptions.ClearTypeHint")
                .Any(a => a.Value == "Enabled"), path);
        }

        foreach (var name in new[] { "PopupGlassResources", "HiFiPanelResources", "SettingsAppearanceResources" })
        {
            var root = XElement.Load(Path.Combine(Source, "Resources", name + ".xaml"));
            var modes = root.Descendants().Where(x => (string?)x.Attribute("Property") == "TextOptions.TextRenderingMode");
            Assert.IsTrue(modes.Any() && modes.All(x => (string?)x.Attribute("Value") == "Grayscale"), name);
            Assert.IsFalse(root.Descendants().Any(x => (string?)x.Attribute("Property") == "RenderOptions.ClearTypeHint"
                && (string?)x.Attribute("Value") == "Enabled"), name);
        }
    }

    [STATestMethod]
    public void Bug466_AllThreeBundledFacesCoverBothChineseTranslations()
    {
        var tables = Path.Combine(Source, "Classes", "Services", "Localization", "Strings");
        var han = new[] { "StringsZhHans.cs", "StringsZhHant.cs" }
            .SelectMany(file => File.ReadAllText(Path.Combine(tables, file)))
            .Where(c => c is >= '\u3400' and <= '\u9fff').Distinct().ToArray();
        Assert.IsTrue(han.Length > 0);
        foreach (string weight in new[] { "Regular", "Medium", "Bold" })
        {
            var face = new GlyphTypeface(new Uri(Path.Combine(Source, "Resources", "Fonts", $"NotoSansSC-{weight}.otf")));
            var missing = han.Where(ch => !face.CharacterToGlyphMap.TryGetValue(ch, out var id) || id == 0);
            Assert.AreEqual("", string.Concat(missing), weight);
        }
    }

    [STATestMethod]
    public void Bug475_ChineseTokenAdvancesAndHighlightShareTheSameWidthAfterScaling()
    {
        var uri = new Uri(Path.Combine(Source, "Resources", "Fonts") + Path.DirectorySeparatorChar);
        var family = new FontFamily(uri, "./#Noto Sans SC");
        const string text = "想太多其实可以简单又轻松";
        var panel = new KineticLyricPresenter { LyricFontFamily = family };
        var root = new Grid { UseLayoutRounding = true, Children = { panel } };
        panel.SetLine(text, false);
        panel.SetProgress(0.63, true, false, 0);
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2, 1 })
        {
            VisualTreeHelper.SetRootDpi(root, new DpiScale(scale, scale));
            var size = new Size(360, 48);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            var tokens = FindTokens(panel)!;
            Assert.AreEqual(text.Length, tokens.Children.Count);
            Assert.AreEqual(panel.CurrentLineWidth, tokens.Children.Cast<TextBlock>().Sum(t => t.DesiredSize.Width),
                0.03, $"DPI scale {scale}");
            Assert.AreEqual(0.63, panel.Progress);
            Assert.IsTrue(root.UseLayoutRounding);
        }

        var changed = new FontFamily("Segoe UI");
        panel.LyricFontFamily = changed;
        Assert.IsFalse(panel.IsMeasureValid);
        root.UpdateLayout();
        Assert.AreEqual(changed, ((TextBlock)FindTokens(panel)!.Children[0]).FontFamily);
        Assert.AreEqual(0.63, panel.Progress);

        static StackPanel? FindTokens(DependencyObject element)
        {
            if (element is StackPanel tokens) return tokens;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                if (FindTokens(VisualTreeHelper.GetChild(element, i)) is { } found) return found;
            return null;
        }
    }

    [TestMethod]
    public void Bug475_TransparentChineseSurfacesKeepSmoothGrayscaleStrokes()
    {
        foreach (var path in Directory.GetFiles(Windows, "*.xaml"))
            Assert.AreEqual("Animated", (string?)XElement.Load(path).Attribute("TextOptions.TextHintingMode"), path);
    }

    [STATestMethod]
    public void Bug467_InitiallyHiddenSwitchUsesItsSavedValueWhenTheTemplateAppears()
    {
        // Use the real thumb and track, without showing a window or running application startup.
        var sheet = XElement.Load(Path.Combine(Windows, "FullPanelPreferencesWindow.xaml"));
        var style = sheet.Descendants().Single(x => (string?)x.Attribute(Xaml + "Key") == "PanelToggle");
        var template = new XElement(style.Descendants().Single(x => x.Name.LocalName == "ControlTemplate"));
        template.SetAttributeValue(XNamespace.Xmlns + "x", Xaml.NamespaceName);
        var knob = template.Descendants().Single(x => (string?)x.Attribute(Xaml + "Name") == "SwitchKnob");
        Assert.AreEqual("SwitchKnob_Loaded", (string?)knob.Attribute("Loaded"));
        knob.Attribute("Loaded")!.Remove();
        var box = new CheckBox { IsChecked = true, Template = (ControlTemplate)XamlReader.Parse(template.ToString()) };
        box.ApplyTemplate();
        var thumb = (Grid)box.Template.FindName("SwitchKnob", box);
        var track = (Border)box.Template.FindName("SwitchOnTrack", box);
        foreach (bool enabled in new[] { true, false, true })
        {
            box.IsChecked = enabled;
            FullPanelPreferencesWindow.RenderSwitch(box, transition: false);
            Assert.AreEqual(enabled ? 14d : 0d, ((TranslateTransform)thumb.RenderTransform).X);
            Assert.AreEqual(enabled ? 1d : 0d, track.Opacity);
        }
    }

    [STATestMethod]
    public void Bug467_EveryMaterialAndMelodyChoiceHasADistinctVisibleSketch()
    {
        var bar = XElement.Load(Path.Combine(Windows, "TaskbarWindow.xaml"));
        var actions = bar.Descendants().Where(x => (string?)x.Attribute("Style") == "{StaticResource MaterialAction}");
        var names = actions.Select(x => (string?)x.Attribute("Tag")).ToArray();
        CollectionAssert.AreEquivalent(Enum.GetNames<CapsuleBackgroundMode>(), names);
        var desktop = new PlayerSketch { Kind = PlayerSketchKind.Desktop, MaxHeight = 45 };
        desktop.Measure(new Size(140, double.PositiveInfinity));
        desktop.Arrange(new Rect(0, 0, 140, 45));
        Assert.AreEqual(45d, desktop.ActualHeight);

        var previews = new List<byte[]>();
        foreach (var name in names.Concat(Enum.GetNames<PanelMelodyStyle>()))
        {
            var sketch = new PlayerSketch { Kind = Enum.Parse<PlayerSketchKind>(name!) };
            sketch.Measure(new Size(46, 22));
            sketch.Arrange(new Rect(0, 0, 46, 22));
            var bitmap = new RenderTargetBitmap(46, 22, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(sketch);
            var pixels = new byte[46 * 22 * 4];
            bitmap.CopyPixels(pixels, 46 * 4, 0);
            Assert.IsTrue(pixels.Any(b => b != 0), name);
            Assert.IsFalse(previews.Any(previous => previous.SequenceEqual(pixels)), name);
            previews.Add(pixels);
        }
    }
}
