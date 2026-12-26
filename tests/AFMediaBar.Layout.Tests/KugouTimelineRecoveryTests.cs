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
