using System.Runtime.InteropServices;
using AFMediaBar.Classes.Models;
using Windows.Media.Control;

namespace AFMediaBar.Classes.Services;

/// <summary>QQ's long-lived SMTC session can lag by ten seconds, even when a newly requested
/// Windows session already reports the native player's current transport state.</summary>
internal sealed class QQMusicPlaybackMonitor
{
    internal const string SourceId = "Tencent.QQMusic";
    internal readonly record struct Sample(bool Playing, double Position, double Duration, DateTimeOffset UpdatedAt,
        string Title, string Artist)
    {
        public GlobalSystemMediaTransportControlsSession? ControlSession { get; init; }
        public GlobalSystemMediaTransportControlsSessionMediaProperties? MediaProperties { get; init; }
    }

    private static readonly TimeSpan MetadataRefreshInterval = TimeSpan.FromMilliseconds(1750);
    private readonly Func<Task<Sample?>> _readAsync;
    private readonly TimeProvider _clock;
    private readonly QQMusicTrackTimeline _trackTimeline;
    private object? _session;
    private MediaSnapshot _baseline = MediaSnapshot.Disconnected;
    private string _title = "";
    private string _artist = "";
    private Sample? _fresh;
    public bool NeedsTrackRefresh => _fresh is { } fresh && (fresh.Title != _title || fresh.Artist != _artist);
    public object? StaleSession => NeedsTrackRefresh ? _session : null;
    private int _generation;
    private int? _readingGeneration;
    private Sample? _sample;
    private Sample? _lastTimeline;
    private DateTimeOffset _lastObservedPause;
    private DateTimeOffset _lastMetadataReadAt;
    private bool _waitingForResumeTimeline;

    public QQMusicPlaybackMonitor(Func<Task<Sample?>>? readAsync = null, TimeProvider? clock = null,
        QQMusicTrackTimeline? trackTimeline = null, Func<QQMusicTrackPreview.Track?>? recoveryCaption = null)
    {
        _clock = clock ?? TimeProvider.System;
        _readAsync = readAsync ?? (() => ReadCurrentSessionAsync(recoveryCaption));
        _trackTimeline = trackTimeline ?? new QQMusicTrackTimeline(_clock);
    }

    public bool IsSelected => _session is not null;
    public bool HasUniqueControlSession => _fresh?.ControlSession is not null;
    internal Sample? Latest => _fresh;
    internal void AdoptRecovered(object selected, MediaSnapshot snapshot, Sample sample)
    {
        Select(null, MediaSnapshot.Disconnected);
        Select(selected, snapshot);
        _fresh = sample;
        Accept(sample, snapshot);
    }
    public bool WaitingForCommandSample { get; private set; }
    public bool HasSample => !WaitingForCommandSample && _sample.HasValue;
    public bool? GetPlaying(object? session) =>
        !WaitingForCommandSample && ReferenceEquals(session, _session) ? _fresh?.Playing : null;
    public GlobalSystemMediaTransportControlsSession? GetFreshControlSession(object? selected) =>
        selected is not null && ReferenceEquals(selected, _session) ? _fresh?.ControlSession : null;

    public void Select(object? session, MediaSnapshot snapshot)
    {
        _baseline = snapshot;
        if (!snapshot.IsConnected || !string.Equals(snapshot.SourceId, SourceId, StringComparison.OrdinalIgnoreCase))
            session = null;
        if (ReferenceEquals(_session, session) &&
            (session is null || (_title == snapshot.Title && _artist == snapshot.Artist)))
            return;

        if (!ReferenceEquals(_session, session))
            _fresh = null;
        _session = session;
        _title = snapshot.Title;
        _artist = snapshot.Artist;
        _trackTimeline.Select(session, _title, _artist);
        _generation++;
        _sample = _lastTimeline = null;
        _lastObservedPause = default;
        _lastMetadataReadAt = default;
        _waitingForResumeTimeline = false;
        WaitingForCommandSample = false;
        // The same poll that discovered a new title also read its transport and clock.
        // Publish those with the rebuilt snapshot, including when QQ is already paused.
        if (_fresh is { } fresh && fresh.Title == _title && fresh.Artist == _artist)
            Accept(fresh, snapshot);
        else
            _fresh = null;
    }

