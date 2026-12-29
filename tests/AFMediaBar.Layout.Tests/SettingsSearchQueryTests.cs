using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Components;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Resources;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public class SettingsSearchQueryTests
{
    [DataTestMethod]
    [DataRow("水纹", "DesktopCard.Material.Motion")]
    [DataRow("深色文字", "DesktopCard.Material.DarkText")]
    [DataRow("斜口唱片", "DesktopCard.Style.Turntable")]
    [DataRow("横版唱片", "DesktopCard.Style.LandscapeVinyl")]
    [DataRow("声纹波形", "Media.Spectrum.Voiceprint.Title")]
    [DataRow("歌詞聲紋", "Media.Spectrum.Voiceprint.Title")]
    [DataRow("lyric waveform", "Media.Spectrum.Voiceprint.Title")]
    [DataRow("艺术家分隔符", "Lyrics.Separators.Title")]
    [DataRow("防误拖", "Interaction.Row.DesktopCardPositionLocked.Title")]
    [DataRow("滑鼠穿透", "Interaction.Row.DesktopCardClickThrough.Title")]
    [DataRow("keep awake", "Interaction.Row.FocusKeepScreenOn.Title")]
    [DataRow("防息屏", "Interaction.Row.FocusKeepScreenOn.Title")]
    [DataRow("隐藏桌面卡片", "DesktopCard.Settings.Open.Title")]
    [DataRow("隱藏桌面卡片", "DesktopCard.Settings.Open.Title")]
    [DataRow("hide desktop card", "DesktopCard.Settings.Open.Title")]
    [DataRow("隐藏桌面卡片封面", "DesktopCard.Settings.HideArtwork.Title")]
    [DataRow("隱藏桌面卡片封面", "DesktopCard.Settings.HideArtwork.Title")]
    [DataRow("hide desktop card artwork", "DesktopCard.Settings.HideArtwork.Title")]
    [DataRow("desktop card 隐藏封面", "DesktopCard.Settings.HideArtwork.Title")]
    [DataRow("taskbar capsule 隱藏封面", "DisplayModes.Rest.Row.HideArtwork.Title")]
    [DataRow("expanded player 隱藏封面", "Panel.Preferences.HideArtwork")]
    [DataRow("展開卡片 hide artwork", "Panel.Preferences.HideArtwork")]
    [DataRow("隱藏展開卡片封面", "Panel.Preferences.HideArtwork")]
    [DataRow("隱藏膠囊封面", "DisplayModes.Rest.Row.HideArtwork.Title")]
    [DataRow("歌词同步", "Panel.LyricTiming.Title")]
    [DataRow("歌詞同步", "Panel.LyricTiming.Title")]
    [DataRow("lyrics sync", "Panel.LyricTiming.Title")]
    [DataRow("换歌弹窗", "Media.Notification.Enabled.Title")]
    [DataRow("換歌提示", "Media.Notification.Enabled.Title")]
    [DataRow("song change toast", "Media.Notification.Enabled.Title")]
    [DataRow("找回胶囊", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("膠囊不見了", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("missing capsule", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("游戏模式", "DisplayModes.GameCapsule.Title")]
    [DataRow("全屏时保留胶囊", "DisplayModes.GameCapsule.Title")]
    [DataRow("仅切歌时", "DisplayModes.GameCapsule.Timing.Title")]
    [DataRow("暂停时保持显示", "DisplayModes.GameCapsule.Timing.Title")]
    [DataRow("暫停也顯示", "DisplayModes.GameCapsule.Timing.Title")]
    [DataRow("keep visible when paused", "DisplayModes.GameCapsule.Timing.Title")]
    [DataRow("全屏时允许点击", "DisplayModes.GameCapsule.Click.Title")]
    [DataRow("游戏调音量", "DisplayModes.GameCapsule.Click.Title")]
    [DataRow("game volume", "DisplayModes.GameCapsule.Click.Title")]
    [DataRow("默认位置", "Common.ResetPosition")]
    [DataRow("靠近時鐘", "DisplayModes.Placement.Row.Position.Title")]
    [DataRow("开机启动", "About.Row.Startup.Title")]
    [DataRow("隨系統啟動", "About.Row.Startup.Title")]
    [DataRow("launch at login", "About.Row.Startup.Title")]
    [DataRow("网页来源", "Media.AllowOtherSources.Title")]
    [DataRow("瀏覽器播放", "Media.AllowOtherSources.Title")]
    [DataRow("browser source", "Media.AllowOtherSources.Title")]
    [DataRow("歌名太小", "Appearance.Row.MediaFontSize.Title")]
    [DataRow("進度拖曳", "DisplayModes.Row.CapsuleProgressSeek.Title")]
    public void Bug269_SearchLeadsToTheRequestedActionAcrossInterfaceLanguages(string phrase, string key)
    {
        foreach (var language in new[] { LocalizationLanguage.SimplifiedChinese, LocalizationLanguage.TraditionalChinese, LocalizationLanguage.English })
        {
            var hits = SettingsSearchPolicy.Search(phrase, SettingsSearchIndex.Build(language));
            Assert.IsTrue(hits.Count > 0, $"{language} {phrase}");
            Assert.AreEqual(key, hits[0].TargetKey, $"{language} {phrase}");
        }
    }

    [TestMethod]
    public void Bug269_MissingTrayIconAndCapsuleLeadToDifferentRecoverySteps()
    {
        var entries = SettingsSearchIndex.Entries;
        foreach (var term in new[] { "图标不见了", "找不到系統匣", "missing tray icon" })
        {
            var hit = SettingsSearchPolicy.Search(term, entries).First();
            Assert.AreEqual("Common.TrayIcon", hit.GroupKey);
            Assert.AreEqual("", hit.TargetKey, "Keep the recovery diagram in view.");
        }
        Assert.AreEqual(0, SettingsSearchPolicy.Search("浏览器自动接管", entries).Count);
        Assert.AreEqual(0, SettingsSearchPolicy.Search("胶囊 不存在的选项", entries).Count);
    }

    [TestMethod]
    public void GroupMenuFollowsVisibleOrderAndCannotJumpToAnInactiveCard()
    {
        var index = SettingsSearchIndex.Entries;
        var idle = index.Single(x => x.GroupKey == "Settings.Capsule.Idle" && x.TargetKey == "");
        var sizing = index.Single(x => x.GroupKey == "Settings.Capsule.Taskbar" && x.TargetKey == "");
        var desktop = index.Single(x => x.GroupKey == "Settings.Desktop.Restore" && x.TargetKey == "");
        var results = SettingsSearchPolicy.BrowseGroups(index, SettingsPageKey.DisplayModes, SettingsSearchMode.Taskbar,
            [idle.Title, desktop.Title, sizing.Title]);
        CollectionAssert.AreEqual(new[] { idle.GroupKey, sizing.GroupKey }, results.Select(x => x.GroupKey).ToArray());
        Assert.IsTrue(results.All(x => x.TargetKey.Length == 0));
    }

    [TestMethod]
    public void LocalDiagnosticsJumpStaysOnAboutWithoutDuplicatingGlobalResults()
    {
        var index = SettingsSearchIndex.Entries;
        var diagnostics = index.Single(x => x.GroupKey == "Common.Group.Diagnostics" && x.TargetKey == "");
        Assert.AreEqual(SettingsPageKey.Application, diagnostics.Page);
        var local = SettingsSearchPolicy.BrowseGroups(index, SettingsPageKey.About, SettingsSearchMode.Taskbar, [diagnostics.Title]);
        Assert.AreEqual(SettingsPageKey.About, local.Single().Page);
        Assert.AreEqual(diagnostics.GroupKey, local.Single().GroupKey);
    }

    [DataTestMethod]
    [DataRow("歌词 网易云")]
    [DataRow("网易云　歌词")]
    [DataRow("歌词　　ＬＲＣＬＩＢ")]
    public void MixedKeywordsReachTheCorrectLyricsSourcesGroup(string query)
    {
        var hits = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Entries);
        Assert.IsTrue(hits.Count > 0, $"No hit for {query}.");
        Assert.AreEqual(SettingsPageKey.Lyrics, hits[0].Page);
        Assert.AreEqual(2, hits[0].GroupIndex);
    }

    [DataTestMethod]
    [DataRow("歌词 字号")]
    [DataRow("歌詞　字號")]
    [DataRow("lyrics font size")]
    public void LyricsFontSizeSearchTargetsTheActualAppearanceControl(string query)
    {
        var hits = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Entries);
        Assert.IsTrue(hits.Count > 0, $"No hit for {query}.");
        Assert.AreEqual(SettingsPageKey.Appearance, hits[0].Page);
        Assert.AreEqual(1, hits[0].GroupIndex);
    }

    [TestMethod]
    public void FullWidthAsciiUsesTheExistingSearchRanking()
    {
        var original = SettingsSearchPolicy.Search("LRCLIB", SettingsSearchIndex.Entries);
        Assert.IsTrue(original.Count > 0);
        CollectionAssert.AreEqual(original.ToArray(),
            SettingsSearchPolicy.Search("ＬＲＣＬＩＢ", SettingsSearchIndex.Entries).ToArray());
    }

    [TestMethod]
    public void FallbackRequiresEveryTermOnTheSameGroupAndKeepsExactAhead()
    {
        SettingsSearchEntry[] entries =
        [
            new(SettingsPageKey.DisplayModes, 2, "Taskbar", "Only one", "", ["font"]),
            new(SettingsPageKey.Appearance, 1, "Appearance", "Text", "", ["font", "size"]),
            new(SettingsPageKey.Lyrics, 0, "Lyrics", "Font size", "", [])
        ];

        Assert.AreEqual(SettingsPageKey.Lyrics, SettingsSearchPolicy.Search("font size", entries)[0].Page);
        var fallback = SettingsSearchPolicy.Search("size font", entries);
        Assert.AreEqual(SettingsPageKey.Lyrics, fallback[0].Page);
        Assert.IsFalse(fallback.Any(hit => hit.Page == SettingsPageKey.DisplayModes));
        Assert.AreEqual(0, SettingsSearchPolicy.Search("size font unindexed", entries).Count);
        Assert.AreEqual(0, SettingsSearchPolicy.Search("　   ", entries).Count);
    }

    [TestMethod]
    public void Bug107_AllTranslatedFieldsAreReachableInEveryDisplayLanguage()
    {
        var languages = new[] { LocalizationLanguage.SimplifiedChinese, LocalizationLanguage.TraditionalChinese, LocalizationLanguage.English };
        foreach (var language in languages)
        {
            var entries = SettingsSearchIndex.Build(language);
            foreach (var field in entries.Where(e => e.TargetKey.Length > 0))
            {
                foreach (var input in languages)
                {
                    string label = Translations.Get(field.TargetKey, input);
                    Assert.AreNotEqual(field.TargetKey, label, $"Unknown field {field.TargetKey}.");
                    var results = SettingsSearchPolicy.Search(label, entries);
                    Assert.IsTrue(results.Any(hit => hit.Page == field.Page && hit.Mode == field.Mode &&
                        hit.GroupKey == field.GroupKey && hit.TargetKey == field.TargetKey),
                        $"{language} / {input} '{label}' missed {field.GroupKey}/{field.TargetKey}.");
                }
            }
        }
    }

    [TestMethod]
    public void Bug107_IndexedGroupsAndFieldTitlesFollowTheActiveXaml()
    {
        var files = new Dictionary<SettingsPageKey, string>
        {
            [SettingsPageKey.DisplayModes] = "DisplayModes",
            [SettingsPageKey.Lyrics] = "Lyrics",
            [SettingsPageKey.Interaction] = "Interaction",
            [SettingsPageKey.Appearance] = "Appearance",
            [SettingsPageKey.MediaAndNotifications] = "ExtraFeatures",
            [SettingsPageKey.Application] = "Application",
            [SettingsPageKey.About] = "About",
            [SettingsPageKey.Sponsor] = "Sponsor",
            [SettingsPageKey.Thanks] = "Thanks",
        };
        var entries = SettingsSearchIndex.Entries;
        var pages = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Pages"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace components = "clr-namespace:AFMediaBar.Components";
        foreach (var (page, file) in files)
        {
            var groups = XDocument.Load(Path.Combine(pages, file + "Page.xaml")).Descendants(components + "SettingsGroup");
            foreach (var scope in groups.GroupBy(group => group.Parent?.Attribute(x + "Name")?.Value switch
            {
                "DesktopCardModeSection" => SettingsSearchMode.DesktopCard,
                "FullPanelModeSection" => SettingsSearchMode.FullPanel,
                _ => SettingsSearchMode.Taskbar,
            }))
            {
                int index = 0;
                foreach (var group in scope)
                {
                    var key = Key(group.Attribute("Header")?.Value);
                    Assert.IsNotNull(key);
                    var candidates = entries.Where(e => e.Page == page && e.Mode == scope.Key && e.GroupKey == key).ToArray();
                    if (key == "Common.Group.Diagnostics" && page == SettingsPageKey.About)
                    {
                        // The same physical log folder is indexed under Application.
                        Assert.AreEqual(0, candidates.Length);
                        ++index;
                        continue;
                    }
                    Assert.AreEqual(index++, candidates.Single(e => e.TargetKey.Length == 0).GroupIndex, key);
                    foreach (var row in group.Descendants(components + "SettingsRow"))
                    {
                        string? title = Key(row.Attribute("Title")?.Value);
                        if (title == null || key == "About.Product.Group" || page == SettingsPageKey.Sponsor)
                            continue;
                        Assert.IsTrue(candidates.Any(e => e.TargetKey == title), $"{key}: missing {title}.");
                    }
                    var targets = group.Descendants().Attributes().Select(attribute => Key(attribute.Value)).ToHashSet();
                    if (key is "Common.Group.LyricsSources" or "Settings.Capsule.Idle")
                    {
                        // Both lists generate rows from their view models instead of literal XAML resources.
                        bool lyrics = key == "Common.Group.LyricsSources";
                        var items = lyrics ? "{Binding ViewModel.SourceEntries}" : "{Binding ViewModel.IdleComponentEntries}";
                        var list = group.Descendants().Single(element => element.Name.LocalName == "ItemsControl" &&
                            (string?)element.Attribute("ItemsSource") == items);
                        var sourceRow = list.Descendants(components + "SettingsRow").Single();
                        var toggle = sourceRow.Descendants().Single(element => element.Name.LocalName == "ToggleSwitch");
                        Assert.AreEqual("{Binding DisplayName}", (string?)sourceRow.Attribute("Title"));
                        Assert.AreEqual("{Binding DisplayName}", (string?)toggle.Attribute("AutomationProperties.Name"));
                        if (lyrics)
                            Assert.AreEqual("{Binding SourceId}", (string?)toggle.Attribute("Tag"));
                        Assert.AreEqual(lyrics ? "{Binding IsEnabled, Mode=TwoWay}" : "{Binding IsVisible, Mode=TwoWay}",
                            (string?)toggle.Attribute("IsChecked"));
                        IEnumerable<string> generatedKeys = lyrics
                            ? LyricsSourceCatalog.DefaultOrder.Select(id => $"Lyrics.Source.{id}")
                            : [TaskbarRestComponentSettingItem.QuickLaunchNoteNameKey, "Settings.Preview.IdleSpectrum",
                               "Settings.Preview.IdleControls", "Settings.Preview.IdleDevice", "Settings.Preview.IdleVolume"];
                        foreach (var targetKey in generatedKeys)
                        {
                            Assert.AreEqual(1, candidates.Count(e => e.TargetKey == targetKey), targetKey);
                            targets.Add(targetKey);
                        }
                    }
                    foreach (var item in candidates.Where(e => e.TargetKey.Length > 0 && e.TargetKey != "About.PerformanceMode.Title"))
                        Assert.IsTrue(targets.Contains(item.TargetKey), $"{key}: obsolete target {item.TargetKey}.");
                }
            }
        }

        static string? Key(string? value)
        {
            const string prefix = "{DynamicResource Loc.";
            return value?.StartsWith(prefix, StringComparison.Ordinal) == true ? value[prefix.Length..^1] : null;
        }
    }

    [DataTestMethod]
    [DataRow("双屏", "Common.Group.ScreenAndPlacement", "Common.TargetMonitor")]
    [DataRow("second screen", "Common.Group.ScreenAndPlacement", "Common.TargetMonitor")]
    [DataRow("只用桌面卡片", "Common.Group.ScreenAndPlacement", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("靠左", "Common.Group.ScreenAndPlacement", "DisplayModes.Placement.Row.Position.Title")]
    [DataRow("居中", "Common.Group.ScreenAndPlacement", "DisplayModes.Placement.Row.Position.Title")]
    [DataRow("dock", "Common.Group.ScreenAndPlacement", "DisplayModes.Placement.Row.Position.Title")]
    [DataRow("拖动进度", "Settings.Capsule.Progress", "DisplayModes.Row.CapsuleProgressSeek.Title")]
    [DataRow("進度拖曳", "Settings.Capsule.Progress", "DisplayModes.Row.CapsuleProgressSeek.Title")]
    [DataRow("drag progress", "Settings.Capsule.Progress", "DisplayModes.Row.CapsuleProgressSeek.Title")]
    [DataRow("歌词延迟", "Settings.Panel.Content", "Panel.LyricTiming.Title")]
    [DataRow("bottom right", "Settings.Desktop.Secondary", "DisplayModes.Row.DesktopCardSecondaryCorner.Title")]
    [DataRow("副螢幕位置", "Settings.Desktop.Secondary", "DisplayModes.Row.DesktopCardSecondaryCorner.Title")]
    [DataRow("左上角", "Settings.Desktop.Secondary", "DisplayModes.Row.DesktopCardSecondaryCorner.Title")]
    [DataRow("副屏", "Settings.Desktop.Secondary", "DisplayModes.Row.DesktopCardFullscreenSecondary.Title")]
    [DataRow("托盘 滚轮", "Common.TrayIcon", "Interaction.Wheel.Primary.Title")]
    [DataRow("滚轮切歌", "Common.Group.InAppRestLayer", "Interaction.Wheel.Primary.Title")]
    [DataRow("省电", "Common.Group.Application", "About.PerformanceMode.Title")]
    [DataRow("字体大小", "Common.Group.MediaBarText", "Appearance.Row.MediaFontSize.Title")]
    [DataRow("自动更新", "Update.Group", "Update.AutoCheck.Title")]
    [DataRow("关闭频谱", "Common.Group.RestLayerComponents", "Media.Spectrum.Visible.Title")]
    [DataRow("重新检测", "Common.MediaSource", "Media.Diagnostic.Refresh")]
    [DataRow("汽水分享", "Common.Group.LyricsSources", "Lyrics.SodaShare.Title")]
    [DataRow("QQ 音乐", "Common.Group.QQMusicFavorite", "Media.QQMusicFavorite.QrLogin.Title")]
    [DataRow("ＱＱ音乐", "Common.Group.QQMusicFavorite", "Media.QQMusicFavorite.QrLogin.Title")]
    [DataRow("网易云登录", "Common.Group.QQMusicFavorite", "Media.NetEaseFavorite.QrLogin.Title")]
    [DataRow("减少动画", "Settings.Appearance.WindowDetails", "Appearance.Row.Motion.Title")]
    [DataRow("双语", "Common.Group.LyricsDisplay", "Lyrics.Row.LanguageMode.Title")]
    public void Bug107_EverydayTermsReachTheControl(string query, string groupKey, string targetKey)
    {
        var hit = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Entries).First();
        Assert.AreEqual(groupKey, hit.GroupKey, query);
        Assert.AreEqual(targetKey, hit.TargetKey, query);
    }

    [TestMethod]
    public void Bug107_DistinguishesEditingObjectsAndOmitsUnsupportedDestinations()
    {
        var entries = SettingsSearchIndex.Entries;
        var cards = SettingsSearchPolicy.Search("隐藏封面", entries).Where(hit => hit.Page == SettingsPageKey.DisplayModes);
        CollectionAssert.AreEquivalent(new[] { SettingsSearchMode.Taskbar, SettingsSearchMode.FullPanel, SettingsSearchMode.DesktopCard },
            cards.Select(c => c.Mode).ToArray());
        var wheels = SettingsSearchPolicy.Search("普通滚轮", entries);
        Assert.IsTrue(wheels.Any(r => r.GroupKey == "Common.TrayIcon"));
        Assert.IsTrue(wheels.Any(r => r.GroupKey == "Common.Group.InAppRestLayer"));
        Assert.AreEqual("Lyrics.Row.TwoLine.Title", SettingsSearchPolicy.Search("双行歌词", entries).First().TargetKey);
        foreach (var query in new[] { "灵动岛", "悬浮球", "動態島", "懸浮球", "dynamic island", "floating ball" })
        {
            var host = SettingsSearchPolicy.Search(query, entries).First();
            Assert.AreEqual("DisplayModes.Host.Title", host.TargetKey, query);
            Assert.AreEqual(SettingsSearchMode.Taskbar, host.Mode, query);
        }
        Assert.IsFalse(SettingsSearchPolicy.Search("便携版", entries, false).Any(r => r.TargetKey == "Update.Portable.Title"));
    }

    [STATestMethod]
    public void Bug828_HiddenAndDisabledOptionsExplainTheirGateWithoutChangingIt()
    {
        var taskbar = new RadioButton { IsChecked = false };
        System.Windows.Automation.AutomationProperties.SetName(taskbar, Translations.Get("DisplayModes.Mode.Taskbar"));
        var host = new SettingsRow { Title = Translations.Get("DisplayModes.Host.Title"), Content = taskbar };
        var group = new SettingsGroup { Content = host };
        group.Measure(new Size(440, 480));
        group.Arrange(new Rect(0, 0, 440, 480));
        var hidden = SettingsSearchIndex.Entries.Where(x => x.GroupKey == "Common.Group.ScreenAndPlacement" &&
            x.TargetKey is not ("" or "DisplayModes.Host.Title")).ToArray();
        Assert.AreEqual(8, hidden.Length);
        foreach (var entry in hidden)
        {
            var result = SettingsSearchLocator.Locate(group, entry.ToHit());
            Assert.AreSame(taskbar, result.Focus, entry.TargetKey);
            Assert.IsNotNull(result.Notice);
            Assert.IsTrue(result.FollowAfterActivation);
            Assert.IsFalse(taskbar.IsChecked);
        }
        foreach (var (key, gate) in new[]
        {
            ("Lyrics.Row.TwoLine.Title", "Lyrics.Row.ShowLyrics.Title"),
            ("Appearance.Row.CustomPlayerFont.Title", "Appearance.Row.ApplyFontsToPlayerAndLyrics.Title"),
            ("DisplayModes.Row.EfficiencyRimLight.Title", "DisplayModes.Row.CapsuleRimLight.Title")
        })
        {
            var toggle = new CheckBox { IsChecked = false };
            group.Content = new StackPanel { Children = {
                new SettingsRow { Title = Translations.Get(gate), Content = toggle },
                new SettingsRow { Title = Translations.Get(key), Content = new CheckBox { IsEnabled = false } }
            }};
            group.Measure(new Size(440, 480));
            group.Arrange(new Rect(0, 0, 440, 480));
            var result = SettingsSearchLocator.Locate(group, SettingsSearchIndex.Entries.Single(x => x.TargetKey == key).ToHit());
            Assert.AreSame(toggle, result.Focus, key);
            Assert.IsNotNull(result.Notice);
            Assert.IsTrue(result.FollowAfterActivation);
            Assert.IsFalse(toggle.IsChecked);
        }
    }

    [STATestMethod]
    public void HiddenGameControlsLeadBackToTimingWithoutSwitchingIt()
    {
        var combo = new ComboBox { Items = { "Playing", "Paused", "Notice" }, SelectedIndex = 2 };
        var row = new SettingsRow { Title = Translations.Get("DisplayModes.GameCapsule.Timing.Title"), Content = combo };
        var group = new SettingsGroup { Content = new StackPanel { Children = { row } } };
        group.Measure(new Size(440, 480));
        group.Arrange(new Rect(0, 0, 440, 480));
        foreach (var name in new[] { "Click", "Motion", "Style" })
        {
            var hit = SettingsSearchIndex.Entries.Single(x => x.TargetKey == $"DisplayModes.GameCapsule.{name}.Title").ToHit();
            var result = SettingsSearchLocator.Locate(group, hit);
            Assert.AreSame(combo, result.Focus, name);
            Assert.IsNotNull(result.Notice);
            Assert.AreEqual(2, combo.SelectedIndex);
        }
    }

    [STATestMethod]
    public void GameModeSearchFindsTheScopeWithoutChangingIt()
    {
        var scope = new ComboBox { Items = { "Off", "Games", "All" }, SelectedIndex = 0 };
        var row = new SettingsRow { Title = Translations.Get("DisplayModes.GameCapsule.Title"), Content = scope };
        var group = new SettingsGroup { Content = new StackPanel { Children = { row } } };
        group.Measure(new Size(440, 480));
        group.Arrange(new Rect(0, 0, 440, 480));
        foreach (var name in new[] { "Style", "Timing", "Position", "Click", "Motion" })
        {
            var hit = SettingsSearchIndex.Entries.Single(x => x.TargetKey == $"DisplayModes.GameCapsule.{name}.Title").ToHit();
            var result = SettingsSearchLocator.Locate(group, hit);
            Assert.AreSame(scope, result.Focus, name);
            Assert.IsNotNull(result.Notice);
            Assert.IsTrue(result.FollowAfterActivation);
            Assert.AreEqual(0, scope.SelectedIndex);
        }
        scope.SelectedIndex = 1;
        var game = SettingsSearchIndex.Entries.Single(x => x.TargetKey == "DisplayModes.GameCapsule.Title").ToHit();
        Assert.AreSame(scope, SettingsSearchLocator.Locate(group, game).Focus);
        Assert.AreEqual(1, scope.SelectedIndex);
    }

    [STATestMethod]
    public void EmbeddedLyricsSearchDirectsToFolderBeforeTheSwitchExists()
    {
        var choose = new Button();
        var item = new SettingsRow { Title = Translations.Get("Lyrics.Folder.Title"), Content = choose };
        var group = new SettingsGroup { Content = new StackPanel { Children = { item } } };
        group.Measure(new Size(440, 480));
        group.Arrange(new Rect(0, 0, 440, 480));
        var hit = SettingsSearchIndex.Entries.Single(x => x.TargetKey == "Lyrics.Folder.Embedded.Title").ToHit();
        var result = SettingsSearchLocator.Locate(group, hit);
        Assert.AreSame(choose, result.Focus);
        Assert.IsNotNull(result.Notice);
        Assert.IsFalse(result.FollowAfterActivation);
    }

    [STATestMethod]
    public void Bug107_SearchOpensNestedGroupsWithoutChangingASetting()
    {
        var hit = SettingsSearchPolicy.Search("刷新率", SettingsSearchIndex.Entries).First();
        var slider = new Slider { Value = 3 };
        var row = new SettingsRow { Title = hit.Title, Content = slider };
        var toggle = new CheckBox { IsChecked = false };
        var parent = new SettingsRow { Title = Translations.Get("Media.Spectrum.Visible.Title"), Content = toggle };
        var expander = new Wpf.Ui.Controls.CardExpander { Content = row };
        var group = new SettingsGroup { Content = new StackPanel { Children = { parent, expander } } };
        group.Measure(new Size(440, 480));
        group.Arrange(new Rect(0, 0, 440, 480));
        var result = SettingsSearchLocator.Locate(group, hit);
        Assert.IsTrue(expander.IsExpanded);
        Assert.AreSame(row, result.Anchor);
        Assert.IsFalse(toggle.IsChecked);
        Assert.AreEqual(3d, slider.Value);
        row.IsEnabled = false;
        var prerequisite = SettingsSearchLocator.Locate(group, hit);
        Assert.AreSame(parent, prerequisite.Anchor);
        Assert.IsNotNull(prerequisite.Notice);
        Assert.IsFalse(toggle.IsChecked);
    }

    [TestMethod]
    public void DirectSettingsEditorsExposeAccessibleNames()
    {
        var pages = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Pages"));
        XNamespace components = "clr-namespace:AFMediaBar.Components";
        foreach (string page in new[] { "Application", "DisplayModes", "Interaction", "Appearance", "Lyrics", "ExtraFeatures" })
        {
            var document = XDocument.Load(Path.Combine(pages, page + "Page.xaml"));
            foreach (var row in document.Descendants(components + "SettingsRow"))
            {
                if (row.Attribute("Title")?.Value.StartsWith("{DynamicResource Loc.", StringComparison.Ordinal) != true)
                    continue;
                foreach (var editor in row.Elements().Where(el => el.Name.LocalName is "ToggleSwitch" or "ComboBox" or "Slider"))
                    Assert.IsTrue(editor.Attributes().Any(a => a.Name.LocalName is "AutomationProperties.Name" or "AutomationProperties.LabeledBy"),
                        page + " / " + row.Attribute("Title")?.Value);
            }
        }
    }
}
