using System.Runtime.InteropServices;
using AFMediaBar.Classes.Models;
using Windows.Media.Control;

namespace AFMediaBar.Classes.Services;

/// <summary>One subscribed QQ session for passive monitoring. Keep transport transitions anchored to the
/// last trusted clock while the session replays pre-pause positions. Active seeks use QQMusicProgress.</summary>
internal sealed class QQMusicPlaybackMonitor : IDisposable
{
    internal const string SourceId = "Tencent.QQMusic";
    internal readonly record struct Sample(bool Playing, double Position, double Duration, DateTimeOffset UpdatedAt,
        string Title, string Artist)
    {
        internal string? Album { get; init; }
        internal long TrackNumber { get; init; }
        internal int? MetadataReadStamp { get; init; }
        public GlobalSystemMediaTransportControlsSession? ControlSession { get; init; }
        public GlobalSystemMediaTransportControlsSessionMediaProperties? MediaProperties { get; init; }
    }

    // MediaPropertiesChanged 事件已在切歌时即时使元数据失效，稳态保底重读拉长至 15 秒以减少跨进程 WinRT 属性封送。
    // MediaPropertiesChanged already invalidates metadata immediately on track changes; extend the steady-state fallback refresh to 15 s.
    private static readonly TimeSpan MetadataRefreshInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StalePrePauseReadingAge = TimeSpan.FromMilliseconds(750);
    private readonly Func<Task<Sample?>> _readAsync;
    private readonly TimeProvider _clock;
    private readonly QQMusicTrackTimeline _trackTimeline;
    private readonly object _nativeGate = new();
    private readonly SemaphoreSlim _managerInitGate = new(1, 1);
    private GlobalSystemMediaTransportControlsSessionManager? _cachedManager;
    private GlobalSystemMediaTransportControlsSession? _attachedSession;
    private readonly MetadataChangeStamp _sessionChange = new();
    private readonly MetadataChangeStamp _metadataChange = new();
    private volatile bool _disposed;
    private object? _session;
    private MediaSnapshot _baseline = MediaSnapshot.Disconnected;
    private string _title = "";
    private string _artist = "";
    private Sample? _fresh;
    private DateTimeOffset _stateObservedAt;
    private int _recordingVersion;
    internal bool HasFreshArtwork => _fresh is { MetadataReadStamp: not null, MediaProperties.Thumbnail: not null };
    internal void InvalidateMetadata() => _metadataChange.Invalidate();
    public bool NeedsTrackRefresh => _fresh is { } fresh && (fresh.Title != _title || fresh.Artist != _artist ||
        _trackTimeline.IsDifferentEdition(fresh.Album, fresh.TrackNumber));
    public object? StaleSession => NeedsTrackRefresh ? _session : null;
    private volatile int _generation;
    private int _managerGeneration;
    private Task<GlobalSystemMediaTransportControlsSessionManager>? _unresponsiveRequest;
    private int _readFailures;
    private long? _failedAt;

    private volatile int _activityVersion;

    // Real playback activity invalidates the cooldown, including a failure
    // reported late by a read that began before the playback event.
    internal void ResumeAfterActivity()
    {
        lock (_nativeGate)
        {
            _activityVersion++;
            _failedAt = null;
            _readFailures = 0;
        }
    }

    private void DelayRetry(int generation, int activity, string reason)
    {
        lock (_nativeGate)
        {
            if (_disposed || generation != _generation || activity != _activityVersion) return;
            _failedAt = _clock.GetTimestamp();
            _readFailures = Math.Min(6, _readFailures + 1);
            if (_readFailures is 1 or 5)
                AppLogService.Current?.Warn("QQMusic", $"Media session unavailable ({reason}), slowing retries.");
        }
    }

    private bool InRetryDelay()
    {
        lock (_nativeGate)
            return _failedAt is long at && _clock.GetElapsedTime(at) <
                TimeSpan.FromSeconds(Math.Min(30, 1 << (_readFailures - 1)));
    }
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
    internal Func<CancellationToken, Task<GlobalSystemMediaTransportControlsSessionManager>>? RequestManagerAsync { get; init; }

