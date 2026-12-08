using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>等待播放器确认跳转请求时的状态及结果。 / States and outcomes while awaiting confirmation of a seek request.</summary>
public enum PanelSeekOutcome { None, Waiting, Confirmed, TimedOut, ContextChanged }

/// <summary>向底层播放器派发跳转指令后的同步结果分类。 / Synchronous dispatch result returned after issuing a seek to the active player.</summary>
internal enum SeekDispatchResult { Verified, PendingAsync, Failed }

/// <summary>面板显示的播放位置、保持状态和确认结果。 / Playback position, hold state, and seek outcome shown by the panel.</summary>
public readonly record struct PanelSeekPresentation(double Position, bool IsHolding, PanelSeekOutcome Outcome);

/// <summary>
/// Holds one user-selected position until the player reports a fresh matching timeline. Command completion alone
/// is not confirmation: SMTC may silently reject a request, or continue publishing an older timeline for a while.
/// The caller supplies time so stale reports, timeout, replacement, and track changes are deterministic in tests.
/// </summary>
public sealed class PanelSeekConfirmation
{
    public static readonly TimeSpan ConfirmationTimeout = TimeSpan.FromSeconds(4);
    public const double ConfirmationToleranceSeconds = 1.25;
    private PendingSeek? _pending;
    private long _version;

    public bool IsPending => _pending is not null;

    public long Begin(MediaSnapshot snapshot, double target, DateTimeOffset now)
    {
        Cancel();
        if (!snapshot.IsConnected || !snapshot.CanSeek || !double.IsFinite(snapshot.Duration) || snapshot.Duration <= 0)
            return 0;

        var position = Math.Clamp(double.IsFinite(target) ? target : 0, 0, snapshot.Duration);
        _pending = new PendingSeek(_version, snapshot, position, now, position, now,
            snapshot.IsPlaying, ResolveRate(snapshot.PlaybackRate));
        return _version;
    }

    public void Cancel()
    {
        _version++;
        _pending = null;
    }

    public bool Fail(long version)
    {
        if (_pending?.Version != version)
            return false;
        Cancel();
        return true;
    }

    public PanelSeekPresentation Read(MediaSnapshot snapshot, DateTimeOffset now) =>
        Evaluate(snapshot, now, mutate: true);

    internal PanelSeekPresentation Peek(MediaSnapshot snapshot, DateTimeOffset now) =>
        Evaluate(snapshot, now, mutate: false);

    private PanelSeekPresentation Evaluate(MediaSnapshot snapshot, DateTimeOffset now, bool mutate)
    {
        var actual = TaskbarExperiencePolicy.GetPosition(snapshot, now);
        if (_pending is not { } pending)
            return new(actual, false, PanelSeekOutcome.None);

        if (!snapshot.CanSeek || !SameTrack(pending.Snapshot, snapshot))
            return mutate ? Finish(actual, PanelSeekOutcome.ContextChanged) : new(actual, false, PanelSeekOutcome.ContextChanged);

        if (now - pending.RequestedAt >= ConfirmationTimeout)
            return mutate ? Finish(actual, PanelSeekOutcome.TimedOut) : new(actual, false, PanelSeekOutcome.TimedOut);

        // Advance only while playing. Re-anchor on each read so pausing while confirmation is in flight does
        // not jump the held position back to the original target.
        var elapsed = Math.Max(0, (now - pending.ProjectedAt).TotalSeconds);
        var held = Math.Clamp(pending.ProjectedPosition + (pending.WasPlaying ? elapsed * pending.Rate : 0),
            0, snapshot.Duration);
        if (mutate)
        {
            _pending = pending with
            {
                ProjectedPosition = held,
                ProjectedAt = now,
                WasPlaying = snapshot.IsPlaying,
                Rate = ResolveRate(snapshot.PlaybackRate)
            };
        }

        // Metadata / artwork refreshes can carry the exact same old timeline. They must never release the hold.
        var fresh = snapshot.TimelineUpdatedAt > pending.Snapshot.TimelineUpdatedAt &&
            snapshot.TimelineUpdatedAt >= pending.RequestedAt - TimeSpan.FromMilliseconds(200);
        if (fresh)
        {
            var reported = snapshot.AppleMusicClock.HasValue
                ? TaskbarExperiencePolicy.GetPosition(snapshot with { AppleMusicClock = null }, now)
                : actual;
            if (IsReportedPositionConfirmed(pending, held, reported, now))
                return mutate ? Finish(actual, PanelSeekOutcome.Confirmed) : new(actual, false, PanelSeekOutcome.Confirmed);
        }

        return new(held, true, PanelSeekOutcome.Waiting);
    }

    private static bool IsReportedPositionConfirmed(PendingSeek pending, double held, double reported, DateTimeOffset now)
    {
        if (!double.IsFinite(reported))
            return false;

        var bandMin = Math.Min(pending.Target, held);
        var bandMax = Math.Max(pending.Target, held);
        if (reported < bandMin - ConfirmationToleranceSeconds || reported > bandMax + ConfirmationToleranceSeconds)
            return false;

        var unseekedProjected = TaskbarExperiencePolicy.GetPosition(pending.Snapshot, now);
        var targetOffset = Math.Abs(pending.Target - unseekedProjected);
        if (targetOffset > ConfirmationToleranceSeconds)
            return Math.Abs(reported - unseekedProjected) >= Math.Min(1.0, targetOffset * 0.4);

        // When natural playback has caught up near pending.Target (e.g. a small forward seek while playing),
        // avoid confirming an unseeked heartbeat that stayed on the original trajectory.
        var requestedJump = Math.Abs(held - unseekedProjected);
        if (requestedJump <= ConfirmationToleranceSeconds || Math.Abs(reported - held) <= ConfirmationToleranceSeconds)
            return true;

        var distToBand = reported < bandMin ? bandMin - reported : (reported > bandMax ? reported - bandMax : 0);
        var distToUnseeked = Math.Abs(reported - unseekedProjected);
        return distToBand < distToUnseeked && distToUnseeked >= 0.25;
    }

    public static bool SameTrack(MediaSnapshot left, MediaSnapshot right) =>
        left.IsConnected && right.IsConnected &&
        string.Equals(left.SourceId, right.SourceId, StringComparison.Ordinal) &&
        string.Equals(left.Title.Trim(), right.Title.Trim(), StringComparison.Ordinal) &&
        string.Equals(left.Artist.Trim(), right.Artist.Trim(), StringComparison.Ordinal) &&
        double.IsFinite(left.Duration) && double.IsFinite(right.Duration) &&
        Math.Abs(left.Duration - right.Duration) <= 1;

    private PanelSeekPresentation Finish(double position, PanelSeekOutcome outcome)
    {
        Cancel();
        return new(position, false, outcome);
    }

    private static double ResolveRate(double value) => double.IsFinite(value) && value > 0 ? value : 1;

    private sealed record PendingSeek(long Version, MediaSnapshot Snapshot, double Target, DateTimeOffset RequestedAt,
        double ProjectedPosition, DateTimeOffset ProjectedAt, bool WasPlaying, double Rate);
}
