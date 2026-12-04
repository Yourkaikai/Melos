namespace AFMediaBar.Classes.Services;

/// <summary>QQ's title and timeline update independently. Both SMTC readers share the
/// accepted clock so the published position and the lyrics request use the same track.</summary>
internal sealed class QQMusicTrackTimeline(TimeProvider? clock = null)
{
    internal readonly record struct Reading(double Position, double Duration, DateTimeOffset UpdatedAt);

    // Recorded handovers take ~1.3 s. Bound the wait when two recordings have the same
    // duration and position, or QQ corrects a duration without changing the metadata.
    internal static readonly TimeSpan HandoverWindow = TimeSpan.FromSeconds(3);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private object? _session;
    private string? _title;
    private string _artist = "";
    private string _album = "";
    private long _trackNumber;
    private sealed record Skip(bool Next, DateTimeOffset At, QQMusicTrackPreview.Track Track,
        string Album, long Number, Reading Clock);
    private Skip? _lastSkip;
    private Skip? _returning;
    private DateTimeOffset _returnUntil;
    private Reading? _previous;
    private Reading? _replacedByCorrection;
    private Reading? _replacedBeforeTitleChange;
    private Reading? _current;
    // A long-lived wrapper can replay its startup clock across several songs, even
    // with a new timestamp on the same frozen position. Keep the recent owners.
    private readonly List<(string? Title, string Artist, Reading Clock)> _recentTracks = [];
    private Reading? _pendingDuration;
    private DateTimeOffset _pendingSince;
    private DateTimeOffset _pendingLastSeen;
    private DateTimeOffset _trackChangedAt;

    public bool WaitingForTrack => _previous.HasValue && !_current.HasValue;
    public void ResetAfterProcessExit()
    {
        _session = null;
        _title = null;
        _artist = _album = "";
        _lastSkip = _returning = null;
        _current = _previous = _replacedByCorrection = _replacedBeforeTitleChange = _pendingDuration = null;
        _recentTracks.Clear();
    }
    public bool CanSeek(double duration) => _pendingDuration is null &&
        _current is { } current && Math.Abs(current.Duration - duration) < 0.1;

    public void Select(object? session, string title, string artist, string? album = null, long trackNumber = 0)
    {
        if (!ReferenceEquals(_session, session))
        {
            _lastSkip = _returning = null;
            _session = session;
            _album = "";
            _trackNumber = 0;
        }
        // QQ can temporarily lose selection to a browser or recreate its SMTC wrapper.
        // Keep its last track and clock, without retaining the old session object.
        if (session is null)
        {
            _pendingDuration = null;
            return;
        }
        if (title != _title || artist != _artist)
        {
            _album = "";
            _trackNumber = 0;
            if (_current is { } outgoing)
            {
                _recentTracks.RemoveAll(track => track.Title == _title && track.Artist == _artist);
                _recentTracks.Add((_title, _artist, _replacedByCorrection ?? outgoing));
                if (_recentTracks.Count > 16)
                    _recentTracks.RemoveAt(0);
            }
            _previous = _replacedByCorrection ?? _current ?? _previous;
            _replacedBeforeTitleChange = _replacedByCorrection;
            _replacedByCorrection = null;
            _trackChangedAt = _clock.GetUtcNow();
            _current = _trackChangedAt - _pendingLastSeen <= HandoverWindow ? _pendingDuration : null;
            _pendingDuration = null;
        }

        _title = title;
        _artist = artist;
        if (album is not null)
        {
            _album = album;
            _trackNumber = trackNumber;
        }
        if (ReturningToRecording() && _current is { } accepted && !SameDuration(accepted, _returning!.Clock))
        {
            _current = null;
            _pendingDuration = null;
        }
    }

    public void OnSkip(bool next, QQMusicTrackPreview.Track? nativeBefore)
    {
        var now = _clock.GetUtcNow();
        var prior = _lastSkip;
        _returning = null;
        _lastSkip = null;
        if (_session is null || nativeBefore is not { } before) return;
        var selected = QQMusicTrackPreview.Track.From(_title ?? "", _artist);
        if (selected == before && _album.Length != 0 && _current is { } current &&
            _pendingDuration is null && _replacedByCorrection is null)
            _lastSkip = new(next, now, selected, _album, _trackNumber, current);

        // A confirmed native move A -> B followed immediately by the opposite skip
        // can return to A before SMTC ever associates B's duration with B's title.
        if (prior is null || prior.Next == next || prior.Track == before || now - prior.At > HandoverWindow)
            return;
        _returning = prior;
        _returnUntil = now + QQMusicTrackPreview.Window;
        if (ReturningToRecording())
        {
            _previous = prior.Clock;
            _current = _pendingDuration = null;
        }
    }

    private bool ReturningToRecording() =>
        _returning is { } known && _clock.GetUtcNow() < _returnUntil && _album == known.Album &&
        _trackNumber == known.Number && QQMusicTrackPreview.Track.From(_title ?? "", _artist) == known.Track;