    public bool IsSelected => _session is not null;
    public bool HasUniqueControlSession => _fresh?.ControlSession is not null;
    internal Sample? Latest => _fresh;
    internal void AdoptRecovered(object selected, MediaSnapshot snapshot, Sample sample)
    {
        Select(null, MediaSnapshot.Disconnected);
        Select(selected, snapshot);
        _fresh = sample;
        _stateObservedAt = _clock.GetUtcNow();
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
        var sameName = _title == snapshot.Title && _artist == snapshot.Artist;
        if (ReferenceEquals(_session, session) &&
            (session is null || (sameName && _recordingVersion == _trackTimeline.RecordingVersion)))
            return;

        _generation++;
        ResumeAfterActivity();
        if (!ReferenceEquals(_session, session))
        {
            _fresh = null;
            if (session is null)
            {
                DetachActiveSession();
            }
            else
            {
                _sessionChange.Invalidate();
                _metadataChange.Invalidate();
            }
        }
        else if (sameName && _sample.HasValue)
        {
            // The catalog discovered another edition before this reader.
            // Do not replay the preceding edition's pause or cached timeline.
            _fresh = null;
        }
        _session = session;
        _title = snapshot.Title;
        _artist = snapshot.Artist;
        _trackTimeline.Select(session, _title, _artist);
        _recordingVersion = _trackTimeline.RecordingVersion;
        _sample = _lastTimeline = null;
        _lastObservedPause = default;
        _lastMetadataReadAt = default;
        _waitingForResumeTimeline = false;
        WaitingForCommandSample = false;
        // The same poll that discovered a new title also read its transport and clock.
        // Publish those with the rebuilt snapshot, including when QQ is already paused.
        if (_fresh is { } fresh && !NeedsTrackRefresh)
            Accept(fresh, snapshot);
        else
            _fresh = null;
    }

    public void Invalidate()
    {
        _generation++;
        ResumeAfterActivity();
        _lastMetadataReadAt = default;
        _metadataChange.Invalidate();
        _sessionChange.Invalidate();
        WaitingForCommandSample = true;
        // Keep the existing subscriptions. A command may invalidate a pending read, never the manager.
    }

    internal void ResetNativeConnection()
    {
        // The directory reconnects asynchronously. Retire old samples immediately,
        // even when the replacement will have the same AUMId and song title.
        _generation++;
        _fresh = _sample = _lastTimeline = null;
        _lastMetadataReadAt = default;
        WaitingForCommandSample = false;
        ResumeAfterActivity();
        ResetNativeManager();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _generation++;
        _session = null;
        _fresh = null;
        _sample = null;
        _lastTimeline = null;
        ResetNativeManager();
    }

