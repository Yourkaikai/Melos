using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QQMusicPlaybackModeTests
{
    private const int Invisible = 0x8000;

    private static (string? Name, int State)[] Controls() =>
        [("雷达播放", Invisible), ("列表循环", Invisible), ("顺序播放", Invisible),
         ("随机播放", Invisible), ("单曲循环", Invisible)];

    [DataTestMethod]
    [DataRow(0, MediaRepeatMode.Radar)]
    [DataRow(1, MediaRepeatMode.All)]
    [DataRow(2, MediaRepeatMode.Off)]
    [DataRow(3, MediaRepeatMode.Shuffle)]
    [DataRow(4, MediaRepeatMode.One)]
    public void ReadsTheVisibleNativeControlEvenWhenThePlayerIsOffscreen(int index, MediaRepeatMode expected)
    {
        var controls = Controls();
        controls[index].State = 0x10000; // STATE_SYSTEM_OFFSCREEN
        Assert.AreEqual(expected, QQMusicPlaybackMode.ResolveButtons(controls));
    }

    [TestMethod]
    public void RejectsSkinChangesAndIntermediateStates()
    {
        var controls = Controls();
        Assert.AreEqual(MediaRepeatMode.Unavailable, QQMusicPlaybackMode.ResolveButtons(controls));
        controls[0].State = controls[1].State = 0;
        Assert.AreEqual(MediaRepeatMode.Unavailable, QQMusicPlaybackMode.ResolveButtons(controls));
        controls[0].State = Invisible;
        controls[3].Name = "列表循环";
        Assert.AreEqual(MediaRepeatMode.Unavailable, QQMusicPlaybackMode.ResolveButtons(controls));
        controls[3].Name = "播放模式";
        Assert.AreEqual(MediaRepeatMode.Unavailable, QQMusicPlaybackMode.ResolveButtons(controls));
    }

    [TestMethod]
    public void SingleRepeatReturnsToAModeOfferedByTheCurrentQueue()
    {
        // QQ renders its icon font as additional text elements in each menu row.
        Assert.AreEqual(MediaRepeatMode.Radar,
            QQMusicPlaybackModeMenu.NextFromLabels(["剧", "雷达播放", "剦", "单曲循环"]));
        Assert.AreEqual(MediaRepeatMode.Shuffle,
            QQMusicPlaybackModeMenu.NextFromLabels(["列表循环", "单曲循环", "顺序播放", "随机播放"]));
        Assert.AreEqual(MediaRepeatMode.Unavailable,
            QQMusicPlaybackModeMenu.NextFromLabels(["单曲循环"]));
        Assert.AreEqual(MediaRepeatMode.Unavailable,
            QQMusicPlaybackModeMenu.NextFromLabels(["雷达播放", "单曲循环", "随机播放"]));
    }

    [DataTestMethod]
    [DataRow(MediaRepeatMode.Radar, MediaRepeatMode.Unavailable, MediaRepeatMode.One)]
    [DataRow(MediaRepeatMode.One, MediaRepeatMode.Radar, MediaRepeatMode.Radar)]
    [DataRow(MediaRepeatMode.One, MediaRepeatMode.Shuffle, MediaRepeatMode.Shuffle)]
    [DataRow(MediaRepeatMode.One, MediaRepeatMode.Unavailable, MediaRepeatMode.Shuffle)]
    public void RadarRequiresAConfirmedQueueButOrdinaryShuffleSurvivesMissingMenuAccess(
        MediaRepeatMode current, MediaRepeatMode menuChoice, MediaRepeatMode expected)
    {
        Assert.AreEqual(expected, QQMusicPlaybackMode.NextMode(current, menuChoice));
    }
}
