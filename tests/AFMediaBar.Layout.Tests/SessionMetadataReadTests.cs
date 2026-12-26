using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class SessionMetadataReadTests
{
    [TestMethod]
    public void MyPlayerGoVideoDoesNotExposeItsTitleOrTriggerAPollingLoop()
    {
        var state = new SessionMetadataRead<string>();
        var now = DateTimeOffset.UtcNow;
        Assert.IsTrue(state.TryBeginRead(false, now, out var song));
        Assert.IsTrue(state.TryComplete(song, "song", now));
        state.Invalidate();
        Assert.IsTrue(state.TryBeginRead(false, now, out var video));
        Assert.IsTrue(state.TryComplete(video, "video", now, excluded: true));
        Assert.IsNull(state.Value);
        Assert.IsFalse(state.TryBeginRead(false, now.AddMinutes(1), out _));

        state.Invalidate();
        Assert.IsTrue(state.TryBeginRead(false, now, out var stale));
        state.Invalidate();
        Assert.IsFalse(state.TryComplete(stale, "old song", now));
        Assert.IsNull(state.Value);
        Assert.IsTrue(state.TryBeginRead(false, now, out var current));
        Assert.IsTrue(state.TryComplete(current, "new song", now));
        Assert.AreEqual("new song", state.Value);
    }

    [TestMethod]
    public void Bug330_AnOldConnectionCannotClearANewerSignalAndNewEventsStillInvalidateAnActiveRead()
    {
        var state = new SessionMetadataRead<string>();
        int queued = 0;
        Parallel.For(0, 100, _ =>
        {
            if (state.TryQueueSignal(0)) Interlocked.Increment(ref queued);
        });
        Assert.AreEqual(1, queued);
        Assert.IsTrue(state.TryQueueSignal(1));
        state.DequeueSignal(0);
        Assert.IsFalse(state.TryQueueSignal(1));
        state.DequeueSignal(1);
        var now = DateTimeOffset.UnixEpoch;
        Assert.IsTrue(state.TryBeginRead(false, now, out var stale));
        Assert.IsTrue(state.TryQueueSignal(1));
        state.DequeueSignal(1);
        state.Invalidate();
        Assert.IsFalse(state.TryComplete(stale, "old", now));
        Assert.IsTrue(state.TryBeginRead(false, now, out var live));
        Assert.IsTrue(state.TryComplete(live, "new", now));
        Assert.AreEqual("new", state.Value);
    }

    [TestMethod]
    public void OutOfOrderCallbacksDuringTheInitialReadCauseOneFreshReadForPanelAndSnapshot()
    {
        var state = new SessionMetadataRead<string>();
        var now = DateTimeOffset.UnixEpoch;
        Assert.IsTrue(state.TryBeginRead(false, now, out var initial));
        Assert.IsFalse(state.TryBeginRead(true, now, out _));
        int updates = 0;
        void UpdatePanel() => updates++;
        state.WaitForTitle(UpdatePanel);
        state.WaitForTitle(UpdatePanel);

        state.Invalidate(); // Callback for C arrives before the upstream callback for B.
        state.Invalidate();
        Assert.IsFalse(state.TryBeginRead(false, now, out _));
        Assert.IsFalse(state.TryComplete(initial, "old track", now));
        Assert.IsFalse(state.HasResult);
        Assert.IsTrue(state.TryBeginRead(false, now, out var current));
        Assert.IsFalse(state.TryBeginRead(true, now, out _));
        Assert.IsTrue(state.TryComplete(current, "new track", now));
        state.NotifyTitleReaders();
        Assert.AreEqual("new track", state.Value);
        Assert.AreEqual(1, updates);
        Assert.IsFalse(state.TryBeginRead(false, now, out _));
        Assert.IsTrue(state.TryBeginRead(true, now, out _));
    }

    [TestMethod]
    public void FailedInitialReadCanRetryWithoutAnImmediateRefreshLoop()
    {
        var state = new SessionMetadataRead<string>();
        var now = DateTimeOffset.UnixEpoch;
        Assert.IsTrue(state.TryBeginRead(false, now, out var first));
        Assert.IsTrue(state.TryComplete(first, null, now));
        Assert.IsTrue(state.HasResult);
        Assert.IsFalse(state.TryBeginRead(true, now, out _));

        Assert.IsTrue(state.TryBeginRead(false, now.AddSeconds(3), out var retry));
        Assert.IsFalse(state.HasResult);
        Assert.IsFalse(state.TryBeginRead(false, now.AddSeconds(4), out _));
        Assert.IsTrue(state.TryComplete(retry, "recovered", now.AddSeconds(4)));
        Assert.AreEqual("recovered", state.Value);
    }

    [TestMethod]
    public void OnlyAWaitingTitleReaderGetsOneRetryForTheSameRevision()
    {
        var state = new SessionMetadataRead<string>();
        Assert.IsTrue(state.TryBeginRead(false, DateTimeOffset.UnixEpoch, out var revision));
        Assert.IsFalse(state.ShouldRetryForTitleReaders(revision, 0));
        state.WaitForTitle(() => { });
        Assert.IsTrue(state.ShouldRetryForTitleReaders(revision, 0));
        Assert.IsFalse(state.ShouldRetryForTitleReaders(revision, 1));
        state.Invalidate();
        Assert.IsFalse(state.ShouldRetryForTitleReaders(revision, 0));
    }
}
