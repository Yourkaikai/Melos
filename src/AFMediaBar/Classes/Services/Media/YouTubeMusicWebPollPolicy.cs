using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal enum YouTubeMusicStallResolutionKind
{
    KeepExisting = 0,
    PublishUpdated = 1,
    ClearStalePage = 2
}

internal readonly record struct YouTubeMusicStallResolution(
    YouTubeMusicStallResolutionKind Kind,
    MediaSnapshot? UpdatedTrack = null,
    bool ClockAdvanced = false);

/// <summary>
/// YouTube Music 网页兼容模式的轮询节拍、曲末停滞检测、文档重绑与曲目身份判定策略（纯函数，便于时序回归测试）。
/// Pure policy for YouTube Music web polling cadence, end-of-track stall detection, document rebinding, and track identity.
/// </summary>
internal static class YouTubeMusicWebPollPolicy
{
    internal const int ActivePollMilliseconds = 1_000;
    internal const int IdlePollMilliseconds = 3_000;
    internal const int EndOfTrackPollMilliseconds = 500;
    internal const double EndOfTrackWatchRemainingSeconds = 3.0;
    internal const int DefaultNullGraceMilliseconds = 2_500;
    // Exceeds ActivePollMilliseconds (1000 ms) so a transient DOM blank on track switch never drops on the first poll,
    // while still releasing promptly when a browser switches away from a closed YouTube Music tab to a video.
    internal const int SmtcMismatchNullGraceMilliseconds = 2_200;
    internal static readonly TimeSpan EndOfTrackStallThreshold = TimeSpan.FromMilliseconds(2_500);
    internal static readonly TimeSpan MidTrackStallThreshold = TimeSpan.FromSeconds(4);
    internal static readonly TimeSpan UnverifiedEndOfTrackFreezeThreshold = TimeSpan.FromMilliseconds(3_500);

    internal static string BuildTrackIdentity(YouTubeMusicPage page) =>
        $"{page.VideoId}\u001f{page.Track.Title}\u001f{page.Track.Artist}\u001f{page.Album}";

    internal static string BuildRawSampleSignature(YouTubeMusicPage page) =>
        $"{page.Window}\u001f{page.VideoId}\u001f{page.Track.SourceId}\u001f{page.Track.Title}\u001f{page.Track.Artist}\u001f{page.Album}\u001f{page.Track.IsPlaying}\u001f{page.Track.Position:F2}\u001f{page.Track.Duration:F2}";

    internal static bool IsSuppressedStalledSample(YouTubeMusicPage sample, string? suppressedRawSignature) =>
        !string.IsNullOrEmpty(suppressedRawSignature) &&
        string.Equals(BuildRawSampleSignature(sample), suppressedRawSignature, StringComparison.Ordinal);

    internal static bool IsDismissedStalledSample(YouTubeMusicPage sample, string? dismissedRawSignature) =>
        !string.IsNullOrEmpty(dismissedRawSignature) &&
        string.Equals(BuildRawSampleSignature(sample), dismissedRawSignature, StringComparison.Ordinal);

    internal static bool IsSameRecording(YouTubeMusicPage? left, YouTubeMusicPage? right) =>
        left is not null && right is not null &&
        string.Equals(BuildTrackIdentity(left), BuildTrackIdentity(right), StringComparison.Ordinal);

    internal static bool IsNearOrPastTrackEnd(MediaSnapshot? track, DateTimeOffset now)
    {
        if (track is not { IsConnected: true, IsPlaying: true, Duration: > 0 })
            return false;

        var extrapolated = TaskbarExperiencePolicy.GetPosition(track, now);
        return track.Position >= track.Duration - 2.0 ||
               track.Duration - extrapolated <= EndOfTrackWatchRemainingSeconds;
    }

    internal static TimeSpan ResolvePollInterval(
        YouTubeMusicPage? page,
        bool idlePruned,
        double hardwareMultiplier,
        DateTimeOffset now,
        bool holdingNullTransition = false)
    {
        if (holdingNullTransition || IsNearOrPastTrackEnd(page?.Track, now))
            return TimeSpan.FromMilliseconds(EndOfTrackPollMilliseconds);

        var multiplier = Math.Max(1.0, hardwareMultiplier);
        var baseMs = idlePruned ? IdlePollMilliseconds : ActivePollMilliseconds;
        return TimeSpan.FromMilliseconds(Math.Round(baseMs * multiplier));
    }

