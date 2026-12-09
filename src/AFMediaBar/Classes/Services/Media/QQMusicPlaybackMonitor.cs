using System.Runtime.InteropServices;
using AFMediaBar.Classes.Models;
using Windows.Media.Control;

namespace AFMediaBar.Classes.Services;

/// <summary>QQ's long-lived SMTC session can lag by ten seconds, even when a newly requested
/// Windows session already reports the native player's current transport state.</summary>
internal sealed class QQMusicPlaybackMonitor : IDisposable
{
    internal const string SourceId = "Tencent.QQMusic";
    internal readonly record struct Sample(bool Playing, double Position, double Duration, DateTimeOffset UpdatedAt,
        string Title, string Artist)
    {
        public GlobalSystemMediaTransportControlsSession? ControlSession { get; init; }
        public GlobalSystemMediaTransportControlsSessionMediaProperties? MediaProperties { get; init; }
    }

    private static readonly TimeSpan MetadataRefreshInterval = TimeSpan.FromSeconds(5);
    private readonly Func<Task<Sample?>> _readAsync;
    private readonly TimeProvider _clock;
    private readonly QQMusicTrackTimeline _trackTimeline;
    private readonly object _nativeGate = new();
    private readonly SemaphoreSlim _managerInitGate = new(1, 1);
    private GlobalSystemMediaTransportControlsSessionManager? _cachedManager;
    private GlobalSystemMediaTransportControlsSession? _attachedSession;
    private volatile bool _sessionsDirty = true;
    private readonly MetadataChangeStamp _metadataChange = new();
    private volatile bool _disposed;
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

