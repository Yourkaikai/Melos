using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 播放状态期望闩锁的"跳转即解除"判定。
///
/// 闩锁记录的是"某一次播放/暂停命令的回声"，解除条件是"快照追上"或"换歌"。但 QQ 音乐的"选中片段
/// 播放"发生在**同一首歌内**：来源与曲名都不变，两条解除条件都不触发，而该功能必然伴随一次进度
/// 跳转。跳转说明用户已经在播放器里另有动作，旧命令的回声不再可信——继续把 IsPlaying 钉在期望值
/// 上会遮住真实状态。判据是"外推的期望位置"与"上报位置"偏差超过容差；正常播放的外推与上报同源
/// 同速，不会误触。
/// The seek-disarm rule for the playback expectation latch.
///
/// The latch holds the echo of one play/pause command and clears when the snapshot catches up or the track
/// changes. QQ Music's "play a selected segment" happens **within the same track**: source and title are
/// unchanged, so neither condition fires, while the feature always comes with a position jump. A jump means
/// the user acted in the player itself and the old command's echo is no longer trustworthy — keeping IsPlaying
/// pinned to the expectation would mask the real state. The rule compares the extrapolated expected position
/// with the reported one; ordinary playback extrapolates from the same source at the same rate, so it never
/// trips by drift.
/// </summary>
public static class MediaPlaybackExpectationPolicy
{
    /// <summary>
    /// 外推"命令发出时"的位置此刻应到达的位置。
    /// Extrapolates where the position held at arm time should be by now.
    /// </summary>
    /// <param name="positionAtArmSeconds">命令发出时的播放位置（秒）。/ Playback position, in seconds, when the command was issued.</param>
    /// <param name="playbackRate">播放倍速；非正值按 1 处理。/ The playback rate; a non-positive value counts as 1.</param>
    /// <param name="sinceArm">自命令发出起的时长。/ The time elapsed since the command was issued.</param>
    public static double ExpectedPosition(double positionAtArmSeconds, double playbackRate, TimeSpan sinceArm) =>
        positionAtArmSeconds + Math.Max(0, sinceArm.TotalSeconds) * (playbackRate > 0 ? playbackRate : 1);

    /// <summary>
    /// 判定上报位置相对期望位置是否构成一次跳转。
    /// Decides whether the reported position counts as a seek relative to the expected one.
    /// </summary>
    /// <param name="expectedPositionSeconds">外推的期望位置（秒）。/ The extrapolated expected position, in seconds.</param>
    /// <param name="reportedPositionSeconds">会话上报的位置（秒）。/ The position the session reports, in seconds.</param>
    /// <param name="toleranceSeconds">容差（秒），超出才算跳转。/ The tolerance, in seconds; only a deviation beyond it is a seek.</param>
    public static bool IsSeek(double expectedPositionSeconds, double reportedPositionSeconds, double toleranceSeconds)
    {
        // 非有限值说明读取本身已经异常：那不是跳转，交给读取失败的处理路径。
        // A non-finite value means the read itself failed: that is not a seek; the read-failure path handles it.
        if (!double.IsFinite(expectedPositionSeconds) || !double.IsFinite(reportedPositionSeconds))
        {
            return false;
        }

        return Math.Abs(reportedPositionSeconds - expectedPositionSeconds) > Math.Max(0, toleranceSeconds);
    }
}

