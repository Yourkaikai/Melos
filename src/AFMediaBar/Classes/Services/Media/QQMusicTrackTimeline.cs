namespace AFMediaBar.Classes.Services;

/// <summary>QQ's title and timeline update independently. Both SMTC readers share the
/// accepted clock so the published position and the lyrics request use the same track.</summary>
internal sealed class QQMusicTrackTimeline(TimeProvider? clock = null)
{
    internal readonly record struct Reading(double Position, double Duration, DateTimeOffset UpdatedAt)
    {
        // Seek-only evidence. Strip it before comparing clocks in the handover history.
        internal (bool Playing, DateTimeOffset ObservedAt)? VerifiedPlayback { get; init; }
    }

    // Recorded handovers take ~1.3 s. Bound the wait when two recordings have the same
    // duration and position, or QQ corrects a duration without changing the metadata.
    internal static readonly TimeSpan HandoverWindow = TimeSpan.FromSeconds(3);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private object? _session;
    private string? _title;
    private string _artist = "";
    private string _album = "";
    private long _trackNumber;
    internal int RecordingVersion { get; private set; }
    internal string Album => _album;
    internal long TrackNumber => _trackNumber;
    internal string RecordingCacheKey(string sessionId) => _album.Length == 0 && _trackNumber == 0
        ? sessionId : $"{sessionId}\u001f{_album}\u001f{_trackNumber}";
    private readonly record struct Recording(string? Title, string Artist, string Album, long Number);
    private Recording Selected => new(_title, _artist, _album, _trackNumber);
    private sealed record Skip(bool Next, DateTimeOffset At, QQMusicTrackPreview.Track Track,
        string Album, long Number, int RecordingVersion, Reading Clock);
    private Skip? _lastSkip;
    private Skip? _returning;
    private DateTimeOffset _returnUntil;
    private Reading? _previous;
    private (Reading Outgoing, DateTimeOffset At)? _earlyStart;
    private Reading? _replacedByCorrection;
    private Reading? _replacedBeforeTitleChange;
    private Reading? _current;
    // A long-lived wrapper can replay its startup clock across several songs, even
    // with a new timestamp on the same frozen position. Keep the recent owners.
    private readonly List<(Recording Owner, Reading Clock)> _recentTracks = [];
    private readonly HashSet<Reading> _parkedDuringHandover = [];
    private Reading? _pendingDuration;
    private bool _pendingAutoAdvance;
    private DateTimeOffset _pendingSince;
    private DateTimeOffset _pendingLastSeen;
    private DateTimeOffset _trackChangedAt;

    public bool WaitingForTrack => _previous.HasValue && !_current.HasValue;
    public void ResetAfterProcessExit()
    {
        _session = null;
        _title = null;
        _artist = _album = "";
        _trackNumber = 0;
        _lastSkip = _returning = null;
        _current = _previous = _replacedByCorrection = _replacedBeforeTitleChange = _pendingDuration = null;
        _earlyStart = null;
        _recentTracks.Clear();
        _parkedDuringHandover.Clear();
    }
    public bool CanSeek(double duration) => _pendingDuration is null &&
        _current is { } current && Math.Abs(current.Duration - duration) < 0.1;

    // A missing field is common on a second read. Only conflicting, known values
    // distinguish two recordings that have identical titles and performers.
    internal bool IsDifferentEdition(string? album, long trackNumber) =>
        IsDifferentEdition(_album, _trackNumber, album, trackNumber);

    internal static bool IsDifferentEdition(string? currentAlbum, long currentNumber, string? album, long trackNumber) =>
        (!string.IsNullOrWhiteSpace(currentAlbum) && !string.IsNullOrWhiteSpace(album) &&
         !string.Equals(currentAlbum.Trim(), album.Trim(), StringComparison.OrdinalIgnoreCase)) ||
        (currentNumber > 0 && trackNumber > 0 && currentNumber != trackNumber);