    internal event Action? NativeStateChanged;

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
        {
            _fresh = null;
            if (session is null)
            {
                DetachActiveSession();
            }
            else
            {
                _sessionsDirty = true;
                _metadataChange.Invalidate();
            }
        }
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
        _metadataChange.Invalidate();
        _sessionsDirty = true;
        WaitingForCommandSample = true;
    }

    internal void ResetNativeConnection()
    {
        ResetNativeManager();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _session = null;
        _fresh = null;
        _sample = null;
        _lastTimeline = null;
        ResetNativeManager();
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
            accepted.UpdatedAt != reading.UpdatedAt || Math.Abs(accepted.Position - reading.Position) > 0.01) return false;

        // Share the clock read at the seek destination with the panel and later QQ polls.
        WaitingForCommandSample = false;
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

    private async Task<GlobalSystemMediaTransportControlsSessionManager?> GetOrCreateManagerAsync()
    {
        if (_disposed)
            return null;

        lock (_nativeGate)
        {
            if (_cachedManager is not null)
                return _cachedManager;
        }

        await _managerInitGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
                return null;

            lock (_nativeGate)
            {
                if (_cachedManager is not null)
                    return _cachedManager;
            }

            var created = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
            if (created is null)
                return null;

            if (_disposed)
                return null;

            lock (_nativeGate)
            {
                if (_cachedManager is null)
                {
                    try
                    {
                        created.SessionsChanged += OnManagerSessionsChanged;
                    }
                    catch (Exception ex) when (ex is COMException or InvalidOperationException)
                    {
                        return null;
                    }

                    _cachedManager = created;
                    _sessionsDirty = true;
                    _metadataChange.Invalidate();
                }

                return _cachedManager;
            }
        }
        finally
        {
            _managerInitGate.Release();
        }
    }

    private void AttachActiveSession(GlobalSystemMediaTransportControlsSession? next)
    {
        GlobalSystemMediaTransportControlsSession? previous;
        lock (_nativeGate)
        {
            if (ReferenceEquals(_attachedSession, next))
                return;

            previous = _attachedSession;
            _attachedSession = _disposed ? null : next;
            _metadataChange.Invalidate();
            if (_attachedSession is not null)
            {
                try
                {
                    _attachedSession.PlaybackInfoChanged += OnSessionPlaybackInfoChanged;
                    _attachedSession.TimelinePropertiesChanged += OnSessionTimelinePropertiesChanged;
                    _attachedSession.MediaPropertiesChanged += OnSessionMediaPropertiesChanged;
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException)
                {
                    _attachedSession = null;
                    _sessionsDirty = true;
                }
            }
        }

        UnsubscribeSessionEvents(previous);
    }

    private void DetachActiveSession() => AttachActiveSession(null);

    private void ResetNativeManager()
    {
        GlobalSystemMediaTransportControlsSessionManager? manager;
        GlobalSystemMediaTransportControlsSession? session;
        lock (_nativeGate)
        {
            manager = _cachedManager;
            _cachedManager = null;
            session = _attachedSession;
            _attachedSession = null;
            _sessionsDirty = true;
            _metadataChange.Invalidate();
        }

        UnsubscribeSessionEvents(session);
        if (manager is not null)
        {
            try
            {
                manager.SessionsChanged -= OnManagerSessionsChanged;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
            }
        }
    }

    private void UnsubscribeSessionEvents(GlobalSystemMediaTransportControlsSession? session)
    {
        if (session is null)
            return;

        try { session.PlaybackInfoChanged -= OnSessionPlaybackInfoChanged; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }

        try { session.TimelinePropertiesChanged -= OnSessionTimelinePropertiesChanged; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }

        try { session.MediaPropertiesChanged -= OnSessionMediaPropertiesChanged; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    private void OnManagerSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        if (_disposed)
            return;

        _sessionsDirty = true;
        _metadataChange.Invalidate();
        NativeStateChanged?.Invoke();
    }

    private void OnSessionPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        if (_disposed)
            return;

        NativeStateChanged?.Invoke();
    }

    private void OnSessionTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        if (_disposed)
            return;

        NativeStateChanged?.Invoke();
    }

    private void OnSessionMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        if (_disposed)
            return;

        _metadataChange.Invalidate();
        NativeStateChanged?.Invoke();
    }

    private async Task<Sample?> ReadCurrentSessionAsync(Func<QQMusicTrackPreview.Track?>? recoveryCaption)
    {
        if (_disposed)
            return null;

        try
        {
            var manager = await GetOrCreateManagerAsync().ConfigureAwait(false);
            if (manager is null)
                return null;

            GlobalSystemMediaTransportControlsSession? selected = null;
            GlobalSystemMediaTransportControlsSessionMediaProperties? matchedProps = null;
            var scanStamp = _metadataChange.Capture();
            var recoveryTarget = recoveryCaption?.Invoke();

            GlobalSystemMediaTransportControlsSession? cachedSession;
            lock (_nativeGate)
            {
                cachedSession = _attachedSession;
            }

            if (cachedSession is not null && !_sessionsDirty && recoveryTarget is null)
            {
                selected = cachedSession;
            }
            else
            {
                IReadOnlyList<GlobalSystemMediaTransportControlsSession>? sessions;
                try
                {
                    sessions = manager.GetSessions();
                    _sessionsDirty = false;
                }
                catch (COMException)
                {
                    ResetNativeManager();
                    return null;
                }

                if (sessions is null)
                {
                    DetachActiveSession();
                    return null;
                }

                var matches = sessions.Where(s => string.Equals(s?.SourceAppUserModelId, SourceId,
                    StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length == 1)
                {
                    selected = matches[0];
                }
                else if (matches.Length > 1 && recoveryTarget is { } caption)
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
            }

            if (selected is null)
            {
                DetachActiveSession();
                return null;
            }

            AttachActiveSession(selected);

            GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback;
            try
            {
                playback = selected.GetPlaybackInfo();
            }
            catch (COMException)
            {
                _sessionsDirty = true;
                DetachActiveSession();
                return null;
            }

            if (playback is null)
            {
                _sessionsDirty = true;
                return null;
            }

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
            var readStamp = _metadataChange.Capture();
            var canReuseMetadata = matchedProps is null &&
                                   _metadataChange.IsFresh(readStamp) &&
                                   !WaitingForCommandSample &&
                                   previous is { Title.Length: > 0, MediaProperties: not null } prev &&
                                   ReferenceEquals(prev.ControlSession, selected) &&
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
                _metadataChange.MarkRead(readStamp);
                _lastMetadataReadAt = now;
            }
            else if (matchedProps is not null)
            {
                _metadataChange.MarkRead(scanStamp);
                _lastMetadataReadAt = now;
            }

            return new Sample(playing, position, duration, timeline?.LastUpdatedTime ?? default,
                metadata.Title ?? "", metadata.Artist ?? "")
            {
                ControlSession = selected,
                MediaProperties = metadata
            };
        }
        catch (COMException)
        {
            ResetNativeManager();
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or System.IO.IOException)
        {
            return null;
        }
    }

    // MediaPropertiesChanged can arrive during the async metadata read. Only acknowledge
    // events seen before that read, not a newer event for the next song.
    internal sealed class MetadataChangeStamp
    {
        private int _eventStamp = 1;
        private int _readStamp;

        public int Capture() => Volatile.Read(ref _eventStamp);

        public bool IsFresh(int captured) =>
            captured == Volatile.Read(ref _readStamp) && captured == Capture();

        public void Invalidate() => Interlocked.Increment(ref _eventStamp);

        public void MarkRead(int captured) => Volatile.Write(ref _readStamp, captured);
    }

}
