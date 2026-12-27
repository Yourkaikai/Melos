using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 酷我音乐（<c>kwmusic.exe</c>）独立媒体来源提供器。
/// 结合滚动窗口标题解析与只读共享内存（<c>Local\kwplayobject.section</c>）实现低开销的实时播放状态、时间线、
/// 最小化/弹窗安全播控与进度跳转，并接入 Melos 在线歌词管线与在线高清封面补全（含 LRU 缓存与内存剪枝）。
/// Standalone media-source provider for KuWo Music (<c>kwmusic.exe</c>) when no Windows SMTC session is published.
/// Combines window-caption metadata with read-only shared memory (<c>Local\kwplayobject.section</c>) for low-overhead timeline polling,
/// minimized/modal-safe transport and seeking, plus Melos online lyrics and artwork enrichment with bounded LRU caches and memory pruning.
/// </summary>
internal sealed class KuwoMusicMediaProvider : IControllableMediaSourceProvider, IMemoryPrunable, IPanelIdleMemoryPrunable, INativeSessionFallback
{
    private const int ActivePollMilliseconds = 500;
    private const int PausedPollMilliseconds = 1_500;
    private const int IdlePollMilliseconds = 2_000;
    private const int NotRunningPollMilliseconds = 3_500;
    private const int BusyRetryMilliseconds = 180;

    private readonly Dispatcher _dispatcher;
    private readonly LyricsService? _lyricsService;
    private OnlineArtworkService? _onlineArtworkService;
    private readonly ProviderArtworkCache _artworkCache = new();
    private readonly LyricsCache _lyricsCache = new();
    private readonly object _lookupGate = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly CancellationTokenSource _lifetime = new();

    private CancellationTokenSource? _cancellation;
    private CancellationTokenSource? _lyricsLookup;
    private string? _currentTrackKey;
    private double? _recordingDuration;
    private readonly ProviderSnapshotState _snapshots = new();
    private int _version;
    private readonly Audio.ApplicationVolumeService? _audioVolumes;
    private volatile bool _nativeActive;
    private volatile bool _isDisposed;
    private volatile MemoryPruneLevel _pruneLevel;
    private volatile int _pollIntervalMilliseconds = ActivePollMilliseconds;

    /// <inheritdoc />
    public string ProviderKey => "provider:kuwo";

    /// <inheritdoc />
    public string PrimarySourceId => "KwMusic.exe";

    /// <inheritdoc />
    public string PruneParticipantName => "kuwo-source";

    /// <summary>当酷我音乐快照变化时触发。/ Raised when the KuWo Music snapshot changes.</summary>
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;

    internal int CachedArtworkCount => _artworkCache.Count;

    internal int CachedLyricsCount => _lyricsCache.Count;

    /// <summary>
    /// 创建酷我音乐媒体来源提供器；保留可选参数以兼容无参测试与依赖注入自动装配。
    /// Creates the KuWo Music media-source provider with optional online lyrics and artwork services.
    /// </summary>
    public KuwoMusicMediaProvider(
        LyricsService? lyricsService = null,
        OnlineArtworkService? onlineArtworkService = null,
        Audio.ApplicationVolumeService? audioVolumes = null)
        : this(
            lyricsService,
            onlineArtworkService,
            Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher)
    {
        _audioVolumes = audioVolumes;
    }

    internal KuwoMusicMediaProvider(
        LyricsService? lyricsService,
        OnlineArtworkService? onlineArtworkService,
        Dispatcher dispatcher)
    {
        _lyricsService = lyricsService;
        _onlineArtworkService = onlineArtworkService;
        _dispatcher = dispatcher;
        SettingsManager.SettingsChanged += OnSettingsChanged;
    }

