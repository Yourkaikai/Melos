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
    private bool _pending;

    /// <summary>应用一个快照，并在新曲目首次进入播放状态时返回 true。 / Applies a snapshot and returns true when a new track first enters playing state.</summary>
    public bool ShouldNotify(MediaSnapshot snapshot) => ShouldNotify(snapshot, out _);

    internal bool ShouldNotify(MediaSnapshot snapshot, out bool changedTrack)
    {
        changedTrack = false;
        var trackKey = CreateIdentity(snapshot);
        if (trackKey is null)
            return false;

        var artist = string.IsNullOrWhiteSpace(snapshot.Artist) ? null : snapshot.Artist.Trim();
        if (_currentTrackKey is null)
        {
            _currentTrackKey = trackKey;
            _currentArtist = artist;
            return false;
        }

        // A missing artist can arrive after the title. Two known artists distinguish same-title recordings.
        changedTrack = !string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal) ||
            (artist is not null && _currentArtist is not null &&
             !string.Equals(_currentArtist, artist, StringComparison.OrdinalIgnoreCase));
        if (changedTrack)
        {
            _currentTrackKey = trackKey;
            _currentArtist = artist;
            _pending = true;
        }
        else if (artist is not null)
            _currentArtist = artist;

        if (!snapshot.IsPlaying || !_pending)
            return false;

        _pending = false;
        return true;
    }

    /// <summary>创建 SMTC 可观察的曲目身份；无有效标题时返回 null。 / Creates the SMTC-observable track identity, or null when no valid title exists.</summary>
    public static string? CreateIdentity(MediaSnapshot snapshot) =>
        snapshot.IsConnected && !string.IsNullOrWhiteSpace(snapshot.Title)
            ? $"{snapshot.SourceId.Trim().ToUpperInvariant()}\u001F{snapshot.Title.Trim().ToUpperInvariant()}"
            : null;
}
