using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class AppleMusicTimelineTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
    private readonly AppleMusicTimeline _timeline = new();
    private readonly object _session = new();
    private static MediaSnapshot Report(double raw, double time) => MediaSnapshot.Disconnected with
    {
        IsConnected = true, IsPlaying = true, CanSeek = true, SourceId = AppleMusicTimeline.SourceId, Title = "Song",
        Position = raw, Duration = 202, PlaybackRate = 1, TimelineUpdatedAt = Start.AddSeconds(time)
    };
    private MediaSnapshot Read(double raw, double time) => _timeline.Apply(Report(raw, time), _session, "", 1, Start.AddSeconds(time));
    private static double Display(MediaSnapshot snapshot, double time) =>
        TaskbarExperiencePolicy.GetPosition(snapshot, Start.AddSeconds(time));

    [TestMethod]
    public void WholeSecondTicksRemainInPhaseThroughRepeatsSkippedSecondsAndLateRefreshes()
    {
        // Selected publications from the native player. The audio fingerprint placed the start
        // 99 ms before its first valid zero; the raw progress loses over a second in this interval.
        double audioStart = -0.099;
        foreach (var (time, raw) in new (double, int)[] { (0, 0), (1.018, 0), (1.768, 1), (2.752, 1),
            (3.767, 2), (9.768, 8), (22.917, 21), (23.930, 22), (24.940, 24), (29.998, 29) })
        {
            var snapshot = Read(raw, time);
            Assert.AreEqual(raw, snapshot.Position);
            Assert.AreEqual(Start.AddSeconds(time), snapshot.TimelineUpdatedAt);
            Assert.AreEqual(time + 0.4 - audioStart, Display(snapshot, time + 0.4), 0.25);
            Assert.AreEqual(snapshot, _timeline.Apply(snapshot, _session, "", 1, Start.AddSeconds(time + 0.8)));
        }
    }

    [TestMethod]
    public void SeekReplayAndAnUnreportedPauseEstablishTheirOwnClock()
    {
        Read(180, 0);
        var seek = Read(26, 1.731);
        Assert.AreEqual(26.5, Display(seek, 1.731), 0.001);
        Read(26, 2.732);
        var moving = Read(27, 3.749);
        var beforePause = Display(moving, 3.749);
        Assert.AreEqual(28.518, beforePause, 0.001);
        Assert.IsTrue(Display(moving, 10.749) <= beforePause + 2);
        var resumed = Read(27, 10.749);
        Assert.AreEqual(beforePause, Display(resumed, 10.749), 0.001);
        Assert.AreEqual(beforePause + 1.01, Display(Read(28, 11.759), 11.759), 0.001);
        Assert.AreEqual(0, Display(Read(0, 12.400), 12.400));
    }

    [TestMethod]
    public void MidTrackJoinWaitsForProgressAndFrozenRepublicationsStayBounded()
    {
        Assert.AreEqual(71, Display(Read(71, 0), 0));
        Assert.AreEqual(73.5, Display(Read(72, 1.01), 1.01), 0.001);
        Read(72, 2.02);
        var frozen = Read(72, 3.03);
        Assert.AreEqual(75, Display(frozen, 30), 0.001);
        Assert.AreEqual(75, Display(Read(72, 4.04), 30), 0.001);
        var older = _timeline.Apply(Report(68, 2), _session, "", 1, Start.AddSeconds(4.1));
        Assert.AreEqual(72, older.Position);
        Assert.AreEqual(Start.AddSeconds(4.04), older.TimelineUpdatedAt);
        var stale = _timeline.Apply(Report(100, 5), _session, "", 1, Start.AddSeconds(12));
        Assert.AreEqual(100, Display(stale, 20), 0.001);
    }

    [TestMethod]
    public void PausesNewTracksSessionsAndOtherSourcesCannotInheritAPreviousEstimate()
    {
        Read(60, 0);
        Read(61, 1.01);
        var paused = Report(61, 1.01) with { IsPlaying = false };
        Assert.AreSame(paused, _timeline.Apply(paused, _session, "", 1, Start.AddSeconds(2)));
        Assert.AreEqual(61, Display(paused, 30));
        Assert.AreEqual(61, Display(Read(61, 3), 3));
        Read(62, 4.01);
        var next = Report(63, 5) with { Title = "Another recording" };
        Assert.AreEqual(63, Display(_timeline.Apply(next, _session, "", 1, Start.AddSeconds(5)), 5));
        Assert.AreEqual(64, Display(_timeline.Apply(next with { Position = 64, TimelineUpdatedAt = Start.AddSeconds(6) },
            new object(), "", 1, Start.AddSeconds(6)), 6));
        foreach (var report in new[] { Report(64, 6) with { SourceId = "chrome.exe" },
            Report(64.125, 6), Report(64, 6) with { PlaybackRate = 2 }, Report(64, 6) with { Duration = 0 } })
            Assert.AreSame(report, _timeline.Apply(report, _session, "", 1, Start.AddSeconds(6)));
        Assert.AreEqual(64, Display(Read(64, 6), 6));
    }

    [TestMethod]
    public void ADisplayEstimateNearAnUnacknowledgedTargetCannotConfirmTheSeek()
    {
        var pending = new PanelSeekConfirmation();
        var initial = Read(70, 0);
        pending.Begin(initial, 71.5, Start.AddSeconds(0.1));
        var next = Read(71, 1.1);
        Assert.AreEqual(72.5, Display(next, 1.1), 0.001);
        Assert.AreEqual(PanelSeekOutcome.Waiting, pending.Read(next, Start.AddSeconds(1.1)).Outcome);
        var landing = Read(74, 1.5);
        Assert.AreEqual(PanelSeekOutcome.Confirmed, pending.Read(landing, Start.AddSeconds(1.5)).Outcome);
    }
}