    /// <inheritdoc />
    public bool CanHandle(string sourceId) =>
        MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.KuwoIdFragments);

    /// <inheritdoc />
    private bool CanPoll() => !_isDisposed && !_nativeActive && _pruneLevel < MemoryPruneLevel.DisplayOff &&
        MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter);

    public void Start()
    {
        MediaProviderPolling.Start(ref _cancellation, CanPoll, PollAsync);
    }

    /// <inheritdoc />
    public void ForceRefreshNow()
    {
        if (!CanPoll())
        {
            return;
        }

        Start();
        SignalWake();
    }

    /// <inheritdoc />
    public void UpdateSessionSnapshot(MediaSnapshot snapshot) =>
        SetNativeSessionActive(snapshot.IsConnected && CanHandle(snapshot.SourceId));

    void INativeSessionFallback.SetNativeSessionActive(bool active) => SetNativeSessionActive(active);

    private void SetNativeSessionActive(bool native)
    {
        if (native == _nativeActive)
        {
            return;
        }

        _nativeActive = native;
        if (native)
        {
            StopPolling();
            ClearActiveTrack();
        }
        else
        {
            ForceRefreshNow();
        }
    }

    /// <inheritdoc />
    public void Prune(MemoryPruneLevel level)
    {
        if (_isDisposed)
        {
            return;
        }

        _pruneLevel = level;
        if (level >= MemoryPruneLevel.Idle)
        {
            _artworkCache.Clear();
            CancelLyricsLookup();
            _lyricsCache.Clear();
            KuwoFooter.ReleaseCachedBitmap();
        }

        if (level >= MemoryPruneLevel.DisplayOff)
        {
            StopPolling();
            return;
        }

        _pollIntervalMilliseconds = level == MemoryPruneLevel.Idle
            ? IdlePollMilliseconds
            : ActivePollMilliseconds;
        if (!_nativeActive)
        {
            Start();
            SignalWake();
        }
    }

    /// <inheritdoc />
    void IPanelIdleMemoryPrunable.PruneAfterPanelIdle() => TrimCachesToActiveTrack();

    internal void TrimCachesToActiveTrack()
    {
        if (_isDisposed)
        {
            return;
        }

        // Release the multi-megabyte PrintWindow bitmap while preserving the lightweight cached client coordinates.
        KuwoFooter.ReleaseCachedBitmap();

        var activeKey = _currentTrackKey;
        if (_nativeActive || string.IsNullOrEmpty(activeKey) || _snapshots.Current is not { IsConnected: true })
        {
            _artworkCache.Clear();
            _lyricsCache.Clear();
            return;
        }

        _artworkCache.TrimToActive(activeKey);
        _lyricsCache.TryGetValue(activeKey, out _);
        _lyricsCache.TrimToCount(1);
    }

    /// <inheritdoc />
    public async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default)
    {
        var expected = _snapshots.Current;
        if (_isDisposed || _nativeActive || expected is not { IsConnected: true })
        {
            return false;
        }

        CancellationTokenSource linked;
        try
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        }
        catch (ObjectDisposedException) when (_isDisposed)
        {
            return false;
        }

        using (linked)
        {
            bool acquired = false;
            try
            {
                await KuwoClientControls.Access.WaitAsync(linked.Token).ConfigureAwait(false);
                acquired = true;

                var latest = _snapshots.Current;
                if (_isDisposed || _nativeActive || latest is null ||
                    !string.Equals(latest.Title, expected.Title, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(latest.Artist, expected.Artist, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                bool sent = await Task.Run(
                    () => KuwoClientControls.Invoke(command, expected, linked.Token, _audioVolumes),
                    linked.Token).ConfigureAwait(false);
                if (sent)
                {
                    SignalWake();
                }

                return sent;
            }
            catch (OperationCanceledException) when (_isDisposed || cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            finally
            {
                if (acquired)
                {
                    KuwoClientControls.Access.Release();
                }
            }
        }
    }

    /// <inheritdoc />
    public async Task<bool> TrySeekAsync(
        MediaSnapshot snapshot,
        double positionSeconds,
        Func<bool>? stillSelected = null,
        CancellationToken cancellationToken = default) =>
        await SeekWithReadbackAsync(snapshot, positionSeconds, stillSelected, cancellationToken, null).ConfigureAwait(false);

    internal async Task<bool> SeekWithReadbackAsync(MediaSnapshot snapshot, double positionSeconds, Func<bool>? stillSelected,
        CancellationToken cancellationToken, Action<MediaSnapshot>? confirm)
    {
        var expected = _snapshots.Current;
        if (_isDisposed || _nativeActive || expected is not { IsConnected: true } ||
            !double.IsFinite(positionSeconds) || positionSeconds < 0 ||
            stillSelected?.Invoke() == false ||
            !string.Equals(expected.Title, snapshot.Title, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(expected.Artist, snapshot.Artist, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        CancellationTokenSource linked;
        try
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        }
        catch (ObjectDisposedException) when (_isDisposed)
        {
            return false;
        }

        using (linked)
        {
            bool acquired = false;
            try
            {
                if (!await KuwoClientControls.Access.WaitAsync(TimeSpan.FromMilliseconds(800), linked.Token).ConfigureAwait(false))
                {
                    return false;
                }

                acquired = true;
                var latest = _snapshots.Current;
                if (_isDisposed || _nativeActive || latest is null || stillSelected?.Invoke() == false ||
                    !string.Equals(latest.Title, expected.Title, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(latest.Artist, expected.Artist, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                double duration = latest.Duration > 0 ? latest.Duration : snapshot.Duration;
                double observed = double.NaN;
                bool sought = await Task.Run(
                    () => KuwoClientControls.TrySeekAsync(expected, positionSeconds, duration, stillSelected, linked.Token,
                        value => observed = value),
                    linked.Token).ConfigureAwait(false);
                if (!sought || !double.IsFinite(observed) || _isDisposed || _nativeActive ||
                    linked.IsCancellationRequested || stillSelected?.Invoke() == false ||
                    _snapshots.Current is not { } current || !PanelSeekConfirmation.SameTrack(latest, current)) return false;
                var verified = current with { Position = observed, TimelineUpdatedAt = DateTimeOffset.UtcNow };
                PublishSnapshot(verified, current);
                SignalWake();
                if (!ReferenceEquals(_snapshots.Current, verified)) return false;
                confirm?.Invoke(verified);
                return true;
            }
            catch (OperationCanceledException) when (_isDisposed || cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            finally
            {
                if (acquired)
                {
                    KuwoClientControls.Access.Release();
                }
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        SettingsManager.SettingsChanged -= OnSettingsChanged;
        CancelLyricsLookup();
        _artworkCache.Clear();
        _lyricsCache.Clear();
        KuwoFooter.ReleaseCachedBitmap();
        KuwoFooter.ClearCachedLayout();
        StopPolling();
        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _lifetime.Dispose();
        _wakeSignal.Dispose();
    }

    internal void SeedCachesForTest(string trackKey, ImageSource? artwork, LyricsResult? lyrics)
    {
        _currentTrackKey = trackKey;
        _artworkCache.Record(trackKey, artwork);
        _lyricsCache.Set(trackKey, lyrics);
    }

    private void SignalWake()
    {
        try
        {
            if (!_isDisposed && _wakeSignal.CurrentCount == 0)
            {
                _wakeSignal.Release();
            }
        }
        catch (Exception ex) when (ex is SemaphoreFullException or ObjectDisposedException)
        {
        }
    }

    private async Task WaitNextPollAsync(int milliseconds, CancellationToken token)
    {
        try
        {
            await _wakeSignal.WaitAsync(milliseconds, token).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void StopPolling()
    {
        MediaProviderPolling.Stop(ref _cancellation);
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.SongLyricsChoices))
        {
            if (_lyricsCache.ConsumeChoiceChangeFor(_snapshots.Current))
            {
                CancelLyricsLookup();
                SignalWake();
            }
            return;
        }

        if (LyricsCacheInvalidationPolicy.ShouldClearCache(e.PropertyName, e.ResetScope))
        {
            CancelLyricsLookup();
            _lyricsCache.Clear();
            SignalWake();
        }

        if (e.PropertyName == nameof(AppSettings.SmtcSourceFilter) ||
            e.ResetScope is SettingsResetScope.ExtraFeatures or SettingsResetScope.All)
        {
            if (!MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter))
            {
                StopPolling();
                ClearActiveTrack();
                return;
            }
            ForceRefreshNow();
        }
    }

    private async Task PollAsync(CancellationTokenSource cancellation, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested && !_isDisposed && !_nativeActive && _pruneLevel < MemoryPruneLevel.DisplayOff)
            {
                bool allowed = MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter);
                if (!allowed)
                {
                    ClearActiveTrack();
                    await WaitNextPollAsync(Math.Max(_pollIntervalMilliseconds, NotRunningPollMilliseconds), token).ConfigureAwait(false);
                    continue;
                }

                if (!KuwoClientControls.Access.Wait(0))
                {
                    await WaitNextPollAsync(BusyRetryMilliseconds, token).ConfigureAwait(false);
                    continue;
                }

                KuwoPlayerReading? reading;
                try
                {
                    reading = KuwoClientControls.Read(token, _audioVolumes);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AppLogService.Current?.Info("KuwoSource", $"Poll failed: {ex.GetType().Name}");
                    reading = null;
                }
                finally
                {
                    KuwoClientControls.Access.Release();
                }

                if (token.IsCancellationRequested || !ReferenceEquals(Volatile.Read(ref _cancellation), cancellation) || !CanPoll())
                {
                    break;
                }

                if (reading is not null)
                {
                    PublishReading(reading, DateTimeOffset.UtcNow, ResolveOnlineArtworkService(), token);
                    int delay = reading.Playing == true
                        ? ScalePollDelay(_pollIntervalMilliseconds)
                        : Math.Max(_pollIntervalMilliseconds, PausedPollMilliseconds);
                    await WaitNextPollAsync(delay, token).ConfigureAwait(false);
                }
                else
                {
                    ClearActiveTrack();
                    await WaitNextPollAsync(Math.Max(_pollIntervalMilliseconds, NotRunningPollMilliseconds), token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException) when (_isDisposed)
        {
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Warn("KuwoSource", $"Poll loop stopped unexpectedly: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Interlocked.CompareExchange(ref _cancellation, null, cancellation);
            cancellation.Dispose();
        }
    }

    private static int ScalePollDelay(int baseMilliseconds)
    {
        double multiplier = Math.Max(1.0, HardwarePerformanceTierPolicy.CurrentBudget.MediaPollIntervalMultiplier);
        return Math.Max(baseMilliseconds, (int)Math.Round(baseMilliseconds * multiplier));
    }

    private double? ResolveRecordingDuration(KuwoPlayerReading reading)
    {
        var hint = KuwoClientControls.ResolveLyricsDurationHint(reading.DurationSeconds);
        if (_recordingDuration is not { } original || _snapshots.Current is not { } previous ||
            previous.Title != reading.Title || previous.Artist != reading.Artist)
            return hint;

        // Losing the shared clock must not interrupt an active lookup or discard its cached result.
        // A VIP preview is a real stream, so keep its duration hint empty.
        if (reading.DurationSeconds == 0 && (_lyricsLookup is not null ||
            _currentTrackKey is { } key && _lyricsCache.TryGetValue(key, out _)))
            return original;

        // Compare with the first sample, so small corrections cannot accumulate across recordings.
        return hint is { } duration && Math.Abs(duration - original) < 1.5 ? original : hint;
    }

    internal void PublishReading(
        KuwoPlayerReading reading, DateTimeOffset sampledAt, OnlineArtworkService? artworkService, CancellationToken token)
    {
        var recordingDuration = ResolveRecordingDuration(reading);
        var trackKey = $"{reading.Title}\u001f{reading.Artist}\u001f{Math.Round(recordingDuration ?? -1)}";
        bool trackChanged = !string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal);
        if (trackChanged)
        {
            _currentTrackKey = trackKey;
            _recordingDuration = recordingDuration;
            _version++;
            CancelLyricsLookup();
        }

        int version = _version;
        var artwork = _artworkCache.Select(trackKey);
        bool hasCachedLyrics = _lyricsCache.TryGetValue(trackKey, out var lyrics);
        if (!hasCachedLyrics && _lyricsLookup is not null && !trackChanged)
        {
            lyrics = _snapshots.Current?.Lyrics;
        }

        bool isPlaying = reading.Playing == true;
        bool canControl = reading.CanControl && reading.Playing.HasValue;
        var snapshot = new MediaSnapshot(
            IsConnected: true,
            IsPlaying: isPlaying,
            CanPlayPause: canControl,
            CanSkipPrevious: reading.CanControl,
            CanSkipNext: reading.CanControl,
            Title: reading.Title,
            Artist: reading.Artist,
            SourceId: PrimarySourceId,
            SourceName: MediaSourceNameFormatter.GetDisplayName(PrimarySourceId, Translations.Get("Service.MediaSource.Kuwo")),
            Artwork: artwork,
            Lyrics: lyrics,
            Position: reading.PositionSeconds,
            Duration: reading.DurationSeconds,
            CanSeek: reading.CanSeek,
            CanChangeRepeat: false,
            RepeatMode: MediaRepeatMode.Unavailable,
            PlaybackRate: reading.PlaybackRate,
            TimelineUpdatedAt: sampledAt);

        if (isPlaying || _snapshots.Current is null ||
            snapshot != (_snapshots.Current with { TimelineUpdatedAt = snapshot.TimelineUpdatedAt }))
        {
            PublishSnapshot(snapshot);
        }

        if (artworkService is not null && artwork is null && _artworkCache.TryBeginLoad(trackKey, token, out var artworkToken))
        {
            _ = LoadArtworkAsync(artworkService, trackKey, reading, version, artworkToken);
        }

        if (_lyricsService is not null && !hasCachedLyrics)
        {
            CancellationTokenSource? lookup = null;
            lock (_lookupGate)
            {
                if (_lyricsLookup is null && !_isDisposed)
                {
                    lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
                    _lyricsLookup = lookup;
                }
            }

            if (lookup is not null)
            {
                _ = LoadLyricsAsync(trackKey, reading, lookup);
            }
        }
    }

    private OnlineArtworkService? ResolveOnlineArtworkService()
    {
        if (_onlineArtworkService is not null)
        {
            return _onlineArtworkService;
        }

        if (_lyricsService is null)
        {
            return null;
        }

        return _onlineArtworkService ??= new OnlineArtworkService();
    }

    private async Task LoadArtworkAsync(
        OnlineArtworkService artworkService,
        string trackKey,
        KuwoPlayerReading reading,
        int version,
        CancellationToken token)
    {
        try
        {
            ImageSource? image = await artworkService
                .GetArtworkForSourceAsync(PrimarySourceId, reading.Title, reading.Artist, album: null, token)
                .ConfigureAwait(false);
            var current = _snapshots.Current;
            if (!token.IsCancellationRequested && !_isDisposed && !_nativeActive && version == _version &&
                string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
            {
                if (_artworkCache.Record(trackKey, image) && image is not null && current is not null)
                {
                    PublishSnapshot(current with { Artwork = image }, current);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch
        {
            if (!token.IsCancellationRequested && !_isDisposed && !_nativeActive && version == _version &&
                string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
            {
                _artworkCache.Record(trackKey, null);
            }
        }
        finally
        {
            _artworkCache.EndLoad(trackKey);
        }
    }

    private async Task LoadLyricsAsync(string trackKey, KuwoPlayerReading reading, CancellationTokenSource lookup)
    {
        bool IsCurrentLookup()
        {
            lock (_lookupGate)
            {
                return !_isDisposed && ReferenceEquals(lookup, _lyricsLookup) && !lookup.IsCancellationRequested &&
                    string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal);
            }
        }

        void ShowLyrics(LyricsResult? result)
        {
            if (_snapshots.Current is { } current && IsCurrentLookup() && !ReferenceEquals(result, current.Lyrics))
            {
                PublishSnapshot(current with { Lyrics = result }, current);
            }
        }

        LyricsCache.Binding? binding = null;
        try
        {
            var settings = SettingsManager.Current;
            var request = new LyricsRequest(
                reading.Title,
                reading.Artist,
                Album: string.Empty,
                DurationSeconds: KuwoClientControls.ResolveLyricsDurationHint(reading.DurationSeconds),
                NetEaseSongId: null,
                MatchStrictness: settings.LyricsMatchStrictness,
                FilterInfoLines: settings.LyricsInfoLineFilterEnabled,
                SourceAppId: PrimarySourceId,
                ArtistSeparators: settings.LyricsArtistSeparators.Separators)
                { ChoiceDurationSeconds = reading.DurationSeconds };

            binding = new LyricsCache.Binding(request);
            var result = await _lyricsService!.GetLyricsAsync(request, lookup.Token, ShowLyrics).ConfigureAwait(false);
            if (!IsCurrentLookup())
            {
                return;
            }

            _lyricsCache.Set(trackKey, result, binding);
            if (result is not null)
            {
                ShowLyrics(result);
            }
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested)
        {
        }
        catch
        {
            if (binding is not null && IsCurrentLookup())
            {
                _lyricsCache.Set(trackKey, _snapshots.Current?.Lyrics, binding);
            }
        }
        finally
        {
            lock (_lookupGate)
            {
                if (ReferenceEquals(lookup, _lyricsLookup))
                {
                    _lyricsLookup = null;
                }
            }

            lookup.Dispose();
        }
    }

    private void ClearActiveTrack()
    {
        _artworkCache.Clear();
        _lyricsCache.Clear();
        if (_currentTrackKey is not null || _snapshots.Current is not null)
        {
            _currentTrackKey = null;
            _recordingDuration = null;
            CancelLyricsLookup();
            PublishSnapshot(null);
        }
    }

    private void CancelLyricsLookup()
    {
        CancellationTokenSource? previous;
        lock (_lookupGate)
        {
            previous = _lyricsLookup;
            _lyricsLookup = null;
        }

        if (previous is null)
        {
            return;
        }

        try
        {
            previous.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void PublishSnapshot(MediaSnapshot? snapshot, MediaSnapshot? expected = null)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted || !_snapshots.TryCommit(snapshot, expected))
            return;

        void Notify()
        {
            if (!_isDisposed && ReferenceEquals(_snapshots.Current, snapshot))
                SnapshotChanged?.Invoke(this, snapshot);
        }

        _dispatcher.BeginInvoke(Notify, DispatcherPriority.Background);
    }
}