    public async Task<bool> RefreshAsync()
    {
        if (!IsSelected || _readingGeneration == _generation || InRetryDelay())
            return false;

        var generation = _generation;
        var sessionStamp = _sessionChange.Capture();
        _readingGeneration = generation;
        var observedAt = _clock.GetUtcNow();
        try
        {
            var sample = await _readAsync();
            // A scan that started before a replacement must neither publish the previous
            // song nor consume the new session's request to enumerate the manager.
            if (generation != _generation || sample.HasValue && sessionStamp != _sessionChange.Capture())
                return false;

            if (sample.HasValue)
            {
                ResumeAfterActivity();
                _sessionChange.MarkRead(sessionStamp);
            }
            if (sample is { MetadataReadStamp: { } stamp })
            {
                _metadataChange.MarkRead(stamp);
                _lastMetadataReadAt = observedAt;
            }

            // Catalog events can publish a newer position for this same selection during the read.
            var snapshot = _baseline;
            var before = Apply(snapshot);
            // Only one QQ session with this AUMID was present. Its first identified
            // sample is enough to read the full new recording through that session.
            _fresh = sample is { } report && !string.IsNullOrWhiteSpace(report.Title) ? report : null;
            _stateObservedAt = observedAt;
            var wasAvailable = HasSample;
            if (_fresh is { } identified && !NeedsTrackRefresh)
                Accept(identified, before);
            else
                _sample = _lastTimeline = null;
            if (_fresh.HasValue)
                WaitingForCommandSample = false;
            return NeedsTrackRefresh || HasFreshArtwork || wasAvailable != HasSample || before != Apply(snapshot);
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
        // The status may change without advancing the clock. A newer Play/Pause
        // request or observation must win even if its timeline stamp is identical.
        var playback = reading.VerifiedPlayback;
        if (playback is { } state && (WaitingForCommandSample ||
            (_stateObservedAt > state.ObservedAt && _fresh?.Playing != state.Playing)))
            return false;
        reading = reading with { VerifiedPlayback = null };
        if (_fresh is not { } sample || displayed.SourceId != SourceId || _title != displayed.Title ||
            _artist != displayed.Artist || NeedsTrackRefresh ||
            (displayed.QQRecordingVersion is { } version && version != _trackTimeline.RecordingVersion) ||
            !_trackTimeline.CanSeek(displayed.Duration) ||
            _trackTimeline.AcceptConfirmedSeek(_session, _title, _artist, reading) is not { } accepted ||
            accepted.UpdatedAt != reading.UpdatedAt || Math.Abs(accepted.Position - reading.Position) > 0.01) return false;

        // A heartbeat already reading the previous position cannot publish its
        // transport or metadata after a verified jump.
        _generation++;
        ResumeAfterActivity();
        WaitingForCommandSample = false;
        if (playback is { } confirmed && confirmed.ObservedAt >= _stateObservedAt)
        {
            _stateObservedAt = confirmed.ObservedAt;
            sample = sample with { Playing = confirmed.Playing };
            _waitingForResumeTimeline = false;
            if (!confirmed.Playing) _lastObservedPause = confirmed.ObservedAt;
        }
        _fresh = _sample = _lastTimeline = sample with
        {
            Position = accepted.Position, Duration = accepted.Duration, UpdatedAt = accepted.UpdatedAt
        };
        return true;
    }

    private Sample ResolveTimeline(Sample report, MediaSnapshot before)
    {
        // A transport change can arrive before its timeline. The reported position can still be the
        // previous pause's timestamp and position, even three seconds into the next play.
        var now = _clock.GetUtcNow();
        bool wasObservingPlaying = _sample is { Playing: true };
        var stateChanged = report.Playing != before.IsPlaying;
        if (!report.Playing)
        {
            _lastObservedPause = now;
            _waitingForResumeTimeline = false;
        }
        else if (stateChanged && _lastObservedPause == default)
            _lastObservedPause = before.TimelineUpdatedAt;
        // More than one old heartbeat may arrive after a pause. A second stale sample must not
        // replace the projected pause anchor, including on the first poll reporting a resume.
        if (_sample is { Playing: false } && !before.IsPlaying && before.Duration > 0 &&
            before.TimelineUpdatedAt - report.UpdatedAt > StalePrePauseReadingAge)
        {
            _waitingForResumeTimeline = report.Playing;
            return report with { Position = before.Position, Duration = before.Duration,
                UpdatedAt = report.Playing ? now : before.TimelineUpdatedAt };
        }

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
            // BUG-101: When transitioning Playing -> Paused, a stale SMTC reading stamped seconds before the
            // pause was captured while playing; never freeze the paused clock backwards at that stale position.
            if (!report.Playing && wasObservingPlaying && stateChanged &&
                report.Duration > 0 && report.UpdatedAt != default && now - report.UpdatedAt > StalePrePauseReadingAge)
            {
                double frozenPosition = report.UpdatedAt > before.TimelineUpdatedAt
                    ? TaskbarExperiencePolicy.GetPosition(before with { Position = report.Position,
                        Duration = report.Duration, TimelineUpdatedAt = report.UpdatedAt }, now)
                    : TaskbarExperiencePolicy.GetPosition(before, now);
                return report with { Position = frozenPosition, UpdatedAt = now };
            }
            // BUG-649. QQ restamps positions at centisecond precision. A small correction
            // can cross a lyric boundary in reverse. Keep the raw reading in _lastTimeline
            // for subsequent comparisons and stabilize only the continuous display clock.
            if (wasObservingPlaying && report.Playing && before.IsPlaying && !WaitingForCommandSample &&
                before.TimelineUpdatedAt != default && report.UpdatedAt > before.TimelineUpdatedAt &&
                report.UpdatedAt <= now && before.Duration == report.Duration)
            {
                double projected = TaskbarExperiencePolicy.GetPosition(before, report.UpdatedAt);
                double lag = projected - report.Position;
                // A near-duplicate sent with a new stamp should behave like an exact duplicate.
                if (lag > 0.2 && Math.Abs(report.Position - before.Position) <= 0.04)
                    return report with { Position = before.Position, UpdatedAt = before.TimelineUpdatedAt };
                if (lag is > 0 and <= 0.06)
                    return report with { Position = projected };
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

        int managerGeneration;
        lock (_nativeGate)
        {
            if (_cachedManager is not null)
                return _cachedManager;
            managerGeneration = _managerGeneration;
        }

        // A stalled Windows request must not keep the gate through a reconnect.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await _managerInitGate.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            lock (_nativeGate)
            {
                if (_disposed || managerGeneration != _managerGeneration || _unresponsiveRequest is { IsCompleted: false }) return null;
                _unresponsiveRequest = null;
                if (_cachedManager is not null)
                    return _cachedManager;
            }

            var request = RequestManagerAsync?.Invoke(timeout.Token)
                ?? GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(timeout.Token);
            GlobalSystemMediaTransportControlsSessionManager created;
            try { created = await MediaSessionGuard.ObserveUntilAsync(request, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                lock (_nativeGate)
                    if (managerGeneration == _managerGeneration && !request.IsCompleted)
                        _unresponsiveRequest = request;
                throw;
            }
            if (created is null)
                return null;

            // Registration is an RPC. Publish the subscribed manager only if no reset raced it.
            try { created.SessionsChanged += OnManagerSessionsChanged; }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                return null;
            }
            lock (_nativeGate)
            {
                if (!_disposed && managerGeneration == _managerGeneration)
                {
                    _cachedManager = created;
                    _metadataChange.Invalidate();
                    return created;
                }
            }
            try { created.SessionsChanged -= OnManagerSessionsChanged; }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException) { }
            return null;
        }
        finally
        {
            _managerInitGate.Release();
        }
    }

