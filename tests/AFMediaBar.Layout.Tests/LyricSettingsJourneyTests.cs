using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Automation;
using System.Windows.Controls;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Views.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LyricSettingsJourneyTests
{
    [TestMethod]
    public void Bug264_WheelSearchOnlyOffersTrackSkippingOnTheCapsule()
    {
        foreach (var language in Enum.GetValues<LocalizationLanguage>())
        {
            var entries = SettingsSearchIndex.Build(language);
            foreach (var query in new[] { "鼠标滚轮", "滑鼠滾輪", "滚轮控制", "滾輪控制", "mouse wheel", "scroll wheel" })
                CollectionAssert.AreEquivalent(new[] { "Common.Group.InAppRestLayer", "Common.TrayIcon" },
                    SettingsSearchPolicy.Search(query, entries).Where(hit => hit.TargetKey == "Interaction.Wheel.Primary.Title")
                        .Select(hit => hit.GroupKey).ToArray(), query);
            foreach (var query in new[] { "滚轮切歌", "滾輪切歌", "scroll to skip" })
                Assert.AreEqual("Common.Group.InAppRestLayer", SettingsSearchPolicy.Search(query, entries).Single().GroupKey, query);
            foreach (var query in new[] { "托盘滚轮切歌", "托盘 滚轮 切歌", "托盤滾輪切歌", "tray wheel skip" })
                Assert.IsFalse(SettingsSearchPolicy.Search(query, entries).Any(hit => hit.GroupKey == "Common.TrayIcon"), query);
            Assert.AreEqual("Common.TrayIcon", SettingsSearchPolicy.Search("托盘滚轮音量", entries).First().GroupKey);
        }
    }

    [STATestMethod]
    public void Bug265_CapsuleShowsTheCorrectAlignmentAndTheLocalSampleStillShowsLyricsWhenDisabled()
    {
        var previous = SettingsManager.Current.Clone();
        try
        {
            SettingsManager.Replace(new AppSettings());
            using var loc = new LocalizationService();
            var vm = new LyricsViewModel(loc);
            var changed = new HashSet<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            vm.TextAlignment = LyricsTextAlignment.Right;
            Assert.IsTrue(changed.Contains(nameof(vm.LyricPreviewAlignment)));
            foreach (var mode in Enum.GetValues<LyricsLanguageMode>())
            {
                vm.LanguageMode = mode;
                vm.CapsuleNextLinePreviewEnabled = true;
                vm.LyricsEnabled = true;
                var expected = mode == LyricsLanguageMode.TranslationFirst ? vm.Example.Translation : vm.Example.Primary;
                Assert.AreEqual(expected, vm.Example.Capsule);
                Assert.AreEqual("Right", vm.CapsulePreviewAlignment);
                Assert.IsTrue(vm.Example.InlinePreview.EndsWith(vm.Example.Next, StringComparison.Ordinal));
                if (mode == LyricsLanguageMode.Bilingual)
                {
                    vm.TwoLineLyricsEnabled = true;
                    Assert.IsTrue(vm.Example.ShowSecondRow);
                    Assert.AreEqual(vm.Example.Translation, vm.Example.SecondRow);
                    Assert.AreEqual(string.Empty, vm.Example.InlinePreview);
                    vm.TwoLineLyricsEnabled = false;
                    Assert.IsFalse(vm.Example.ShowSecondRow);
                    Assert.IsFalse(string.IsNullOrEmpty(vm.Example.InlinePreview));
                }
                var lyric = vm.Example.Primary;
                vm.LyricsEnabled = false;
                Assert.AreEqual(lyric, vm.Example.Primary);
                Assert.AreNotEqual(lyric, vm.Example.Capsule);
                Assert.AreEqual(string.Empty, vm.Example.InlinePreview);
                foreach (var title in Enum.GetValues<TaskbarMediaTextAlignment>())
                {
                    SettingsManager.SetTaskbarExperienceSettings(SettingsManager.Current.TaskbarExperience with { MediaTextAlignment = title });
                    Assert.AreEqual(title.ToString(), vm.CapsulePreviewAlignment);
                    Assert.AreEqual("Right", vm.LyricPreviewAlignment);
                }
            }
            changed.Clear();
            var reset = SettingsManager.Current.Clone();
            reset.TaskbarExperience = reset.TaskbarExperience with { MediaTextAlignment = TaskbarMediaTextAlignment.Left };
            SettingsManager.Replace(reset, SettingsResetScope.DisplayModes);
            Assert.IsTrue(changed.Contains(nameof(vm.CapsulePreviewAlignment)));
            Assert.AreEqual("Left", vm.CapsulePreviewAlignment);
            changed.Clear();
            reset.LyricsTextAlignment = LyricsTextAlignment.Center;
            SettingsManager.Replace(reset);
            Assert.IsTrue(changed.Contains(nameof(vm.LyricPreviewAlignment)));
            Assert.AreEqual("Center", vm.LyricPreviewAlignment);
        }
        finally { SettingsManager.Replace(previous); }
    }

    [TestMethod]
    public void Bug266_MoreLyricOptionsMatchTheSingleLineTaskbar()
    {
        foreach (var language in Enum.GetValues<LocalizationLanguage>())
        {
            var entries = SettingsSearchIndex.Build(language);
            var fields = entries.Where(x => x.GroupKey == "Settings.Lyrics.MoreDisplay" && x.TargetKey.Length > 0);
            CollectionAssert.AreEquivalent(new[] { "Lyrics.Row.UnsungOpacity.Title", "Lyrics.Row.InfoLines.Title" },
                fields.Select(x => x.TargetKey).ToArray());
            foreach (var query in new[] { "多行显示", "多行顯示", "multiple lines" })
                Assert.IsFalse(SettingsSearchPolicy.Search(query, entries).Any(hit => hit.GroupKey == "Settings.Lyrics.MoreDisplay"));
        }
    }

    [TestMethod]
    public void Bug1383_EveryEmptyResultHasAnExplanationInEachLanguage()
    {
        foreach (var language in Enum.GetValues<LocalizationLanguage>())
        {
            var prompt = Translations.Get("Lyrics.Sources.Callout", language);
            StringAssert.Contains(prompt, Translations.Get("Lyrics.Choose.Open", language));
            foreach (var reason in Enum.GetValues<LyricsEmptyReason>())
            {
                string key = "Lyrics.Choose." + reason;
                string message = Translations.Get(key, language);
                Assert.IsFalse(string.IsNullOrWhiteSpace(message));
                Assert.AreNotEqual(key, message);
            }
        }
    }

    [TestMethod]
    public void Bug270_LyricSourcesCanBeReorderedSkippedOrPromotedByThePlayer()
    {
        ILyricsProvider[] providers = [new OfflineProvider(LyricsSourceCatalog.QQMusic), new OfflineProvider(LyricsSourceCatalog.Kugou)];
        var order = new LyricsSourceSettings([LyricsSourceCatalog.Kugou, LyricsSourceCatalog.QQMusic]);
        Assert.AreEqual(LyricsSourceCatalog.Kugou, LyricsSourcePolicy.ResolveActive(providers, order).First().SourceName);
        Assert.AreEqual(LyricsSourceCatalog.QQMusic, LyricsSourcePolicy.ResolveActive(providers, order, "QQMusic.exe").First().SourceName);
        Assert.AreEqual(LyricsSourceCatalog.Kugou, LyricsSourcePolicy.ResolveActive(providers,
            new LyricsSourceSettings([LyricsSourceCatalog.Kugou]), "QQMusic.exe").Single().SourceName);
        Assert.AreEqual(0, LyricsSourcePolicy.ResolveActive(providers, new LyricsSourceSettings([]), "QQMusic.exe").Count);
        foreach (var language in Enum.GetValues<LocalizationLanguage>())
            Assert.IsFalse(Translations.Get("Lyrics.Sources.Callout", language).Contains("QQ", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class OfflineProvider(string name) : ILyricsProvider
    {
        public string SourceName => name;
        public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken) => throw new AssertFailedException();
    }

    [STATestMethod]
    public void Bug271_SearchRevealsThePlayerPrerequisiteAndFocusesTheLink()
    {
        const string key = "Lyrics.SodaShare.Title";
        var input = new TextBox();
        AutomationProperties.SetName(input, Translations.Get(key));
        var card = new Border { Child = new StackPanel { Children = { new TextBlock(), new Button(), input } } };
        var group = new SettingsGroup { Content = card };
        var result = SettingsSearchLocator.Locate(group, SettingsSearchIndex.FindTarget(key)!.Value);
        Assert.AreSame(card, result.Anchor);
        Assert.AreSame(input, result.Focus);
        Assert.IsNull(result.Notice);
        // If the help text alone fills the viewport, keep the input accessible.
        var offset = SettingsGroupScrollPolicy.ResolveSearchOffset(100, 220, 34, 8, 90, 1000);
        Assert.IsTrue(offset <= 220 && offset + 90 >= 254);
    }

    [STATestMethod]
    public void Bug271_ShareLinkDistinguishesWrongPlayerFromMissingTrackLength()
    {
        const BindingFlags privateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        static void Inject(object instance, string name, object value) =>
            instance.GetType().GetField(name, privateInstance)!.SetValue(instance, value);
        var playback = new SharedLyricsPlayback();
        var media = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        Inject(media, "_publishGate", new object());
        Inject(media, "_sharedLyrics", playback);
        var page = (LyricsPage)RuntimeHelpers.GetUninitializedObject(typeof(LyricsPage));
        SongLyricsChoiceTests.AttachChoiceControls(page);
        Inject(page, "_mediaSessionService", media);
        Inject(page, "_lyricsService", new LyricsService()); // No providers and no network.
        using var scope = new ShareLookupCancellationScope();
        Inject(page, "_shareLookupScope", scope);
        page.SodaShareStatus = new TextBlock();
        page.SodaShareLink = new TextBox { Text = "https://www.kugou.com/song/#hash=" + new string('a', 32) };
        foreach (var suffix in new[] { "NeedPlayer", "NeedDuration", "NoLyrics" })
            page.SodaShareStatus.Resources["Loc.Lyrics.SodaShare." + suffix] = suffix;
        var lookup = typeof(LyricsPage).GetMethod("ExecuteShareLookupAsync", privateInstance)!;
        string Lookup(string source, int duration)
        {
            playback.Observe(MediaSnapshot.Disconnected with { IsConnected = source.Length > 0, SourceId = source, Duration = duration });
            var operation = (Task)lookup.Invoke(page, null)!;
            Assert.IsTrue(operation.IsCompletedSuccessfully);
            return page.SodaShareStatus.Text;
        }
        Assert.AreEqual("NeedPlayer", Lookup("", 0));
        Assert.AreEqual("NeedPlayer", Lookup("QQMusic.exe", 190));
        Assert.AreEqual("NeedDuration", Lookup("kgmusic.exe", 0));
        Assert.AreEqual("NoLyrics", Lookup("kgmusic.exe", 190));
    }

    [STATestMethod]
    public void Bug1264_SecondaryPreviewPreservesDisabledAndSubsetSettings()
    {
        var previous = SettingsManager.Current.Clone();
        try
        {
            SettingsManager.Replace(new AppSettings
            {
                LyricsEnabled = true, TwoLineLyricsEnabled = true,
                LyricsLanguageMode = LyricsLanguageMode.Bilingual,
                LyricsSecondaryLine = new([LyricsSecondaryLineMode.Romanization])
            });
            using var loc = new LocalizationService();
            var vm = new LyricsViewModel(loc);
            Assert.AreEqual(1, vm.SecondaryLineEntries.Count);
            StringAssert.Contains(vm.Example.SecondRow, "wɪnd");
            SettingsManager.SetLyricsSecondaryLineSettings(new([]));
            Assert.AreEqual(0, vm.SecondaryLineEntries.Count);
            Assert.AreEqual(string.Empty, vm.Example.SecondRow);
            vm.ResetSecondaryLineOrderCommand.Execute(null);
            Assert.AreEqual(3, vm.SecondaryLineEntries.Count);
            vm.LyricsEnabled = false;
            Assert.IsFalse(vm.CanConfigureSecondary);
        }
        finally { SettingsManager.Replace(previous); }
    }

    [STATestMethod]
    public void Bug1271_RelabelingFolderControlsPreservesARejectedChoice()
    {
        var previous = SettingsManager.Current;
        var language = Translations.ActiveLanguage;
        try
        {
            var page = (LyricsPage)RuntimeHelpers.GetUninitializedObject(typeof(LyricsPage));
            SongLyricsChoiceTests.AttachChoiceControls(page);
            SettingsManager.Current = new AppSettings { LyricsFolder = @"C:\Library\MyLyrics" };
            page.FolderError.Visibility = System.Windows.Visibility.Visible;
            var update = typeof(LyricsPage).GetMethod("UpdateFolderRow", BindingFlags.NonPublic | BindingFlags.Instance)!;
            foreach (var next in Enum.GetValues<LocalizationLanguage>())
            {
                Translations.SetActiveLanguage(next);
                update.Invoke(page, null);
                StringAssert.Contains(AutomationProperties.GetName(page.FolderButton), "MyLyrics");
                StringAssert.Contains(AutomationProperties.GetName(page.FolderButton), Translations.Get("Lyrics.Folder.Select"));
                StringAssert.Contains(AutomationProperties.GetName(page.ForgetFolderButton), "MyLyrics");
                Assert.AreEqual(System.Windows.Visibility.Visible, page.EmbeddedFolderRow.Visibility);
                Assert.IsFalse(page.PreferEmbeddedLyricsSwitch.IsChecked == true);
                Assert.IsFalse(Translations.Get("Lyrics.Folder.Embedded.Title").StartsWith("Lyrics.", StringComparison.Ordinal));
                StringAssert.Contains(AutomationProperties.GetName(page.ForgetFolderButton), Translations.Get("Lyrics.Folder.Title"));
                Assert.AreEqual(System.Windows.Visibility.Visible, page.FolderError.Visibility);
            }
            SettingsManager.Current.LyricsFolder = null;
            update.Invoke(page, null);
            Assert.AreEqual(Translations.Get("Lyrics.Folder.Select"), AutomationProperties.GetName(page.FolderButton));
            Assert.AreEqual(System.Windows.Visibility.Collapsed, page.ForgetFolderButton.Visibility);
            Assert.AreEqual(System.Windows.Visibility.Collapsed, page.EmbeddedFolderRow.Visibility);
        }
        finally { Translations.SetActiveLanguage(language); SettingsManager.Current = previous; }
    }
}