    internal static bool HasTrackOrClockChanged(YouTubeMusicPage previous, YouTubeMusicPage next) =>
        previous.Window != next.Window ||
        !string.Equals(previous.VideoId, next.VideoId, StringComparison.Ordinal) ||
        !string.Equals(previous.Album, next.Album, StringComparison.Ordinal) ||
        !string.Equals(previous.Track.SourceId, next.Track.SourceId, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(previous.Track.Title, next.Track.Title, StringComparison.Ordinal) ||
        !string.Equals(previous.Track.Artist, next.Track.Artist, StringComparison.Ordinal) ||
        previous.Track.IsPlaying != next.Track.IsPlaying || previous.Track.PlaybackRate != next.Track.PlaybackRate ||
        previous.Track.CanPlayPause != next.Track.CanPlayPause ||
        previous.Track.CanSkipNext != next.Track.CanSkipNext ||
        previous.Track.CanSkipPrevious != next.Track.CanSkipPrevious ||
        Math.Abs(previous.Track.Duration - next.Track.Duration) > 0.5 ||
        Math.Abs(previous.Track.Position - next.Track.Position) > 0.05;

    internal static bool IsClockStalled(
        MediaSnapshot track,
        DateTimeOffset lastClockProgressAt,
        DateTimeOffset now)
    {
        if (!track.IsConnected || !track.IsPlaying || !(track.Duration > 0) || lastClockProgressAt == default)
            return false;

        var stalledFor = now - lastClockProgressAt;
        if (stalledFor <= TimeSpan.Zero)
            return false;

        var nearOrPastEnd = track.Duration > 0 &&
            (track.Position >= track.Duration - 2.0 ||
             TaskbarExperiencePolicy.GetPosition(track, now) >= track.Duration - 0.5);

        return nearOrPastEnd
            ? stalledFor >= EndOfTrackStallThreshold
            : stalledFor >= MidTrackStallThreshold;
    }

    internal static bool ShouldForceDocumentRebind(
        YouTubeMusicPage previous,
        YouTubeMusicPage? current,
        DateTimeOffset lastClockProgressAt,
        DateTimeOffset now) =>
        current is null ||
        (previous.Track.IsPlaying &&
         current.Track.IsPlaying &&
         !HasTrackOrClockChanged(previous, current) &&
         IsClockStalled(previous.Track, lastClockProgressAt, now));

    internal static bool ShouldCheckBrowserClock(
        YouTubeMusicPage previous,
        YouTubeMusicPage next,
        string? suppressedSignature,
        DateTimeOffset lastClockProgressAt,
        DateTimeOffset now)
    {
        // A playing correction is projected normally until the next stall threshold.
        // Do not turn one frozen web reading into a full SMTC scan at every poll.
        var suppressed = IsSuppressedStalledSample(next, suppressedSignature);
        return suppressed && !previous.Track.IsPlaying ||
            ((suppressed || !HasTrackOrClockChanged(previous, next)) &&
             IsClockStalled(previous.Track, lastClockProgressAt, now));
    }

    internal static YouTubeMusicStallResolution ResolveStalledSnapshot(
        YouTubeMusicPage page,
        IReadOnlyList<BrowserSmtcSnapshot>? browserSmtc,
        DateTimeOffset lastClockProgressAt,
        DateTimeOffset now,
        bool suppressed = false)
    {
        var recoveringPause = suppressed && !page.Track.IsPlaying;
        if (!recoveringPause && !IsClockStalled(page.Track, lastClockProgressAt, now))
            return new(YouTubeMusicStallResolutionKind.KeepExisting);

        var nearOrPastEnd = page.Track.Duration > 0 &&
            (page.Track.Position >= page.Track.Duration - 2.0 ||
             TaskbarExperiencePolicy.GetPosition(page.Track, now) >= page.Track.Duration - 0.5);

        if (browserSmtc is not null)
        {
            var match = browserSmtc.FirstOrDefault(sample => YouTubeMusicFavorite.MatchesSmtcTrack(page, sample));
            if (match is not null)
            {
                if (!match.IsPlaying)
                {
                    if (recoveringPause)
                        return new(YouTubeMusicStallResolutionKind.KeepExisting);

                    var pos = match.Position > 0 ? match.Position : page.Track.Position;
                    return new(
                        YouTubeMusicStallResolutionKind.PublishUpdated,
                        page.Track with
                        {
                            IsPlaying = false,
                            Position = ClampPosition(pos, page.Track.Duration),
                            TimelineUpdatedAt = now
                        },
                        ClockAdvanced: true);
                }

                if ((!suppressed || match.TimelineUpdatedAt > page.Track.TimelineUpdatedAt) &&
                    MediaPlaybackClaimPolicy.IsTimelineFresh(match.TimelineUpdatedAt, now) &&
                    (match.Position > page.Track.Position + 0.25 || match.Position + 1.0 < page.Track.Position))
                {
                    return new(
                        YouTubeMusicStallResolutionKind.PublishUpdated,
                        page.Track with
                        {
                            IsPlaying = true,
                            Position = ClampPosition(match.Position, page.Track.Duration),
                            PlaybackRate = match.PlaybackRate, TimelineUpdatedAt = match.TimelineUpdatedAt
                        },
                        ClockAdvanced: true);
                }

                if (!recoveringPause && nearOrPastEnd && now - lastClockProgressAt >= UnverifiedEndOfTrackFreezeThreshold)
                {
                    return new(
                        YouTubeMusicStallResolutionKind.PublishUpdated,
                        page.Track with
                        {
                            IsPlaying = false,
                            Position = page.Track.Duration,
                            TimelineUpdatedAt = now
                        },
                        ClockAdvanced: false);
                }

                return new(YouTubeMusicStallResolutionKind.KeepExisting);
            }

            // Browser SMTC has moved on to another playing item while UIA remained frozen on the previous track.
            if (browserSmtc.Any(sample => sample.IsPlaying && !string.IsNullOrWhiteSpace(sample.Title)))
            {
                return new(YouTubeMusicStallResolutionKind.ClearStalePage);
            }

            if (recoveringPause)
                return new(YouTubeMusicStallResolutionKind.KeepExisting);

            // Browser SMTC reports zero playing sessions while UIA is stalled claiming Playing.
            return new(
                YouTubeMusicStallResolutionKind.PublishUpdated,
                page.Track with
                {
                    IsPlaying = false,
                    Position = ClampPosition(page.Track.Position, page.Track.Duration),
                    TimelineUpdatedAt = now
                },
                ClockAdvanced: false);
        }

        if (!recoveringPause && nearOrPastEnd && now - lastClockProgressAt >= UnverifiedEndOfTrackFreezeThreshold)
        {
            return new(
                YouTubeMusicStallResolutionKind.PublishUpdated,
                page.Track with
                {
                    IsPlaying = false,
                    Position = page.Track.Duration,
                    TimelineUpdatedAt = now
                },
                ClockAdvanced: false);
        }

        return new(YouTubeMusicStallResolutionKind.KeepExisting);
    }

    internal static bool ShouldHoldNullRead(
        YouTubeMusicPage previous,
        IReadOnlyList<BrowserSmtcSnapshot>? browserSmtc,
        long elapsedSinceLastSeenMs)
    {
        if (browserSmtc is not null)
        {
            if (browserSmtc.Count == 0)
                return false;

            var stillPlayingSame = browserSmtc.Any(sample =>
                sample.IsPlaying && YouTubeMusicFavorite.MatchesSmtcTrack(previous, sample));
            if (!stillPlayingSame)
                return elapsedSinceLastSeenMs < SmtcMismatchNullGraceMilliseconds;
        }

        return elapsedSinceLastSeenMs < DefaultNullGraceMilliseconds;
    }

    private static double ClampPosition(double position, double duration)
    {
        if (!double.IsFinite(position) || position < 0)
            return 0;

        return duration > 0 ? Math.Clamp(position, 0, duration) : position;
    }
}
