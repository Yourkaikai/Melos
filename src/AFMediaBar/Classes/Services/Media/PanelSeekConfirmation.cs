using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>等待播放器确认跳转请求时的状态及结果。 / States and outcomes while awaiting confirmation of a seek request.</summary>
public enum PanelSeekOutcome { None, Waiting, Confirmed, TimedOut, ContextChanged }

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

    public PanelSeekPresentation Read(MediaSnapshot snapshot, DateTimeOffset now)
    {
        var actual = TaskbarExperiencePolicy.GetPosition(snapshot, now);
        if (_pending is not { } pending)
            return new(actual, false, PanelSeekOutcome.None);

        if (!snapshot.CanSeek || !SameTrack(pending.Snapshot, snapshot))
            return Finish(actual, PanelSeekOutcome.ContextChanged);

        if (now - pending.RequestedAt >= ConfirmationTimeout)
            return Finish(actual, PanelSeekOutcome.TimedOut);

        // Advance only while playing. Re-anchor on each read so pausing while confirmation is in flight does
        // not jump the held position back to the original target.
        var elapsed = Math.Max(0, (now - pending.ProjectedAt).TotalSeconds);
        var held = Math.Clamp(pending.ProjectedPosition + (pending.WasPlaying ? elapsed * pending.Rate : 0),
            0, snapshot.Duration);
        _pending = pending with
        {
            ProjectedPosition = held,
            ProjectedAt = now,
            WasPlaying = snapshot.IsPlaying,
            Rate = ResolveRate(snapshot.PlaybackRate)
        };

        // Metadata / artwork refreshes can carry the exact same old timeline. They must never release the hold.
        var fresh = snapshot.TimelineUpdatedAt > pending.Snapshot.TimelineUpdatedAt &&
            snapshot.TimelineUpdatedAt >= pending.RequestedAt - TimeSpan.FromMilliseconds(200);
        if (fresh)
        {
            var reported = snapshot.AppleMusicClock.HasValue
                ? TaskbarExperiencePolicy.GetPosition(snapshot with { AppleMusicClock = null }, now)
                : actual;
            if (double.IsFinite(reported) && Math.Abs(reported - held) <= ConfirmationToleranceSeconds)
                return Finish(actual, PanelSeekOutcome.Confirmed);
        }

        return new(held, true, PanelSeekOutcome.Waiting);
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
