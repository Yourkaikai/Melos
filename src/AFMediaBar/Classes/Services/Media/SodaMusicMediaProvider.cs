using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>Reads the Soda desktop player's accessible transport when it has no active system session.</summary>
internal sealed class SodaMusicMediaProvider : IControllableMediaSourceProvider, IMemoryPrunable, INativeSessionFallback
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly Func<CancellationToken, Action<int>, SodaClientReading?> _read;
    private readonly Func<MediaTransportCommand, MediaSnapshot, CancellationToken, Func<bool>, bool> _invoke;
    private readonly SemaphoreSlim _access = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _activeScan;
    private MediaSnapshot? _current;
    private SodaClientReading? _previous;
    private DateTimeOffset _lastRead;
    private DateTimeOffset _lastMovement;
    private DateTimeOffset _intentExpires;
    private long _nextPollAt;
    private bool? _intent;
    private bool? _playing;
    private volatile int _recordingVersion;
    private volatile int _generation;
    private bool _native;
    private bool _disposed;
    private MemoryPruneLevel _pruneLevel;

    public string ProviderKey => "provider:sodamusic";
    public string PrimarySourceId => "SodaMusic.exe";
    public string PruneParticipantName => "soda-source";
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;

    private readonly LyricsService? _lyrics;
    private MediaSnapshotBuilder? _enrichment;

    public SodaMusicMediaProvider(LyricsService? lyrics = null) : this(SodaClientControls.Read, SodaClientControls.Invoke)
    {
        _lyrics = lyrics;
        _access = SodaClientControls.SharedAccess;
    }

    internal SodaMusicMediaProvider(Func<CancellationToken, SodaClientReading?> read,
        Func<MediaTransportCommand, MediaSnapshot, CancellationToken, Func<bool>, bool> invoke)
        : this((token, _) => read(token), invoke) { }

    internal SodaMusicMediaProvider(Func<CancellationToken, Action<int>, SodaClientReading?> read,
        Func<MediaTransportCommand, MediaSnapshot, CancellationToken, Func<bool>, bool> invoke)
    {
        _read = read;
        _invoke = invoke;
        _timer.Tick += OnTick;
    }

    public bool CanHandle(string sourceId) =>
        MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.SodaMusicIdFragments);

    public void UpdateSessionSnapshot(MediaSnapshot snapshot) =>
        SetNativeSessionActive(snapshot.IsConnected && CanHandle(snapshot.SourceId));

    void INativeSessionFallback.SetNativeSessionActive(bool active) => SetNativeSessionActive(active);

    private void SetNativeSessionActive(bool native)
    {
        if (native == _native) return;
        _native = native;
        InvalidateScan();
        if (native)
        {
            _timer.Stop();
            Clear();
        }
        else
        {
            // SMTC can disappear briefly between songs while the footer is rebuilding.
            _nextPollAt = Math.Max(_nextPollAt, Environment.TickCount64 + 500);
            Start();
        }
    }

    private void InvalidateScan()
    {
        _generation++;
        _activeScan?.Cancel();
    }

    public void Start() => ForceRefreshNow();

    public void ForceRefreshNow()
    {
        if (_disposed || _native || _pruneLevel >= MemoryPruneLevel.DisplayOff) return;
        if (!MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter))
        {
            InvalidateScan();
            _timer.Stop();
            Clear();
            return;
        }
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(100, _nextPollAt - Environment.TickCount64));
        _timer.Start();
    }

    public void Prune(MemoryPruneLevel level)
    {
        _pruneLevel = level;
        if (level >= MemoryPruneLevel.DisplayOff)
        {
            StopEnrichment();
            InvalidateScan();
            _timer.Stop();
        }
        else ForceRefreshNow();
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || _native || _pruneLevel >= MemoryPruneLevel.DisplayOff) return;
        if (!MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter))
        {
            ForceRefreshNow();
            return;
        }
        var started = Environment.TickCount64;
        if (started < _nextPollAt) { ForceRefreshNow(); return; }
        if (!_access.Wait(0)) return;
        // A system session can disappear just after a command. Check inside the
        // shared gate, then leave it free during the renderer's settle interval.
        int delay = SodaClientControls.PassiveReadDelay();
        if (delay > 0)
        {
            _access.Release();
            _nextPollAt = Environment.TickCount64 + delay;
            ForceRefreshNow();
            return;
        }
        int generation = _generation;
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _activeScan = scan;
        try
        {
            if (!await RunExclusiveAsync(PollAsync, scan.Token, () =>
            {
                if (generation != _generation || _disposed) return;
                // Space stalled probe starts by at least one slow polling interval,
                // even if the worker returns just after the deadline. After a long
                // stall, give the renderer another normal interval to recover.
                _nextPollAt = Math.Max(started + 3500, Environment.TickCount64 + 500);
                ForceRefreshNow();
            }) && !_disposed && generation == _generation)
            {
                Clear();
                _timer.Interval = TimeSpan.FromMilliseconds(3500);
            }
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (_disposed) { }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("SodaSource", $"Poll failed: {ex.GetType().Name}");
            if (!_disposed && generation == _generation) _timer.Interval = TimeSpan.FromMilliseconds(3500);
        }
        finally
        {
            if (ReferenceEquals(_activeScan, scan)) _activeScan = null;
        }

        async Task<bool> PollAsync(CancellationToken token)
        {
            bool allowed = MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter);
            int defer = 0;
            var read = allowed
                ? await Task.Run(() => _read(token, ms => defer = ms), token)
                : null;
            if (_disposed || token.IsCancellationRequested || generation != _generation) return false;
            var now = DateTimeOffset.UtcNow;
            if (defer > 0)
            {
                // Preserve the ordinary document-replacement grace period, but do
                // not pin the previous song for the length of a fresh startup.
                _nextPollAt = Environment.TickCount64 + defer;
                if (now < _lastRead || now - _lastRead + TimeSpan.FromMilliseconds(defer) > TimeSpan.FromSeconds(2))
                    Clear();
                ForceRefreshNow();
                return true;
            }
            if (read is not null)
            {
                _lastRead = now;
                Observe(read, now);
            }
            // The client replaces its accessible document when a song changes. Keep the selected
            // source during that brief gap. Every command still checks the live player's title.
            else if (!allowed || now < _lastRead || now - _lastRead > TimeSpan.FromSeconds(2)) Clear();
            _timer.Interval = TimeSpan.FromMilliseconds(_current is null ? 3500 : _pruneLevel == MemoryPruneLevel.Idle ? 1700 : 500);
            return true;
        }
    }

    // BUG-675: bound the caller's wait, not the lifetime of a native MSAA call.
    // A stuck client must never occupy the shared command queue or admit a second
    // native operation. Only release the slot once the original call has unwound.
    private async Task<bool> RunExclusiveAsync(Func<CancellationToken, Task<bool>> operation, CancellationToken parent,
        Action? onLateRelease = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var work = RunAndReleaseAsync(timeout.Token);
        try { return await work.WaitAsync(timeout.Token); }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            _ = ObserveLateCallAsync(work);
            return false;
        }

        async Task<bool> RunAndReleaseAsync(CancellationToken deadline)
        {
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(parent, deadline);
                return await operation(linked.Token);
            }
            finally { _access.Release(); }
        }

        async Task ObserveLateCallAsync(Task<bool> pending)
        {
            try { await pending; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { AppLogService.Current?.Info("SodaSource", $"Late call failed: {ex.GetType().Name}"); }
            finally { onLateRelease?.Invoke(); }
        }
    }

    internal void Observe(SodaClientReading read, DateTimeOffset now)
    {
        var previous = _previous;
        // Reuse unchanged credits so an identical poll still compares equal as a record.
        var credits = _current?.ArtistCredits is { } prior && read.ArtistCredits is { } next && prior.SequenceEqual(next)
            ? prior : read.ArtistCredits;
        bool sameTrack = previous?.Title == read.Title && previous?.Artist == read.Artist &&
                         ReferenceEquals(_current?.ArtistCredits, credits);
        if (!sameTrack)
        {
            _recordingVersion++;
            _lastMovement = now;
            _playing = null;
            _intent = null;
        }
        else if (read.IsPlaying is null)
        {
            // Some layouts expose a whole-second clock, others only the accessible progress bar.
            double? advance = read.Position - previous!.Position ?? read.ProgressFraction - previous.ProgressFraction;
            if (advance > 0)
            {
                _lastMovement = now;
                _playing = true;
            }
            else if (advance is not null && (now < _lastMovement || now - _lastMovement > TimeSpan.FromSeconds(1.7)))
            {
                _playing = false;
            }
        }

        if (read.IsPlaying is { } actual) _playing = actual;
        if (now >= _intentExpires || _intentExpires - now > TimeSpan.FromSeconds(1.7) || read.IsPlaying.HasValue) _intent = null;
        var playing = _intent ?? _playing;
        _previous = read;
        var snapshot = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = playing == true, CanPlayPause = playing.HasValue,
            CanSkipNext = true, CanSkipPrevious = true,
            Title = read.Title, Artist = read.Artist, ArtistCredits = credits, SourceId = PrimarySourceId,
            SourceName = Translations.Get("Service.MediaSource.SodaMusic"),
            Position = read.Position ?? 0, Duration = read.Duration ?? 0,
            TimelineUpdatedAt = now
        };
        if (_current is not null && (_current with { TimelineUpdatedAt = now }) == snapshot) return;
        _current = snapshot;
        SnapshotChanged?.Invoke(this, snapshot);
    }

    public Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default) =>
        TryExecuteCommandAsync(command, null, null, cancellationToken);

    internal async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, Func<bool>? stillSelected,
        Func<bool>? canSend, CancellationToken cancellationToken = default)
    {
        if (_disposed) return false;
        CancellationTokenSource linked;
        try { linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token); }
        catch (ObjectDisposedException) when (_disposed) { return false; }

        using (linked)
        {
            Task<bool> Execute() => ExecuteOnDispatcherAsync(command, stillSelected, canSend, linked.Token);
            try
            {
                if (!_timer.Dispatcher.CheckAccess())
                    return await _timer.Dispatcher.InvokeAsync(Execute, DispatcherPriority.Normal, linked.Token).Task.Unwrap();
                return await Execute();
            }
            catch (OperationCanceledException) when (_disposed && !cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }
    }

    private async Task<bool> ExecuteOnDispatcherAsync(MediaTransportCommand command, Func<bool>? stillSelected,
        Func<bool>? canSend, CancellationToken token)
    {
        var target = _current;
        if (_disposed || _native || _pruneLevel >= MemoryPruneLevel.DisplayOff || target is null || canSend?.Invoke() == false) return false;
        int recording = _recordingVersion;
        int generation = _generation;

        if (!await _access.WaitAsync(TimeSpan.FromMilliseconds(800), token)) return false;
        return await RunExclusiveAsync(SendAsync, token);

        async Task<bool> SendAsync(CancellationToken token)
        {
            bool Current() => !token.IsCancellationRequested && generation == _generation &&
                recording == _recordingVersion && canSend?.Invoke() != false;
            token.ThrowIfCancellationRequested();
            if (_disposed || _native || !Current() || stillSelected?.Invoke() == false) return false;
            bool? wanted = command switch
            {
                MediaTransportCommand.Play => true,
                MediaTransportCommand.Pause => false,
                MediaTransportCommand.TogglePlayPause => !(_intent ?? _playing),
                _ => null
            };
            if (command is MediaTransportCommand.Play or MediaTransportCommand.Pause)
            {
                var known = _intent ?? _playing;
                if (known is null) return false;
                if (known == wanted) return true;
            }
            var sent = await Task.Run(() => _invoke(command, target, token, Current), token);
            if (!sent || _disposed || _native || token.IsCancellationRequested || generation != _generation ||
                recording != _recordingVersion || stillSelected?.Invoke() == false) return false;
            if (wanted.HasValue)
            {
                _intent = wanted;
                _intentExpires = DateTimeOffset.UtcNow.AddSeconds(1.7);
                if (wanted.Value) _nextPollAt = Environment.TickCount64 + 500;
            }
            ForceRefreshNow();
            return true;
        }
    }

    public Task<bool> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds, Func<bool>? stillSelected = null,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    internal MediaSnapshot EnrichSelected(MediaSnapshot track)
    {
        if (_lyrics is null || _disposed || _native || _pruneLevel >= MemoryPruneLevel.DisplayOff ||
            _current is not { } current || !track.IsConnected || track.SourceId != PrimarySourceId ||
            current.Title != track.Title || current.Artist != track.Artist)
        {
            StopEnrichment();
            return track;
        }
        if (_enrichment is null)
        {
            _enrichment = new MediaSnapshotBuilder(_lyrics);
            _enrichment.EnrichmentCompleted += OnLyricsReady;
        }
        return track with { Lyrics = _enrichment.GetLyrics(ProviderKey, PrimarySourceId, track.Title,
            track.Artist, track.LyricsAlbum ?? "", track.Position, track.Duration, waitingForTrack: false) ?? track.Lyrics };
    }

    private void OnLyricsReady()
    {
        if (_timer.Dispatcher.HasShutdownStarted) return;
        var builder = _enrichment;
        _timer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (builder != null && ReferenceEquals(builder, _enrichment) && _current is { } current)
                SnapshotChanged?.Invoke(this, current);
        }));
    }

    private void StopEnrichment()
    {
        if (_enrichment is not { } builder) return;
        _enrichment = null;
        builder.EnrichmentCompleted -= OnLyricsReady;
        builder.DisposeStandaloneLyrics();
    }

    private void Clear()
    {
        StopEnrichment();
        _previous = null;
        _intent = null;
        _playing = null;
        if (_current is null) return;
        _recordingVersion++;
        _current = null;
        SnapshotChanged?.Invoke(this, null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopEnrichment();
        _timer.Stop();
        _timer.Tick -= OnTick;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
