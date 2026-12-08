using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class PanelSeekConfirmationTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 8, 0, 0, TimeSpan.Zero);
    private static MediaSnapshot Track(bool playing = false) => MediaSnapshot.Disconnected with
    {
        IsConnected = true, CanSeek = true, IsPlaying = playing, SourceId = "player", Title = "Song", Artist = "Artist",
        Position = 20, Duration = 240, TimelineUpdatedAt = Now - TimeSpan.FromSeconds(1)
    };

    [TestMethod]
    public void StaleTimelineCannotPullTheReleasedThumbBack()
    {
        var state = new PanelSeekConfirmation();
        var track = Track();
        state.Begin(track, 120, Now);
        var held = state.Read(track with { SourceName = "Artwork refresh" }, Now + TimeSpan.FromSeconds(1));
        Assert.IsTrue(held.IsHolding);
        Assert.AreEqual(120, held.Position);
        Assert.AreEqual(PanelSeekOutcome.Waiting, held.Outcome);
    }

    [TestMethod]
    public void FreshMatchingTimelineConfirmsButFreshWrongPositionDoesNot()
    {
        var state = new PanelSeekConfirmation();
        var track = Track();
        state.Begin(track, 120, Now);
        Assert.IsTrue(state.Read(track with { TimelineUpdatedAt = Now }, Now).IsHolding);
        var confirmed = state.Read(track with { Position = 120, TimelineUpdatedAt = Now }, Now + TimeSpan.FromMilliseconds(300));
        Assert.IsFalse(confirmed.IsHolding);
        Assert.AreEqual(PanelSeekOutcome.Confirmed, confirmed.Outcome);
        Assert.AreEqual(120, confirmed.Position);
        Assert.IsFalse(state.IsPending);
    }

    [TestMethod]
    public void UnchangedTimestampDoesNotConfirmEvenWhenItsOldPositionCoincides()
    {
        var state = new PanelSeekConfirmation();
        var track = Track();
        state.Begin(track, 20, Now);
        Assert.IsTrue(state.Read(track, Now + TimeSpan.FromMilliseconds(100)).IsHolding);
    }

    [TestMethod]
    public void PlayingHoldAdvancesAtPlaybackRateAndPauseKeepsItsCurrentPosition()
    {
        var state = new PanelSeekConfirmation();
        var track = Track(true) with { PlaybackRate = 2 };
        state.Begin(track, 100, Now);
        Assert.AreEqual(102, state.Read(track, Now + TimeSpan.FromSeconds(1)).Position);
        Assert.AreEqual(104, state.Read(track with { IsPlaying = false }, Now + TimeSpan.FromSeconds(2)).Position);
        Assert.AreEqual(104, state.Read(track with { IsPlaying = false }, Now + TimeSpan.FromSeconds(3)).Position);
    }

    [TestMethod]
    public void UnconfirmedRequestTimesOutOnceAndRestoresActualPosition()
    {
        var state = new PanelSeekConfirmation();
        var track = Track();
        state.Begin(track, 160, Now);
        var timedOut = state.Read(track, Now + PanelSeekConfirmation.ConfirmationTimeout);
        Assert.IsFalse(timedOut.IsHolding);
        Assert.AreEqual(20, timedOut.Position);
        Assert.AreEqual(PanelSeekOutcome.TimedOut, timedOut.Outcome);
        Assert.AreEqual(PanelSeekOutcome.None, state.Read(track, Now + TimeSpan.FromSeconds(10)).Outcome);
    }

    [TestMethod]
    public void NewTrackOrLostSeekCapabilityCancelsAnOldRequest()
    {
        foreach (var next in new[] { Track() with { Title = "Next song" }, Track() with { SourceId = "other" },
            Track() with { Artist = "Other artist" }, Track() with { Duration = 100 }, Track() with { CanSeek = false },
            MediaSnapshot.Disconnected })
        {
            var state = new PanelSeekConfirmation();
            state.Begin(Track(), 160, Now);
            var result = state.Read(next, Now + TimeSpan.FromMilliseconds(100));
            Assert.AreEqual(PanelSeekOutcome.ContextChanged, result.Outcome);
            Assert.IsFalse(result.IsHolding);
        }
    }

    [TestMethod]
    public void OldCompletionOrFailureCannotClearANewerRequest()
    {
        var state = new PanelSeekConfirmation();
        var old = state.Begin(Track(), 60, Now);
        var current = state.Begin(Track(), 160, Now + TimeSpan.FromMilliseconds(100));
        Assert.IsFalse(state.Fail(old));
        Assert.AreEqual(160, state.Read(Track(), Now + TimeSpan.FromMilliseconds(200)).Position);
        Assert.IsTrue(state.Fail(current));
        Assert.IsFalse(state.IsPending);
    }

    [TestMethod]
    public void CloseCancellationAndInvalidRangesNeverLeaveAHold()
    {
        var state = new PanelSeekConfirmation();
        var request = state.Begin(Track(), 160, Now);
        state.Cancel();
        Assert.IsFalse(state.Fail(request));
        Assert.IsFalse(state.Read(Track(), Now).IsHolding);
        Assert.AreEqual(0, state.Begin(Track() with { Duration = double.NaN }, 50, Now));
        Assert.AreEqual(0, state.Begin(Track() with { CanSeek = false }, 50, Now));
        Assert.AreEqual(0, state.Begin(MediaSnapshot.Disconnected, 50, Now));
    }

    [TestMethod]
    public void TargetsStayInsideTheTrackIncludingBothEndpoints()
    {
        foreach (var (target, expected) in new[] { (-20d, 0d), (300d, 240d), (double.NaN, 0d) })
        {
            var state = new PanelSeekConfirmation();
            state.Begin(Track(), target, Now);
            Assert.AreEqual(expected, state.Read(Track(), Now).Position);
        }
    }

    [TestMethod]
    public void BufferedAsyncSeekStartingAtTargetConfirmsWhileUnseekedTrajectoryDoesNot()
    {
        // Player buffers 1.4s during an online seek to 100s and begins playback at 100.0s at T0+1.4s.
        var state = new PanelSeekConfirmation();
        var track = Track(playing: true);
        state.Begin(track, 100, Now);
        var buffered = state.Read(
            track with { Position = 100.0, TimelineUpdatedAt = Now + TimeSpan.FromMilliseconds(1400) },
            Now + TimeSpan.FromMilliseconds(1400));
        Assert.IsFalse(buffered.IsHolding);
        Assert.AreEqual(PanelSeekOutcome.Confirmed, buffered.Outcome);
        Assert.AreEqual(100.0, buffered.Position, 1e-6);

        // 2x playback rate with 0.8s buffering must also confirm.
        var fastState = new PanelSeekConfirmation();
        var fastTrack = Track(playing: true) with { PlaybackRate = 2.0 };
        fastState.Begin(fastTrack, 120, Now);
        var fastConfirmed = fastState.Read(
            fastTrack with { Position = 120.0, TimelineUpdatedAt = Now + TimeSpan.FromMilliseconds(800) },
            Now + TimeSpan.FromMilliseconds(800));
        Assert.AreEqual(PanelSeekOutcome.Confirmed, fastConfirmed.Outcome);

        // Unseeked natural playback continuing near 20s + 1.4s must NOT falsely confirm a jump to 100s.
        var unseekedState = new PanelSeekConfirmation();
        unseekedState.Begin(track, 100, Now);
        var unseeked = unseekedState.Read(
            track with { Position = 22.4, TimelineUpdatedAt = Now + TimeSpan.FromMilliseconds(1400) },
            Now + TimeSpan.FromMilliseconds(1400));
        Assert.IsTrue(unseeked.IsHolding);
        Assert.AreEqual(PanelSeekOutcome.Waiting, unseeked.Outcome);
    }

    [TestMethod]
    public void PeekReportsTimeoutWithoutConsumingPendingState()
    {
        var state = new PanelSeekConfirmation();
        var track = Track();
        state.Begin(track, 160, Now);

        var peeked = state.Peek(track, Now + PanelSeekConfirmation.ConfirmationTimeout);
        Assert.AreEqual(PanelSeekOutcome.TimedOut, peeked.Outcome);
        Assert.IsTrue(state.IsPending, "Peek must never clear _pending before UpdateProgress consumes TimedOut.");

        var consumed = state.Read(track, Now + PanelSeekConfirmation.ConfirmationTimeout);
        Assert.AreEqual(PanelSeekOutcome.TimedOut, consumed.Outcome);
        Assert.IsFalse(state.IsPending);
    }
}
