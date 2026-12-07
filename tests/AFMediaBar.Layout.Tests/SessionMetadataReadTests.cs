using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class SessionMetadataReadTests
{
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
