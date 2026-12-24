using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class SessionMetadataReadTests
{
    [TestMethod]
    public async Task Bug702_SkipIgnoresOldMetadataThenVerifiesOnlyTheNewCover()
    {
        var before = ("Wrong", "Artist");
        var shown = before;
        var next = ("The Wave", "Artist");
        var replies = new Queue<(string, string)>([before, ("", ""), next, next]);
        var published = new List<(string, string)>();
        await MediaSessionService.RecoverSpotifySkipAsync(before, () => true, () => shown, accept =>
        {
            var reply = replies.Dequeue();
            if (accept(reply)) published.Add(shown = reply);
            return Task.CompletedTask;
        }, _ => Task.CompletedTask);

        CollectionAssert.AreEqual(new[] { next, next }, published);
        Assert.AreEqual(0, replies.Count);
    }

    [TestMethod]
    public async Task Bug702_NewerSkipOrSessionRetiresAnInFlightRead()
    {
        var before = ("A", "Artist");
        bool current = true;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        var pending = MediaSessionService.RecoverSpotifySkipAsync(before, () => current, () => before, async accept =>
        {
            reads++;
            await release.Task;
            Assert.IsFalse(accept(("B", "Artist")));
        }, _ => Task.CompletedTask);
        current = false;
        release.SetResult();
        await pending;
        Assert.AreEqual(1, reads);
    }

    [TestMethod]
    public async Task Bug702_AnEventWinsOverAnOlderReadAndStaleArtwork()
    {
        var before = ("A", "Artist");
        var shown = before;
        int reads = 0;
        await MediaSessionService.RecoverSpotifySkipAsync(before, () => true, () => shown, accept =>
        {
            reads++;
            shown = ("C", "Artist");
            Assert.IsFalse(accept(("B", "Artist")));
            return Task.CompletedTask;
        }, _ => Task.CompletedTask);
        Assert.AreEqual(2, reads);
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
