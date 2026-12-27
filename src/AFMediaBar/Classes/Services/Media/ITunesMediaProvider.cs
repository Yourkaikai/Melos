using System.Diagnostics;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 在 Windows 未提供歌曲时连接经典 iTunes，读写共享一个有超时的后台通道。
/// Connects to classic iTunes when Windows has no song. Reads and controls share a bounded worker.
/// </summary>
internal sealed class ITunesMediaProvider : IControllableMediaSourceProvider, IMemoryPrunable, INativeSessionFallback
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly ITunesAutomation.Connect _connect;
    private readonly TimeSpan _timeout;
    private readonly SemaphoreSlim _access = new(1, 1);
    private readonly LyricsService? _lyrics;
    private readonly OnlineArtworkService? _artwork;
    private MediaSnapshotBuilder? _enrichment;
    private volatile MediaSnapshot? _current;
    private volatile bool _disposed;
    private volatile bool _native;
    private volatile MemoryPruneLevel _level;
    private volatile int _generation;
    private bool _polling;
    private int _misses;
    private volatile string? _bridgeStatus;
    internal string? BridgeStatus => _bridgeStatus;
    private long? _coverRetryAt;

    public ITunesMediaProvider(LyricsService lyrics, OnlineArtworkService artwork)
        : this(ITunesAutomation.WithRunningPlayer, TimeSpan.FromSeconds(2))
    {
        _lyrics = lyrics;
        _artwork = artwork;
    }

    internal ITunesMediaProvider(ITunesAutomation.Connect connect, TimeSpan timeout)
    {
        _connect = connect;
        _timeout = timeout;
        _timer.Tick += OnTick;
    }

    public string ProviderKey => "provider:itunes";
    public string PrimarySourceId => ITunesAutomation.Source;
    public string PruneParticipantName => "itunes-source";
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;
    public bool CanHandle(string sourceId) => MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.ITunesIds);
    private bool Active => !_disposed && !_native && _level < MemoryPruneLevel.DisplayOff;
    private bool Allowed => MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter);

    public void Start() => ForceRefreshNow();

    public void UpdateSessionSnapshot(MediaSnapshot snapshot) =>
        SetNativeSessionActive(snapshot.IsConnected && CanHandle(snapshot.SourceId) && !string.IsNullOrWhiteSpace(snapshot.Title));

    void INativeSessionFallback.SetNativeSessionActive(bool active) => SetNativeSessionActive(active);

    private void SetNativeSessionActive(bool native)
    {
        if (_native == native || _disposed) return;
        _native = native;
        Reset();
    }

    public void Prune(MemoryPruneLevel level)
    {
        if (_disposed || _level == level) return;
        _level = level;
        if (!Active) Reset();
        else ForceRefreshNow();
    }

    private void Reset()
    {
        _generation++;
        _bridgeStatus = null;
        _timer.Stop();
        Clear();
        if (Active) ForceRefreshNow();
    }

    public void ForceRefreshNow()
    {
        if (!Active || _timer.Dispatcher.HasShutdownStarted) return;
        if (!_timer.Dispatcher.CheckAccess())
        {
            _timer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ForceRefreshNow));
            return;
        }
        if (!Allowed)
        {
            _generation++;
            _timer.Stop();
            Clear();
            return;
        }
        _timer.Interval = TimeSpan.FromMilliseconds(75);
        _timer.Start();
    }

    private async void OnTick(object? sender, EventArgs args) => await PollAsync();

    internal async Task PollAsync()
    {
        if (!Active || _polling) return;
        var generation = _generation;
        _polling = true;
        try
        {
            if (!Allowed) { Clear(); return; }
            var previous = _current;
            bool retryCover = _coverRetryAt is { } due && Environment.TickCount64 >= due;
            MediaSnapshot? result = null;
            var ok = await RunAsync((app, instance, valid) =>
                (result = ITunesAutomation.Read(app, instance, previous, valid, retryCover)) is not null, false, default);
            if (!Active || generation != _generation) return;
            if (!Allowed) { Clear(); return; }
            if (!ok || result is null)
            {
                if (++_misses >= 2) Clear();
                return;
            }
            _misses = 0;
            // Cloud artwork may arrive after the title. Allow one delayed retry per recording.
            if (result.Artwork is not null) _coverRetryAt = null;
            else if (previous is null || !PanelSeekConfirmation.SameTrack(previous, result) ||
                previous.LyricsAlbum != result.LyricsAlbum) _coverRetryAt = Environment.TickCount64 + 3000;
            else if (retryCover) _coverRetryAt = null;
            if (!result.IsPlaying && previous is not null && previous == result with { TimelineUpdatedAt = previous.TimelineUpdatedAt })
                return;
            _current = result;
            SnapshotChanged?.Invoke(this, result);
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("iTunes", $"Refresh failed: {ex.GetType().Name}");
        }
        finally
        {
            _polling = false;
            if (Active && generation == _generation)
                _timer.Interval = TimeSpan.FromMilliseconds(_current is null ? 5000 :
                    _level == MemoryPruneLevel.Idle ? 2500 : _current.IsPlaying ? 750 : 1500);
        }
    }

    // Report state changes only, without exposing the track, account, process ID or COM error text.
    private void ReportBridge(string? status)
    {
        if (status == BridgeStatus) return;
        _bridgeStatus = status;
        if (status is not null) AppLogService.Current?.Info("iTunes", status);
    }

    internal static string ClassifyFailure(Exception error, bool connected)
    {
        var cause = error.GetBaseException();
        if (cause is System.ComponentModel.Win32Exception { NativeErrorCode: 5 or 740 })
            return "itunes.accessDenied";
        return (uint)cause.HResult switch
        {
            0x80070005 or 0x800702E4 => "itunes.accessDenied",
            0x80040154 or 0x80040155 => "itunes.notRegistered",
            0x8002801D => "itunes.typeLibraryMissing",
            0x80010001 or 0x8001010A => "itunes.busy",
            _ => connected ? "itunes.readFailed" : "itunes.connectFailed"
        };
    }

    // A hung out-of-process COM call cannot be cancelled. Only its waiter times out.
    // Keep the slot until the call actually exits, so another poll cannot start another blocked worker.
    private async Task<bool> RunAsync(Func<object, string, Func<bool>, bool> operation, bool command,
        CancellationToken token, Func<bool>? stillSelected = null)
    {
        var generation = _generation;
        long start = Stopwatch.GetTimestamp();
        bool retired = false;
        bool Valid() => !Volatile.Read(ref retired) && generation == _generation && Active &&
            !token.IsCancellationRequested && Stopwatch.GetElapsedTime(start) < _timeout &&
            stillSelected?.Invoke() != false;
        if (!Valid()) return false;
        try
        {
            if (!await _access.WaitAsync(command ? 400 : 0, token).ConfigureAwait(false)) return false;
            var worker = Task.Run(() =>
            {
                bool connected = false;
                try
                {
                    var ok = Valid() && _connect(Valid, (app, instance) =>
                    {
                        connected = true;
                        return Valid() && operation(app, instance, Valid);
                    }) && Valid();
                    return (ok, status: ok ? "itunes.connected" : connected ? "itunes.noTrack" : null);
                }
                catch (Exception ex)
                {
                    return (ok: false, status: (string?)ClassifyFailure(ex, connected));
                }
                finally { _access.Release(); }
            });
            var remaining = _timeout - Stopwatch.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero) throw new TimeoutException();
            var result = await worker.WaitAsync(remaining, token).ConfigureAwait(false);
            if (!command && generation == _generation && Active)
                ReportBridge(Valid() ? result.status : "itunes.timeout");
            return result.ok;
        }
        catch (OperationCanceledException) { return false; }
        catch (TimeoutException)
        {
            // WaitAsync may finish before the high-resolution clock reaches the deadline.
            // The caller has given up even if a late ROT response still sees time remaining.
            Volatile.Write(ref retired, true);
            if (!command && generation == _generation && Active) ReportBridge("itunes.timeout");
            return false;
        }
    }

    public Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default) =>
        TryExecuteCommandAsync(command, () => true, cancellationToken);

    internal Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, Func<bool> canSend, CancellationToken token = default) =>
        ControlAsync(_current, (app, _, valid) => ITunesAutomation.Transport(app, command, valid), canSend, token);

    public Task<bool> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds, Func<bool>? stillSelected = null,
        CancellationToken cancellationToken = default) =>
        ControlAsync(snapshot, (app, instance, valid) => ITunesAutomation.Seek(app, instance, snapshot, positionSeconds, valid),
            stillSelected, cancellationToken);

    public Task<bool> TryCycleRepeatModeAsync(CancellationToken cancellationToken = default) =>
        TryCycleRepeatModeAsync(() => true, cancellationToken);

    internal Task<bool> TryCycleRepeatModeAsync(Func<bool> canSend, CancellationToken token = default)
    {
        var snapshot = _current;
        if (snapshot is not { CanChangeRepeat: true }) return Task.FromResult(false);
        return ControlAsync(snapshot, (app, instance, valid) => ITunesAutomation.CycleMode(app, instance, snapshot, valid),
            canSend, token);
    }

    private async Task<bool> ControlAsync(MediaSnapshot? snapshot, Func<object, string, Func<bool>, bool> send,
        Func<bool>? selected, CancellationToken token)
    {
        if (snapshot?.ITunesRecordingId is not { } id || !Allowed || selected?.Invoke() == false) return false;
        bool StillSelected() => id == _current?.ITunesRecordingId && selected?.Invoke() != false;
        var ok = await RunAsync((app, instance, valid) =>
            id.StartsWith(instance + "/", StringComparison.Ordinal) && valid() && send(app, instance, valid),
            true, token, StillSelected).ConfigureAwait(false);
        if (ok) ForceRefreshNow();
        return ok;
    }

    internal MediaSnapshot EnrichSelected(MediaSnapshot selected)
    {
        if (_lyrics is null || !Active || selected.ITunesRecordingId is null ||
            selected.ITunesRecordingId != _current?.ITunesRecordingId)
        {
            StopEnrichment();
            return selected;
        }
        if (_enrichment is null)
        {
            _enrichment = new MediaSnapshotBuilder(_lyrics, _artwork);
            _enrichment.EnrichmentCompleted += OnEnriched;
        }
        return _enrichment.EnrichStandaloneTrack(selected);
    }

    private void OnEnriched()
    {
        if (_timer.Dispatcher.HasShutdownStarted) return;
        _timer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (Active && _enrichment is not null && _current is { } track)
                SnapshotChanged?.Invoke(this, track);
        }));
    }

    private void StopEnrichment()
    {
        if (_enrichment is null) return;
        _enrichment.EnrichmentCompleted -= OnEnriched;
        _enrichment.DisposeStandaloneLyrics();
        _enrichment = null;
    }

    private void Clear()
    {
        _misses = 0;
        _coverRetryAt = null;
        StopEnrichment();
        if (_current is null) return;
        _current = null;
        if (!_disposed) SnapshotChanged?.Invoke(this, null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Tick -= OnTick;
        Reset();
        SnapshotChanged = null;
    }
}