    private void AttachActiveSession(GlobalSystemMediaTransportControlsSession? next, int generation)
    {
        GlobalSystemMediaTransportControlsSession? previous;
        lock (_nativeGate)
        {
            if (_disposed || generation != _generation || ReferenceEquals(_attachedSession, next))
                return;
            previous = _attachedSession;
        }
        if (next is not null)
        {
            try
            {
                next.PlaybackInfoChanged += OnSessionPlaybackInfoChanged;
                next.TimelinePropertiesChanged += OnSessionTimelinePropertiesChanged;
                next.MediaPropertiesChanged += OnSessionMediaPropertiesChanged;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                UnsubscribeSessionEvents(next);
                next = null;
            }
        }
        lock (_nativeGate)
        {
            if (!_disposed && generation == _generation && ReferenceEquals(_attachedSession, previous))
            {
                _attachedSession = next;
                _metadataChange.Invalidate();
            }
            else previous = next;
        }
        UnsubscribeSessionEvents(previous);
    }

    private void DetachActiveSession() => AttachActiveSession(null, _generation);

    private void ResetNativeManager(int? generation = null)
    {
        GlobalSystemMediaTransportControlsSessionManager? manager;
        GlobalSystemMediaTransportControlsSession? session;
        lock (_nativeGate)
        {
            if (generation.HasValue && generation != _generation) return;
            _managerGeneration++;
            _unresponsiveRequest = null;
            manager = _cachedManager;
            _cachedManager = null;
            session = _attachedSession;
            _attachedSession = null;
            _sessionChange.Invalidate();
            _metadataChange.Invalidate();
        }

        UnsubscribeSessionEvents(session);
        if (manager is not null)
        {
            try
            {
                manager.SessionsChanged -= OnManagerSessionsChanged;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void UnsubscribeSessionEvents(GlobalSystemMediaTransportControlsSession? session)
    {
        if (session is null)
            return;

        try { session.PlaybackInfoChanged -= OnSessionPlaybackInfoChanged; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException) { }

        try { session.TimelinePropertiesChanged -= OnSessionTimelinePropertiesChanged; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException) { }

        try { session.MediaPropertiesChanged -= OnSessionMediaPropertiesChanged; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException) { }
    }

    private void OnManagerSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        if (_disposed)
            return;

        _sessionChange.Invalidate();
        _metadataChange.Invalidate();
        ResumeAfterActivity();
        NativeStateChanged?.Invoke();
    }

    private void OnSessionPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        if (_disposed)
            return;

        ResumeAfterActivity();
        NativeStateChanged?.Invoke();
    }

    private void OnSessionTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        if (_disposed)
            return;

        ResumeAfterActivity();
        NativeStateChanged?.Invoke();
    }

    private void OnSessionMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        if (_disposed)
            return;

