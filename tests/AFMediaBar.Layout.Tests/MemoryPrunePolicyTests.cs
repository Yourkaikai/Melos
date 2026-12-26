using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 后台剪枝的档位判定：哪些信号把进程压到哪一档，以及什么时候值得再执行一次深度回收。
/// The prune level decision: which signals push the process to which level, and when a deep reclaim is worth running again.
/// </summary>
[TestClass]
public sealed class MemoryPrunePolicyTests
{
    [STATestMethod]
    public void Bug671_ClickAndPowerChangesNeverWaitForTheProcessLock()
    {
        using var power = new PowerStateMonitor();
        using var catalog = new MediaSessionCatalog();
        using var trimmer = new ProcessMemoryTrimmer();
        using var coordinator = new MemoryPruneCoordinator(power, catalog, trimmer, []);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(MemoryPruneCoordinator);
        var apply = type.GetMethod("Apply", flags)!;
        var worker = type.GetField("_trimWorkerActive", flags)!;
        var trimGate = type.GetField("_trimGate", flags)!.GetValue(coordinator)!;
        var gate = typeof(ProcessMemoryTrimmer).GetField("_processGate", flags)!.GetValue(trimmer)!;
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            lock (gate)
            {
                held.Set();
                release.Wait(TimeSpan.FromSeconds(5));
            }
        }) { IsBackground = true };
        holder.Start();
        var ui = Environment.CurrentManagedThreadId;
        var changes = new List<(int Thread, MemoryPruneLevel Level)>();
        coordinator.LevelChanged += (_, e) => changes.Add((Environment.CurrentManagedThreadId, e.Level));

        try
        {
            Assert.IsTrue(held.Wait(TimeSpan.FromSeconds(3)));
            // No elapsed-time assertions. The lock owner is not released until
            // after all these calls return, including the watchdog's sample.
            Assert.IsNull(trimmer.TryCapture());
            type.GetField("_level", flags)!.SetValue(coordinator, MemoryPruneLevel.Idle);
            coordinator.ResumeOnPanelInput();
            coordinator.ResumeOnPanelInput();
            Assert.AreEqual(MemoryPruneLevel.None, coordinator.CurrentLevel);
            foreach (var level in new[] { MemoryPruneLevel.DisplayOff, MemoryPruneLevel.Idle })
                apply.Invoke(coordinator, [level, default(MemoryPruneSignals)]);
            coordinator.ResumeOnPanelInput();
            CollectionAssert.AreEqual(new[] { (ui, MemoryPruneLevel.None), (ui, MemoryPruneLevel.DisplayOff),
                (ui, MemoryPruneLevel.Idle), (ui, MemoryPruneLevel.None) }, changes);
            Assert.IsTrue(holder.IsAlive);
            lock (trimGate) Assert.IsTrue((bool)worker.GetValue(coordinator)!);
        }
        finally
        {
            release.Set();
            Assert.IsTrue(holder.Join(TimeSpan.FromSeconds(3)));
        }

        Assert.IsTrue(SpinWait.SpinUntil(() =>
        {
            lock (trimGate) return !(bool)worker.GetValue(coordinator)!;
        }, TimeSpan.FromSeconds(5)));
        Assert.IsFalse((bool)typeof(ProcessMemoryTrimmer).GetField("_ecoQosEnabled", flags)!.GetValue(trimmer)!);
        Assert.IsNotNull(trimmer.TryCapture());
    }

    [TestMethod]
    [DataRow(MemoryTrimStrength.Gentle)]
    [DataRow(MemoryTrimStrength.Deep)]
    public void Bug683_StaleAutomaticReclaimStopsBeforeGcEvenIfThePlayerWasAlreadyActive(MemoryTrimStrength strength)
    {
        using var power = new PowerStateMonitor();
        using var catalog = new MediaSessionCatalog();
        using var trimmer = new ProcessMemoryTrimmer();
        using var coordinator = new MemoryPruneCoordinator(power, catalog, trimmer, []);
        var input = typeof(MemoryPruneCoordinator).GetField("_panelInputVersion", BindingFlags.NonPublic | BindingFlags.Instance)!;
        int version = (int)input.GetValue(coordinator)!;
        int checks = 0;
        var result = trimmer.TrimWorkingSetIfCurrent(strength, () =>
        {
            if (++checks == 2) coordinator.ResumeOnPanelInput();
            return version == (int)input.GetValue(coordinator)!;
        });
        Assert.IsNull(result);
        Assert.AreEqual(2, checks);
        Assert.AreEqual(MemoryPruneLevel.None, coordinator.CurrentLevel);
    }

    [TestMethod]
    public void Bug671_WakeDuringCounterReadCancelsDeepReclaimBeforeCompacting()
    {
        using var trimmer = new ProcessMemoryTrimmer();
        int checks = 0;
        var result = trimmer.ReclaimIfCurrent(MemoryPruneLevel.Suspended, () => ++checks == 1);
        Assert.IsNull(result);
        Assert.AreEqual(2, checks);
    }

    [TestMethod]
    [DataRow(true, true, true, MemoryPruneLevel.Suspended)]
    [DataRow(false, true, false, MemoryPruneLevel.DisplayOff)]
    [DataRow(false, false, true, MemoryPruneLevel.DisplayOff)]
    public void Bug622_PowerBroadcastDoesNotReadEitherPlaybackSource(
        bool suspended, bool locked, bool displayOff, MemoryPruneLevel expected)
    {
        var now = DateTime.UtcNow;
        var last = now.AddHours(-1);
        int reads = 0;
        bool Read() { reads++; return false; }
        var actual = MemoryPruneCoordinator.ResolvePruneLevel(now, ref last, TimeSpan.FromHours(1),
            suspended, locked, displayOff, Read, () => Read(), out var signals);
        Assert.AreEqual(expected, actual);
        Assert.AreEqual(0, reads);
        Assert.AreEqual(TimeSpan.FromHours(1), signals.SinceLastMedia);
    }

    [TestMethod]
    public void Bug622_PendingCheckDelaysPruningWithoutRestartingTheMediaIdleClock()
    {
        var now = DateTime.UtcNow;
        var last = now.AddHours(-1);
        MemoryPruneLevel Resolve(bool provider, Func<bool?> detector) =>
            MemoryPruneCoordinator.ResolvePruneLevel(now, ref last, TimeSpan.FromHours(1),
                false, false, false, () => provider, detector, out _);
        Assert.AreEqual(MemoryPruneLevel.None, Resolve(false, () => null));
        Assert.AreEqual(now.AddHours(-1), last);
        Assert.AreEqual(MemoryPruneLevel.Idle, Resolve(false, () => false));
        Assert.AreEqual(MemoryPruneLevel.None, Resolve(false, () => true));
        Assert.AreEqual(now, last);
        Assert.AreEqual(MemoryPruneLevel.None, Resolve(true, () => throw new AssertFailedException("Already playing")));
    }

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Bug622_AnotherPausedEventKeepsIdleDuringOneFreshCheck(bool expired)
    {
        var ui = Dispatcher.CurrentDispatcher;
        using var power = new PowerStateMonitor();
        using var catalog = new MediaSessionCatalog();
        using var trimmer = new ProcessMemoryTrimmer();
        using var coordinator = new MemoryPruneCoordinator(power, catalog, trimmer, []);
        int calls = 0;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var probe = new PlayerPresenceProbe<MemoryPruneCoordinator.PlaybackCheck>(ui, () =>
        {
            int version = Interlocked.Increment(ref calls) - 1;
            if (version != 0)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(4));
            }
            return new(version, 0, Stopwatch.GetTimestamp(), false);
        });
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = coordinator.GetType();
        var ready = new TaskCompletionSource<bool>();
        probe.Read(() => ready.TrySetResult(true));
        Assert.IsTrue(TestTrayDocking.Pump(ready.Task));
        type.GetField("_playbackProbe", flags)!.SetValue(coordinator, probe);
        type.GetField("_level", flags)!.SetValue(coordinator, MemoryPruneLevel.Idle);
        type.GetField("_lastPlaybackCheck", flags)!.SetValue(coordinator, probe.Read(null));
        if (expired)
            probe.GetType().GetField("_published", flags)!.SetValue(probe, Stopwatch.GetTimestamp() - 2 * Stopwatch.Frequency);
        type.GetMethod("RequestMediaEvaluation", flags)!.Invoke(coordinator, null);
        var read = type.GetMethod("ReadSmtcPlayback", flags)!.CreateDelegate<Func<bool?>>(coordinator);
        var now = DateTime.UtcNow;
        var last = now.AddHours(-1);
        MemoryPruneLevel Resolve(TimeSpan idle, bool published = false) =>
            MemoryPruneCoordinator.ResolvePruneLevel(now, ref last, idle, false, false, false, () => published, read, out _);
        var confirmed = new TaskCompletionSource<bool>();
        try
        {
            var pending = Resolve(TimeSpan.FromHours(1));
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(1)), "An invalidated fresh sample must trigger a new check.");
            Assert.AreEqual(MemoryPruneLevel.Idle, pending, "A new pending check must not wake a paused player.");
            for (int i = 0; i < 30; i++) Assert.AreEqual(MemoryPruneLevel.Idle, Resolve(TimeSpan.FromHours(1)));
            Assert.AreEqual(2, calls);
            Assert.AreEqual(MemoryPruneLevel.None, Resolve(TimeSpan.Zero));
            Assert.AreEqual(MemoryPruneLevel.None, Resolve(TimeSpan.FromHours(1), published: true));
            Assert.IsNull(probe.Read(() => confirmed.TrySetResult(true)));
        }
        finally { release.Set(); }
        Assert.IsTrue(TestTrayDocking.Pump(confirmed.Task));
        last = now.AddHours(-1);
        Assert.AreEqual(MemoryPruneLevel.Idle, Resolve(TimeSpan.FromHours(1)));
        Assert.AreEqual(2, calls);
    }

    [STATestMethod]
    public void Bug622_TimeoutLeavesIdleOnceAndNeverQueuesBehindAStuckRead()
    {
        var ui = Dispatcher.CurrentDispatcher;
        using var power = new PowerStateMonitor();
        using var catalog = new MediaSessionCatalog();
        using var trimmer = new ProcessMemoryTrimmer();
        using var coordinator = new MemoryPruneCoordinator(power, catalog, trimmer, []);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int calls = 0, transitions = 0;
        var resumed = new TaskCompletionSource<bool>();
        var finished = new TaskCompletionSource<bool>();
        using var probe = new PlayerPresenceProbe<MemoryPruneCoordinator.PlaybackCheck>(ui, () =>
        {
            Interlocked.Increment(ref calls);
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(4));
            finished.TrySetResult(true);
            return new(0, 0, Stopwatch.GetTimestamp(), false);
        }, TimeSpan.FromMilliseconds(40), notifyUnavailable: true);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = coordinator.GetType();
        type.GetField("_level", flags)!.SetValue(coordinator, MemoryPruneLevel.Idle);
        type.GetField("_playbackProbe", flags)!.SetValue(coordinator, probe);
        var read = type.GetMethod("ReadSmtcPlayback", flags)!.CreateDelegate<Func<bool?>>(coordinator);
        coordinator.LevelChanged += (_, e) =>
        {
            transitions++;
            resumed.TrySetResult(e.Level == MemoryPruneLevel.None);
        };
        try
        {
            Assert.AreEqual(false, read());
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(1)));
            Assert.IsTrue(TestTrayDocking.Pump(resumed.Task));
            Assert.IsNull(read());
            probe.GetType().GetField("_published", flags)!.SetValue(probe, 0L);
            for (int i = 0; i < 30; i++) coordinator.Evaluate();
            Assert.AreEqual(1, calls);
        }
        finally { release.Set(); }
        Assert.IsTrue(TestTrayDocking.Pump(finished.Task));
        Assert.AreEqual(1, transitions);
        Assert.AreEqual(MemoryPruneLevel.None, coordinator.CurrentLevel);
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug622_StalledPlaybackCheckLeavesInputResponsiveAndRejectsSupersededResults(bool reconnected)
    {
        var ui = Dispatcher.CurrentDispatcher;
        using var power = new PowerStateMonitor();
        using var catalog = new MediaSessionCatalog();
        using var trimmer = new ProcessMemoryTrimmer();
        using var coordinator = new MemoryPruneCoordinator(power, catalog, trimmer, []);
        const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(MemoryPruneCoordinator);
        var activity = type.GetField("_mediaActiveAtUtc", fields)!;
        var before = DateTime.UtcNow.AddMinutes(-1);
        activity.SetValue(coordinator, before);
        int calls = 0;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var rechecked = new TaskCompletionSource<bool>();
        using var probe = new PlayerPresenceProbe<MemoryPruneCoordinator.PlaybackCheck>(ui, () =>
        {
            int attempt = Interlocked.Increment(ref calls);
            var check = new MemoryPruneCoordinator.PlaybackCheck(0, catalog.ConnectionVersion, Stopwatch.GetTimestamp(), attempt == 1);
            if (attempt > 1)
            {
                rechecked.TrySetResult(true);
                return check;
            }
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(4));
            return check;
        });
        type.GetField("_playbackProbe", fields)!.SetValue(coordinator, probe);
        coordinator.SetPlaybackActivityProvider(() => false);
        var ready = new TaskCompletionSource<bool>();
        try
        {
            for (int i = 0; i < 40; i++) coordinator.Evaluate();
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(1)));
            Assert.IsNull(probe.Read(() => ready.TrySetResult(ui.CheckAccess())));
            Assert.IsTrue(TestTrayDocking.Pump(ui.InvokeAsync(() => !ready.Task.IsCompleted, DispatcherPriority.Input).Task));
            Assert.AreEqual(1, calls);
            if (reconnected)
                typeof(MediaSessionCatalog).GetField("_connectionVersion", fields)!.SetValue(catalog, 1);
        }
        finally { release.Set(); }

        Assert.IsTrue(TestTrayDocking.Pump(ready.Task));
        if (reconnected) Assert.IsTrue(TestTrayDocking.Pump(rechecked.Task));
        Assert.AreEqual(reconnected ? 2 : 1, calls);
        Assert.AreEqual(reconnected, before == (DateTime)activity.GetValue(coordinator)!);
    }

    /// <summary>一切正常（有媒体、用户刚操作过）：不剪枝。/ Nothing to prune while media plays and the user is active.</summary>
    [TestMethod]
    public void ActivePlaybackAndActiveUserStayAtNone()
    {
        var level = MemoryPrunePolicy.Resolve(new MemoryPruneSignals(
            IsSuspended: false,
            IsSessionLocked: false,
            IsDisplayOff: false,
            SinceLastMedia: TimeSpan.FromSeconds(20),
            UserIdle: TimeSpan.FromSeconds(30)));

        Assert.AreEqual(MemoryPruneLevel.None, level);
    }

    /// <summary>
    /// 空闲档要求**媒体与用户同时空闲**：只满足一边都不算。
    /// 用户还在用电脑时清掉封面与歌词缓存，只会让下一次切歌重新联网，得不偿失；而媒体还在播时清缓存更是明显的倒退。
    /// The idle level requires **both** media and the user to be idle; either one alone is not enough. Dropping the artwork and lyric caches while the
    /// user is still at the machine only makes the next track fetch them again, and doing it while media is playing would be a clear regression.
    /// </summary>
    [TestMethod]
    public void IdleRequiresBothMediaIdleAndUserIdle()
    {
        var mediaIdle = MemoryPrunePolicy.MediaIdleThreshold + TimeSpan.FromSeconds(1);
        var userIdle = MemoryPrunePolicy.UserIdleThreshold + TimeSpan.FromSeconds(1);

        Assert.AreEqual(
            MemoryPruneLevel.Idle,
            MemoryPrunePolicy.Resolve(new MemoryPruneSignals(false, false, false, mediaIdle, userIdle)));

        // 用户刚回来（有输入）：即使媒体早已停止也不进空闲档。
        // The user has just come back, so no idle level even though media stopped long ago.
        Assert.AreEqual(
            MemoryPruneLevel.None,
            MemoryPrunePolicy.Resolve(new MemoryPruneSignals(false, false, false, mediaIdle, TimeSpan.FromSeconds(5))));

        // 媒体还在（或刚刚还在）：即使用户离开很久也不进空闲档。
        // Media is still present, so no idle level even though the user left long ago.
        Assert.AreEqual(
            MemoryPruneLevel.None,
            MemoryPrunePolicy.Resolve(new MemoryPruneSignals(false, false, false, TimeSpan.FromSeconds(30), userIdle)));
    }

    /// <summary>阈值本身是边界：正好等于阈值即视为空闲，差一秒都不算。/ The thresholds are boundaries: exactly at them counts as idle, one second short does not.</summary>
    [TestMethod]
    public void IdleThresholdsAreInclusive()
    {
        Assert.AreEqual(
            MemoryPruneLevel.Idle,
            MemoryPrunePolicy.Resolve(new MemoryPruneSignals(
                false,
                false,
                false,
                MemoryPrunePolicy.MediaIdleThreshold,
                MemoryPrunePolicy.UserIdleThreshold)));

        Assert.AreEqual(
            MemoryPruneLevel.None,
            MemoryPrunePolicy.Resolve(new MemoryPruneSignals(
                false,
                false,
                false,
                MemoryPrunePolicy.MediaIdleThreshold - TimeSpan.FromMilliseconds(1),
                MemoryPrunePolicy.UserIdleThreshold)));
    }

    /// <summary>
    /// 优先级：睡眠高于显示关闭，显示关闭高于空闲；三者同时成立时取最高的那一档。
    /// Priority: suspending outranks a closed display, which outranks idle; when all three hold, the deepest one wins.
    /// </summary>
    [TestMethod]
    public void DeeperSignalsOutrankIdle()
    {
        var longIdle = TimeSpan.FromHours(3);

        Assert.AreEqual(
            MemoryPruneLevel.DisplayOff,
            MemoryPrunePolicy.Resolve(new MemoryPruneSignals(false, false, true, longIdle, longIdle)));

        Assert.AreEqual(
            MemoryPruneLevel.DisplayOff,
            MemoryPrunePolicy.Resolve(new MemoryPruneSignals(false, true, false, longIdle, longIdle)));

        Assert.AreEqual(
            MemoryPruneLevel.DisplayOff,
            MemoryPrunePolicy.Resolve(new MemoryPruneSignals(false, true, true, longIdle, longIdle)));

        Assert.AreEqual(
            MemoryPruneLevel.Suspended,
            MemoryPrunePolicy.Resolve(new MemoryPruneSignals(true, true, true, longIdle, longIdle)));
    }

    /// <summary>锁屏与关屏处于同一档：两者的可见后果相同（没人看得见这个进程）。/ A locked session and a dark display share a level, because their visible consequence is the same: nobody can see this process.</summary>
    [TestMethod]
    public void LockedSessionAndDarkDisplayShareTheSameLevel()
    {
        Assert.AreEqual(
            MemoryPruneLevel.DisplayOff,
            MemoryPrunePolicy.Resolve(new MemoryPruneSignals(false, true, false, TimeSpan.Zero, TimeSpan.Zero)));
        Assert.AreEqual(
            MemoryPruneLevel.DisplayOff,
            MemoryPrunePolicy.Resolve(new MemoryPruneSignals(false, false, true, TimeSpan.Zero, TimeSpan.Zero)));
    }

    /// <summary>档位变化一定执行（包括恢复到常规运行）。/ A level change always runs, the return to normal operation included.</summary>
    [TestMethod]
    public void AnyLevelChangeAppliesImmediately()
    {
        Assert.IsTrue(MemoryPrunePolicy.ShouldApply(MemoryPruneLevel.Idle, MemoryPruneLevel.None));
        Assert.IsTrue(MemoryPrunePolicy.ShouldApply(MemoryPruneLevel.DisplayOff, MemoryPruneLevel.Idle));
        Assert.IsTrue(MemoryPrunePolicy.ShouldApply(MemoryPruneLevel.None, MemoryPruneLevel.Suspended));
        Assert.IsTrue(MemoryPrunePolicy.ShouldApply(MemoryPruneLevel.Suspended, MemoryPruneLevel.DisplayOff));
    }

    [TestMethod]
    public void Bug900_LockedResumeAndLongScreenOffDoNotRetrim()
    {
        foreach (var level in Enum.GetValues<MemoryPruneLevel>())
            Assert.IsFalse(MemoryPrunePolicy.ShouldApply(level, level));
        Assert.IsFalse(MemoryPrunePolicy.NeedsProcessChange(MemoryPruneLevel.DisplayOff, MemoryPruneLevel.Suspended));
        Assert.IsFalse(MemoryPrunePolicy.NeedsProcessChange(MemoryPruneLevel.Suspended, MemoryPruneLevel.DisplayOff));
        Assert.IsTrue(MemoryPrunePolicy.NeedsProcessChange(MemoryPruneLevel.DisplayOff, MemoryPruneLevel.None));
        Assert.IsTrue(MemoryPrunePolicy.NeedsProcessChange(MemoryPruneLevel.None, MemoryPruneLevel.DisplayOff));
    }

    /// <summary>
    /// 评估周期随档位变化：剪枝后要变短（"用户回来了"没有广播，只靠轮询看得见），睡眠时反而最长（机器已在睡，不该再定时醒来）。
    /// The evaluation period follows the level: it shrinks once pruned, because "the user is back" has no broadcast and is only visible by polling, and it
    /// is longest while suspending, because the machine is already asleep and the process should stop waking up on a timer.
    /// </summary>
    [TestMethod]
    public void EvaluationPeriodShrinksWhilePrunedAndGrowsWhileSuspending()
    {
        var active = MemoryPrunePolicy.EvaluationIntervalFor(MemoryPruneLevel.None);
        var idle = MemoryPrunePolicy.EvaluationIntervalFor(MemoryPruneLevel.Idle);
        var displayOff = MemoryPrunePolicy.EvaluationIntervalFor(MemoryPruneLevel.DisplayOff);
        var suspended = MemoryPrunePolicy.EvaluationIntervalFor(MemoryPruneLevel.Suspended);

        Assert.AreEqual(MemoryPrunePolicy.EvaluationInterval, active);
        Assert.AreEqual(MemoryPrunePolicy.PrunedEvaluationInterval, idle);
        Assert.IsTrue(idle < active);
        Assert.IsTrue(displayOff > idle);
        Assert.IsTrue(suspended >= displayOff);
    }

    /// <summary>档位取值必须单调递增，否则"档位更高就更彻底"的判定会反过来。/ The level values have to increase monotonically, otherwise "a deeper level reclaims more" inverts.</summary>
    [TestMethod]
    public void LevelsAreOrderedByDepth()
    {
        Assert.IsTrue(MemoryPruneLevel.None < MemoryPruneLevel.Idle);
        Assert.IsTrue(MemoryPruneLevel.Idle < MemoryPruneLevel.DisplayOff);
        Assert.IsTrue(MemoryPruneLevel.DisplayOff < MemoryPruneLevel.Suspended);
        Assert.AreEqual(0, (int)MemoryPruneLevel.None);
    }
}
