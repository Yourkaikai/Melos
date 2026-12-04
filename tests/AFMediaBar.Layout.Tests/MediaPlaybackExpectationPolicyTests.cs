using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>播放期望闩锁"跳转即解除"的纯策略测试。 / Pure policy tests for the expectation latch's seek-disarm rule.</summary>
[TestClass]
public sealed class MediaPlaybackExpectationPolicyTests
{
    [TestMethod]
    public void PauseWaitsThroughStalePollsAndFreezesTheDisplayedPositionUntilConfirmed()
    {
        var now = DateTimeOffset.UtcNow;
        var old = MediaSnapshot.Disconnected with { IsConnected = true, Title = "A", IsPlaying = true,
            Position = 17, Duration = 210, TimelineUpdatedAt = now.AddSeconds(-3) };
        var latch = new MediaPlaybackExpectation();
        latch.Arm(old, false, now);
        // The catalog already said paused when the fresh manager still saw playing.
        latch.Apply(old with { IsPlaying = false }, false, now);
        Assert.IsTrue(latch.IsActive);
        var delayed = old with { Position = 27.1, TimelineUpdatedAt = now.AddSeconds(7) };
        var paused = latch.Apply(delayed, true, now.AddSeconds(7));
        Assert.IsTrue(latch.IsActive);
        Assert.IsFalse(paused.IsPlaying);
        Assert.AreEqual(20, paused.Position, 0.001);
        var confirmed = delayed with { IsPlaying = false, Position = 20.1 };
        Assert.AreEqual(confirmed, latch.Apply(confirmed, true, now.AddSeconds(8)));
        Assert.IsFalse(latch.IsActive);
    }

    [TestMethod]
    public void HandoverKeepsCommandsOnTheIntendedTrackAndReleasesOnSeekOrTimeout()
    {
        var now = DateTimeOffset.UtcNow;
        var track = MediaSnapshot.Disconnected with { IsConnected = true, Title = "同名", Artist = "甲",
            Position = 60, Duration = 200, TimelineUpdatedAt = now };
        var latch = new MediaPlaybackExpectation();
        latch.Arm(track, true, now);
        var other = track with { Artist = "乙", Duration = 0, Position = 0 };
        Assert.AreEqual(other, latch.Apply(other, true, now));
        latch.Arm(other, true, now);
        var firstClock = other with { Duration = 224, Position = 81, TimelineUpdatedAt = now.AddSeconds(1) };
        var resolved = latch.Apply(firstClock, true, now.AddSeconds(1));
        Assert.IsTrue(resolved.IsPlaying);
        Assert.AreEqual(81, resolved.Position, 0.001);
        Assert.AreEqual(firstClock, latch.Apply(firstClock, true, now.AddSeconds(15)));
        latch.Arm(track, true, now);
        var seek = track with { Position = 102, TimelineUpdatedAt = now.AddSeconds(1) };
        Assert.AreEqual(seek, latch.Apply(seek, true, now.AddSeconds(1)));
        Assert.IsFalse(latch.IsActive);
    }

    [TestMethod]
    public void ExpectedPositionExtrapolatesByPlaybackRate()
    {
        var atRateOne = MediaPlaybackExpectationPolicy.ExpectedPosition(30, 1, TimeSpan.FromSeconds(10));
        var atDoubleRate = MediaPlaybackExpectationPolicy.ExpectedPosition(30, 2, TimeSpan.FromSeconds(10));

        Assert.AreEqual(40, atRateOne, 1e-9);
        Assert.AreEqual(50, atDoubleRate, 1e-9);
    }

    [TestMethod]
    public void ExpectedPositionClampsNegativeElapsedAndNonPositiveRate()
    {
        var negativeElapsed = MediaPlaybackExpectationPolicy.ExpectedPosition(30, 1, TimeSpan.FromSeconds(-5));
        var nonPositiveRate = MediaPlaybackExpectationPolicy.ExpectedPosition(30, 0, TimeSpan.FromSeconds(10));

        Assert.AreEqual(30, negativeElapsed, 1e-9);
        Assert.AreEqual(40, nonPositiveRate, 1e-9);
    }

    [TestMethod]
    public void DeviationWithinToleranceIsNotASeek()
    {
        // 正常播放：外推与上报同源同速，只有秒级粒度内的抖动。
        // Ordinary playback: extrapolation and reporting share one source and rate; only sub-second jitter.
        Assert.IsFalse(MediaPlaybackExpectationPolicy.IsSeek(40, 40.4, toleranceSeconds: 5));
        Assert.IsFalse(MediaPlaybackExpectationPolicy.IsSeek(40, 42, toleranceSeconds: 2));
    }

    [TestMethod]
    public void DeviationBeyondToleranceInEitherDirectionIsASeek()
    {
        // 片段播放回跳与手动前跳都要解除；容差边界（恰好相等）不算跳转。
        // A segment jump back and a manual jump forward both disarm; the boundary (exactly equal) is not a seek.
        Assert.IsTrue(MediaPlaybackExpectationPolicy.IsSeek(120, 30, toleranceSeconds: 5));
        Assert.IsTrue(MediaPlaybackExpectationPolicy.IsSeek(30, 120, toleranceSeconds: 5));
        Assert.IsFalse(MediaPlaybackExpectationPolicy.IsSeek(30, 35, toleranceSeconds: 5));
    }

    [TestMethod]
    public void NonFiniteReadsAreNeverASeek()
    {
        // 读取异常产生的非有限值交给读取失败路径，不算跳转。
        // A non-finite value from a failed read belongs to the read-failure path, not to a seek.
        Assert.IsFalse(MediaPlaybackExpectationPolicy.IsSeek(double.NaN, 30, toleranceSeconds: 5));
        Assert.IsFalse(MediaPlaybackExpectationPolicy.IsSeek(30, double.PositiveInfinity, toleranceSeconds: 5));
    }
}