    public void Invalidate()
    {
        _generation++;
        _lastMetadataReadAt = default;
        WaitingForCommandSample = true;
    }

    public async Task<bool> RefreshAsync()
    {
        if (!IsSelected || _readingGeneration == _generation)
            return false;

        var generation = _generation;
        _readingGeneration = generation;
        try
        {
            var sample = await _readAsync();
            if (generation != _generation)
                return false;

            // Catalog events can publish a newer position for this same selection during the read.
            var snapshot = _baseline;
            var before = Apply(snapshot);
            // Only one QQ session with this AUMID was present. Its first identified
            // sample is enough to read the full new recording through that session.
            _fresh = sample is { } report && !string.IsNullOrWhiteSpace(report.Title) ? report : null;
            var wasAvailable = HasSample;
            if (_fresh is { } identified && !NeedsTrackRefresh)
                Accept(identified, before);
            else
                _sample = _lastTimeline = null;
            if (_fresh.HasValue)
                WaitingForCommandSample = false;
            return NeedsTrackRefresh || wasAvailable != HasSample || before != Apply(snapshot);
        }
        finally
        {
            if (_readingGeneration == generation)
                _readingGeneration = null;
        }
    }

    private void Accept(Sample report, MediaSnapshot before)
    {
        var timeline = _trackTimeline.Observe(new(report.Position, report.Duration, report.UpdatedAt));
        var filtered = report with { Position = timeline?.Position ?? 0,
            Duration = timeline?.Duration ?? 0, UpdatedAt = timeline?.UpdatedAt ?? default };
        _sample = _trackTimeline.WaitingForTrack ? filtered : ResolveTimeline(filtered, before);
    }

    internal bool ApplyConfirmedSeek(MediaSnapshot displayed, QQMusicTrackTimeline.Reading reading)
    {
        if (_fresh is not { } sample || displayed.SourceId != SourceId || _title != displayed.Title ||
            _artist != displayed.Artist || sample.Title != _title || sample.Artist != _artist ||
            !_trackTimeline.CanSeek(reading.Duration) || _trackTimeline.Observe(reading) is not { } accepted ||
            accepted.UpdatedAt < reading.UpdatedAt) return false;

        // Share the clock read at the seek destination with the panel and later QQ polls.
        _sample = _lastTimeline = sample with
        {
            Position = accepted.Position, Duration = accepted.Duration, UpdatedAt = accepted.UpdatedAt
        };
        return true;
    }

    private Sample ResolveTimeline(Sample report, MediaSnapshot before)
    {
        // A fresh manager sees play/pause immediately. Its position can still be the
        // previous pause's timestamp and position, even three seconds into the next play.
        var now = _clock.GetUtcNow();
        var stateChanged = report.Playing != before.IsPlaying;
        if (!report.Playing)
        {
            _lastObservedPause = now;
            _waitingForResumeTimeline = false;
        }
        else if (stateChanged && _lastObservedPause == default)
            _lastObservedPause = before.TimelineUpdatedAt;
        var moved = false;
        if (report.Duration > 0 && (_lastTimeline is not { } last || report.UpdatedAt >= last.UpdatedAt))
        {
            moved = _lastTimeline is not { } previous ||
                    previous.Position != report.Position || previous.Duration != report.Duration;
            _lastTimeline = report;
        }

        // A confirmed resume can arrive one poll after the transport flips, with a
        // new source timestamp but the exact position where the player was paused.
        if (report.Playing && report.Duration > 0 && report.UpdatedAt > _lastObservedPause &&
            (stateChanged || _waitingForResumeTimeline))
        {
            _waitingForResumeTimeline = false;
            return report;
        }
        if (moved)
        {
            // A position stamped after the last observed pause already includes the
            // transport change. Keep that stamp, including the fraction of a poll
            // which elapsed before we read it.
            if (report.Playing && report.UpdatedAt <= _lastObservedPause)
            {
                if (stateChanged || before.Duration <= 0 || before.TimelineUpdatedAt == default)
                {
                    _waitingForResumeTimeline = true;
                    return report with { UpdatedAt = now };
                }
                return report with { Position = before.Position, UpdatedAt = before.TimelineUpdatedAt };
            }
            return report;
        }

        if (stateChanged)
        {
            _waitingForResumeTimeline = report.Playing;
            return report with { Position = TaskbarExperiencePolicy.GetPosition(before, now),
                Duration = before.Duration, UpdatedAt = now };
        }
        return report with { Position = before.Position, Duration = before.Duration, UpdatedAt = before.TimelineUpdatedAt };
    }

