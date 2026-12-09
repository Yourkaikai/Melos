using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Melos.Diagnostics.Proof;

[TestClass]
public sealed class FreezeProbeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaximumGateWait = TimeSpan.FromSeconds(10);

    [TestMethod]
    [DoNotParallelize]
    public void DisabledByDefaultAndOnlyExactProcessOptInCreatesAProbe()
    {
        string? before = Environment.GetEnvironmentVariable(FreezeProbe.OptInVariable);
        try
        {
            foreach (string? value in new string?[] { null, "", "0", "true", " 1", "1 ", "yes" })
            {
                Environment.SetEnvironmentVariable(FreezeProbe.OptInVariable, value);
                Assert.IsNull(FreezeProbe.FromEnvironment(Environment.CurrentManagedThreadId));
            }
            Environment.SetEnvironmentVariable(FreezeProbe.OptInVariable, "1");
            using var active = FreezeProbe.FromEnvironment(Environment.CurrentManagedThreadId);
            Assert.IsNotNull(active);
        }
        finally
        {
            Environment.SetEnvironmentVariable(FreezeProbe.OptInVariable, before);
        }
    }

    [TestMethod]
    public void IsolatedWpfDispatcherFirstOverduePulseKeepsActiveVisibilityAndPreviousDock()
    {
        var clock = new Clock();
        var ready = new TaskCompletionSource<(Dispatcher Dispatch, FreezeProbe Probe)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var ui = new Thread(() =>
        {
            try
            {
                var dispatch = Dispatcher.CurrentDispatcher;
                using var trace = FreezeProbe.Create("1", Environment.CurrentManagedThreadId, clock.Read)!;
                ready.SetResult((dispatch, trace));
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                ready.TrySetException(ex);
            }
        }) { IsBackground = true, Name = "Melos synthetic dispatcher" };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();

        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher? dispatch = null;
        try
        {
            var active = ready.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
            dispatch = active.Dispatch;
            var trace = active.Probe;
            dispatch.InvokeAsync(() =>
            {
                using var mark = trace.Begin(Stage.DockSetParent);
                clock.At(45);
            }, DispatcherPriority.Normal).Task.WaitAsync(Timeout).GetAwaiter().GetResult();

            clock.At(100);
            var work = dispatch.InvokeAsync(() =>
            {
                using var mark = trace.Begin(Stage.VisibilityCommit);
                entered.SetResult();
                if (!release.Wait(MaximumGateWait))
                    throw new TimeoutException("The owned fixture gate was not released.");
            }, DispatcherPriority.Normal);
            entered.Task.WaitAsync(Timeout).GetAwaiter().GetResult();

            bool Post(Action pulse)
            {
                if (active.Dispatch.HasShutdownStarted)
                    return false;
                return active.Dispatch.BeginInvoke(DispatcherPriority.Normal, pulse).Status != DispatcherOperationStatus.Aborted;
            }

            trace.Poll(Post); // queue one actual WPF acknowledgement behind the test-owned gate
            clock.At(1100);
            trace.Poll(Post);
            clock.At(2100);
            trace.Poll(Post);
            clock.At(2599);
            trace.Poll(Post);
            Assert.IsNull(trace.TakeFirstEvidence());
            clock.At(2600);
            trace.Poll(Post);
            var first = trace.TakeFirstEvidence();
            Assert.IsNotNull(first);
            Assert.AreEqual(Environment.ProcessId, first.OwnPid);
            Assert.AreEqual(ui.ManagedThreadId, first.OwnUiManagedThread);
            Assert.AreEqual(Environment.CurrentManagedThreadId, first.OwnSamplerManagedThread);
            Assert.AreNotEqual(first.OwnUiManagedThread, first.OwnSamplerManagedThread);
            Assert.AreEqual(2500L, first.UnansweredForMs);
            Assert.AreEqual(Stage.VisibilityCommit, first.ActiveStage);
            Assert.AreEqual(2500L, first.ActiveForMs);
            Assert.AreEqual(Stage.DockSetParent, first.LastCompletedStage);
            Assert.AreEqual(45L, first.LastCompletedDurationMs);
            Console.WriteLine($"Synthetic freeze: own_pid={first.OwnPid}, own_ui_managed_tid={first.OwnUiManagedThread}, own_sampler_managed_tid={first.OwnSamplerManagedThread}, unanswered_ms={first.UnansweredForMs}, active={first.ActiveStage}, active_ms={first.ActiveForMs}, previous={first.LastCompletedStage}, previous_ms={first.LastCompletedDurationMs}");
            clock.At(3500);
            trace.Poll(Post);
            Assert.IsNull(trace.TakeFirstEvidence(), "One first report per held pulse, not one per tick.");
            release.Set();
            work.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
            dispatch.InvokeAsync(() => { }, DispatcherPriority.Normal).Task.WaitAsync(Timeout).GetAwaiter().GetResult();
            trace.Poll(Post);
            dispatch.InvokeAsync(() => { }, DispatcherPriority.Normal).Task.WaitAsync(Timeout).GetAwaiter().GetResult();
            clock.At(4500);
            trace.Poll(Post);
            Assert.IsNull(trace.TakeFirstEvidence(), "A responsive queue does not produce a stale warning.");
        }
        finally
        {
            release.Set();
            dispatch?.BeginInvokeShutdown(DispatcherPriority.Send);
            Assert.IsTrue(ui.Join(Timeout), "Synthetic UI thread was not stopped.");
        }
    }

    [TestMethod]
    public void QueueRejectionLongDriverGapAndLateAcknowledgementDoNotMasqueradeAsUiHang()
    {
        var clock = new Clock();
        using var trace = FreezeProbe.Create("1", Environment.CurrentManagedThreadId, clock.Read)!;
        trace.Poll(_ => false);
        clock.At(1000);
        trace.Poll(_ => throw new InvalidOperationException("Synthetic closed queue."));
        clock.At(2000);
        var pulses = new Queue<Action>();
        bool Queue(Action pulse) { pulses.Enqueue(pulse); return true; }
        trace.Poll(Queue);
        Assert.IsNull(trace.TakeFirstEvidence());
        clock.At(7000); // the driver went silent for five seconds
        trace.Poll(Queue);
        Assert.AreEqual(1, pulses.Count);
        Assert.IsNull(trace.TakeFirstEvidence(), "A long gap in the driver does not prove the UI was blocked.");
        clock.At(7500);
        trace.Poll(Queue);
        Assert.AreEqual(2, pulses.Count);
        pulses.Dequeue().Invoke(); // abandoned ticket cannot acknowledge the newer one
        clock.At(8500);
        trace.Poll(Queue);
        clock.At(9500);
        trace.Poll(Queue);
        clock.At(10000);
        trace.Poll(Queue);
        Assert.AreEqual(2500L, trace.TakeFirstEvidence()?.UnansweredForMs);
        pulses.Dequeue().Invoke();
        trace.Dispose();
        trace.Poll(_ => throw new AssertFailedException("A stopped probe must never post."));
        Assert.IsNull(trace.TakeFirstEvidence());
    }

    [TestMethod]
    public void SlowReaderKeepsFirstEvidenceAndNestedStagesRestoreTheOwnerFrame()
    {
        var clock = new Clock();
        using var trace = FreezeProbe.Create("1", Environment.CurrentManagedThreadId, clock.Read)!;
        var pulses = new Queue<Action>();
        bool Queue(Action pulse) { pulses.Enqueue(pulse); return true; }

        using var outer = trace.Begin(Stage.DockSetParent);
        clock.At(5);
        using (trace.Begin(Stage.AppBarQuery))
            clock.At(30); // nested callback returns to the dock stage
        trace.Poll(Queue);
        clock.At(1030);
        trace.Poll(Queue);
        clock.At(2030);
        trace.Poll(Queue);
        clock.At(2530);
        trace.Poll(Queue);
        pulses.Dequeue().Invoke();

        using (trace.Begin(Stage.RegionCommit))
        {
            clock.At(2550);
            trace.Poll(Queue);
            clock.At(3550);
            trace.Poll(Queue);
            clock.At(4550);
            trace.Poll(Queue);
            clock.At(5050);
            trace.Poll(Queue);
            pulses.Dequeue().Invoke();
        }
        var first = trace.TakeFirstEvidence();
        Assert.IsNotNull(first);
        Assert.AreEqual(Stage.DockSetParent, first.ActiveStage);
        Assert.AreEqual(2530L, first.ActiveForMs);
        Assert.AreEqual(Stage.AppBarQuery, first.LastCompletedStage);
        Assert.AreEqual(25L, first.LastCompletedDurationMs);
        Assert.IsNull(trace.TakeFirstEvidence(), "One bounded first record, not an unbounded log.");
    }

    [TestMethod]
    public void StopCannotTurnAnAlreadyInFlightPostIntoNewEvidence()
    {
        var clock = new Clock();
        using var trace = FreezeProbe.Create("1", Environment.CurrentManagedThreadId, clock.Read)!;
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task inFlight = Task.Run(() => trace.Poll(ack =>
        {
            started.SetResult(ack);
            return release.Wait(MaximumGateWait); // a test-only race, not an implementation of Post
        }));
        try
        {
            Action late = started.Task.WaitAsync(Timeout).GetAwaiter().GetResult();
            trace.Dispose();
            release.Set();
            inFlight.WaitAsync(Timeout).GetAwaiter().GetResult();
            late();
            clock.At(5000);
            trace.Poll(_ => throw new AssertFailedException("A new poll after disposal must not post."));
            Assert.IsNull(trace.TakeFirstEvidence());
        }
        finally
        {
            release.Set();
            inFlight.WaitAsync(Timeout).GetAwaiter().GetResult();
        }
    }

    private sealed class Clock
    {
        private long _now;
        internal long Read() => Interlocked.Read(ref _now);
        internal void At(long value) => Interlocked.Exchange(ref _now, value);
    }
}
