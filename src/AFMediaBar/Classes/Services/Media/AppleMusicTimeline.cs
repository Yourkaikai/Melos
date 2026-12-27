using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>Reconstructs the display clock from the Windows Apple Music player's whole-second publications.</summary>
internal sealed class AppleMusicTimeline
{
    internal const string SourceId = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";
    // The native player publishes about once a second. A reader can receive a publication
    // one tick late. Beyond two ticks we have no evidence of continued playback.
    private const double ProjectionSeconds = 2;
    private (object? Session, string Title, string Artist, string Album, long TrackNumber, double Duration) _track;
    private DateTimeOffset _updatedAt;
    private double _raw;
    private AppleMusicDisplayClock _display;
    private bool _joinedMidTrack;
    private bool _repeated;

    internal void Reset() => _track = default;

    internal MediaSnapshot Apply(MediaSnapshot snapshot, object session, string album, long trackNumber, DateTimeOffset now)
    {
        var raw = snapshot.Position;
        var at = snapshot.TimelineUpdatedAt;
        if (!snapshot.IsPlaying || !NativeMediaTransport.IsAppleMusic(snapshot.SourceId) ||
            snapshot.PlaybackRate != 1 || snapshot.Duration <= 0 || string.IsNullOrWhiteSpace(snapshot.Title) ||
            raw != Math.Truncate(raw) || at == default)
        {
            Reset();
            return snapshot;
        }

        var track = (session, snapshot.Title, snapshot.Artist, album, trackNumber, snapshot.Duration);
        // A wall-clock correction makes the previous tick a future publication.
        // A genuinely late packet still follows the ordinary old-event guard.
        var sameTrack = _track == track && _updatedAt <= now;
        // A metadata or artwork refresh can repeat the exact same publication, even during a stall.
        if (sameTrack && at == _updatedAt && raw == _raw)
            return snapshot with { AppleMusicClock = _display };

        // A delayed older event cannot rewind the selected recording or confirm a new seek.
        if (sameTrack && at < _updatedAt)
            return snapshot with { Position = _raw, TimelineUpdatedAt = _updatedAt, AppleMusicClock = _display };

        var age = (now - at).TotalSeconds;
        if (age < 0 || age > ProjectionSeconds)
        {
            Reset();
            return snapshot with { AppleMusicClock = new(raw, raw) };
        }

        var elapsed = (at - _updatedAt).TotalSeconds;
        var step = raw - _raw;
        var position = raw;
        var holding = false;
        if (!sameTrack)
        {
            _joinedMidTrack = raw > 0;
            _repeated = false;
        }
        else if (elapsed > ProjectionSeconds && step == 0)
        {
            // The app can keep reporting Playing throughout a pause. A fresh publication
            // at the same second after silence resumes from the last observation.
            position = _display.Position;
            _repeated = false;
        }
        else if (elapsed <= 0 || step < 0 || step > elapsed + 1.05 ||
            (elapsed > ProjectionSeconds && Math.Abs(step - elapsed) > 1.05))
        {
            // A seek/replay starts a new phase. A whole-second landing hides its fraction.
            // If observations were missed, wait for progress to distinguish a mid-track join.
            _joinedMidTrack = elapsed > ProjectionSeconds && step > 0;
            if (!_joinedMidTrack && raw > 0) position += 0.5;
            _repeated = false;
        }
        else
        {
            // On ordinary playback the integer comes from the preceding one-second tick.
            // Allow its whole quantization interval and keep elapsed time within it, instead
            // of introducing a new phase error at each publication. Zero at startup and a
            // seek landing belong to the current tick; repeated values can be legitimate.
            holding = step == 0 && _repeated;
            position = _display.Position + elapsed;
            if (step > 0)
            {
                if (_joinedMidTrack) position = raw + 1.5;
                position = Math.Clamp(position, raw + 1, raw + 2);
                _joinedMidTrack = false;
            }
            else
            {
                position = Math.Min(position, holding ? _display.Limit : raw + ProjectionSeconds);
            }
            _repeated = step == 0;
        }

        position = Math.Min(position, snapshot.Duration);
        var limit = position + (holding ? 0 : ProjectionSeconds);
        if (_repeated && !holding) limit = Math.Min(limit, position + 1);
        _display = new(position, Math.Min(snapshot.Duration, limit));
        _raw = raw;
        _updatedAt = at;
        _track = track;
        return snapshot with { AppleMusicClock = _display };
    }
}
