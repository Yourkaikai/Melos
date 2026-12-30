using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ToggleSwitch = Wpf.Ui.Controls.ToggleSwitch;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    [STATestMethod]
    public void IdleBrowserRequiresItsOwnPermissionAndRetainsTheSourceList()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), """
            {"schemaVersion":2,"settings":{"smtcSourceFilter":{"enabled":true,
            "allowedSourceIds":["Chrome.exe"],"allowOtherMediaSources":true}}}
            """);
        using (var store = new SettingsPersistenceService(_directory))
        {
            store.Initialize();
            WithMediaSettings((vm, _) =>
            {
                SetDetectedSources(vm);
                Assert.IsTrue(vm.AllowOtherMediaSources);
                Assert.IsFalse(vm.AutoFollowBrowserWhenIdle);
                vm.AutoFollowBrowserWhenIdle = true;
                Assert.IsTrue(vm.AutoFollowBrowserWhenIdle);
                Assert.AreEqual(Translations.Format("Media.SourceList.AutoName", "Google Chrome"), vm.SourceListSummary);
                Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed("MSEdge", SettingsManager.Current.SmtcSourceFilter));
            });
        }
        SettingsManager.Replace(new AppSettings());
        using var reloaded = new SettingsPersistenceService(_directory);
        reloaded.Initialize();
        WithMediaSettings((vm, _) =>
        {
            Assert.IsTrue(vm.AutoFollowBrowserWhenIdle);
            Assert.AreEqual(Translations.Get("Media.IdleBrowser.Description"), vm.IdleBrowserDescription);
            vm.AllowOtherMediaSources = false;
            Assert.AreEqual(Translations.Get("Media.IdleBrowser.Off"), vm.IdleBrowserDescription);
            vm.AutoFollowBrowserWhenIdle = true;
            Assert.IsFalse(vm.AutoFollowBrowserWhenIdle);
            vm.AllowOtherMediaSources = true;
            Assert.IsFalse(vm.AutoFollowBrowserWhenIdle);
            CollectionAssert.AreEqual(new[] { "Chrome.exe" }, Allowed());
        });
    }

    [TestMethod]
    public void IdleBrowserDebouncesEntryButYieldsImmediatelyToPlayingMusic()
    {
        TimeSpan grace = TimeSpan.FromSeconds(1);
        var idle = new MediaAutoSwitchSignals(true, false, false, false, false, true, true, grace, grace);
        MediaAutoSwitchDecision Tab(MediaAutoSwitchSignals s) => MediaAutoSwitchPolicy.ResolveWithIdleBrowser(s, true);
        Assert.AreEqual(MediaAutoSwitchDecision.WaitForGrace, Tab(idle with { ReplacementMatchesPending = false }));
        Assert.AreEqual(MediaAutoSwitchDecision.WaitForGrace, Tab(idle with { SincePending = grace / 2 }));
        Assert.AreEqual(MediaAutoSwitchDecision.Switch, Tab(idle));
        Assert.AreEqual(MediaAutoSwitchDecision.Switch, Tab(idle with { CurrentExists = false }));
        Assert.AreEqual(MediaAutoSwitchDecision.Stay, Tab(idle with { CurrentIsPlaying = true }));
        Assert.AreEqual(MediaAutoSwitchDecision.Stay, Tab(idle with { IsManualSelection = true }));
        var playingTab = idle with { CurrentIsBrowserSource = true, CurrentIsPlaying = true, ReplacementMatchesPending = false };
        Assert.AreEqual(MediaAutoSwitchDecision.Stay, Tab(playingTab));
        Assert.AreEqual(MediaAutoSwitchDecision.Switch, MediaAutoSwitchPolicy.ResolveWithIdleBrowser(playingTab, false));
        Assert.AreEqual(MediaAutoSwitchDecision.Stay, MediaAutoSwitchPolicy.ResolveWithIdleBrowser(
            playingTab with { IsManualSelection = true }, false));
    }

    [TestMethod]
    public void IdleBrowserLeavesDedicatedPlayersAndUnknownApplicationsOutOfItsFallback()
    {
        foreach (var id in new[] { "Chrome.exe", @"C:\Program Files\Google\Chrome\chrome.exe", "MSEdge",
                 "Microsoft.MicrosoftEdge_8wekyb3d8bbwe!MicrosoftEdge", "308046B0AF4A39CB", "firefox", "Brave.exe" })
            Assert.IsTrue(MediaSourceKindPolicy.CanFollowBrowser(id), id);
        foreach (var id in new[] { "NotChrome.exe", "Operation.exe", "QuarkCloudDrive", "quarkbrowser.exe", "Chrome.TikTok",
                 "Chrome._crx_cinhimbnkkaeohfgghhklpknlkffjgod", "open.spotify", "VLC", "QQMusic.exe", "douyin", "random" })
            Assert.IsFalse(MediaSourceKindPolicy.CanFollowBrowser(id), id);
    }

    [STATestMethod]
    public void IdleBrowserSettingUsesTheSourceGroupAndFitsAtDoubleDpi()
    {
        var page = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Pages/ExtraFeaturesPage.xaml"));
        var toggle = page.Descendants().Single(el => ((string?)el.Attribute("IsChecked"))?.Contains("AutoFollowBrowserWhenIdle") == true);
        var owningRow = toggle.Ancestors().Single(el => el.Name.LocalName == "SettingsRow");
        StringAssert.Contains((string)owningRow.Attribute("IsEnabled")!, "AllowOtherMediaSources");
        Assert.IsNotNull(SettingsSearchIndex.FindTarget("Media.IdleBrowser.Title"));
        foreach (var language in Enum.GetValues<LocalizationLanguage>())
        foreach (var dark in new[] { true, false })
        {
            var stack = new StackPanel();
            var background = dark ? Color.FromRgb(32, 32, 32) : Color.FromRgb(246, 246, 246);
            var host = new Border { Child = stack, Padding = new Thickness(18, 10, 18, 10),
                Background = new SolidColorBrush(background), Width = 490 };
            host.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/AFMediaBar;component/Resources/SettingsComponentResources.xaml", UriKind.Relative)
            });
            SettingsGlassPalette.ApplyWorkspace(host.Resources, background, Colors.SteelBlue, dark, false);
            foreach (var key in new[] { "Media.AllowOtherSources", "Media.IdleBrowser" })
            {
                var control = new ToggleSwitch { IsChecked = key == "Media.AllowOtherSources" || dark,
                    Style = (Style)host.FindResource("AfSettingsToggleStyle") };
                stack.Children.Add(new SettingsRow { Title = Translations.Get(key + ".Title", language),
                    Description = Translations.Get(key + ".Description", language), Content = control });
            }
            host.Measure(new Size(490, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            host.UpdateLayout();
            foreach (SettingsRow row in stack.Children)
            {
                Assert.IsFalse(row.Title.StartsWith("Media.", StringComparison.Ordinal));
                var description = (TextBlock)row.Template.FindName("RowDescription", row);
                var control = (ToggleSwitch)row.Content;
                Assert.IsTrue(description.ActualHeight > 0 && control.ActualWidth > 0);
                Assert.IsTrue(description.TranslatePoint(new Point(description.ActualWidth, 0), row).X <=
                              control.TranslatePoint(new Point(0, 0), row).X);
            }
            if (Environment.GetEnvironmentVariable("MELOS_AUDIT_VISUALS") is not { } output) continue;
            var image = new RenderTargetBitmap(980, (int)Math.Ceiling(host.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            image.Render(host);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            Directory.CreateDirectory(output);
            using var stream = File.Create(Path.Combine(output, $"idle-browser-{language}-{dark}.png"));
            png.Save(stream);
        }
    }
}