// A gesture belongs to the selected recording, even before a usable clock arrives.
// QQ's version is local to its session reader, never a cross-source catalog ID.
// 未知标识不能连接两次不同录音的操作。 / A missing ID must not bridge gestures between recordings.
internal readonly record struct PlaybackIdentity(
    string Source, string Title, string Artist, bool Connected, int? QQRecordingVersion, string? NetEaseRecordingId,
    string? ITunesRecordingId)
{
    internal static bool Matches(MediaSnapshot left, MediaSnapshot right) =>
        From(left) == From(right) &&
        !(left.Duration > 0 && right.Duration > 0 && Math.Abs(left.Duration - right.Duration) > 2) &&
        !RecordingAlbum.Conflicts(left.LyricsAlbum, right.LyricsAlbum) &&
        (!MediaRepeatAvailability.IsQQMusic(left.SourceId) || !RecordingAlbum.Conflicts(left.QQAlbumTitle, right.QQAlbumTitle));

    internal static PlaybackIdentity From(MediaSnapshot snapshot) => new(
        snapshot.SourceId, snapshot.Title, snapshot.Artist, snapshot.IsConnected,
        string.Equals(snapshot.SourceId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase)
            ? snapshot.QQRecordingVersion : null,
        !string.IsNullOrWhiteSpace(snapshot.NetEaseRecordingId) && NetEaseTransport.IsSource(snapshot.SourceId)
            ? snapshot.NetEaseRecordingId : null, snapshot.ITunesRecordingId);
}

/// <summary>Holds the displayed transport and clock while the media source catches up to a command.</summary>
internal sealed class MediaPlaybackExpectation
{
    internal static readonly TimeSpan ConfirmationTimeout = TimeSpan.FromSeconds(15);
    private MediaSnapshot? _target;
    private double _lastReportedPosition;
    public bool IsActive => _target is not null;
    public bool? PendingPlaying => _target?.IsPlaying;

    public void Clear() => _target = null;

    public bool HasExpired(DateTimeOffset now) =>
        _target is { } target && (now - target.TimelineUpdatedAt >= ConfirmationTimeout ||
            target.TimelineUpdatedAt - now > TimeSpan.FromSeconds(2));

    // A report without a timeline has no timestamp to compare, so its playback state can still confirm.
    public bool CanConfirm(DateTimeOffset timelineUpdatedAt) =>
        _target is not { } target || MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(timelineUpdatedAt) || timelineUpdatedAt >= target.TimelineUpdatedAt;

    public void Arm(MediaSnapshot displayed, bool play, DateTimeOffset now)
    {
        _lastReportedPosition = displayed.Position;
        _target = displayed with
        {
            IsPlaying = play,
            Position = TaskbarExperiencePolicy.GetPosition(displayed, now),
            AppleMusicClock = null,
            TimelineUpdatedAt = now
        };
    }

    public MediaSnapshot Apply(MediaSnapshot reported, bool canConfirm, DateTimeOffset now)
    {
        if (_target is not { } target)
            return reported;

        if (!reported.IsConnected || !PlaybackIdentity.Matches(target, reported) ||
            HasExpired(now) ||
            (canConfirm && reported.IsPlaying == target.IsPlaying) || HasSeeked(target, reported))
        {
            _target = null;
            return reported;
        }

        _lastReportedPosition = reported.Position;
        return Present(reported);
    }

    public MediaSnapshot Present(MediaSnapshot reported)
    {
        if (_target is not { } target || NativeMediaTransport.IsAppleMusic(target.SourceId) ||
            !PlaybackIdentity.Matches(target, reported))
            return reported;

        // A command during a track handover can predate its first usable timeline.
        if (target.Duration <= 0 || target.Duration != reported.Duration)
            return reported with { IsPlaying = target.IsPlaying };
        return reported with
        {
            IsPlaying = target.IsPlaying,
            Position = target.Position,
            AppleMusicClock = null,
            TimelineUpdatedAt = target.TimelineUpdatedAt
        };
    }

    private bool HasSeeked(MediaSnapshot target, MediaSnapshot reported)
    {
        if (target.Duration <= 0 || reported.Duration != target.Duration ||
            reported.TimelineUpdatedAt <= target.TimelineUpdatedAt ||
            Math.Abs(reported.Position - _lastReportedPosition) <= 0.05)
            return false;

        // During echo lag either a frozen position or normal progress can still arrive.
        var advancing = MediaPlaybackExpectationPolicy.ExpectedPosition(target.Position, reported.PlaybackRate,
            reported.TimelineUpdatedAt - target.TimelineUpdatedAt);
        var nearest = Math.Clamp(reported.Position, target.Position, advancing);
        return MediaPlaybackExpectationPolicy.IsSeek(nearest, reported.Position, 5);
    }
}
