using System.Reflection;
using System.Runtime.CompilerServices;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 验证酷狗争锁与空读对播放时钟的不同影响。/ Distinguishes a busy KuGou reader from an unreadable clock.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class KugouClockContentionTests
{
    [TestMethod]
    public async Task Bug936_HiddenClockScanDoesNotQueueBehindAStalledNativeCall()
    {
        using var gate = new SemaphoreSlim(1, 1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = PlayerWindowAccess.ReadBoundedAsync<int?>(gate, _ =>
        {
            started.TrySetResult();
            return release.Task;
        }, default, TimeSpan.FromMilliseconds(350), waitForAccess: false, busyResult: -1);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.IsNull(await read);
            var busy = PlayerWindowAccess.ReadBoundedAsync<int?>(gate, _ => Task.FromResult<int?>(42),
                default, TimeSpan.FromSeconds(2), waitForAccess: false, busyResult: -1);
            Assert.IsTrue(busy.IsCompletedSuccessfully);
            Assert.AreEqual(-1, await busy);
        }
        finally { release.TrySetResult(1); }
        Assert.IsTrue(await gate.WaitAsync(TimeSpan.FromSeconds(3)));
        gate.Release();
    }
    [TestMethod]
    public void Bug534_WholeSecondsPreserveFractionAndNoLongerCrossLyricBoundariesBackwards()
    {
        var start = DateTimeOffset.UnixEpoch;
        var current = new KugouClientState(40, 180, start, MediaRepeatMode.All);
        for (var i = 1; i < 48; i++)
        {
            var elapsed = 1.25 * i;
            var read = new KugouClientState(Math.Floor(40 + elapsed), 180, start.AddSeconds(elapsed),
                MediaRepeatMode.One, CanSeek: true);
            current = KugouClientControls.ReconcileClock(current, read, true, 1);
            Assert.AreEqual(40 + elapsed, current.Position, .0001, $"poll {i}");
            Assert.AreEqual(read.UpdatedAt, current.UpdatedAt);
            Assert.AreEqual(MediaRepeatMode.One, current.RepeatMode);
            Assert.IsTrue(current.CanSeek);
        }
    }

    [TestMethod]
    public void Bug534_RepeatSamplesPausesDifferentClocksAndRealJumpsAreDistinct()
    {
        var prior = new KugouClientState(40.1, 180, DateTimeOffset.UnixEpoch, default);
        var sample = prior with { UpdatedAt = prior.UpdatedAt.AddSeconds(.4), Position = 40 };
        Assert.AreEqual(40.7, KugouClientControls.ReconcileClock(prior, sample, true, 1.5).Position, .0001);
        Assert.AreEqual(40.1, KugouClientControls.ReconcileClock(prior, sample, false, 1).Position);
        Assert.AreSame(sample, KugouClientControls.ReconcileClock(null, sample, true, 1));
        Assert.AreSame(prior, KugouClientControls.ReconcileClock(prior, sample with { UpdatedAt = prior.UpdatedAt.AddSeconds(-1) }, true, 1));
        foreach (var changed in new[] { sample with { Position = 0 }, sample with { Position = 39 },
            sample with { Position = 70 }, sample with { Duration = 200 }, sample with { UsesPercentFallback = true },
            sample with { UpdatedAt = prior.UpdatedAt.AddSeconds(2) } })
            Assert.AreSame(changed, KugouClientControls.ReconcileClock(prior, changed, true, 1));
    }

    [TestMethod]
    public async Task Bug068_BusyPollPreservesClockCountAndRetryTimeButMissingClockCountsOnce()
    {
        using var catalog = new MediaSessionCatalog();
        using var context = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var type = typeof(MediaSessionService);
        var service = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(type);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo Field(string name) => type.GetField(name, flags)!;
        var poll = type.GetMethod("ReadKugouStateAsync", flags)!;
        var displayed = type.GetProperty(nameof(MediaSessionService.CurrentSnapshot))!;
        var track = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "KuGou.exe", Title = "Clock fixture", Duration = 180
        };
        var time = DateTimeOffset.UnixEpoch;
        var state = new KugouClientState(42, 180, time, default);
        Field("_publishGate").SetValue(service, new object());
        Field("_catalog").SetValue(service, catalog);
        Field("_kugouContext").SetValue(service, context);
        Field("_kugouState").SetValue(service, state);
        Field("_kugouReadAt").SetValue(service, time);
        Field("_kugouNullReads").SetValue(service, 1);
        displayed.SetValue(service, track);

        // Hold the actual gate so the production reader returns before looking for a player.
        var gate = (SemaphoreSlim)typeof(KugouClientControls)
            .GetField("Access", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        Assert.IsTrue(gate.Wait(0));
        try
        {
            Assert.IsTrue((await KugouClientControls.TryReadAsync(track, context.Token)).IsBusy);
            await (Task)poll.Invoke(service, [track, CancellationToken.None])!;
            Assert.AreSame(state, Field("_kugouState").GetValue(service));
            Assert.AreEqual(1, (int)Field("_kugouNullReads").GetValue(service)!);
            Assert.AreEqual(time, (DateTimeOffset)Field("_kugouReadAt").GetValue(service)!);
            Assert.AreEqual(0, gate.CurrentCount);

            // No title and an unconnected catalog yield an actual missing read, even with the gate held.
            var missing = track with { Title = "" };
            displayed.SetValue(service, missing);
            await (Task)poll.Invoke(service, [missing, CancellationToken.None])!;
            Assert.AreSame(state, Field("_kugouState").GetValue(service));
            Assert.AreEqual(2, (int)Field("_kugouNullReads").GetValue(service)!);
            Assert.AreNotEqual(time, (DateTimeOffset)Field("_kugouReadAt").GetValue(service)!);
        }
        finally
        {
            gate.Release();
        }
    }
}
