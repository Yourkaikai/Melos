using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 酷狗未向系统提供歌名时从桌面客户端发现曲目。进度与循环模式仍由现有读数器提供。
/// Discovers KuGou tracks missing from Windows. The existing clock and repeat readers own the timeline.
/// </summary>
internal sealed class KugouMusicMediaProvider : IControllableMediaSourceProvider, IMemoryPrunable, INativeSessionFallback
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly CancellationTokenSource _lifetime = new();
    private volatile MediaSnapshot? _current;
    private bool _native;
    private bool _reading;
    private bool _disposed;
    private MemoryPruneLevel _level;
    private int _misses;
    private int _generation;
    private readonly LyricsService? _lyrics;
    private readonly OnlineArtworkService? _artwork;
    private MediaSnapshotBuilder? _enrichment;

    public string ProviderKey => "provider:kugou";
    public string PrimarySourceId => "KuGou.exe";
    public string PruneParticipantName => "kugou-source";
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;

    public KugouMusicMediaProvider(LyricsService? lyrics = null, OnlineArtworkService? artwork = null)
    {
        _lyrics = lyrics;
        _artwork = artwork;
        _timer.Tick += OnTick;
    }
    public bool CanHandle(string sourceId) => KugouClientControls.IsSource(sourceId);
    public void Start() => ForceRefreshNow();

    public void UpdateSessionSnapshot(MediaSnapshot snapshot) =>
        SetNativeSessionActive(snapshot.IsConnected && CanHandle(snapshot.SourceId) && !string.IsNullOrWhiteSpace(snapshot.Title));

    void INativeSessionFallback.SetNativeSessionActive(bool active) => SetNativeSessionActive(active);

    private void SetNativeSessionActive(bool native)
    {
        if (_native == native) return;
        _native = native;
        _generation++;
        if (!native) ForceRefreshNow();
        else
        {
            _timer.Stop();
            Clear();
        }
    }

    public void Prune(MemoryPruneLevel level)
    {
        var resumed = _level >= MemoryPruneLevel.DisplayOff && level < MemoryPruneLevel.DisplayOff;
        _level = level;
        if (level >= MemoryPruneLevel.DisplayOff)
        {
            _generation++;
            _timer.Stop();
            StopEnrichment();
        }
        else
        {
            if (resumed && CanPoll && _current is not null) SnapshotChanged?.Invoke(this, _current);
            ForceRefreshNow();
        }
    }

    private bool CanPoll => !_disposed && !_native && _level < MemoryPruneLevel.DisplayOff;
    private bool Allowed => MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter);

    public void ForceRefreshNow()
    {
        if (!CanPoll) return;
        if (!Allowed)
        {
            _generation++;
            _timer.Stop();
            Clear();
            return;
        }
        _timer.Interval = TimeSpan.FromMilliseconds(100);
        _timer.Start();
    }

    private async void OnTick(object? sender, EventArgs args)
    {
        if (!CanPoll || _reading) return;
        _reading = true;
        var generation = _generation;
        try
        {
            if (!Allowed) { Clear(); return; }
            var read = await KugouClientControls.DiscoverAsync(_lifetime.Token);
            if (!CanPoll || generation != _generation) return;
            if (!Allowed) { Clear(); return; }
            ObserveDiscovery(read);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("KugouSource", $"Poll failed: {ex.GetType().Name}");
            if (CanPoll && generation == _generation) Observe(null);
        }
        finally
        {
            _reading = false;
            if (CanPoll && generation == _generation)
                _timer.Interval = TimeSpan.FromMilliseconds(_current is null ? 3000 :
                    _level == MemoryPruneLevel.Idle ? 2000 : 1000);
        }
    }

    internal void ObserveDiscovery(KugouClientControls.Discovery? read)
    {
        if (!CanPoll) return;
        // A timed-out worker may keep Access indefinitely. Waiting for a second
        // miss could leave the old track playing as every later scan reports busy.
        if (read is null) Clear();
        else if (!read.Value.Busy) Observe(read.Value.Track);
    }

    internal void Observe(KugouClientControls.Track? track)
    {
        if (!CanPoll) return;
        if (track is null)
        {
            // During a track change the caption and the footer may briefly disagree.
            if (++_misses >= 2) Clear();
            return;
        }
        _misses = 0;
        var snapshot = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = track.Playing, CanPlayPause = true,
            CanSkipNext = track.Next, CanSkipPrevious = track.Previous,
            Title = track.Title, Artist = track.Artist, SourceId = PrimarySourceId,
            SourceName = Translations.Get("Service.MediaSource.Kugou")
        };
        if (_current == snapshot) return;
        _current = snapshot;
        SnapshotChanged?.Invoke(this, snapshot);
    }

    private void Clear()
    {
        _misses = 0;
        StopEnrichment();
        if (_current is null) return;
        _current = null;
        SnapshotChanged?.Invoke(this, null);
    }

    // The system-session builder resets whenever Windows reports no player. Keep
    // the selected desktop song's requests independent of those empty refreshes.
    internal MediaSnapshot EnrichSelected(MediaSnapshot selected)
    {
        if (_lyrics is null || !CanPoll || _current is not { } track ||
            selected.SourceId != track.SourceId || selected.Title != track.Title || selected.Artist != track.Artist)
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
            if (CanPoll && _enrichment is not null && _current is { } track)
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

    public Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default) =>
        TryExecuteCommandAsync(command, () => true, cancellationToken);

    internal async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, Func<bool> canSend,
        CancellationToken cancellationToken = default)
    {
        if (!CanPoll || _current is not { } expected || !Allowed) return false;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        bool Current() => ReferenceEquals(_current, expected) && !linked.IsCancellationRequested && canSend();
        try
        {
            var sent = await KugouClientControls.InvokeAsync(command, expected, Current, linked.Token);
            if (sent) ForceRefreshNow();
            return sent;
        }
        catch (OperationCanceledException) when (_disposed) { return false; }
    }

    // MediaSessionService dispatches all KuGou seeks through its recording-scoped
    // cancellation token and publishes the verified clock before completing.
    public Task<bool> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds, Func<bool>? stillSelected = null,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        StopEnrichment();
        _lifetime.Cancel();
        _lifetime.Dispose();
        _current = null;
    }
}