    public Reading? Observe(Reading reading)
    {
        if (reading.Duration <= 0)
            return _current;

        var now = _clock.GetUtcNow();
        if (ReturningToRecording() && _returning is { } known)
        {
            if (!SameDuration(known.Clock, reading) || reading.UpdatedAt <= known.Clock.UpdatedAt)
                return _current;
            if (_current is null)
                return _current = reading;
        }
        // A paused recording keeps its old stamp, even after visiting another
        // track. Only the same recording may reclaim that exact clock.
        if (_current is null && _recentTracks.Contains((_title, _artist, reading)))
            return _current = reading;

        if (IsEarlierRecording(reading, now))
            return _current;
        // A duration correction can actually be the next song getting ahead of its title.
        // If QQ replays the displaced clock under the new title, it belongs to the old
        // recording. The next observation of the corrected clock may now confirm the new one.
        if (_replacedBeforeTitleChange is { } displaced && SameDuration(displaced, reading))
        {
            // QQ also re-stamps a frozen position. A pause may have lasted minutes before
            // handover, so don't count that whole pause as plausible movement in the new song.
            var anchor = displaced.UpdatedAt < _trackChangedAt && reading.UpdatedAt >= _trackChangedAt
                ? displaced with { UpdatedAt = _trackChangedAt } : displaced;
            if (reading.UpdatedAt <= displaced.UpdatedAt || ContinuesClock(anchor, reading))
            {
                if (reading.UpdatedAt > displaced.UpdatedAt)
                    _replacedBeforeTitleChange = reading;
                return _current;
            }
        }
        if (_current is not { } current)
        {
            // A new timestamp alone can be one last heartbeat of the old song.
            if (_previous is { } previous && SameDuration(previous, reading) &&
                (reading == previous || reading.UpdatedAt < previous.UpdatedAt ||
                 (now - _trackChangedAt < HandoverWindow && ContinuesClock(previous, reading))))
                return null;
            if (_replacedBeforeTitleChange is { } replaced && SameDuration(replaced, reading))
                _replacedBeforeTitleChange = null;
            return _current = reading;
        }

        if (SameDuration(current, reading))
        {
            if (now - _pendingLastSeen > HandoverWindow)
                _pendingDuration = null;
            if (_previous is { } previous && SameDuration(previous, reading) &&
                now - _trackChangedAt < HandoverWindow && ContinuesClock(previous, reading) &&
                !ContinuesClock(current, reading))
                return _current;
            if (reading.UpdatedAt >= current.UpdatedAt)
                _current = reading with { Duration = current.Duration };
            return _current;
        }

        // A lagging reader can still report the replaced track, including a newer
        // heartbeat. On another title change Select releases this duration again.
        if (_previous is { } old && SameDuration(old, reading) &&
            (reading.UpdatedAt <= current.UpdatedAt || ContinuesClock(old, reading)))
            return _current;

        if (_pendingDuration is not { } pending || !SameDuration(pending, reading))
        {
            _pendingDuration = reading;
            _pendingSince = now;
        }
        else if (reading.UpdatedAt >= pending.UpdatedAt)
        {
            _pendingDuration = reading;
            if (now - _pendingSince >= HandoverWindow && reading.UpdatedAt >= current.UpdatedAt)
            {
                _replacedByCorrection = _previous = current;
                _current = reading;
                _pendingDuration = null;
            }
        }
        _pendingLastSeen = now;
        return _current;
    }

    private bool IsEarlierRecording(Reading reading, DateTimeOffset now)
    {
        // Even an unfamiliar duration cannot belong to a later recording if its
        // timestamp predates the last confirmed clock. Cold start has no such bound.
        var latest = _current ?? _previous;
        if (latest is { } known && reading.UpdatedAt != default && reading.UpdatedAt < known.UpdatedAt)
            return true;

        foreach (var track in _recentTracks)
        {
            if ((track.Title == _title && track.Artist == _artist) || !SameDuration(track.Clock, reading))
                continue;
            if (reading == track.Clock)
                return true;

            // The immediately preceding clock has its own equal-duration handover
            // below. Older clocks parked mid-song remain recognizable even when
            // re-stamped. Allow a genuine new start at zero after the ambiguity clears.
            if (_previous is { } previous && SameDuration(previous, reading))
                continue;
            if ((_current is null || !SameDuration(_current.Value, reading)) &&
                Math.Abs(reading.Position - track.Clock.Position) < 1 &&
                (track.Clock.Position > 1 || now - _trackChangedAt < HandoverWindow))
                return true;
        }
        return false;
    }

    private static bool SameDuration(Reading first, Reading second) =>
        Math.Abs(first.Duration - second.Duration) < 0.1;

    private static bool ContinuesClock(Reading previous, Reading reading)
    {
        var elapsed = Math.Max(0, (reading.UpdatedAt - previous.UpdatedAt).TotalSeconds);
        var movement = reading.Position - previous.Position;
        // Accommodate a frozen pause or advancing playback with slight rounding drift.
        return movement >= -1 && movement <= elapsed * 2 + 1;
    }
}
