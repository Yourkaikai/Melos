using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class KugouTimelineRecoveryTests
{
    private static readonly MediaSnapshot MissingClock = MediaSnapshot.Disconnected with
    {
        IsConnected = true, IsPlaying = true, SourceId = "KuGou.exe",
        Title = "Song (Live)", Artist = "Singer", Duration = 220.4,
        CanSeek = true, KugouSession = ("session", "")
    };

    [TestMethod]
    public void Bug1373_ZeroClockRequiresVerifiedProgressEvenWhenTheArtistIsKnown()
    {
        var now = DateTimeOffset.UnixEpoch.AddMinutes(3);
        const string caption = "Singer - Song (Live) - 酷狗音乐";
        var track = MissingClock with { Duration = 0, CanSeek = false };
        Assert.IsNull(KugouClientControls.ConfirmHiddenClock(track, "Singer", caption, now, null, 101, 12));
        Assert.AreEqual(0d, TaskbarExperiencePolicy.GetLyricPosition(track, now));
        var sample = KugouClientControls.ConfirmCaptionClock(track, "Singer", caption, 73, 205, now);
        Assert.IsNotNull(sample);
        var restored = MediaSessionService.WithKugouTimeline(track, sample);
        Assert.AreEqual(205d, restored.Duration);
        Assert.IsFalse(restored.CanSeek);
        Assert.AreEqual(75d, TaskbarExperiencePolicy.GetLyricPosition(restored, now.AddSeconds(2)));
        Assert.AreEqual(73d, TaskbarExperiencePolicy.GetLyricPosition(restored with { IsPlaying = false }, now.AddSeconds(2)));
    }

    [TestMethod]
    [DoNotParallelize]
    public void Bug1373_CurrentDurationWinsOverAnOlderEditInThePercentCache()
    {
        var track = MissingClock with { Title = "Clock test 1373", Duration = 205 };
        KugouClientControls.RememberTrackDuration(track.Title, track.Artist, 301);
        try
        {
            Assert.AreEqual(205d, KugouClientControls.ResolveFallbackDuration(track, 260));
            Assert.AreEqual(260d, KugouClientControls.ResolveFallbackDuration(track with { Duration = 0 }, 260));
            Assert.AreEqual(301d, KugouClientControls.ResolveFallbackDuration(track with { Duration = 0 }, 0));
        }
        finally { KugouClientControls.ClearFallbackStateForTests(); }
    }

    [TestMethod]
    public void Bug936_TrayClockKeepsItsOriginOnlyDuringTheSameRecording()
    {
        var now = DateTimeOffset.UnixEpoch.AddMinutes(3);
        const string caption = "Singer - Song (Live) - 酷狗音乐";
        var track = MissingClock with { Artist = "酷狗音乐", Duration = 0, CanSeek = false };
        var anchor = new KugouClientState(36, 220, now.AddSeconds(-22), MediaRepeatMode.One,
            CanSeek: true, CaptionLyricsArtist: "Singer", ClockWindow: 101, ClockProcessId: 12);
        var continued = KugouClientControls.ConfirmHiddenClock(track, "Singer", caption, now, anchor, 101, 12);
        Assert.IsNotNull(continued);
        Assert.AreEqual(anchor.UpdatedAt, continued.UpdatedAt);
        Assert.AreEqual(58d, TaskbarExperiencePolicy.GetLyricPosition(
            MediaSessionService.WithKugouTimeline(track, continued), now));
        Assert.IsFalse(continued.CanSeek);
        Assert.AreEqual(MediaRepeatMode.Unavailable, continued.RepeatMode);
        var paused = track with { IsPlaying = false };
        Assert.AreEqual(36d, TaskbarExperiencePolicy.GetLyricPosition(
            MediaSessionService.WithKugouTimeline(paused, continued), now));
        foreach (var invalid in new KugouClientState?[]
        {
            null, anchor with { ClockWindow = 102 }, anchor with { ClockProcessId = 13 },
            anchor with { CaptionLyricsArtist = "Unknown" }, anchor with { UsesPercentFallback = true },
            anchor with { Position = 198 }, anchor with { UpdatedAt = now.AddMinutes(1) }
        })
            Assert.IsNull(KugouClientControls.ConfirmHiddenClock(track, "Singer", caption, now, invalid, 101, 12));
        foreach (var invalid in new[]
        {
            track with { Title = "Song" }, track with { Duration = 300 },
            track with { KugouSession = null }, track with { IsPlaybackChanging = true },
            track with { Artist = "Other" }, track with { TimelineUpdatedAt = now },
            track with { Position = 4, TimelineUpdatedAt = now.AddMinutes(-1) }
        })
            Assert.IsNull(KugouClientControls.ConfirmHiddenClock(invalid, "Singer", caption, now, anchor, 101, 12));
        Assert.IsNull(KugouClientControls.ConfirmHiddenClock(track, "Singer",
            "Singer - Song (Studio) - 酷狗音乐", now, anchor, 101, 12));
    }

    [TestMethod]
    public void Bug936_TrayTitleCanBeReverifiedWithoutMovingThePlaybackAnchor()
    {
        var now = DateTimeOffset.UtcNow;
        const string caption = "Singer - Song (Live) - 酷狗音乐";
        var anchor = new KugouClientState(36, 220, now.AddSeconds(-22), MediaRepeatMode.Unavailable,
            ClockWindow: 101, ClockProcessId: 12);
        var hidden = KugouClientControls.ConfirmHiddenClock(MissingClock, "Singer", caption, now, anchor, 101, 12);
        Assert.IsNotNull(hidden);
        var restored = MediaSessionService.WithKugouTimeline(MissingClock, hidden);
        Assert.AreEqual(58d, TaskbarExperiencePolicy.GetLyricPosition(restored, now), 0.01);
        Assert.AreEqual(anchor.UpdatedAt, restored.TimelineUpdatedAt);
        Assert.AreSame(MissingClock, MediaSessionService.WithKugouTimeline(MissingClock, anchor));
        var expired = KugouClientControls.ConfirmHiddenClock(MissingClock, "Singer", caption, now.AddSeconds(-20), anchor, 101, 12);
        Assert.IsNotNull(expired);
        Assert.AreSame(MissingClock, MediaSessionService.WithKugouTimeline(MissingClock, expired));
        var rewind = MissingClock with { TimelineUpdatedAt = now };
        Assert.AreSame(rewind, MediaSessionService.WithKugouTimeline(rewind, hidden));
    }

    [TestMethod]
    public void Bug931_SeekSupportDoesNotProveThatThePlayerReportedAClock()
    {
        var now = DateTimeOffset.UtcNow;
        var footer = new KugouClientState(56, 220, now, default);
        var lyrics = new LyricsResult("Test", LyricsTextParser.Parse("[00:02]First\n[00:54]Middle\n[01:02]Next"));
        var presenter = new LyricLinePresenter();
        foreach (var unset in new[] { default(DateTimeOffset), MediaPlaybackClaimPolicy.WinRtEpoch })
        {
            var raw = MissingClock with { Lyrics = lyrics, TimelineUpdatedAt = unset };
            Assert.AreEqual(string.Empty, presenter.Update(lyrics, 0).Text);
            var restored = MediaSessionService.WithKugouTimeline(raw, footer);
            Assert.IsTrue(restored.CanSeek);
            Assert.AreEqual(raw.Duration, restored.Duration);
            Assert.AreEqual(footer.UpdatedAt, restored.TimelineUpdatedAt);
            double position = TaskbarExperiencePolicy.GetLyricPosition(restored, now.AddSeconds(1));
            Assert.AreEqual(57d, position);
            Assert.AreEqual("Middle", presenter.Update(restored.Lyrics, position).Text);
        }
    }

    [TestMethod]
    public void Bug931_RespectRealZeroPositionsAndRejectConflictingOrStaleSamples()
    {
        var now = DateTimeOffset.UtcNow;
        var footer = new KugouClientState(56, 220, now, default);
        foreach (var raw in new[]
        {
            MissingClock with { TimelineUpdatedAt = now },
            MissingClock with { Position = 12 },
            MissingClock with { IsPlaying = false },
            MissingClock with { IsPlaybackChanging = true }
        })
            Assert.AreSame(raw, MediaSessionService.WithKugouTimeline(raw, footer));

        foreach (var invalid in new[]
        {
            footer with { Duration = 227 }, footer with { Duration = 205 },
            footer with { Position = 226 }, footer with { UpdatedAt = default },
            footer with { UpdatedAt = now.AddMinutes(-5) }
        })
            Assert.AreSame(MissingClock, MediaSessionService.WithKugouTimeline(MissingClock, invalid));

        var roundedEnd = MediaSessionService.WithKugouTimeline(MissingClock, footer with { Duration = 221, Position = 221 });
        Assert.AreEqual(MissingClock.Duration, roundedEnd.Position);
        var readOnly = MissingClock with { CanSeek = false };
        Assert.AreSame(readOnly, MediaSessionService.WithKugouTimeline(readOnly, footer with { Duration = 240 }));
        var standalone = readOnly with { Duration = 0, KugouSession = null };
        var timed = MediaSessionService.WithKugouTimeline(standalone, footer);
        Assert.AreEqual(footer.Duration, timed.Duration);
        Assert.AreEqual(footer.Position, timed.Position);
        Assert.IsFalse(timed.CanSeek);
    }

    [TestMethod]
    public void Bug931_ReturnToZeroRetiresThePreviousReadWithoutLoopingOnRepeatedZeros()
    {
        var previous = MissingClock with { Position = 80 };
        Assert.IsTrue(MediaSessionService.MustRestartKugouRead(previous, MissingClock, previous));
        Assert.IsTrue(MediaSessionService.MustRestartKugouRead(previous,
            MissingClock with { TimelineUpdatedAt = DateTimeOffset.UtcNow }, previous));
        Assert.IsFalse(MediaSessionService.MustRestartKugouRead(MissingClock, MissingClock, previous));
        Assert.IsTrue(MediaSessionService.MustRestartKugouRead(MissingClock, MissingClock with { Title = "Another" }, previous));
        Assert.IsTrue(MediaSessionService.MustRestartKugouRead(MissingClock, MissingClock with { Duration = 222.5 }, previous));
        Assert.IsTrue(MediaSessionService.MustRestartKugouRead(MissingClock,
            MissingClock with { KugouSession = ("other", "") }, previous));
    }
}
