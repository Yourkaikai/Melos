using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class NativeSnapshotReadsTests
{
    [TestMethod]
    public void PollSlowerThanTimerStillPublishesWithoutOverlapping()
    {
        var reads = new NativeSnapshotReads();
        long? pending = null;
        int started = 0, published = 0, peakPending = 0, inFlight = 0;
        int due = -1;
        for (int now = 0; now <= 15_000; now += 50)
        {
            if (pending is { } done && now == due)
            {
                if (reads.IsCurrent(done)) published++;
                reads.End(done);
                pending = null;
                inFlight--;
            }
            if (now < 15_000 && now % 1250 == 0 && reads.TryBeginPoll() is { } read)
            {
                pending = read;
                started++;
                peakPending = Math.Max(peakPending, ++inFlight);
                due = now + 1700;
            }
        }
        Assert.AreEqual(6, started);
        Assert.AreEqual(6, published);
        Assert.AreEqual(1, peakPending);
    }

    [TestMethod]
    public void TrackChangeAndCommandSupersedeSlowPollAndOlderCompletionsCannotUnlockThem()
    {
        var reads = new NativeSnapshotReads();
        var slow = reads.TryBeginPoll()!.Value;
        var changedTrack = reads.Begin();
        var command = reads.Begin();
        Assert.IsFalse(reads.IsCurrent(slow));
        Assert.IsFalse(reads.IsCurrent(changedTrack));
        Assert.IsTrue(reads.IsCurrent(command));
        reads.End(changedTrack);
        reads.End(slow);
        Assert.IsNull(reads.TryBeginPoll());
        reads.End(command);
        Assert.IsNotNull(reads.TryBeginPoll());
    }

    [TestMethod]
    public void ReconnectCanPollImmediatelyAndLateReturnsCannotPublishOrUnlockTheNewRead()
    {
        var reads = new NativeSnapshotReads();
        var retired = reads.Begin();
        reads.Invalidate();
        var fresh = reads.TryBeginPoll()!.Value;
        reads.End(retired);
        Assert.IsFalse(reads.IsCurrent(retired));
        Assert.IsTrue(reads.IsCurrent(fresh));
        Assert.IsNull(reads.TryBeginPoll());
        reads.End(fresh);
        Assert.IsNotNull(reads.TryBeginPoll());
    }
}
