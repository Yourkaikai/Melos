using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;
using static AFMediaBar.Classes.Services.MenuFrameProcess;

namespace AFMediaBar.Layout.Tests;

/// <summary>原位菜单画面的父进程看护。 / Tests the parent-side menu frame watchdog.</summary>
[TestClass]
public sealed class MenuFrameProcessTests
{
    [DllImport("kernel32.dll")]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind,
        [Out] byte[] information, int length, out uint written);

    [DllImport("kernel32.dll")]
    private static extern bool GetHandleInformation(SafeFileHandle job, out uint flags);

    [TestMethod]
    public void Bug1457_OnlyOneChildCanJoinAndItCannotInheritTheKillOnCloseHandle()
    {
        using var job = CreateWorkerJob();
        Assert.IsTrue(GetHandleInformation(job, out var handleFlags));
        Assert.AreEqual(0u, handleFlags & 1u);
        var data = new byte[IntPtr.Size == 8 ? 144 : 112];
        Assert.IsTrue(QueryInformationJobObject(job, 9, data, data.Length, out uint written));
        Assert.AreEqual((uint)data.Length, written);
        // JOBOBJECT_EXTENDED_LIMIT_INFORMATION begins with two time limits,
        // flags, and two aligned SIZE_T working set limits before the count.
        Assert.AreEqual(0x2008u, BitConverter.ToUInt32(data, 16) & 0x2008u);
        Assert.AreEqual(1u, BitConverter.ToUInt32(data, IntPtr.Size == 8 ? 40 : 28));
        job.Dispose();
        Assert.IsTrue(job.IsClosed);
    }

    [TestMethod]
    public void Bug1457_TheWatchdogCannotTargetAnExistingMelosInstance()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Classes/Services/Taskbar/MenuFrameProcess.cs"));
        int start = source.IndexOf("Process.Start(info)", StringComparison.Ordinal);
        int assigned = source.IndexOf("AssignProcessToJobObject(lifetime, child.SafeHandle)", StringComparison.Ordinal);
        int send = source.IndexOf("Background(() => WriteFrames(", StringComparison.Ordinal);
        Assert.IsTrue(start > 0 && start < assigned && assigned < send);
        StringAssert.Contains(source, "child.Kill()");
        foreach (string forbidden in new[] { "GetProcessesByName(", "GetProcessById(", "Kill(true", "Kill(entireProcessTree:" })
            Assert.IsFalse(source.Contains(forbidden, StringComparison.Ordinal), forbidden);
    }

    [TestMethod]
    public void Bug1457_OnlyTheRunningMelosExecutableCanReceiveTheFrame()
    {
        const string folder = @"C:\Program Files\Melos";
        const string path = folder + @"\AFMediaBar.exe";
        foreach (string? rejected in new[] { null, "AFMediaBar.exe", @"C:\other\AFMediaBar.exe",
                     folder + @"\testhost.exe", path + ".old", folder + @"\nested\..\AFMediaBar.exe" })
            Assert.IsNull(LaunchInfo(rejected, folder));

        var info = LaunchInfo(path, folder);
        Assert.IsNotNull(info);
        Assert.AreEqual(path, info.FileName);
        Assert.AreEqual(folder, info.WorkingDirectory);
        CollectionAssert.AreEqual(new[] { "--menu-frame" }, info.ArgumentList.ToArray());
        Assert.IsTrue(info.CreateNoWindow && info.RedirectStandardInput && info.RedirectStandardOutput);
        Assert.IsFalse(info.UseShellExecute);
        Assert.AreEqual("", info.Arguments);
        // Reproduce Process's automatic first flush and the final writer disposal.
        using var bytes = new MemoryStream();
        using (var writer = new StreamWriter(bytes, info.StandardInputEncoding!, leaveOpen: true) { AutoFlush = true })
            writer.BaseStream.Write("MLMF"u8);
        CollectionAssert.AreEqual("MLMF"u8.ToArray(), bytes.ToArray());
    }

    [TestMethod]
    public void Bug1457_HeartbeatBudgetStartsBeforeTheWorkerAttaches()
    {
        var watch = new Watch();
        Assert.AreEqual(Watch.StartupMs, watch.NextWait(0));
        Assert.IsFalse(watch.TryPresent(0));
        Assert.AreEqual(Status.Ready, watch.Receive(1, 17));
        Assert.IsTrue(watch.NextWait(17) is >= 80 and <= 100);
        Assert.IsFalse(watch.TryPresent(17));
        Assert.AreEqual(1, watch.NextWait(17 + Watch.HeartbeatMs - 1));
        Assert.AreEqual(0, watch.NextWait(17 + Watch.HeartbeatMs));
        Assert.AreEqual(Status.Timeout, watch.Receive(15, 17 + Watch.HeartbeatMs));
        Assert.AreEqual(Status.Timeout, new Watch().Receive(1, Watch.StartupMs));
    }

    [TestMethod]
    public void Bug1457_ActiveHeartbeatsExtendTheLeaseButCannotReviveAnExpiredWorker()
    {
        var watch = new Watch();
        long now = Watch.StartupMs - 1;
        Assert.AreEqual(Status.Ready, watch.Receive(1, now));
        Assert.AreEqual(Status.Reserved, watch.Receive(15, now += 5));
        Assert.IsTrue(watch.TryPresent(now));
        Assert.AreEqual(Status.Busy, watch.Receive(16, now += 5));
        Assert.AreEqual(Status.Shown, watch.Receive(2, now += 15));
        for (int tick = 0; tick < 500; tick++)
            Assert.AreEqual(Status.Heartbeat, watch.Receive(3, now += 16));
        Assert.AreEqual(Watch.HeartbeatMs, watch.NextWait(now));
        Assert.AreEqual(Status.Timeout, watch.Receive(3, now + Watch.HeartbeatMs + 1));
    }

    [TestMethod]
    public void Bug1457_UnexpectedBytesCannotStartOrKeepAnUnconfirmedProjectionAlive()
    {
        foreach (int code in new[] { 0, 2, 3, 5, 6, 10, 42, 255 })
            Assert.AreEqual(Status.Failed, new Watch().Receive(code, 10));
        foreach (int code in new[] { 1, 3, 5, 255 })
        {
            var watch = new Watch();
            Assert.AreEqual(Status.Ready, watch.Receive(1, 5));
            Assert.AreEqual(Status.Failed, watch.Receive(code, 6));
        }
        Assert.AreEqual(Status.Failed, new Watch().Receive(4, 0));
        Assert.AreEqual(Status.Exited, new Watch().Receive(-1, 0));
    }

    [TestMethod]
    public async Task Bug1457_DisposalDoesNotWaitForStartupOrDiagnosticsOnTheCallingThread()
    {
        // The test host is intentionally not AFMediaBar.exe. This exercises the
        // real background start/cleanup path without launching a desktop client.
        Assert.IsNull(LaunchInfo(Environment.ProcessPath, AppContext.BaseDirectory));
        var reports = new ConcurrentQueue<string>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var session = Reserve(default, code =>
        {
            reports.Enqueue(code);
            entered.SetResult();
            release.Wait(TimeSpan.FromSeconds(5));
            throw new IOException("Diagnostics unavailable");
        }, () => reports.Enqueue("Unexpected callback"));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            session.Dispose();
            session.Dispose();
            Assert.IsFalse(session.Completion.IsCompleted);
        }
        finally
        {
            release.Set();
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            session.Dispose();
        }
        CollectionAssert.AreEqual(new[] { "Failed" }, reports.ToArray());
        Assert.IsFalse(session.IsReady);
        Assert.IsFalse(session.IsShowing);
        Assert.IsFalse(session.CanRefresh);
        Assert.IsFalse(session.TryPresent(default, []));
        Assert.IsFalse(session.TryRefresh(default, []));
    }

    private static Watch Park()
    {
        var watch = new Watch();
        Assert.AreEqual(Status.Ready, watch.Receive(1, 23));
        Assert.AreEqual(Status.Reserved, watch.Receive(15, 32));
        return watch;
    }

    [TestMethod]
    public void Bug1461_ParkedHelperSleepsWithoutPollingAndWakesEvenAfterLongIdle()
    {
        var watch = Park();
        long now = (long)TimeSpan.FromDays(60).TotalMilliseconds;
        Assert.IsTrue(watch.IsReady);
        Assert.AreEqual(Timeout.Infinite, watch.NextWait(32));
        Assert.AreEqual(Timeout.Infinite, watch.NextWait(now));
        Assert.AreEqual(Status.Busy, watch.Receive(16, now));
        Assert.IsTrue(watch.IsReady);
        Assert.AreEqual(Watch.HeartbeatMs, watch.NextWait(now));
        Assert.AreEqual(Status.Parked, watch.Receive(15, ++now));
        Assert.AreEqual(Timeout.Infinite, watch.NextWait(now));
        Assert.AreEqual(Status.Exited, watch.Receive(-1, ++now));
    }

    [TestMethod]
    public void Bug1461_OnlyOneDrawAtATimeAndWithdrawalReleasesTheSlotBeforeTheNextDraw()
    {
        var watch = Park();
        long now = 4000;
        for (int cycle = 0; cycle < 40; cycle++)
        {
            Assert.IsTrue(watch.TryPresent(now));
            Assert.IsFalse(watch.IsReady);
            Assert.IsFalse(watch.TryPresent(now));
            Assert.AreEqual(Status.Busy, watch.Receive(16, ++now));
            if (cycle % 2 == 0)
            {
                Assert.AreEqual(Status.Shown, watch.Receive(2, ++now));
                Assert.AreEqual(Status.Heartbeat, watch.Receive(3, now += 16));
                Assert.IsFalse(watch.TryPresent(now));
            }
            Assert.AreEqual(Status.Hidden, watch.Receive(4, ++now));
            Assert.IsTrue(watch.IsReady);
            Assert.AreEqual(Timeout.Infinite, watch.NextWait(now));
        }
    }

    [TestMethod]
    public void Bug1462_PumpAcknowledgementsBeforeOrDuringWriteNeverConsumeADraw()
    {
        var watch = Park();
        Assert.AreEqual(Status.Busy, watch.Receive(16, 4200));
        Assert.IsTrue(watch.TryPresent(4210));
        Assert.AreEqual(Watch.HeartbeatMs - 10, watch.NextWait(4210));
        Assert.AreEqual(Status.Parked, watch.Receive(15, 4215));
        Assert.AreEqual(Watch.ResponseMs - 5, watch.NextWait(4215));
        for (int i = 0; i < 40; i++)
        {
            Assert.AreEqual(Status.Busy, watch.Receive(16, 4216 + i * 2));
            Assert.AreEqual(Status.Parked, watch.Receive(15, 4217 + i * 2));
            Assert.IsFalse(watch.IsReady);
            Assert.IsFalse(watch.TryPresent(4217 + i * 2));
        }
        Assert.AreEqual(Status.Busy, watch.Receive(16, 4300));
        Assert.AreEqual(Status.Shown, watch.Receive(2, 4310));
        Assert.AreEqual(Status.Hidden, watch.Receive(4, 4320));
        Assert.IsTrue(watch.IsReady);
    }

    [TestMethod]
    public void Bug1462_StuckWritesAndBusyPumpsRemainBoundedDespiteMessageTraffic()
    {
        var stalled = Park();
        Assert.IsTrue(stalled.TryPresent(500));
        Assert.AreEqual(0, stalled.NextWait(500 + Watch.ResponseMs));
        var storm = Park();
        Assert.IsTrue(storm.TryPresent(500));
        for (int t = 1; t < Watch.ResponseMs - 1; t += 2)
        {
            Assert.AreEqual(Status.Busy, storm.Receive(16, 500 + t));
            Assert.AreEqual(Status.Parked, storm.Receive(15, 501 + t));
        }
        Assert.AreEqual(Status.Timeout, storm.Receive(16, 500 + Watch.ResponseMs));
        var busy = Park();
        Assert.AreEqual(Status.Busy, busy.Receive(16, 500));
        Assert.IsFalse(busy.TryPresent(500 + Watch.HeartbeatMs));
        Assert.AreEqual(Status.Timeout, busy.Receive(15, 500 + Watch.HeartbeatMs));
    }

    [TestMethod]
    public void Bug1462_IgnoreNeitherUnsolicitedFramesNorMalformedIdleStates()
    {
        foreach (int code in new[] { 1, 2, 3, 4, 5, 6, 13, 14, 15, 17, 18, 255 })
            Assert.AreEqual(Status.Failed, Park().Receive(code, 45));
        foreach (int code in new[] { 2, 3, 4, 16, 17, 18 })
        {
            var watch = Park();
            Assert.AreEqual(Status.Busy, watch.Receive(16, 50));
            Assert.AreEqual(Status.Failed, watch.Receive(code, 51));
        }
    }

    [TestMethod]
    public void Bug1464_OnlyAnEarlyDrawCanReportPreparedAndOnlyOnceAfterBusy()
    {
        var early = Park();
        Assert.IsTrue(early.TryPresent(100, awaitMenu: true));
        Assert.AreEqual(Status.Failed, early.Receive(17, 101));

        var normal = Park();
        Assert.IsTrue(normal.TryPresent(100));
        Assert.IsFalse(normal.TryPresent(101, awaitMenu: true));
        Assert.AreEqual(Status.Busy, normal.Receive(16, 102));
        Assert.AreEqual(Status.Failed, normal.Receive(17, 103));

        foreach (int code in new[] { 15, 16, 17 })
        {
            var watch = Park();
            Assert.IsTrue(watch.TryPresent(100, awaitMenu: true));
            Assert.AreEqual(Status.Busy, watch.Receive(16, 101));
            Assert.AreEqual(Status.Prepared, watch.Receive(17, 102));
            Assert.IsFalse(watch.IsReady);
            Assert.IsFalse(watch.TryPresent(103));
            Assert.AreEqual(Status.Heartbeat, watch.Receive(3, 118));
            Assert.AreEqual(Status.Failed, watch.Receive(code, 119));
        }
    }

    [TestMethod]
    public void Bug1464_FastMenusAndCancelledPressesReleaseTheSlotWithoutRequiringPreparation()
    {
        var watch = Park();
        long now = 100;
        foreach (bool prepared in new[] { true, false })
        foreach (bool shown in new[] { true, false })
        {
            Assert.IsTrue(watch.TryPresent(++now, awaitMenu: true));
            Assert.AreEqual(Status.Busy, watch.Receive(16, ++now));
            Assert.AreEqual(Status.Parked, watch.Receive(15, ++now)); // unrelated message
            Assert.AreEqual(Status.Busy, watch.Receive(16, ++now));
            if (prepared) Assert.AreEqual(Status.Prepared, watch.Receive(17, ++now));
            if (shown) Assert.AreEqual(Status.Shown, watch.Receive(2, ++now));
            Assert.AreEqual(Status.Hidden, watch.Receive(4, ++now));
            Assert.IsTrue(watch.IsReady);
            Assert.AreEqual(Timeout.Infinite, watch.NextWait(now));
        }
        Assert.IsTrue(watch.TryPresent(++now));
        Assert.AreEqual(Status.Busy, watch.Receive(16, ++now));
        Assert.AreEqual(Status.Failed, watch.Receive(17, ++now));
    }

    [TestMethod]
    public void Bug1464_PreparingDoesNotRelaxResponseOrHeartbeatDeadlines()
    {
        var late = Park();
        Assert.IsTrue(late.TryPresent(500, awaitMenu: true));
        Assert.AreEqual(Status.Busy, late.Receive(16, 560));
        Assert.AreEqual(Status.Timeout, late.Receive(17, 500 + Watch.ResponseMs));

        var busy = Park();
        Assert.IsTrue(busy.TryPresent(500, awaitMenu: true));
        Assert.AreEqual(Status.Busy, busy.Receive(16, 501));
        Assert.AreEqual(Status.Timeout, busy.Receive(17, 501 + Watch.HeartbeatMs));

        var silent = Park();
        Assert.IsTrue(silent.TryPresent(500, awaitMenu: true));
        Assert.AreEqual(Status.Busy, silent.Receive(16, 501));
        Assert.AreEqual(Status.Prepared, silent.Receive(17, 502));
        Assert.AreEqual(Status.Timeout, silent.Receive(2, 502 + Watch.HeartbeatMs));
    }

    [TestMethod]
    public void Bug1464_OnlyAConfirmedShowCanOutliveTheFixedPreparationDeadline()
    {
        const long prepared = 610;
        const long deadline = prepared + MenuFrame.PreparationMs + Watch.HeartbeatMs;
        foreach (bool show in new[] { true, false })
        {
            var watch = Park();
            Assert.IsTrue(watch.TryPresent(500, awaitMenu: true));
            Assert.AreEqual(Status.Busy, watch.Receive(16, 560));
            Assert.AreEqual(Status.Prepared, watch.Receive(17, prepared));
            for (long t = prepared + 16; t < deadline; t += 16)
                Assert.AreEqual(Status.Heartbeat, watch.Receive(3, t));
            Assert.AreEqual(1, watch.NextWait(deadline - 1));
            if (!show)
            {
                Assert.AreEqual(Status.Timeout, watch.Receive(3, deadline));
                continue;
            }
            Assert.AreEqual(Status.Shown, watch.Receive(2, deadline - 1));
            Assert.AreEqual(Status.Heartbeat, watch.Receive(3, deadline + 15));
            Assert.AreEqual(Watch.HeartbeatMs, watch.NextWait(deadline + 15));
            Assert.AreEqual(Status.Failed, watch.Receive(17, deadline + 16));
        }
    }

    private static Watch Show()
    {
        var watch = Park();
        Assert.IsTrue(watch.TryPresent(90));
        Assert.AreEqual(Status.Busy, watch.Receive(16, 91));
        Assert.AreEqual(Status.Shown, watch.Receive(2, 100));
        return watch;
    }

    [TestMethod]
    public void Bug1465_OnlyOneLiveUpdateIsPermittedBetweenShownAndHidden()
    {
        var watch = Park();
        Assert.IsFalse(watch.TryRefresh(40));
        Assert.IsTrue(watch.TryPresent(50, awaitMenu: true));
        Assert.AreEqual(Status.Busy, watch.Receive(16, 51));
        Assert.AreEqual(Status.Prepared, watch.Receive(17, 52));
        Assert.IsFalse(watch.IsShowing);
        Assert.IsFalse(watch.CanRefresh);
        Assert.IsFalse(watch.TryRefresh(53));
        long now = 60;
        Assert.AreEqual(Status.Shown, watch.Receive(2, now));
        for (int i = 0; i < 100; ++i)
        {
            Assert.IsTrue(watch.IsShowing && watch.CanRefresh);
            Assert.IsTrue(watch.TryRefresh(++now));
            Assert.IsTrue(watch.IsShowing);
            Assert.IsFalse(watch.CanRefresh);
            Assert.IsFalse(watch.TryRefresh(++now));
            Assert.IsFalse(watch.TryPresent(++now));
            Assert.AreEqual(Status.Heartbeat, watch.Receive(3, now += 12));
            Assert.AreEqual(Status.Refreshed, watch.Receive(18, ++now));
        }
        Assert.AreEqual(Status.Hidden, watch.Receive(4, ++now));
        Assert.IsFalse(watch.IsShowing || watch.CanRefresh);
        Assert.IsFalse(watch.TryRefresh(++now));
        Assert.IsTrue(watch.IsReady);
        Assert.AreEqual(Timeout.Infinite, watch.NextWait(now));
    }

    [TestMethod]
    public void Bug1465_LiveUpdatesCannotRenewHeartbeatsOrBeKeptAliveByHeartbeats()
    {
        var silent = Show();
        Assert.IsTrue(silent.TryRefresh(110));
        Assert.AreEqual(Status.Refreshed, silent.Receive(18, 150));
        Assert.AreEqual(1, silent.NextWait(100 + Watch.HeartbeatMs - 1));
        Assert.IsFalse(silent.TryRefresh(100 + Watch.HeartbeatMs));
        Assert.AreEqual(Status.Timeout, silent.Receive(3, 100 + Watch.HeartbeatMs));

        var blocked = Show();
        Assert.IsTrue(blocked.TryRefresh(110));
        for (int t = 16; t < Watch.ResponseMs; t += 16)
        {
            Assert.AreEqual(Status.Heartbeat, blocked.Receive(3, 110 + t));
            Assert.IsFalse(blocked.TryRefresh(110 + t));
        }
        Assert.AreEqual(1, blocked.NextWait(110 + Watch.ResponseMs - 1));
        Assert.AreEqual(Status.Timeout, blocked.Receive(18, 110 + Watch.ResponseMs));
    }

    [TestMethod]
    public void Bug1465_ClosingDuringWritePreventsReopeningUntilTheOldPixelsAreDiscarded()
    {
        var watch = Show();
        Assert.IsTrue(watch.TryRefresh(105));
        Assert.AreEqual(Status.Hidden, watch.Receive(4, 110));
        Assert.IsFalse(watch.IsShowing || watch.IsReady || watch.CanRefresh);
        Assert.IsFalse(watch.TryRefresh(111));
        Assert.IsFalse(watch.TryPresent(112));
        Assert.AreEqual(Status.Busy, watch.Receive(16, 113));
        Assert.AreEqual(Status.Parked, watch.Receive(15, 114)); // unrelated message
        Assert.AreEqual(Watch.ResponseMs - 9, watch.NextWait(114));
        Assert.AreEqual(Status.Busy, watch.Receive(16, 115));
        Assert.IsFalse(watch.TryPresent(116, awaitMenu: true));
        Assert.AreEqual(Status.Drained, watch.Receive(18, 117));
        Assert.IsTrue(watch.IsReady);
        Assert.IsFalse(watch.IsShowing);
        // A dispatcher callback may race the worker's following Parked byte.
        Assert.IsTrue(watch.TryPresent(118, awaitMenu: true));
        Assert.AreEqual(Status.Parked, watch.Receive(15, 119));
        Assert.IsFalse(watch.IsReady);
        Assert.AreEqual(Status.Busy, watch.Receive(16, 120));
        Assert.AreEqual(Status.Prepared, watch.Receive(17, 121));
        Assert.AreEqual(Status.Shown, watch.Receive(2, 122));
        Assert.IsTrue(watch.CanRefresh);
    }

    [TestMethod]
    public void Bug1465_UnacknowledgedHiddenWritesExpireAndStalePacketsCannotActAsANewDraw()
    {
        var expired = Show();
        Assert.IsTrue(expired.TryRefresh(110));
        Assert.AreEqual(Status.Hidden, expired.Receive(4, 111));
        Assert.AreEqual(Status.Timeout, expired.Receive(16, 110 + Watch.ResponseMs));
        foreach (int code in new[] { 2, 3, 4, 17 })
        {
            var watch = Show();
            Assert.IsTrue(watch.TryRefresh(110));
            Assert.AreEqual(Status.Hidden, watch.Receive(4, 111));
            Assert.AreEqual(Status.Busy, watch.Receive(16, 112));
            Assert.AreEqual(Status.Failed, watch.Receive(code, 113));
        }
        var duplicate = Show();
        Assert.IsTrue(duplicate.TryRefresh(110));
        Assert.AreEqual(Status.Refreshed, duplicate.Receive(18, 111));
        Assert.AreEqual(Status.Failed, duplicate.Receive(18, 112));
    }

    [TestMethod]
    public void Bug1461_ReaderWriterAndDeadlineWakeIndependently()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Classes/Services/Taskbar/MenuFrameProcess.cs"));
        StringAssert.Contains(source, "Background(() => ReadStatus(");
        StringAssert.Contains(source, "Background(() => WriteFrames(");
        StringAssert.Contains(source, "Monitor.Wait(_gate, wait)");
        StringAssert.Contains(source, "Monitor.Wait(_gate)");
        StringAssert.Contains(source, "_reservation.WriteReservation(input)");
        string reader = source[source.IndexOf("private void ReadStatus(", StringComparison.Ordinal)..
            source.IndexOf("private static void Notify(", StringComparison.Ordinal)];
        Assert.IsFalse(reader.Contains(".Write(", StringComparison.Ordinal));
        Assert.IsFalse(reader.Contains("Thread.Sleep(", StringComparison.Ordinal));
        Assert.IsFalse(reader.Contains("Task.Delay(", StringComparison.Ordinal));
    }
}