        _metadataChange.Invalidate();
        ResumeAfterActivity();
        NativeStateChanged?.Invoke();
    }

    private async Task<Sample?> ReadCurrentSessionAsync(Func<QQMusicTrackPreview.Track?>? recoveryCaption)
    {
        if (_disposed)
            return null;

        var generation = _generation;
        var activity = _activityVersion;
        var previous = _fresh;
        var lastMetadataReadAt = _lastMetadataReadAt;
        var waitingForCommand = WaitingForCommandSample;
        // The cached manager path completes synchronously. Leave the dispatcher before
        // touching WinRT even on that path, and only publish on the original generation.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        if (_disposed || generation != _generation) return null;
        try
        {
            var manager = await GetOrCreateManagerAsync().ConfigureAwait(false);
            if (generation != _generation) return null;
            if (manager is null)
            {
                DelayRetry(generation, activity, "manager");
                return null;
            }

            GlobalSystemMediaTransportControlsSession? selected = null;
            GlobalSystemMediaTransportControlsSessionMediaProperties? matchedProps = null;
            var scanStamp = _metadataChange.Capture();
            var recoveryTarget = recoveryCaption?.Invoke();

            GlobalSystemMediaTransportControlsSession? cachedSession;
            lock (_nativeGate)
            {
                cachedSession = _attachedSession;
            }

            if (cachedSession is not null && _sessionChange.IsFresh(_sessionChange.Capture()) && recoveryTarget is null)
            {
                selected = cachedSession;
            }
            else
            {
                IReadOnlyList<GlobalSystemMediaTransportControlsSession>? sessions;
                try
                {
                    if (_disposed || generation != _generation) return null;
                    sessions = manager.GetSessions();
                }
                catch (COMException)
                {
                    DelayRetry(generation, activity, "sessions");
                ResetNativeManager(generation);
                    return null;
                }
                catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
                {
                    _sessionChange.Invalidate();
                    return null;
                }

                if (sessions is null)
                {
                    AttachActiveSession(null, generation);
                    return null;
                }

                var matches = sessions.Where(s => string.Equals(MediaSessionGuard.SourceId(s), SourceId,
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
                        if (generation != _generation) return null;
                        GlobalSystemMediaTransportControlsSessionMediaProperties? props;
                        try { props = await MediaSessionGuard.ReadNativePropertiesAsync(candidate).ConfigureAwait(false); }
                        catch (Exception ex) when (ex is COMException or InvalidOperationException or System.IO.IOException or OperationCanceledException)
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
                AttachActiveSession(null, generation);
                return null;
            }

            AttachActiveSession(selected, generation);
            if (generation != _generation) return null;

            GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback;
            try
            {
                playback = selected.GetPlaybackInfo();
            }
            catch (COMException)
            {
                DelayRetry(generation, activity, "playback");
                _sessionChange.Invalidate();
                AttachActiveSession(null, generation);
                return null;
            }

            if (playback is null)
            {
                DelayRetry(generation, activity, "session");
                _sessionChange.Invalidate();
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
            var duration = timeline is null ? 0 : MediaSessionGuard.Duration(timeline.StartTime, timeline.EndTime);
            var position = timeline is null ? 0 : MediaSessionGuard.Position(timeline.Position, timeline.StartTime, duration);
            var updatedAt = timeline?.LastUpdatedTime ?? default;

            var now = _clock.GetUtcNow();
            var readStamp = _metadataChange.Capture();
            var canReuseMetadata = matchedProps is null &&
                                   _metadataChange.IsFresh(readStamp) &&
                                   !waitingForCommand &&
                                   previous is { Title.Length: > 0, MediaProperties: not null } prev &&
                                   ReferenceEquals(prev.ControlSession, selected) &&
                                   prev.Playing == playing &&
                                   Math.Abs(duration - prev.Duration) < 0.1 &&
                                   position >= prev.Position - 1.5 &&
                                   now >= lastMetadataReadAt && now - lastMetadataReadAt < MetadataRefreshInterval;

            var metadata = canReuseMetadata ? previous?.MediaProperties : matchedProps;
            if (metadata is null)
            {
                metadata = await MediaSessionGuard.ReadNativePropertiesAsync(selected).ConfigureAwait(false);
                if (metadata is null || generation != _generation)
                    return null;
            }

            return new Sample(playing, position, duration, updatedAt,
                metadata.Title ?? "", metadata.Artist ?? "")
            {
                MetadataReadStamp = canReuseMetadata ? null : matchedProps is null ? readStamp : scanStamp,
                Album = canReuseMetadata ? previous!.Value.Album : metadata.AlbumTitle,
                TrackNumber = canReuseMetadata ? previous!.Value.TrackNumber : metadata.TrackNumber,
                ControlSession = selected,
                MediaProperties = metadata
            };
        }
        catch (COMException)
        {
            DelayRetry(generation, activity, "COM");
            ResetNativeManager(generation);
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or System.IO.IOException)
        {
            DelayRetry(generation, activity, ex.GetType().Name);
            return null;
        }
    }

    // Session and metadata events can race a read. Each stream acknowledges only
    // events seen before that read, never a replacement or the next song.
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
