using System.Diagnostics;

namespace Melos.Diagnostics.Proof;

internal enum Stage
{
    DockSetParent,
    UndockSetParent,
    VisibilityCommit,
    AppBarQuery,
    RegionCommit
}

internal sealed record FreezeEvidence(
    int OwnPid,
    int OwnUiManagedThread,
    int OwnSamplerManagedThread,
    long UnansweredForMs,
    Stage? ActiveStage,
    long? ActiveForMs,
    Stage? LastCompletedStage,
    long? LastCompletedDurationMs);

/// <summary>
/// Isolated proof. An owner UI thread publishes stage marks; an independent driver polls it.
/// No timer, HWND, file writer, process inspection or third-party dependency is started here.
/// </summary>
internal sealed class FreezeProbe : IDisposable
{
    internal const string OptInVariable = "MELOS_TASKBAR_FREEZE_DIAG";
    private const long StallAfterMilliseconds = 2500;
    // Assumes an independent driver's target cadence of 500 ms. If it missed more
    // than four slots, skip the entire observation rather than attributing a stalled
    // scheduler/system to the UI. This favors a missed warning over a false claim.
    private const long DiscardGapOverMilliseconds = 2000;
    private static readonly long StartTimestamp = Stopwatch.GetTimestamp();
    private static readonly object Stopped = new();
    private readonly Func<long> _milliseconds;
    private readonly int _pid = Environment.ProcessId;
    private readonly int _owner;
    private State _state = new(null, null);
    private Pulse? _pending;
    private long? _lastPoll;
    private int _polling;
    // First evidence is a one-slot mailbox. A slow or absent sink cannot block the sampler,
    // evict the unread first record, increase memory without bound or resurrect a stopped probe.
    private object? _mailbox;

    private sealed record Frame(Stage Stage, long Start, Frame? Parent);
    private sealed record Finished(Stage Stage, long Duration);
    private sealed record State(Frame? Active, Finished? Last);
    private sealed class Pulse(long since)
    {
        internal long Since { get; } = since;
        internal int Status; // 0 pending, 1 reported, 2 acknowledged/abandoned
    }

    private sealed class Lease(FreezeProbe probe, Frame frame) : IDisposable
    {
        public void Dispose() => probe.End(frame);
    }

    private FreezeProbe(int ownerManagedThread, Func<long> milliseconds)
    {
        _owner = ownerManagedThread;
        _milliseconds = milliseconds;
    }

    internal static FreezeProbe? FromEnvironment(int ownerManagedThread) =>
        Create(Environment.GetEnvironmentVariable(OptInVariable), ownerManagedThread,
            () => Stopwatch.GetElapsedTime(StartTimestamp).Ticks / TimeSpan.TicksPerMillisecond);

    internal static FreezeProbe? Create(string? flag, int ownerManagedThread, Func<long> milliseconds) =>
        flag == "1" ? new FreezeProbe(ownerManagedThread, milliseconds) : null;

    internal IDisposable? Begin(Stage stage)
    {
        if (IsStopped || Environment.CurrentManagedThreadId != _owner || !Enum.IsDefined(stage))
            return null;
        State current = Volatile.Read(ref _state);
        var next = new Frame(stage, _milliseconds(), current.Active);
        Volatile.Write(ref _state, current with { Active = next });
        return new Lease(this, next);
    }

    private void End(Frame frame)
    {
        if (IsStopped || Environment.CurrentManagedThreadId != _owner)
            return;
        State current = Volatile.Read(ref _state);
        if (!ReferenceEquals(frame, current.Active))
            return; // ordinary using scopes are LIFO; never overwrite a different active mark
        Volatile.Write(ref _state, new State(frame.Parent,
            new Finished(frame.Stage, Math.Max(0, _milliseconds() - frame.Start))));
    }

    // post must queue asynchronously and report rejection. It must never Invoke/wait or do I/O.
    internal void Poll(Func<Action, bool> post)
    {
        if (IsStopped || Interlocked.Exchange(ref _polling, 1) != 0)
            return;
        try
        {
            long now = _milliseconds();
            var previous = _lastPoll;
            _lastPoll = now;
            var pending = Volatile.Read(ref _pending);
            if (previous.HasValue && (now < previous.Value || now - previous.Value > DiscardGapOverMilliseconds))
            {
                if (pending is not null)
                    Acknowledge(pending); // driver itself went silent; do not label this as a UI hang
                return;
            }

            if (pending is not null)
            {
                long duration = now - pending.Since;
                if (duration < StallAfterMilliseconds || Volatile.Read(ref pending.Status) != 0)
                    return;

                // The evidence path reads bounded scalar state before any optional output.
                // It intentionally does not call a memory sampler, WCT, I/O or the UI.
                State state = Volatile.Read(ref _state);
                if (Interlocked.CompareExchange(ref pending.Status, 1, 0) == 0)
                {
                    var evidence = new FreezeEvidence(_pid, _owner, Environment.CurrentManagedThreadId,
                        duration, state.Active?.Stage,
                        state.Active is { } active ? Math.Max(0, now - active.Start) : null,
                        state.Last?.Stage, state.Last?.Duration);
                    Interlocked.CompareExchange(ref _mailbox, evidence, null);
                }
                return;
            }

            if (IsStopped)
                return;
            var next = new Pulse(now);
            Volatile.Write(ref _pending, next);
            if (IsStopped)
            {
                Acknowledge(next);
                return;
            }
            // Stop prevents publication atomically. A concurrent Poll already in this
            // call may still enqueue one harmless acknowledgement before it returns.
            try
            {
                if (!post(() => Acknowledge(next)))
                    Acknowledge(next);
            }
            catch (InvalidOperationException)
            {
                Acknowledge(next); // e.g. an already stopped dispatcher or rejected queue
            }
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    internal FreezeEvidence? TakeFirstEvidence()
    {
        while (Volatile.Read(ref _mailbox) is FreezeEvidence evidence)
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _mailbox, null, evidence), evidence))
                return evidence;
        }
        return null;
    }

    private bool IsStopped => ReferenceEquals(Volatile.Read(ref _mailbox), Stopped);

    private void Acknowledge(Pulse pulse)
    {
        Interlocked.Exchange(ref pulse.Status, 2);
        Interlocked.CompareExchange(ref _pending, null, pulse);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _mailbox, Stopped);
        if (Volatile.Read(ref _pending) is { } pending)
            Acknowledge(pending);
    }
}
