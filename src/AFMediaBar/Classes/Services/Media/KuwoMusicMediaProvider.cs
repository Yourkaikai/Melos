using System.Collections.Concurrent;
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
internal sealed class KuwoMusicMediaProvider : IControllableMediaSourceProvider, IMemoryPrunable, IPanelIdleMemoryPrunable
{
    private const int ActivePollMilliseconds = 500;
    private const int PausedPollMilliseconds = 1_500;
    private const int IdlePollMilliseconds = 2_000;
    private const int NotRunningPollMilliseconds = 3_500;
    private const int BusyRetryMilliseconds = 180;
    private const int ArtworkCacheCapacity = 4;

    private readonly Dispatcher _dispatcher;
    private readonly LyricsService? _lyricsService;
    private OnlineArtworkService? _onlineArtworkService;
    private readonly object _artworkCacheGate = new();
    private LruCache<string, ImageSource?>? _artworkCache;
    private readonly ConcurrentDictionary<string, byte> _pendingArtwork = new(StringComparer.Ordinal);
    private readonly LyricsCache _lyricsCache = new();
    private readonly object _lookupGate = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly CancellationTokenSource _lifetime = new();

    private CancellationTokenSource? _cancellation;
    private CancellationTokenSource? _lyricsLookup;
    private string? _currentTrackKey;
    private MediaSnapshot? _currentSnapshot;
    private bool _hasReportedAvailability;
    private int _version;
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

    internal int CachedArtworkCount
    {
        get
        {
            lock (_artworkCacheGate)
            {
                return _artworkCache?.Count ?? 0;
            }
        }
    }

    internal int CachedLyricsCount => _lyricsCache.Count;