    public void Select(object? session, string title, string artist, string? album = null, long trackNumber = 0)
    {
        if (!ReferenceEquals(_session, session))
        {
            _lastSkip = _returning = null;
            _earlyStart = null;
            _pendingDuration = null;
            _session = session;
        }
        // QQ can temporarily lose selection to a browser or recreate its SMTC wrapper.
        // Keep its last track and clock, without retaining the old session object.
        if (session is null)
            return;
        if (title != _title || artist != _artist || IsDifferentEdition(album, trackNumber))
        {
            RecordingVersion++;
            _parkedDuringHandover.Clear();
            _trackChangedAt = _clock.GetUtcNow();
            // A near-end restart can be a single-track loop until the title changes.
            // Keep the outgoing clock for stale-reader filtering. Still require
            // another observation under the new title before enabling seek.
            var prior = _earlyStart is { } start && _trackChangedAt - start.At <= HandoverWindow
                ? start.Outgoing : _current;
            _earlyStart = null;
            if ((_replacedByCorrection ?? prior) is { } outgoing)
            {
                var owner = Selected;
                _recentTracks.RemoveAll(track => track.Owner == owner);
                _recentTracks.Add((owner, outgoing));
                if (_recentTracks.Count > 16)
                    _recentTracks.RemoveAt(0);
            }
            _album = "";
            _trackNumber = 0;
            _previous = _replacedByCorrection ?? prior ?? _previous;
            _replacedBeforeTitleChange = _replacedByCorrection;
            _replacedByCorrection = null;
            _current = _trackChangedAt - _pendingLastSeen <= HandoverWindow ? _pendingDuration : null;
            _pendingDuration = null;
        }

        _title = title;
        _artist = artist;
        if (_album.Length == 0 && !string.IsNullOrWhiteSpace(album))
            _album = album.Trim();
        if (trackNumber > 0)
            _trackNumber = trackNumber;
        if (ReturningToRecording() && _current is { } accepted && !SameDuration(accepted, _returning!.Clock))
        {
            _current = null;
            _pendingDuration = null;
        }
    }

