using System;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// "正在播放"宣称的可信度：宣称必须有时间轴佐证——真正在播的来源秒级刷新时间轴，
/// 浏览器页面停播后宣称残留、时间轴死在 0:00 的形态必须被识破（它曾把自动跟随永久钉死在死会话上）。
/// Trust test for a "playing" claim: claims need timeline evidence — a real source refreshes its timeline at
/// second cadence, while a browser's residual claim with a timeline dead at 0:00 must be unmasked (it used to
/// pin auto-follow to a dead session forever).
/// </summary>
[TestClass]
public sealed class MediaPlaybackClaimPolicyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-09-25T12:00:00Z");

    [TestMethod]
    public void Bug969_RollingTheClockBackDoesNotGrantPermanentPlaybackOwnership()
    {
        Assert.IsFalse(MediaPlaybackClaimPolicy.IsTimelineFresh(Now.AddHours(1), Now));
        Assert.IsTrue(MediaPlaybackClaimPolicy.IsTimelineFresh(Now.AddMilliseconds(100), Now));
        Assert.IsTrue(MediaSessionRecoveryPolicy.ShouldRebuild(true, true, Now, Now.AddHours(1), TimeSpan.FromSeconds(10)));
        var target = new MediaPlaybackExpectation();
        target.Arm(AFMediaBar.Classes.Models.MediaSnapshot.Disconnected, true, Now);
        Assert.IsTrue(target.HasExpired(Now.AddHours(-1)));
    }

    [TestMethod]
    public void RecentlyUpdatedTimelineBacksTheClaim()
    {
        Assert.IsTrue(MediaPlaybackClaimPolicy.IsTimelineFresh(Now.AddSeconds(-2), Now));
        // 窗口边界本身仍算新鲜。/ The window boundary itself still counts as fresh.
        Assert.IsTrue(MediaPlaybackClaimPolicy.IsTimelineFresh(
            Now - MediaPlaybackClaimPolicy.FreshClaimWindow, Now));
    }

    [TestMethod]
    public void TimelineOlderThanTheWindowIsStale()
    {
        Assert.IsFalse(MediaPlaybackClaimPolicy.IsTimelineFresh(Now.AddSeconds(-20), Now));
    }

    [TestMethod]
    public void TimelineThatNeverUpdatedIsNeverFresh()
    {
        // 浏览器页面从不上报时间轴（0:00/0:00，LastUpdatedTime 为默认零值）：宣称永远没有佐证。
        // A browser page never reports a timeline (0:00/0:00, default LastUpdatedTime): the claim never has evidence.
        Assert.IsFalse(MediaPlaybackClaimPolicy.IsTimelineFresh(default, Now));
    }

    [TestMethod]
    public void TrustedClaimRequiresBothPlayingAndFreshTimeline()
    {
        Assert.IsTrue(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: true, timelineLastUpdated: Now.AddSeconds(-2), now: Now));
        // 宣称 Playing 但时间轴死了 → 不可信。/ Claiming Playing with a dead timeline → untrusted.
        Assert.IsFalse(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: true, timelineLastUpdated: Now.AddSeconds(-20), now: Now));
        // 时间轴新鲜但没宣称在播 → 不可信。/ Fresh timeline but not claiming Playing → untrusted.
        Assert.IsFalse(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: false, timelineLastUpdated: Now.AddSeconds(-2), now: Now));
    }

    [TestMethod]
    public void FreshnessWindowCoversSlowestUpdateRhythmAndOneStatusEcho()
    {
        // 播放中的时间轴更新是秒级；窗口必须盖过最慢节奏与 QQ 音乐约 10 秒的状态回声，
        // 又必须短到谎报不会无限期地守不住位置。
        // Playing timelines update at second cadence; the window must cover the slowest rhythm and QQ Music's
        // ~10 s status echo while staying short enough that a lie cannot hold the bar indefinitely.
        Assert.IsTrue(MediaPlaybackClaimPolicy.FreshClaimWindow > TimeSpan.FromSeconds(10));
        Assert.IsTrue(MediaPlaybackClaimPolicy.FreshClaimWindow <= TimeSpan.FromSeconds(30));
    }
}
