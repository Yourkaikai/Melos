using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 口语搜索需要保留对象、限制词和可用范围。命中只能导航，不能替用户选中设置。
/// Spoken queries must retain their subject, constraints and available scope. A result only offers navigation.
/// </summary>
[TestClass]
public sealed class SettingsSymptomSearchTests
{
    [DataTestMethod]
    [DataRow("怎么找回任务栏上的音乐条", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("工作列的播放條消失了", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("Bring back my music bar!", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("别让播放条跟着歌名忽长忽短", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("我想鎖定音樂條的長度", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("Keep the capsule the same size", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("没放歌时任务栏小黑胶怎么关", "DisplayModes.Rest.Component.QuickLaunchNote")]
    [DataRow("閒置時不要顯示唱片", "DisplayModes.Rest.Component.QuickLaunchNote")]
    [DataRow("hide the bar when nothing is playing", "Settings.Capsule.Idle")]
    [DataRow("關掉音樂軟體後工作列不想顯示", "Settings.Capsule.Idle")]
    [DataRow("用滚轮打开音乐软件", "Media.QuickLaunch.FromNote.Title")]
    [DataRow("只想抓特定音樂軟體的歌", "Media.SourceFilter.Title")]
    [DataRow("Only allow certain players", "Media.SourceFilter.Title")]
    [DataRow("浏览器放歌怎么接进来", "Media.AllowOtherSources.Title")]
    [DataRow("My music player isn't showing up", "Media.Diagnostic.RefreshRow.Title")]
    [DataRow("偵測不到我的播放器", "Media.Diagnostic.RefreshRow.Title")]
    [DataRow("歌词跟人声对不上", "Panel.LyricTiming.Title")]
    [DataRow("歌詞跑太快了", "Panel.LyricTiming.Title")]
    [DataRow("Lyrics are out of sync", "Panel.LyricTiming.Title")]
    public void Bug335_DescribeTheProblemWithoutKnowingTheLabel(string query, string expected)
    {
        foreach (var entries in Locales)
        {
            var hits = SettingsSearchPolicy.Search(query, entries);
            Assert.IsTrue(hits.Count > 0, query);
            var first = hits[0];
            Assert.AreEqual(expected, first.TargetKey.Length > 0 ? first.TargetKey : first.GroupKey, query);
        }
    }

    [DataTestMethod]
    [DataRow("用滚轮切换耳机和音箱", "DisplayModes.Rest.Row.DeviceButton.Title")]
    [DataRow("滾輪調節音量", "DisplayModes.Rest.Row.VolumeButton.Title")]
    [DataRow("mouse wheel to change song volume", "DisplayModes.Rest.Row.VolumeButton.Title")]
    public void Bug335_WheelOffersTheSpecificButtonAndCapsuleBinding(string query, string expected)
    {
        foreach (var entries in Locales)
        {
            var hits = SettingsSearchPolicy.Search(query, entries);
            Assert.AreEqual(2, hits.Count);
            Assert.AreEqual(expected, hits[0].TargetKey);
            Assert.AreEqual("Common.Group.InAppRestLayer", hits[1].GroupKey);
            Assert.AreEqual("Interaction.Wheel.Primary.Title", hits[1].TargetKey);
        }
    }

    [DataTestMethod]
    [DataRow("把正在播的歌下载成MP3")]
    [DataRow("調整重低音等化器")]
    [DataRow("change windows wifi network")]
    [DataRow("歌词慢半拍怎么调蓝牙延迟")]
    [DataRow("桌面卡片忽长忽短")]
    [DataRow("歌词对不上封面")]
    [DataRow("托盘滚轮切歌")]
    [DataRow("托盘滚轮切换耳机和音箱")]
    [DataRow("sync lyrics to a second computer")]
    [DataRow("unhide my browser passwords")]
    [DataRow("hide music bar when playing games")]
    [DataRow("show desktop bar when idle")]
    [DataRow("lyrics out of syncc")]
    [DataRow("lyrics outofsync")]
    [DataRow("选中播放器后下载歌词")]
    [DataRow("music bar volume out of sync")]
    [DataRow("keep changing the bar size")]
    [DataRow("please help me")]
    public void Bug335_DoNotDropOtherSurfacesOrUnknownRequirements(string query)
    {
        foreach (var entries in Locales)
            Assert.AreEqual(0, SettingsSearchPolicy.Search(query, entries).Count, query);
    }

    [TestMethod]
    public void Bug335_PreferExactLabelsAndRequireAnAvailableDestination()
    {
        var query = "歌词总是慢半拍";
        var entries = Locales[0];
        var exact = new SettingsSearchEntry(SettingsPageKey.Lyrics, 0, "示例", query, "", [])
            { GroupKey = "Example", TargetKey = "Sample.Exact" };
        Assert.AreEqual("Sample.Exact", SettingsSearchPolicy.Search(query, [.. entries, exact]).Single().TargetKey);
        Assert.AreEqual(0, SettingsSearchPolicy.Search(query, entries.Where(e => e.Page == SettingsPageKey.Lyrics).ToArray()).Count);
        Assert.AreEqual(0, SettingsSearchPolicy.Search(new string('慢', 1200) + "歌词对不上", entries).Count);
    }


    [DataTestMethod]
    [DataRow("隐藏胶囊上的歌名")]
    [DataRow("hide taskbar song title")]
    [DataRow("关掉任务栏上的图标")]
    [DataRow("hide bar while playing")]
    [DataRow("锁住胶囊")]
    [DataRow("lock the music bar")]
    [DataRow("record a song")]
    [DataRow("record music")]
    [DataRow("歌词慢了 2 个版本")]
    [DataRow("lyrics 123")]
    [DataRow("lyrics out of sync 123abc")]
    [DataRow("hide bar when Spotify closes")]
    [DataRow("nothing")]
    public void Bug335_NeverOfferTheMasterSwitchForAnUnsupportedPartOrCondition(string query)
    {
        foreach (var entries in Locales)
            Assert.AreEqual(0, SettingsSearchPolicy.Search(query, entries).Count, query);
    }

    [DataTestMethod]
    [DataRow("hide capsule when not playing", "Settings.Capsule.Idle")]
    [DataRow("不放歌就把胶囊藏起来", "Settings.Capsule.Idle")]
    [DataRow("任务栏上的播放器不见了", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("關掉播放器就隱藏膠囊", "Settings.Capsule.Idle")]
    [DataRow("关掉任务栏播放器", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("用鼠标滚轮调声音大小", "DisplayModes.Rest.Row.VolumeButton.Title")]
    [DataRow("NPSMSvc", "Media.Diagnostic.RefreshRow.Title")]
    [DataRow("Spotify 不見了", "Media.Diagnostic.RefreshRow.Title")]
    [DataRow("foobar2000 识别不到", "Media.Diagnostic.RefreshRow.Title")]
    [DataRow("歌词总是慢了2秒", "Panel.LyricTiming.Title")]
    [DataRow("lyrics delayed by 1 second", "Panel.LyricTiming.Title")]
    [DataRow("只讓 Spotify 顯示在膠囊上", "Media.SourceFilter.Title")]
    [DataRow("Chrome 放歌怎么接入", "Media.AllowOtherSources.Title")]
    public void Bug335_DistinguishPlaybackConditionsFromTheMainSwitch(string query, string key)
        => Bug335_DescribeTheProblemWithoutKnowingTheLabel(query, key);

    [DataTestMethod]
    [DataRow("托盘还在，想把胶囊放回任务栏", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("my mini player is missing from the bottom bar", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("拔掉外接螢幕後膠囊消失了", "Common.TargetMonitor")]
    [DataRow("切歌时总挤到旁边的图标", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("每次換歌工作列上的膠囊都撐得太寬", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("my pill keeps resizing on every track", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("没开播放器时保留声波", "Settings.Preview.IdleSpectrum")]
    [DataRow("沒播歌時工作列可以留哪些元件", "Settings.Capsule.Idle")]
    [DataRow("keep the vinyl icon when nothing plays", "DisplayModes.Rest.Component.QuickLaunchNote")]
    [DataRow("滚轮挑常用播放器启动", "Media.QuickLaunch.FromNote.Title")]
    [DataRow("滑鼠滾輪單獨調正在播放的音量", "DisplayModes.Rest.Row.VolumeButton.Title")]
    [DataRow("scroll to swap speakers and headphones", "DisplayModes.Rest.Row.DeviceButton.Title")]
    [DataRow("开了本地播放器却读不到歌名", "Media.Diagnostic.RefreshRow.Title")]
    [DataRow("讓本機的影音軟體顯示歌名", "Media.AllowOtherSources.Title")]
    [DataRow("browser videos keep taking over my music", "Media.AllowOtherSources.Title")]
    [DataRow("戴着蓝牙耳机歌词比伴奏快", "Panel.LyricTiming.Title")]
    [DataRow("唱完才出歌詞，想提早半秒", "Panel.LyricTiming.Title")]
    [DataRow("lyrics are 0.5 seconds behind the vocals.", "Panel.LyricTiming.Title")]
    [DataRow("lyrics are 0.5 seconds、behind the vocals.", "Panel.LyricTiming.Title")]
    [DataRow("lyrics are 0.5 seconds behind the vocals", "Panel.LyricTiming.Title")]
    public void Bug356_UseTheSymptomAndContextToFindTheSetting(string query, string key)
        => Bug335_DescribeTheProblemWithoutKnowingTheLabel(query, key);

    [DataTestMethod]
    [DataRow("调鼠标滚轮每次滚动网页行数")]
    [DataRow("调蓝牙耳机音量和歌词延迟")]
    [DataRow("按歌詞時間移除人聲")]
    [DataRow("待機時關閉外接螢幕")]
    [DataRow("本地视频自动剪辑")]
    [DataRow("change the size of the taskbar search box")]
    [DataRow("embed lyrics into my tracks")]
    [DataRow("delay speakers by 0.5 seconds")]
    [DataRow("lyrics 1.2.3 seconds")]
    [DataRow("tray scroll to swap speakers and headphones")]
    [DataRow("show a video on my taskbar")]
    [DataRow("固定显示器大小")]
    [DataRow("my tray is missing on the taskbar")]
    [DataRow("keep monitor size fixed")]
    [DataRow("show lyrics on my screen when playing video")]
    [DataRow("消失的托盘怎么显示")]
    [DataRow("固定图标大小")]
    [DataRow("lock the song title size")]
    public void Bug356_RejectOtherTasksDespiteSharedVocabulary(string query)
        => Bug335_DoNotDropOtherSurfacesOrUnknownRequirements(query);

    [TestMethod]
    [DataRow("窄屏之后任务栏胶囊跑丢了", "Common.TargetMonitor")]
    [DataRow("讓工作列的音樂條回到主螢幕", "Common.TargetMonitor")]
    [DataRow("move the music bar to my other monitor", "Common.TargetMonitor")]
    [DataRow("任务栏底下那条播放器怎么调回来", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("只剩系統匣，工作列播放區消失", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("I have the desktop card but want my taskbar back", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("换歌以后别再把其他图标顶走", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("讓工作列歌名不要自己伸縮", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("keep this player widget a constant width", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("歌名太长会把胶囊拉得很长", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("播放器退出以后任务栏想留空", "Settings.Capsule.Idle")]
    [DataRow("沒放歌就把小黑膠拿掉吧", "DisplayModes.Rest.Component.QuickLaunchNote")]
    [DataRow("keep a spectrum visible with no player open", "Settings.Preview.IdleSpectrum")]
    [DataRow("滑轮单独控制这首歌的声音", "DisplayModes.Rest.Row.VolumeButton.Title")]
    [DataRow("滑鼠捲動切換藍牙喇叭與耳機", "DisplayModes.Rest.Row.DeviceButton.Title")]
    [DataRow("open my preferred music app with the mouse wheel", "Media.QuickLaunch.FromNote.Title")]
    [DataRow("网页抢歌名，想设一个白名单", "Media.SourceFilter.Title")]
    [DataRow("明明有在播卻抓不到", "Media.Diagnostic.RefreshRow.Title")]
    [DataRow("include video players and browser tabs", "Media.AllowOtherSources.Title")]
    [DataRow("想只看网易云和QQ音乐", "Media.SourceFilter.Title")]
    [DataRow("音乐在放却检测不到播放器", "Media.Diagnostic.RefreshRow.Title")]
    [DataRow("词跟唱的差了半秒", "Panel.LyricTiming.Title")]
    [DataRow("連上耳機後歌詞比聲音晚", "Panel.LyricTiming.Title")]
    [DataRow("the lyrics trail far behind the singing", "Panel.LyricTiming.Title")]
    [DataRow("能否把字幕调早一点", "Panel.LyricTiming.Title")]
    [DataRow("歌词跟嘴型对不上", "Panel.LyricTiming.Title")]
    [DataRow("can my lyrics run 0.2 seconds earlier", "Panel.LyricTiming.Title")]
    public void Bug365_RouteDifferentDescriptionsOfTheSameTask(string query, string expected) =>
        Bug335_DescribeTheProblemWithoutKnowingTheLabel(query, expected);

    [TestMethod]
    [DataRow("歌词比声音慢，想导出歌词")]
    [DataRow("歌词时间偏移后下载文件")]
    [DataRow("把字幕时间轴写入电影")]
    [DataRow("只播 Spotify 广告")]
    [DataRow("让浏览器自动接管")]
    [DataRow("禁止系统待机时休眠")]
    [DataRow("滑轮改网页缩放")]
    [DataRow("换设备时切歌")]
    [DataRow("固定任务栏搜索框大小")]
    [DataRow("任務欄固定圖示大小")]
    [DataRow("只把视频转成音频")]
    [DataRow("同步歌詞到手機")]
    [DataRow("顯示工作列的時鐘秒數")]
    [DataRow("export lyrics with timing")]
    [DataRow("change the system volume with the wheel everywhere")]
    [DataRow("sync audio and video playback")]
    [DataRow("make the browser my default music player")]
    [DataRow("move desktop card to another monitor")]
    [DataRow("hide taskbar when playing games")]
    [DataRow("lyrics delayed xyz")]
    [DataRow("show bar xyz")]
    [DataRow("用滚轮调音量abc")]
    [DataRow("歌词偏移🤷")]
    [DataRow("任务栏天气隐藏")]
    [DataRow("固定任务栏日历宽度")]
    [DataRow("同步歌词到手表")]
    [DataRow("同步歌詞到手錶")]
    [DataRow("用滚轮调整游戏音量")]
    [DataRow("歌词时差拿来做铃声")]
    public void Bug365_KeepRecognizedWordsFromOverridingAnotherTask(string query) =>
        Bug335_DoNotDropOtherSurfacesOrUnknownRequirements(query);

    [TestMethod]
    public void Bug365_AmbiguousMissingControlsOfferSeveralPlacesToCheck()
    {
        foreach (var entries in Locales)
        {
            var results = SettingsSearchPolicy.Search("沒顯示", entries);
            var keys = results.Select(hit => hit.TargetKey).ToList();
            CollectionAssert.Contains(keys, "DisplayModes.Placement.Row.Enabled.Title");
            CollectionAssert.Contains(keys, "Media.Diagnostic.RefreshRow.Title");
        }
    }

    [DataTestMethod]
    [DataRow("把播放器加入來源", "Media.AllowOtherSources.Title")]
    [DataRow("add VLC as a source", "Media.AllowOtherSources.Title")]
    [DataRow("在托盘添加 Spotify 快捷入口", "Media.QuickLaunch.FromNote.Title")]
    [DataRow("add VLC to the tray shortcuts", "Media.QuickLaunch.FromNote.Title")]
    [DataRow("choose which music apps to follow", "Media.SourceFilter.Title")]
    [DataRow("播放器連不上，怎麼重掃", "Media.Diagnostic.RefreshRow.Title")]
    [DataRow("換顯示器之後音樂條消失", "Common.TargetMonitor")]
    [DataRow("move my pill to the main display", "Common.TargetMonitor")]
    [DataRow("re-enable my music pill", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("工作列播放條太滿，想改窄", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("no player connected, which buttons stay visible", "Settings.Capsule.Idle")]
    [DataRow("沒開播放器還要留黑膠圓盤", "DisplayModes.Rest.Component.QuickLaunchNote")]
    [DataRow("歌词晚半秒，往前挪", "Panel.LyricTiming.Title")]
    [DataRow("現場版歌詞要往後推", "Panel.LyricTiming.Title")]
    [DataRow("move the lyric lines later", "Panel.LyricTiming.Title")]
    public void RouteByObjectActionAndCondition(string query, string expected) =>
        Bug335_DescribeTheProblemWithoutKnowingTheLabel(query, expected);

    [DataTestMethod]
    [DataRow("use my wheel to lower player volume", "DisplayModes.Rest.Row.VolumeButton.Title")]
    [DataRow("滑鼠滾輪換螢幕喇叭", "DisplayModes.Rest.Row.DeviceButton.Title")]
    [DataRow("cycle audio devices by scrolling", "DisplayModes.Rest.Row.DeviceButton.Title")]
    public void WheelSeparatesLevelFromDevice(string query, string expected) =>
        Bug335_WheelOffersTheSpecificButtonAndCapsuleBinding(query, expected);

    [DataTestMethod]
    [DataRow("用滚轮换麦克风")]
    [DataRow("用滚轮切换耳机音量")]
    [DataRow("raise volume and switch speakers by wheel")]
    [DataRow("cycle players with the wheel")]
    [DataRow("備份播放器來源")]
    [DataRow("add a player source shortcut")]
    [DataRow("add VLC as a source and launch the player")]
    [DataRow("换显示器后桌面卡片没了")]
    [DataRow("move the monitor")]
    [DataRow("change my main monitor refresh rate")]
    [DataRow("打開工作列的按鈕")]
    [DataRow("re-enable taskbar weather")]
    [DataRow("re-enable-unknown taskbar music bar")]
    [DataRow("往后挪字幕并保存到视频")]
    [DataRow("move lyric lines to a second screen")]
    [DataRow("duplicate lyrics earlier")]
    [DataRow("move the lines earlier")]
    public void RejectUnsupportedOrConflictingActions(string query) =>
        Bug335_DoNotDropOtherSurfacesOrUnknownRequirements(query);

    [TestMethod]
    [DataRow("一键启动常用播放器", "Media.QuickLaunch.FromNote.Title")]
    [DataRow("pick a player to open with wheel", "Media.QuickLaunch.FromNote.Title")]
    [DataRow("有在播歌却说识别不到播放器", "Media.Diagnostic.RefreshRow.Title")]
    [DataRow("重新顯示工作列音樂控制列", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("移到第二台顯示器", "Common.TargetMonitor")]
    [DataRow("將播放列縮窄", "DisplayModes.Width.Row.Fixed.Title")]
    [DataRow("待機要打開小黑膠", "DisplayModes.Rest.Component.QuickLaunchNote")]
    [DataRow("其他影片播放器能接入嗎", "Media.AllowOtherSources.Title")]
    [DataRow("show music controls on the taskbar", "DisplayModes.Placement.Row.Enabled.Title")]
    [DataRow("what shows when the music is stopped", "Settings.Capsule.Idle")]
    [DataRow("turn my music up with the wheel", "DisplayModes.Rest.Row.VolumeButton.Title")]
    [DataRow("player missing while playing", "Media.Diagnostic.RefreshRow.Title")]
    public void Bug372_ShortActionsAndTheirObjects(string query, string expected) =>
        Bug335_DescribeTheProblemWithoutKnowingTheLabel(query, expected);

    [TestMethod]
    [DataRow("hide all controls on the taskbar")]
    [DataRow("turn off music with the wheel")]
    [DataRow("turn the wheel to move the music bar")]
    [DataRow("hide music controls on the desktop")]
    [DataRow("在第二台螢幕關閉影片")]
    [DataRow("一键锁屏")]
    [DataRow("切換影片播放器的字幕")]
    [DataRow("打开唱片文件")]
    public void Bug372_UnrelatedCommandsKeepAllOfTheirConstraints(string query) =>
        Bug335_DoNotDropOtherSurfacesOrUnknownRequirements(query);

    [TestMethod]
    [DataRow("双行歌词", true)]
    [DataRow("第二行內容", true)]
    [DataRow("TWO-LINE LYRICS", true)]
    [DataRow("two line lyrics?", true)]
    [DataRow("convert a two-line file", false)]
    [DataRow("怎么导出双行歌词", false)]
    [DataRow("two line subtitles", false)]
    public void Bug373_TwoLineQueriesNowLeadDirectlyToTheSupportedControls(string query, bool offer)
    {
        foreach (var entries in Locales)
        {
            var hits = SettingsSearchPolicy.Search(query, entries);
            Assert.AreEqual(offer, hits.Any(h => h.TargetKey is "Lyrics.Row.TwoLine.Title" or "Lyrics.Row.SecondLine.Title"), query);
            Assert.IsTrue(entries.Any(entry => entry.TargetKey == "Lyrics.Row.CapsuleNextLine.Title"));
        }
    }

    private static readonly SettingsSearchEntry[][] Locales =
        [SettingsSearchIndex.Build(LocalizationLanguage.SimplifiedChinese),
         SettingsSearchIndex.Build(LocalizationLanguage.TraditionalChinese),
         SettingsSearchIndex.Build(LocalizationLanguage.English)];
}