    public MediaSnapshot Apply(MediaSnapshot snapshot)
    {
        if (_sample is not { } sample || !snapshot.IsConnected ||
            !string.Equals(snapshot.SourceId, SourceId, StringComparison.OrdinalIgnoreCase) ||
            _title != snapshot.Title || _artist != snapshot.Artist)
            return snapshot;

        // A delayed catalog event can agree on Playing yet still refer to the old position.
        // Keep the accepted clock until a later position from the fresh session corrects it.
        if (!_trackTimeline.WaitingForTrack && _lastTimeline is null && snapshot.Duration > 0 && snapshot.TimelineUpdatedAt > sample.UpdatedAt)
            return snapshot with { IsPlaying = sample.Playing };
        return snapshot with
        {
            IsPlaying = sample.Playing,
            Position = sample.Position,
            Duration = sample.Duration,
            TimelineUpdatedAt = sample.UpdatedAt
        };
    }

    private async Task<Sample?> ReadCurrentSessionAsync(Func<QQMusicTrackPreview.Track?>? recoveryCaption)
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
            GlobalSystemMediaTransportControlsSession? selected = null;
            if (manager?.GetSessions() is not { } sessions) return null;
            var matches = sessions.Where(s => string.Equals(s?.SourceAppUserModelId, SourceId,
                StringComparison.OrdinalIgnoreCase)).ToArray();
            GlobalSystemMediaTransportControlsSessionMediaProperties? matchedProps = null;
            if (matches.Length == 1) selected = matches[0];
            else if (matches.Length > 1 && recoveryCaption?.Invoke() is { } caption)
            {
                // A crashed client can remain on the Windows list alongside its replacement.
                // Use only an unambiguous match with the surviving desktop client's caption.
                foreach (var candidate in matches)
                {
                    GlobalSystemMediaTransportControlsSessionMediaProperties? props;
                    try { props = await candidate.TryGetMediaPropertiesAsync().AsTask().ConfigureAwait(false); }
                    catch (Exception ex) when (ex is COMException or InvalidOperationException or System.IO.IOException)
                    { continue; }
                    if (props is null || QQMusicTrackPreview.Track.From(props.Title ?? "", props.Artist ?? "") != caption) continue;
                    if (selected is not null) return null;
                    selected = candidate;
                    matchedProps = props;
                }
            }
            if (selected is null)
                return null;

            if (selected.GetPlaybackInfo() is not { } playback)
                return null;
            var playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline;
            try
            {
                timeline = selected.GetTimelineProperties();
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                timeline = null;
            }
            var duration = timeline is null ? 0 : Math.Max(0, (timeline.EndTime - timeline.StartTime).TotalSeconds);
            var position = timeline is null ? 0 : Math.Clamp((timeline.Position - timeline.StartTime).TotalSeconds, 0, duration);

            var now = _clock.GetUtcNow();
            var previous = _fresh;
            var canReuseMetadata = matchedProps is null &&
                                   !WaitingForCommandSample &&
                                   previous is { Title.Length: > 0 } prev &&
                                   prev.Playing == playing &&
                                   Math.Abs(duration - prev.Duration) < 0.1 &&
                                   position >= prev.Position - 1.5 &&
                                   now - _lastMetadataReadAt < MetadataRefreshInterval;

            var metadata = canReuseMetadata ? previous?.MediaProperties : matchedProps;
            if (metadata is null)
            {
                metadata = await selected.TryGetMediaPropertiesAsync().AsTask().ConfigureAwait(false);
                if (metadata is null)
                    return null;
                _lastMetadataReadAt = now;
            }
            else if (matchedProps is not null)
                _lastMetadataReadAt = now;

            return new Sample(playing, position, duration, timeline?.LastUpdatedTime ?? default,
                metadata.Title ?? "", metadata.Artist ?? "")
            {
                ControlSession = selected,
                MediaProperties = metadata
            };
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or System.IO.IOException)
        {
            return null;
        }
    }
}
