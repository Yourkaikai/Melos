using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Runtime.InteropServices;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class NativeSessionDirectoryTests
{
    [TestMethod]
    public void Bug940_OneDeadPlayerCannotSkipSiblingOrDirectoryRemovals()
    {
        List<int> sequence = [];
        using var links = new SessionSubscriptions();
        links.Add(() => { }, () => { sequence.Add(1); throw new COMException(); });
        links.Add(() => { }, () => sequence.Add(2));
        Assert.ThrowsException<UnauthorizedAccessException>(() => links.Add(
            () => throw new UnauthorizedAccessException(), () => sequence.Add(3)));
        links.Dispose();
        links.Dispose();
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, sequence);
    }

    [TestMethod]
    public async Task Bug940_CoalescesConcurrentRefreshesAndRunsRetirementOnceAfterTheLastWriter()
    {
        using var release = new ManualResetEventSlim();
        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int scans = 0, detached = 0;
        var queue = new SessionScanQueue(() =>
        {
            Interlocked.Increment(ref scans);
            began.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(4));
        }, () => Interlocked.Increment(ref detached));
        var running = queue.Request();
        await began.Task.WaitAsync(TimeSpan.FromSeconds(3));
        try
        {
            Parallel.For(0, 1000, _ => Assert.AreSame(running, queue.Request()));
            Assert.AreEqual(1, scans);
        }
        finally { release.Set(); }
        await running.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.AreEqual(2, scans);
        await queue.Request(stop: true);
        await queue.Request();
        await queue.Request(stop: true);
        Assert.AreEqual(1, detached);
        Assert.AreEqual(2, scans);
    }

    [TestMethod]
    public void Bug940_Bug1088_DistinctFocusProxyMatchesPublishedTimelineOnlyWithinItsSource()
    {
        var now = DateTimeOffset.UtcNow;
        var newer = new NativeSessionSignal(Status.Playing, now, TimeSpan.FromMinutes(2));
        var focused = newer with { Updated = now.AddMinutes(-1), End = TimeSpan.FromMinutes(3) };
        object olderTab = new(), latestTab = new(), proxy = new(), single = new();
        NativeSessionSignal Read(object handle) => handle == latestTab ? newer : focused;
        var tabs = new[] { ("same", latestTab), ("same", olderTab), ("other", single) };
        List<object> observed = [];
        var first = NativeSessionDirectory.SelectControls(tabs, "same", proxy, Read, observed.Add);
        CollectionAssert.AreEquivalent(new[] { latestTab, olderTab }, observed);
        Assert.AreSame(olderTab, first["same"]);
        Assert.AreSame(single, first["other"]);
        var next = NativeSessionDirectory.SelectControls(tabs, "other", proxy, Read, _ => { });
        Assert.AreSame(latestTab, next["same"]);
        var replaced = NativeSessionDirectory.SelectControls(new[] { ("same", latestTab) },
            "same", proxy, _ => throw new AssertFailedException("Single session requires no timeline"), _ => { });
        Assert.AreSame(latestTab, replaced["same"]);
    }

    [TestMethod]
    [DataRow("chrome.exe")]
    [DataRow("cloudmusic.exe")]
    [DataRow("QQMusic")]
    [DataRow("AppleMusic.exe")]
    public void Bug1088_BackgroundPlaybackWinsEvenAgainstANewerPausedFocus(string source)
    {
        var now = DateTimeOffset.UtcNow;
        var paused = new NativeSessionSignal(Status.Paused, now, TimeSpan.FromMinutes(3));
        var playing = new NativeSessionSignal(Status.Playing, default, default);
        var tabs = new[] { (source, "first"), (source, "second") };
        string active = "second";
        List<string> watched = [];
        string Pick() => NativeSessionDirectory.SelectControls(tabs, source, "proxy",
            handle => handle == active ? playing : paused, watched.Add)[source];
        Assert.AreEqual("second", Pick());
        CollectionAssert.Contains(watched, "first");
        active = "first";
        Assert.AreEqual("first", Pick());
    }

    [TestMethod]
    [DataRow(false, "Song", false)]
    [DataRow(true, null, false)]
    [DataRow(true, "  ", false)]
    [DataRow(true, "Loading...", false)]
    [DataRow(true, "加载中…", false)]
    [DataRow(true, "Song", true)]
    public void Bug941_OnlyAUniqueTitledNativeSessionCanSilenceBackgroundPolling(bool unique, string? title, bool expected) =>
        Assert.AreEqual(expected, MediaSessionService.CanSuppressNativeFallback(unique, title));

    [TestMethod]
    public async Task Bug942_TimeoutDoesNotReleaseBlockedPlayerOrBlockOthers()
    {
        var commands = new PlayerOperationGate();
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        try
        {
            var held = commands.RunAsync("kugou", token =>
            {
                calls++;
                return release.Task;
            }, TimeSpan.FromMilliseconds(80));
            Assert.IsFalse(await held.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.IsFalse(await commands.RunAsync("KUGOU", _ =>
            {
                calls++;
                return Task.FromResult(true);
            }, TimeSpan.FromMilliseconds(200)));
            Assert.IsTrue(await commands.RunAsync("spotify", _ => Task.FromResult(true), TimeSpan.FromSeconds(1)));
            Assert.AreEqual(1, calls);
        }
        finally { release.TrySetResult(true); }
        Assert.IsTrue(await commands.RunAsync("kugou", _ => Task.FromResult(true), TimeSpan.FromSeconds(2), queue: true));
    }

    [TestMethod]
    public async Task Bug943_BusyModeSkipsPollAndExpiredQueuedClicksCannotFireLate()
    {
        var modes = new PlayerOperationGate();
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = modes.RunAsync("qq", _ => release.Task, TimeSpan.FromSeconds(4));
        int calls = 0;
        Task<bool> Dispatch(CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(true);
        }
        try
        {
            Assert.IsFalse(await modes.RunAsync("qq", Dispatch, TimeSpan.FromSeconds(1)));
            Assert.IsFalse(await modes.RunAsync("qq", Dispatch, TimeSpan.FromMilliseconds(80), queue: true));
            Assert.IsTrue(await modes.RunAsync("cloudmusic", _ => Task.FromResult(true), TimeSpan.FromSeconds(1)));
        }
        finally { release.TrySetResult(true); }
        Assert.IsTrue(await first);
        Assert.IsTrue(await modes.RunAsync("qq", Dispatch, TimeSpan.FromSeconds(2), queue: true));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void Bug977_UnknownPrivilegeOrHigherIntegrityCannotReceiveControl()
    {
        Assert.IsFalse(PlayerWindowAccess.AllowsControl(false, null));
        Assert.IsFalse(PlayerWindowAccess.AllowsControl(null, false));
        Assert.IsFalse(PlayerWindowAccess.AllowsControl(false, true));
        Assert.IsTrue(PlayerWindowAccess.AllowsControl(false, false));
        Assert.IsTrue(PlayerWindowAccess.AllowsControl(true, true));
        Assert.IsTrue(PlayerWindowAccess.CanControl(Environment.ProcessId));
        Assert.IsFalse(PlayerWindowAccess.CanControl(-1));
    }

    [TestMethod]
    public void Bug979_LimitedQueryStillIdentifiesThisProcessWithoutOpeningItsModules()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Assert.AreEqual(process.StartTime.ToFileTimeUtc(), PlayerWindowAccess.CreationTime(process.Id));
        Assert.AreEqual(process.StartTime.ToUniversalTime(),
            DateTimeOffset.FromFileTime(PlayerWindowAccess.CreationTime(process.Id)).UtcDateTime);
        Assert.IsTrue(string.Equals(Environment.ProcessPath, PlayerWindowAccess.Executable(process.Id), StringComparison.OrdinalIgnoreCase));
    }
}