    /// <summary>
    /// 创建酷我音乐媒体来源提供器；保留可选参数以兼容无参测试与依赖注入自动装配。
    /// Creates the KuWo Music media-source provider with optional online lyrics and artwork services.
    /// </summary>
    public KuwoMusicMediaProvider(
        LyricsService? lyricsService = null,
        OnlineArtworkService? onlineArtworkService = null)
        : this(
            lyricsService,
            onlineArtworkService,
            Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher)
    {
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
    public void Start()
    {
        if (_isDisposed || _nativeActive || _pruneLevel >= MemoryPruneLevel.DisplayOff || _cancellation is not null)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        _ = Task.Run(() => PollAsync(cancellation, cancellation.Token), CancellationToken.None);
    }

    /// <inheritdoc />
    public void ForceRefreshNow()
    {
        if (_isDisposed || _nativeActive || _pruneLevel >= MemoryPruneLevel.DisplayOff)
        {
            return;
        }

        Start();
        SignalWake();
    }

    /// <inheritdoc />
    public void UpdateSessionSnapshot(MediaSnapshot snapshot)
    {
        bool native = snapshot.IsConnected && CanHandle(snapshot.SourceId);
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
            ClearArtworkCache();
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
        if (_nativeActive || string.IsNullOrEmpty(activeKey) || _currentSnapshot is not { IsConnected: true })
        {
            ClearArtworkCache();
            _lyricsCache.Clear();
            return;
        }

        TrimArtworkCache(activeKey);
        _lyricsCache.TryGetValue(activeKey, out _);
        _lyricsCache.TrimToCount(1);
    }

    /// <inheritdoc />
    public async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default)
    {
        var expected = _currentSnapshot;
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

                var latest = _currentSnapshot;
                if (_isDisposed || _nativeActive || latest is null ||
                    !string.Equals(latest.Title, expected.Title, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(latest.Artist, expected.Artist, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                bool sent = await Task.Run(
                    () => KuwoClientControls.Invoke(command, expected, linked.Token),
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
        CancellationToken cancellationToken = default)
    {
        var expected = _currentSnapshot;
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
                var latest = _currentSnapshot;
                if (_isDisposed || _nativeActive || latest is null || stillSelected?.Invoke() == false ||
                    !string.Equals(latest.Title, expected.Title, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(latest.Artist, expected.Artist, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                double duration = latest.Duration > 0 ? latest.Duration : snapshot.Duration;
                bool sought = await Task.Run(
                    () => KuwoClientControls.TrySeekAsync(expected, positionSeconds, duration, stillSelected, linked.Token),
                    linked.Token).ConfigureAwait(false);
                if (sought)
                {
                    SignalWake();
                }

                return sought;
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
        ClearArtworkCache();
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
        SetCachedArtwork(trackKey, artwork);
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
        var cancellation = Interlocked.Exchange(ref _cancellation, null);
        if (cancellation is null)
        {
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (LyricsCacheInvalidationPolicy.ShouldClearCache(e.PropertyName, e.ResetScope))
        {
            CancelLyricsLookup();
            _lyricsCache.Clear();
            SignalWake();
        }

        if (e.PropertyName == nameof(AppSettings.SmtcSourceFilter) ||
            e.ResetScope is SettingsResetScope.ExtraFeatures or SettingsResetScope.All)
        {
            SignalWake();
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
                    reading = KuwoClientControls.Read(token);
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

                if (_isDisposed || _nativeActive || _pruneLevel >= MemoryPruneLevel.DisplayOff)
                {
                    break;
                }

                if (reading is not null)
                {
                    PublishReading(reading, DateTimeOffset.UtcNow, token);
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

    private void PublishReading(KuwoPlayerReading reading, DateTimeOffset sampledAt, CancellationToken token)
    {
        var trackKey = $"{reading.Title}\u001f{reading.Artist}";
        bool trackChanged = !string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal);
        if (trackChanged)
        {
            _currentTrackKey = trackKey;
            _version++;
            CancelLyricsLookup();
        }

        int version = _version;
        bool hasCachedArtwork = TryGetCachedArtwork(trackKey, out var artwork);
        bool hasCachedLyrics = _lyricsCache.TryGetValue(trackKey, out var lyrics);
        if (!hasCachedLyrics && _lyricsLookup is not null && !trackChanged)
        {
            lyrics = _currentSnapshot?.Lyrics;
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

        if (isPlaying || _currentSnapshot is null ||
            snapshot != (_currentSnapshot with { TimelineUpdatedAt = snapshot.TimelineUpdatedAt }))
        {
            PublishSnapshot(snapshot);
        }

        var artworkService = ResolveOnlineArtworkService();
        if (artworkService is not null && !hasCachedArtwork && _pendingArtwork.TryAdd(trackKey, 0))
        {
            _ = LoadArtworkAsync(artworkService, trackKey, reading, version, token);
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
                .GetArtworkAsync(reading.Title, reading.Artist, album: null, token)
                .ConfigureAwait(false);
            if (!_isDisposed && !_nativeActive && version == _version &&
                string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
            {
                SetCachedArtwork(trackKey, image);
                if (image is not null && _currentSnapshot is { } current)
                {
                    PublishSnapshot(current with { Artwork = image });
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (!_isDisposed && !_nativeActive && version == _version &&
                string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
            {
                SetCachedArtwork(trackKey, null);
            }
        }
        finally
        {
            _pendingArtwork.TryRemove(trackKey, out _);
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
            if (IsCurrentLookup() && _currentSnapshot is { } current && !ReferenceEquals(result, current.Lyrics))
            {
                PublishSnapshot(current with { Lyrics = result });
            }
        }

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
                ArtistSeparators: settings.LyricsArtistSeparators.Separators);

            var result = await _lyricsService!.GetLyricsAsync(request, lookup.Token, ShowLyrics).ConfigureAwait(false);
            if (!IsCurrentLookup())
            {
                return;
            }

            _lyricsCache.Set(trackKey, result);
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
            if (IsCurrentLookup())
            {
                _lyricsCache.Set(trackKey, _currentSnapshot?.Lyrics);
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
        ClearArtworkCache();
        _lyricsCache.Clear();
        if (_currentTrackKey is not null || _currentSnapshot is not null)
        {
            _currentTrackKey = null;
            CancelLyricsLookup();
            PublishSnapshot(null);
        }
    }

    private bool TryGetCachedArtwork(string key, out ImageSource? artwork)
    {
        lock (_artworkCacheGate)
        {
            if (_artworkCache is not null && _artworkCache.TryGetValue(key, out artwork))
            {
                return true;
            }
        }

        artwork = null;
        return false;
    }

    private void SetCachedArtwork(string key, ImageSource? artwork)
    {
        if (_isDisposed || _nativeActive)
        {
            return;
        }

        lock (_artworkCacheGate)
        {
            (_artworkCache ??= new LruCache<string, ImageSource?>(ArtworkCacheCapacity)).Set(key, artwork);
        }
    }

    private void ClearArtworkCache()
    {
        lock (_artworkCacheGate)
        {
            _artworkCache?.Clear();
            _artworkCache = null;
        }
    }

    private void TrimArtworkCache(string activeKey)
    {
        lock (_artworkCacheGate)
        {
            if (_artworkCache is null)
            {
                return;
            }

            if (_artworkCache.TryGetValue(activeKey, out _))
            {
                _artworkCache.TrimToCount(1);
            }
            else
            {
                _artworkCache.Clear();
                _artworkCache = null;
            }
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

    private void PublishSnapshot(MediaSnapshot? snapshot)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (_hasReportedAvailability && snapshot is null && _currentSnapshot is null)
        {
            return;
        }

        _hasReportedAvailability = true;
        _currentSnapshot = snapshot;
        _dispatcher.BeginInvoke(
            () => SnapshotChanged?.Invoke(this, snapshot),
            DispatcherPriority.Background);
    }
}
