using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 从媒体快照识别可观察的曲目切换，并抑制首次快照和非曲目更新。
/// Detects observable track changes while suppressing the first snapshot and non-track updates.
/// </summary>
public sealed class TrackChangeNotificationPolicy
{
    private string? _currentTrackKey;
    private string? _currentArtist;
    private string? _currentAlbum;
    private long _currentTrackNumber;
    private string? _recording;
    private double _duration;
    private bool _pending;

    /// <summary>应用一个快照，并在新曲目首次进入播放状态时返回 true。 / Applies a snapshot and returns true when a new track first enters playing state.</summary>
    public bool ShouldNotify(MediaSnapshot snapshot) => ShouldNotify(snapshot, out _);

    internal bool ShouldNotify(MediaSnapshot snapshot, out bool changedTrack)
    {
        changedTrack = false;
        var trackKey = CreateIdentity(snapshot);
        if (trackKey is null)
        {
            if (!snapshot.IsConnected) _pending = false;
            return false;
        }

        var artist = string.IsNullOrWhiteSpace(snapshot.Artist) ? null : snapshot.Artist.Trim();
        // A caption preview, artist correction or restarted QQ process can change the local
        // version without starting another recording. Require conflicting known details.
        var qq = string.Equals(snapshot.SourceId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase);
        var album = qq && !string.IsNullOrWhiteSpace(snapshot.QQAlbumTitle) ? snapshot.QQAlbumTitle.Trim() : snapshot.LyricsAlbum;
        var recording = snapshot.ITunesRecordingId ?? snapshot.NetEaseRecordingId;
        var number = qq && snapshot.QQTrackNumber > 0 ? snapshot.QQTrackNumber : 0;
        changedTrack = _currentTrackKey is not null &&
            (!string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal) ||
             (artist is not null && _currentArtist is not null &&
              !string.Equals(_currentArtist, artist, StringComparison.OrdinalIgnoreCase)) ||
             RecordingAlbum.Conflicts(_currentAlbum, album) ||
             (_duration > 0 && snapshot.Duration > 0 && Math.Abs(_duration - snapshot.Duration) > 2) ||
             (_recording is not null && recording is not null && _recording != recording) ||
             (number > 0 && _currentTrackNumber > 0 && number != _currentTrackNumber));
        if (_currentTrackKey is null || changedTrack)
        {
            _currentTrackKey = trackKey;
            _currentArtist = artist;
            _currentAlbum = album;
            _duration = snapshot.Duration;
            _recording = recording;
            _currentTrackNumber = number;
            _pending = changedTrack;
        }
        else
        {
            _currentArtist ??= artist;
            _currentAlbum ??= album;
            _recording ??= recording;
            if (_duration <= 0) _duration = snapshot.Duration;
            if (number > 0) _currentTrackNumber = number;
        }

        if (!snapshot.IsPlaying || !_pending)
            return false;

        _pending = false;
        return true;
    }

    /// <summary>创建 SMTC 可观察的曲目身份；无有效标题时返回 null。 / Creates the SMTC-observable track identity, or null when no valid title exists.</summary>
    public static string? CreateIdentity(MediaSnapshot snapshot) =>
        snapshot.IsConnected && TrackText.Clean(snapshot.Title) is { Length: > 0 } title
            ? $"{TrackText.Clean(snapshot.SourceId).ToUpperInvariant()}\u001F{title.ToUpperInvariant()}"
            : null;
}
