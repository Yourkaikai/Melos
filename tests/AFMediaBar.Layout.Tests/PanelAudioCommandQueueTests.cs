using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class PanelAudioCommandQueueTests
{
    [TestMethod]
    public async Task CallerCancellationNeverLetsTwoNativeWritesOverlap()
    {
        var queue = new PanelAudioCommandQueue();
        var finishFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var first = queue.RunAsync(() => { calls++; return finishFirst.Task; }, () => true, CancellationToken.None);
        using var cancelledWait = new CancellationTokenSource();
        var uiWait = first.WaitAsync(cancelledWait.Token);
        cancelledWait.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => uiWait);
        var second = queue.RunAsync(() => { calls++; return Task.FromResult(true); }, () => true, CancellationToken.None);
        Assert.AreEqual(1, calls);
        Assert.IsFalse(second.IsCompleted);
        finishFirst.SetResult(true);
        Assert.IsTrue(await second.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task AQueuedCancelledOrSupersededIntentNeverInvokesTheApi()
    {
        var queue = new PanelAudioCommandQueue();
        var finishFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = queue.RunAsync(() => finishFirst.Task, () => true, CancellationToken.None);
        var called = false;
        using var closed = new CancellationTokenSource();
        var cancelled = queue.RunAsync(() => { called = true; return Task.FromResult(true); }, () => true, closed.Token);
        var stale = queue.RunAsync(() => { called = true; return Task.FromResult(true); }, () => false, CancellationToken.None);
        closed.Cancel();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => cancelled);
        finishFirst.SetResult(true);
        await first;
        Assert.IsFalse(await stale.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.IsFalse(called);
    }

    [TestMethod]
    public async Task NativeFailureReleasesTheSlotForTheNextRealIntent()
    {
        var queue = new PanelAudioCommandQueue();
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            queue.RunAsync(() => throw new InvalidOperationException("Endpoint gone"), () => true, CancellationToken.None));
        Assert.IsTrue(await queue.RunAsync(() => Task.FromResult(true), () => true, CancellationToken.None));
    }
}