    public void OnSkip(bool next, QQMusicTrackPreview.Track? nativeBefore)
    {
        var now = _clock.GetUtcNow();
        _earlyStart = null;
        var prior = _lastSkip;
        _returning = null;
        _lastSkip = null;
        if (_session is null || nativeBefore is not { } before) return;
        var selected = QQMusicTrackPreview.Track.From(_title ?? "", _artist);
        if (selected == before && _album.Length != 0 && _current is { } current &&
            _pendingDuration is null && _replacedByCorrection is null)
            _lastSkip = new(next, now, selected, _album, _trackNumber, RecordingVersion, current);

        // A confirmed native move A -> B followed immediately by the opposite skip
        // can return to A before SMTC ever associates B's duration with B's title.
        if (prior is null || prior.Next == next || now - prior.At > HandoverWindow)
            return;
        // Identical window captions need independent evidence that B was selected.
        if (prior.Track == before && (selected != before || !IsDifferentEdition(prior.Album, prior.Number)))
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

    // Passive heartbeats can belong to either of two equal-length tracks. A seek
    // read back on the selected recording has stronger evidence than position alone.
    internal Reading? AcceptConfirmedSeek(object? session, string title, string artist, Reading reading)
    {
        if (session is null || !ReferenceEquals(_session, session) || _title != title || _artist != artist ||
            _pendingDuration is not null || _current is not { } current || !SameDuration(current, reading) ||
            !double.IsFinite(reading.Position) || reading.Position < 0 || reading.Position > reading.Duration ||
            reading.UpdatedAt == default)
            return null;

        // A concurrent newer observation wins. The caller verifies the exact stamp
        // and position, including when a poll already accepted this same seek.
        if (reading.UpdatedAt < current.UpdatedAt ||
            (reading.UpdatedAt == current.UpdatedAt && reading.Position != current.Position))
            return current;
        _earlyStart = null;
        if (_lastSkip?.RecordingVersion == RecordingVersion)
            _lastSkip = null;
        return _current = reading with { Duration = current.Duration };
    }

    public Reading? Observe(Reading reading)
    {
        if (reading.Duration <= 0 || (reading.UpdatedAt == default && (_current.HasValue || _previous.HasValue)))
            return _current;

        var now = _clock.GetUtcNow();
        // A rapid A -> B -> A return constrains the duration and timestamp, but
        // even a newer sample can still be B when the recordings are equally long.
        // Keep the usual handover checks for both exact and re-stamped B clocks.
        if (ReturningToRecording() && _returning is { } known &&
            (!SameDuration(known.Clock, reading) || reading.UpdatedAt <= known.Clock.UpdatedAt))
            return _current;
        // A paused recording keeps its old stamp, even after visiting another
        // track. Only the same recording may reclaim that exact clock.
        if (_current is null && _recentTracks.Contains((Selected, reading)))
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
                 (now - _trackChangedAt < HandoverWindow && (ContinuesClock(previous, reading) || reading.Position == 0))))
                return null;
            if (_replacedBeforeTitleChange is { } replaced && SameDuration(replaced, reading))
                _replacedBeforeTitleChange = null;
            return _current = reading;
        }

        if (SameDuration(current, reading))
        {
            if (_previous is { } previous && SameDuration(previous, reading) &&
                now - _trackChangedAt < HandoverWindow && ContinuesClock(previous, reading) &&
                !ContinuesClock(current, reading))
                return _current;
            // A newer observation of the selected recording supersedes an
            // unconfirmed clock from the other reader, even inside the window.
            if (_pendingDuration is { } candidate &&
                (now - _pendingLastSeen > HandoverWindow || reading.UpdatedAt > candidate.UpdatedAt))
                _pendingDuration = null;
            if (reading.UpdatedAt > current.UpdatedAt && reading.Position != current.Position)
                RememberEarlyStart(current, reading, now);
            if (reading.UpdatedAt > current.UpdatedAt)
                _current = reading with { Duration = current.Duration };
            return _current;
        }

        // A lagging reader can still report the replaced track, including a newer
        // heartbeat. On another title change Select releases this duration again.
        if (_previous is { } old && SameDuration(old, reading) &&
            (reading.UpdatedAt <= current.UpdatedAt || ContinuesClock(old, reading)))
            return _current;

        // Two readers can return in reverse order. A different, older candidate
        // must neither replace the latest one nor extend its lifetime.
        if (reading.UpdatedAt <= current.UpdatedAt ||
            (_pendingDuration is { } newer && reading != newer && reading.UpdatedAt <= newer.UpdatedAt))
            return _current;
        if (_pendingDuration is not { } pending || !SameDuration(pending, reading))
        {
            _pendingDuration = reading;
            _pendingSince = now;
            // A reset at the projected end of the outgoing recording is
            // evidence of auto-advance, not a correction of its duration.
            var gap = (reading.UpdatedAt - current.UpdatedAt).TotalSeconds;
            _pendingAutoAdvance = reading.Position <= HandoverWindow.TotalSeconds &&
                Math.Abs(current.Position + gap - current.Duration) <= HandoverWindow.TotalSeconds * 2;
        }
        else
        {
            _pendingDuration = reading;
            if (!_pendingAutoAdvance && now - _pendingSince >= HandoverWindow)
            {
                _earlyStart = null;
                _replacedByCorrection = _previous = current;
                _current = reading;
                _pendingDuration = null;
            }
        }
        _pendingLastSeen = now;
        return _current;
    }

    private void RememberEarlyStart(Reading current, Reading reading, DateTimeOffset now)
    {
        bool jumped = !ContinuesClock(current, reading);
        if (jumped) _earlyStart = null;
        if ((now - reading.UpdatedAt).Duration() > HandoverWindow) return;

        double edge = HandoverWindow.TotalSeconds;
        if (jumped && current.Duration - current.Position <= edge && reading.Position <= edge)
        {
            _earlyStart = (current, now);
            return;
        }

        // Two starts can be only a few tenths apart. Anchor the outgoing song
        // to the actual skip, so the normal three-second wait still applies.
        if (_lastSkip is { } skip && skip.RecordingVersion == RecordingVersion &&
            reading.UpdatedAt > skip.At && now - skip.At <= HandoverWindow &&
            (jumped || (skip.Clock.Position <= edge && reading.Position <= edge)) &&
            reading.Position != skip.Clock.Position && SameDuration(skip.Clock, reading))
            _earlyStart = (skip.Clock, now);
    }

    private bool IsEarlierRecording(Reading reading, DateTimeOffset now)
    {
        // Even an unfamiliar duration cannot belong to a later recording if its
        // timestamp predates the last confirmed clock. Cold start has no such bound.
        var latest = _current ?? _previous;
        if (latest is { } known && reading.UpdatedAt < known.UpdatedAt)
            return true;

        var selected = Selected;
        var current = _current.GetValueOrDefault();
        bool sameLength = _current.HasValue && SameDuration(current, reading);
        bool switching = now - _trackChangedAt < HandoverWindow;
        foreach (var track in _recentTracks)
        {
            if (track.Owner == selected || !SameDuration(track.Clock, reading))
                continue;
            if (reading == track.Clock)
                return true;

            if (Math.Abs(reading.Position - track.Clock.Position) >= 1 ||
                (sameLength && ContinuesClock(current, reading)))
                continue;

            // A clock already seen re-stamped at a parked mid-song position
            // cannot become trustworthy by repeating it after the timeout.
            if (switching && track.Clock.Position > HandoverWindow.TotalSeconds &&
                reading.UpdatedAt > track.Clock.UpdatedAt)
                _parkedDuringHandover.Add(track.Clock);
            if (_parkedDuringHandover.Contains(track.Clock))
                return true;

            // In equal-length A -> B -> C only B has its own handover checks.
            // Also filter a parked A, while allowing a new start after the wait.
            if (track.Clock != _previous && (switching || (!sameLength && track.Clock.Position > 1)))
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
