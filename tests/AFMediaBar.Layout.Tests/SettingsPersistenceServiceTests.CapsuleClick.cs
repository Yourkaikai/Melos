using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    [TestMethod]
    public void Bug1441_OldAndInvalidClickOptionsKeepPreviouslyInertAreasDisabled()
    {
        var old = JsonSerializer.Deserialize<GlobalInteractionSettings>("""{"ArtworkClickAction":1,"TextClickAction":0}""");
        Assert.IsTrue(old.CloseOnSecondClick && !old.WholeCapsuleClick && !old.OpenPlayerOnCoverClick);
        Assert.AreEqual(PlayerClickAction.Disabled, old.GapAction);
        Assert.AreEqual(PlayerClickAction.Disabled, old.SpectrumAction);
        Assert.AreEqual(PlayerClickAction.OpenFullPanel, old.CapsuleAction);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), """
            {"schemaVersion":2,"settings":{"interaction":{"artworkClickAction":"ActivateSource",
            "textClickAction":"TogglePlayPause","gapAction":"retired","spectrumAction":1234}}}
            """);
        using var storage = new SettingsPersistenceService(_directory);
        storage.Initialize();
        Assert.AreEqual(GlobalInteractionSettings.Default with
        {
            ArtworkClickAction = PlayerClickAction.ActivateSource, TextClickAction = PlayerClickAction.TogglePlayPause
        }, SettingsManager.Current.Interaction);
    }

    [TestMethod]
    public void Bug1441_ClickOptionsPersistAndResetWithoutChangingTheTrayOrDiscardingSplitBindings()
    {
        using var localization = new LocalizationService();
        var view = new InteractionViewModel(localization, new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService());
        GlobalInteractionSettings configured;
        using (var store = new SettingsPersistenceService(_directory))
        {
            store.Initialize();
            view.OpenPlayerOnCoverClick = true;
            view.TextClickAction = PlayerClickAction.OpenFullscreenLyrics;
            view.ArtworkClickAction = PlayerClickAction.ActivateSource;
            view.SpectrumAction = PlayerClickAction.TogglePlayPause;
            view.GapAction = PlayerClickAction.Disabled;
            view.CloseOnSecondClick = false;
            SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { FullLayerEnabled = false };
            Assert.IsTrue(view.PanelDisabled);
            view.WholeCapsuleClick = true;
            Assert.IsFalse(view.PanelDisabled);
            Assert.IsFalse(view.SeparateClicks);
            Assert.AreEqual(Translations.Get("Common.OpenFullPanel"), view.TextClickPreview);
            Assert.AreEqual(Translations.Get("Interaction.CoverPlayer.Preview"), view.CoverClickPreview);
            view.CapsuleAction = PlayerClickAction.Disabled;
            configured = SettingsManager.Current.Interaction;
            store.Flush();
        }
        SettingsManager.ResetAll();
        using var loaded = new SettingsPersistenceService(_directory);
        loaded.Initialize();
        Assert.AreEqual(configured, SettingsManager.Current.Interaction);
        Assert.AreEqual(GlobalInteractionSettings.Default.TrayClickAction, view.TrayClickAction);
        view.WholeCapsuleClick = false;
        Assert.IsTrue(view.SeparateClicks);
        Assert.AreEqual(PlayerClickAction.OpenFullscreenLyrics, view.TextClickAction);
        Assert.AreEqual(PlayerClickAction.ActivateSource, view.ArtworkClickAction);
        Assert.AreEqual(PlayerClickAction.TogglePlayPause, view.SpectrumAction);
        view.ResetInteraction();
        Assert.AreEqual(GlobalInteractionSettings.Default, SettingsManager.Current.Interaction);
    }

    [STATestMethod]
    public void Bug1441_ClickControlsUseTheActualTranslatedRowsAt192Dpi()
    {
        var page = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Pages/InteractionPage.xaml"));
        var elements = page.Descendants().Where(e => e.Name.LocalName == "SettingsRow" &&
            ((string?)e.Attribute("Title"))?.Contains("Loc.Interaction.Row.") == true)
            .SkipWhile(e => !e.Attribute("Title")!.Value.Contains("CoverPlayer.Title"))
            .TakeWhile(e => !e.Attribute("Title")!.Value.Contains("CapsuleTrackPreview.Title")).ToList();
        Assert.AreEqual(8, elements.Count);
        foreach (var element in elements)
        {
            var key = element.Attribute("Title")!.Value.Split("Loc.")[1].TrimEnd('}');
            Assert.AreEqual("Common.Group.InAppRestLayer", SettingsSearchIndex.FindTarget(key)?.GroupKey, key);
        }

        // Parse the production rows, including bindings, styles and selection values, without opening Settings.
        var markup = string.Join("\n", elements).Replace("clr-namespace:AFMediaBar.Components", "clr-namespace:AFMediaBar.Components;assembly=AFMediaBar");
        Border CreateHost() => (Border)XamlReader.Parse($$"""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml"
                    xmlns:settings="clr-namespace:AFMediaBar.Classes.Settings;assembly=AFMediaBar"
                    UseLayoutRounding="True" Width="490" Padding="18,10">
              <Border.Resources>
                <ResourceDictionary>
                  <ResourceDictionary.MergedDictionaries>
                    <ResourceDictionary Source="/AFMediaBar;component/Resources/SettingsComponentResources.xaml" />
                  </ResourceDictionary.MergedDictionaries>
                  <BooleanToVisibilityConverter x:Key="AfBooleanToVisibilityConverter" />
                  <Style TargetType="ComboBox" BasedOn="{StaticResource AfSettingsSelectStyle}" />
                  <Style TargetType="ComboBoxItem" BasedOn="{StaticResource AfSettingsSelectItemStyle}" />
                </ResourceDictionary>
              </Border.Resources>
              <StackPanel>{{markup}}</StackPanel>
            </Border>
            """);
        using var language = new LocalizationService();
        var view = new InteractionViewModel(language, new FakeDisplayMonitorService(), new TaskbarLengthConstraintsService());
        foreach (var locale in Enum.GetValues<LocalizationLanguage>())
        foreach (var dark in new[] { false, true })
        foreach (var whole in new[] { false, true })
        {
            var host = CreateHost();
            var rows = ((StackPanel)host.Child).Children.OfType<SettingsRow>().ToArray();
            var surface = dark ? Color.FromRgb(32, 32, 32) : Color.FromRgb(246, 246, 246);
            host.Background = new SolidColorBrush(surface);
            SettingsGlassPalette.ApplyWorkspace(host.Resources, surface, Colors.SteelBlue, dark, false);
            foreach (string key in Translations.Keys.Where(key => key.StartsWith("Interaction.") || key.StartsWith("Common.")
                         || key == "Panel.Utility.FullscreenLyrics"))
                host.Resources["Loc." + key] = Translations.Get(key, locale);
            view.OpenPlayerOnCoverClick = whole;
            view.WholeCapsuleClick = whole;
            view.ArtworkClickAction = PlayerClickAction.ActivateSource;
            view.CapsuleAction = PlayerClickAction.OpenFullscreenLyrics;
            host.DataContext = new { ViewModel = view };
            VisualTreeHelper.SetRootDpi(host, new DpiScale(2, 2));
            host.Measure(new Size(host.Width, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            host.UpdateLayout();
            var visible = rows.Where(row => row.Visibility == Visibility.Visible).ToArray();
            Assert.AreEqual(whole ? 4 : 7, visible.Length);
            foreach (var row in visible)
            {
                var label = (TextBlock)row.Template.FindName("RowTitle", row);
                var editor = (FrameworkElement)row.Content;
                Assert.IsTrue(label.ActualWidth > 0 && label.ActualHeight > 0 && editor.ActualWidth > 0, row.Title);
                Assert.IsFalse(string.IsNullOrWhiteSpace(row.Title) || row.Title.StartsWith("Interaction."), row.Title);
                Rect Bounds(FrameworkElement e) => e.TransformToAncestor(row).TransformBounds(new Rect(e.RenderSize));
                Assert.IsFalse(Bounds(label).IntersectsWith(Bounds(editor)), row.Title);
                Assert.IsTrue(Bounds(editor).Right <= row.ActualWidth + 1, row.Title);
                if (editor is ComboBox box)
                {
                    Assert.AreEqual(5, box.Items.Count);
                    Assert.IsTrue(box.SelectedItem is ComboBoxItem { Content: string { Length: > 0 } }, row.Title);
                }
            }
            if (Environment.GetEnvironmentVariable("MELOS_AUDIT_VISUALS") is not { Length: > 0 } output) continue;
            Directory.CreateDirectory(output);
            var image = new RenderTargetBitmap(980, (int)Math.Ceiling(host.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            image.Render(host);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            string state = whole ? "whole" : "split";
            using var stream = File.Create(Path.Combine(output, $"capsule-click-{locale}-{(dark ? "dark" : "light")}-{state}.png"));
            png.Save(stream);
        }
    }
}
