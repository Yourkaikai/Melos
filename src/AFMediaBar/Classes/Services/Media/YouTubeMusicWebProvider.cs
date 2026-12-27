using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 浏览器未暴露专用音乐 SMTC 会话时，为已核验的 YouTube Music 标签页提供来源、封面、歌词与曲末恢复，并响应后台内存与休眠剪枝。
/// Verified source for a YouTube Music web tab when its browser lacks a dedicated music SMTC session,
/// including verified artwork enrichment, lyrics lookup, end-of-track stall recovery, and memory pruning.
/// </summary>
internal sealed class YouTubeMusicWebProvider : IControllableMediaSourceProvider, IMemoryPrunable, IPanelIdleMemoryPrunable
{
    private const int ActiveDiscoveryCooldownMilliseconds = 5_000;
    private const int IdleDiscoveryCooldownMilliseconds = 15_000;
    private const int ActivityDiscoveryFloorMilliseconds = 600;
    private const int PostDisconnectRecoveryWindowMilliseconds = 15_000;
    private const int ArtworkCacheCapacity = 4;

    private readonly record struct CachedWebArtwork(ImageSource? Image, int Hash);

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(YouTubeMusicWebPollPolicy.ActivePollMilliseconds)
    };
    private readonly DispatcherTimer _stallRecoveryTimer = new(DispatcherPriority.Background);
    private readonly CancellationTokenSource _stop = new();
    private readonly MediaSessionCatalog? _catalog;
    private readonly LyricsService? _lyricsService;
    private readonly OnlineArtworkService? _onlineArtworkService;
    private readonly object _artworkCacheGate = new();
    private LruCache<string, CachedWebArtwork>? _artworkCache;
    private CancellationTokenSource? _artworkLookup;
    private string? _artworkTrackKey;
    private ImageSource? _currentArtwork;
    private int _currentArtworkHash;
    private int _artworkAttempts;
    private long _nextArtworkRetryTick;
    private readonly Func<YouTubeMusicPage, CancellationToken, Task<(ImageSource? Image, int Hash)>>? _artworkLoaderOverride;

    private const int MaxArtworkAttemptsPerTrack = 2;
    private const int ArtworkRetryCooldownMilliseconds = 2_000;

    private YouTubeMusicPage? _page;
    private bool _reading;
    private bool _recheckRequested;
    private bool _selected;
    private volatile bool _disposed;
    private bool _prunedSuspended;
    private bool _idlePruned;
    private long _nextDiscovery;
    private long _lastDiscoveryStartTick;
    private long _nullHoldStartedTick;
    private string? _recentDisconnectedBrowser;
    private long _recentDisconnectUntilTick;
    private DateTimeOffset _lastClockProgressUtc;
    private string? _suppressedStalledRawSignature;
    private string? _dismissedStalledRawSignature;

    private MediaSnapshotBuilder? _lyrics;
    private bool _lyricRefreshQueued;
    private bool _artworkRefreshQueued;
    private bool _refreshArtwork;

    public YouTubeMusicWebProvider(
        MediaSessionCatalog? catalog = null,
        LyricsService? lyricsService = null,
        OnlineArtworkService? onlineArtworkService = null)
    {
        _catalog = catalog;
        _lyricsService = lyricsService;
        _onlineArtworkService = onlineArtworkService;
        _timer.Tick += PollSelected;
        _stallRecoveryTimer.Tick += OnStallRecoveryTick;
    }

    internal YouTubeMusicWebProvider(
        MediaSessionCatalog? catalog,
        LyricsService? lyricsService,
        OnlineArtworkService? onlineArtworkService,
        Func<YouTubeMusicPage, CancellationToken, Task<(ImageSource? Image, int Hash)>>? artworkLoaderOverride)
        : this(catalog, lyricsService, onlineArtworkService)
    {
        _artworkLoaderOverride = artworkLoaderOverride;
    }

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

    internal void SetPageForTesting(YouTubeMusicPage? page, bool selected = true)
    {
        if (!YouTubeMusicWebPollPolicy.IsSameRecording(_page, page))
        {
            ResetCurrentArtworkState();
        }
        _page = page;
        _selected = selected;
        _lastClockProgressUtc = page?.Track.TimelineUpdatedAt ?? default;
    }

    internal void ApplyReadResultForTesting(
        YouTubeMusicPage? next,
        IReadOnlyList<BrowserSmtcSnapshot>? browserSmtc,
        DateTimeOffset completedAt,
        bool isDiscovery = false)
    {
        var previous = isDiscovery ? null : _page;
        ApplyReadResult(previous, next, browserSmtc, completedAt);
    }

    // Standalone browser snapshots do not go through the SMTC snapshot builder.
    // Keep a separate lookup lane for both lyrics and verified artwork so a blank SMTC refresh cannot cancel a verified tab's request.
    internal MediaSnapshot EnrichSelectedSnapshot(MediaSnapshot snapshot)
    {
        if (_disposed || !_selected || _prunedSuspended ||
            _page is not { } page || !ReferenceEquals(page.Track, snapshot))
        {
            return snapshot;
        }

        if (snapshot.Lyrics is null && _lyricsService is not null)
        {
            if (_lyrics is null)
            {
                _lyrics = new MediaSnapshotBuilder(_lyricsService);
                _lyrics.EnrichmentCompleted += OnLyricsReady;
            }

            snapshot = EnrichPageLyrics(_lyrics, page);
        }

        if (snapshot.Artwork is null)
        {
            var artwork = GetOrRequestArtwork(page);
            if (artwork is not null)
            {
                snapshot = snapshot with { Artwork = artwork };
            }
        }

        return snapshot;
    }

    internal MediaSnapshot EnrichSelectedLyrics(MediaSnapshot snapshot) => EnrichSelectedSnapshot(snapshot);

    internal static MediaSnapshot EnrichPageLyrics(MediaSnapshotBuilder builder, YouTubeMusicPage page)
    {
        var snapshot = page.Track;
        var metadata = TrackMetadataNormalizer.NormalizeForEnrichment(snapshot.Title, snapshot.Artist, snapshot.SourceId, page.Album);
        var lyrics = builder.GetLyrics(page.VideoId, snapshot.SourceId, metadata.Title, metadata.Artist,
            page.Album, snapshot.Position, snapshot.Duration, waitingForTrack: false);
        return snapshot with { Lyrics = lyrics, LyricsAlbum = page.Album, NormalizeLyricsMetadata = true };
    }

    private ImageSource? GetOrRequestArtwork(YouTubeMusicPage page)
    {
        var key = YouTubeMusicWebPollPolicy.BuildTrackIdentity(page);
        if (!string.Equals(_artworkTrackKey, key, StringComparison.Ordinal))
        {
            // Immediately clear previous track's artwork before starting the new lookup to guarantee zero cross-track bleed.
            ResetCurrentArtworkState();
            _artworkTrackKey = key;
        }

        if (!_refreshArtwork && _currentArtwork is not null)
        {
            PromoteArtworkHash(_currentArtworkHash);
            return _currentArtwork;
        }

        if (!_refreshArtwork && TryGetCachedArtwork(key, out var cached))
        {
            _currentArtwork = cached.Image;
            _currentArtworkHash = cached.Hash;
            PromoteArtworkHash(cached.Hash);
            return cached.Image;
        }

        if (_artworkLookup is not null ||
            _artworkAttempts >= MaxArtworkAttemptsPerTrack ||
            Environment.TickCount64 < _nextArtworkRetryTick)
        {
            return _currentArtwork;
        }

        _refreshArtwork = false;
        _artworkAttempts++;
        var lookup = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _artworkLookup = lookup;
        _ = LoadArtworkAsync(key, page, lookup);
        return _currentArtwork;
    }

    private async Task LoadArtworkAsync(string key, YouTubeMusicPage page, CancellationTokenSource lookup)
    {
        var token = lookup.Token;
        var disposedFlag = 0;
        void DisposeLookupOnce()
        {
            if (Interlocked.Exchange(ref disposedFlag, 1) == 0)
            {
                lookup.Dispose();
            }
        }

        (ImageSource? Image, int Hash) loaded = default;
        try
        {
            loaded = _artworkLoaderOverride is not null
                ? await _artworkLoaderOverride(page, token).ConfigureAwait(false)
                : await ResolveVerifiedArtworkAsync(page, _catalog, _onlineArtworkService, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("YouTubeMusicWeb", $"Artwork lookup failed: {ex.GetType().Name}");
        }
        finally
        {
            var cancelled = token.IsCancellationRequested;
            if (!_disposed && !_timer.Dispatcher.HasShutdownStarted)
            {
                var operation = _timer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    try
                    {
                        var stillCurrent = ReferenceEquals(_artworkLookup, lookup);
                        if (stillCurrent)
                            _artworkLookup = null;

                        if (_disposed || cancelled || _prunedSuspended)
                            return;

                        // Cache non-null covers so returning to a recent recording is instant; null results stay retryable if SMTC artwork arrives slightly later.
                        if (stillCurrent && loaded.Image is not null)
                        {
                            SetCachedArtwork(key, new CachedWebArtwork(loaded.Image, loaded.Hash));
                        }

                        if (!stillCurrent || !_selected || _page is not { } activePage ||
                            !string.Equals(YouTubeMusicWebPollPolicy.BuildTrackIdentity(activePage), key, StringComparison.Ordinal))
                        {
                            return;
                        }

                        if (loaded.Image is not null)
                        {
                            _currentArtwork = loaded.Image;
                            _currentArtworkHash = loaded.Hash;
                            PromoteArtworkHash(loaded.Hash);
                            QueueArtworkPublish();
                        }
                        else
                        {
                            _nextArtworkRetryTick = Environment.TickCount64 + ArtworkRetryCooldownMilliseconds;
                        }
                    }
                    finally
                    {
                        DisposeLookupOnce();
                    }
                }));
                operation.Aborted += (_, _) => DisposeLookupOnce();
                if (operation.Status == DispatcherOperationStatus.Aborted)
                {
                    DisposeLookupOnce();
                }
            }
            else
            {
                DisposeLookupOnce();
            }
        }
    }

    internal static async Task<(ImageSource? Image, int Hash)> ResolveVerifiedArtworkAsync(
        YouTubeMusicPage page,
        MediaSessionCatalog? catalog,
        OnlineArtworkService? onlineArtworkService,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ImageSource? lowResFallback = null;
        int lowResHash = 0;

        // Tier 1: Matching browser SMTC thumbnail (exact official YTM square cover, zero extra network calls).
        if (catalog is not null && YouTubeMusicFavorite.TryGetWebBrowserName(page.Track.SourceId) is { } browserFamily)
        {
            var smtcSessions = await catalog.ReadBrowserSmtcSessionsAsync(browserFamily, cancellationToken).ConfigureAwait(false);
            var matched = smtcSessions.FirstOrDefault(sample =>
                sample.Thumbnail is not null && YouTubeMusicFavorite.MatchesSmtcTrack(page, sample));
            if (matched?.Thumbnail is { } thumbnail)
            {
                var (smtcImage, smtcHash) = await ArtworkLoader.ReadThumbnailAsync(thumbnail, cancellationToken).ConfigureAwait(false);
                if (smtcImage is not null)
                {
                    if (!OnlineArtworkService.NeedsResolutionUpgrade(smtcImage, ArtworkLoader.ResolveDecodePixelWidth()))
                    {
                        return (smtcImage, smtcHash);
                    }

                    lowResFallback = smtcImage;
                    lowResHash = smtcHash;
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Tier 2: Existing Melos online music artwork service (QQ Music / NetEase square covers).
        if (onlineArtworkService is not null && !string.IsNullOrWhiteSpace(page.Track.Title))
        {
            var normalized = TrackMetadataNormalizer.NormalizeForEnrichment(
                page.Track.Title, page.Track.Artist, page.Track.SourceId, page.Album);
            var queryTitle = string.IsNullOrWhiteSpace(normalized.Title) ? page.Track.Title : normalized.Title;
            var onlineImage = await onlineArtworkService
                .GetArtworkAsync(queryTitle, normalized.Artist, page.Album, cancellationToken)
                .ConfigureAwait(false);
            if (onlineImage is not null)
            {
                ArtworkLoader.TryGetThumbnailHash(onlineImage, out var onlineHash);
                return (onlineImage, onlineHash);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Tier 3: Validated YouTube videoId thumbnail fallback (16:9 mqdefault center-cropped to square, zero 4:3 letterbox bars).
        if (YouTubeMusicFavorite.TryBuildYouTubeThumbnailUrl(page.VideoId) is { } ytUrl)
        {
            var ytBitmap = await ArtworkLoader.GetImageFromUrlAsync(ytUrl, cancellationToken).ConfigureAwait(false);
            if (ytBitmap is not null)
            {
                ArtworkLoader.TryGetThumbnailHash(ytBitmap, out var ytHash);
                ImageSource finalImage = ytBitmap.PixelWidth != ytBitmap.PixelHeight
                    ? (ImageSource?)ArtworkLoader.CropToSquare(ytBitmap) ?? ytBitmap
                    : ytBitmap;
                return (finalImage, ytHash);
            }
        }

        return (lowResFallback, lowResHash);
    }

    private static void PromoteArtworkHash(int hash)
    {
        if (hash == 0)
            return;

        ArtworkLoader.SetCurrentHash(hash);
    }

    private void QueueArtworkPublish()
    {
        if (_disposed || _artworkRefreshQueued)
            return;

        _artworkRefreshQueued = true;
        _timer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _artworkRefreshQueued = false;
            if (!_disposed && _selected && !_prunedSuspended && _page is { } page)
                SnapshotChanged?.Invoke(this, page.Track);
        }));
    }

    private void OnLyricsReady()
    {
        if (_disposed || _lyricRefreshQueued) return;
        _lyricRefreshQueued = true;
        _timer.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _lyricRefreshQueued = false;
            if (!_disposed && _selected && !_prunedSuspended && _page is { } page)
                SnapshotChanged?.Invoke(this, page.Track);
        }));
    }

    public string ProviderKey => "provider:youtube-music-web";
    public string PrimarySourceId => _page?.Track.SourceId ?? "YouTubeMusic.Web";

    /// <summary>参与者名称，只用于诊断。/ Participant name, used for diagnostics only.</summary>
    public string PruneParticipantName => "youtube-music-web";

    public bool CanHandle(string sourceId) => sourceId.StartsWith(YouTubeMusicFavorite.WebSource, StringComparison.Ordinal);
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;
    internal event Action? StallRecoveryDue;
    internal YouTubeMusicPage? SelectedPage => _selected ? _page : null;
    internal TimeSpan CurrentPollIntervalForTesting => _timer.Interval;

    internal bool IsTrackingBrowser(string? browserFamily) =>
        _selected && _page is { } page &&
        string.Equals(YouTubeMusicFavorite.TryGetWebBrowserName(page.Track.SourceId), browserFamily, StringComparison.OrdinalIgnoreCase);

    internal bool IsRecentDisconnectedBrowser(string? browserFamily) =>
        !string.IsNullOrWhiteSpace(browserFamily) &&
        _recentDisconnectedBrowser is not null &&
        Environment.TickCount64 <= _recentDisconnectUntilTick &&
        string.Equals(_recentDisconnectedBrowser, browserFamily, StringComparison.OrdinalIgnoreCase);

    public void Start() { }
    public void UpdateSessionSnapshot(MediaSnapshot snapshot) { }
    public void ForceRefreshNow()
    {
        if (!_prunedSuspended)
        {
            _dismissedStalledRawSignature = null;
            _nextDiscovery = 0;
        }
    }

    /// <summary>
    /// 当受支持浏览器触发 SMTC 切歌或播放状态事件时，立即唤醒当前已选中的 YouTube Music 网页轮询或清除发现冷却。
    /// Wakes the active YouTube Music web poller immediately (or clears discovery cooldown) when a supported browser raises an SMTC track/state change.
    /// </summary>
    // Only a metadata event bypasses an existing cover. State/timeline ticks must never trigger network lookups.
    internal void RefreshBrowserCover()
    {
        if (!_selected || _page is null || _disposed || _prunedSuspended) return;
        CancelArtworkLookup();
        _artworkAttempts = 0;
        _nextArtworkRetryTick = 0;
        _refreshArtwork = true;
        QueueArtworkPublish();
    }

    internal void NotifyBrowserActivity(string? browserFamily, bool allowCooldownClear = true, bool metadataChanged = false)
    {
        if (_disposed || _prunedSuspended || string.IsNullOrWhiteSpace(browserFamily) ||
            !YouTubeMusicFavorite.WebBrowsers.Contains(browserFamily, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        if (_selected && IsTrackingBrowser(browserFamily))
        {
            // Browser SMTC metadata often populates Thumbnail slightly after title change; allow one fresh artwork check if still missing.
            if (metadataChanged) RefreshBrowserCover();
            else if (_currentArtwork is null && _artworkLookup is null && _artworkAttempts < MaxArtworkAttemptsPerTrack)
            {
                _nextArtworkRetryTick = 0;
                QueueArtworkPublish();
            }

            if (_reading)
            {
                _recheckRequested = true;
                return;
            }

            ReadAsync(discover: null);
            return;
        }

        if (!_selected && allowCooldownClear)
        {
            // Only bypass the normal 5s/15s/tier-scaled discovery cooldown during the short recovery window
            // right after a YouTube Music session in this browser disconnected, preventing ordinary video tabs
            // from turning browser SMTC traffic into 600ms UIA scans.
            var nowTick = Environment.TickCount64;
            if (IsRecentDisconnectedBrowser(browserFamily) &&
                (_lastDiscoveryStartTick == 0 || nowTick - _lastDiscoveryStartTick >= ActivityDiscoveryFloorMilliseconds))
            {
                _nextDiscovery = 0;
            }
        }
    }

    /// <summary>
    /// 按剪枝档位放慢或彻底暂停 Chromium UI Automation 标签页遍历，并在 Idle 以上清理封面与歌词缓存。
    /// Slows down or suspends Chromium UI Automation tab walks according to the background prune level,
    /// releasing artwork and lyrics caches at Idle and above.
    /// </summary>
    /// <param name="level">目标剪枝档位。/ Target memory-prune level.</param>
    void IPanelIdleMemoryPrunable.PruneAfterPanelIdle()
    {
        if (_disposed) return;
        _lyrics?.PruneStandaloneLyrics(suspended: false);
        ClearArtworkCache();
    }

    public void Prune(MemoryPruneLevel level)
    {
        if (_disposed)
            return;

        var wasSuspended = _prunedSuspended;
        _prunedSuspended = level >= MemoryPruneLevel.DisplayOff;
        _idlePruned = level == MemoryPruneLevel.Idle;

        if (_prunedSuspended)
        {
            _timer.Stop();
            _stallRecoveryTimer.Stop();
            _lyrics?.PruneStandaloneLyrics(suspended: true);
            _suppressedStalledRawSignature = null;
            _dismissedStalledRawSignature = null;
            _nullHoldStartedTick = 0;
            ClearRecentDisconnect();
            ResetCurrentArtworkState();
            ClearArtworkCache();
            _nextDiscovery = long.MaxValue;
            return;
        }

        if (_idlePruned)
        {
            _lyrics?.PruneStandaloneLyrics(suspended: false);
            ClearArtworkCache();
        }

        UpdateTimerInterval();

        if (wasSuspended)
        {
            _nextDiscovery = 0;
            if (_selected && _page is not null) QueueArtworkPublish();
            else ScheduleRecovery(500);
        }

        if (_selected && !_timer.IsEnabled)
            _timer.Start();
    }

    internal void SetSelected(bool selected)
    {
        if (_selected && !selected)
        {
            _lyrics?.ResetSelectedLyrics();
            ResetCurrentArtworkState();
            _recheckRequested = false;
            _nullHoldStartedTick = 0;
            _suppressedStalledRawSignature = null;
        }

        _selected = selected;
        if (selected && !_disposed && !_prunedSuspended)
        {
            _stallRecoveryTimer.Stop();
            ClearRecentDisconnect();
            UpdateTimerInterval();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    internal bool CanAutoConnect(MediaSnapshot snapshot, MediaSnapshot previous, SmtcSourceFilterSettings filter) =>
        _page is { } page && ReferenceEquals(page.Track, snapshot) &&
        IsEligibleFallback(snapshot, previous, filter);

    internal static bool IsEligibleFallback(MediaSnapshot snapshot, MediaSnapshot previous, SmtcSourceFilterSettings filter) =>
        snapshot.IsConnected && snapshot.SourceId.StartsWith(YouTubeMusicFavorite.WebSource, StringComparison.Ordinal) &&
        MediaSourceFilterPolicy.IsAllowed(snapshot.SourceId, filter) &&
        (snapshot.IsPlaying || (previous.IsConnected &&
            string.Equals(previous.SourceId, snapshot.SourceId, StringComparison.OrdinalIgnoreCase)));

    internal bool CanDiscover =>
        !_reading && !_selected && !_disposed && !_prunedSuspended && Environment.TickCount64 >= _nextDiscovery;

    internal void Discover(IEnumerable<string> nativeIds, IReadOnlySet<string>? playingBrowsers = null)
    {
        if (!CanDiscover) return;
        double multiplier = Math.Max(1.0, HardwarePerformanceTierPolicy.CurrentBudget.MediaPollIntervalMultiplier);
        int baseCooldown = _idlePruned ? IdleDiscoveryCooldownMilliseconds : ActiveDiscoveryCooldownMilliseconds;
        var nowTick = Environment.TickCount64;
        _lastDiscoveryStartTick = nowTick;
        _nextDiscovery = nowTick + (long)Math.Round(baseCooldown * multiplier);
        var occupied = nativeIds.Where(YouTubeMusicFavorite.IsYouTubeMusicSource)
            .SelectMany(YouTubeMusicFavorite.BrowserProcesses).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var filter = SettingsManager.Current.SmtcSourceFilter;
        var candidates = YouTubeMusicFavorite.WebBrowsers.Where(name => !occupied.Contains(name) &&
            (playingBrowsers is null || playingBrowsers.Contains(name)) &&
            MediaSourceFilterPolicy.IsAllowed(YouTubeMusicFavorite.WebSource + name, filter)).ToArray();
        if (playingBrowsers is null || candidates.Length != 0)
            ReadAsync(candidates);
    }

    private void UpdateTimerInterval()
    {
        var interval = YouTubeMusicWebPollPolicy.ResolvePollInterval(
            _page,
            _idlePruned,
            HardwarePerformanceTierPolicy.CurrentBudget.MediaPollIntervalMultiplier,
            DateTimeOffset.UtcNow,
            holdingNullTransition: _nullHoldStartedTick != 0);
        if (_timer.Interval != interval)
            _timer.Interval = interval;
    }

    internal void RunPollTickForTesting() => PollSelected(this, EventArgs.Empty);

    private void ClearRecentDisconnect()
    {
        _recentDisconnectedBrowser = null;
        _recentDisconnectUntilTick = 0;
    }

    private void NoteRecentDisconnect(string? sourceId)
    {
        var browser = YouTubeMusicFavorite.TryGetWebBrowserName(sourceId);
        if (browser is null)
            return;

        _recentDisconnectedBrowser = browser;
        _recentDisconnectUntilTick = Environment.TickCount64 + PostDisconnectRecoveryWindowMilliseconds;
    }

    private void OnStallRecoveryTick(object? sender, EventArgs e)
    {
        _stallRecoveryTimer.Stop();
        if (_disposed || _prunedSuspended || _selected) return;
        if (!CanDiscover)
        {
            // Another discovery may have extended the cooldown or still be reading.
            ScheduleRecovery(Math.Max(500, _nextDiscovery - Environment.TickCount64 + 100));
            return;
        }
        StallRecoveryDue?.Invoke();
    }

    private void ScheduleRecovery(long delay)
    {
        if (_disposed || _prunedSuspended) return;
        _stallRecoveryTimer.Stop();
        _stallRecoveryTimer.Interval = TimeSpan.FromMilliseconds(delay);
        _stallRecoveryTimer.Start();
    }

    private void PollSelected(object? sender, EventArgs e)
    {
        if (_disposed || _prunedSuspended || _page is null)
            return;

        UpdateTimerInterval();
        if (!_reading)
            ReadAsync(null);
    }

    internal static MediaSnapshot? GetEgoDiscoveryTrack(IReadOnlyList<BrowserSmtcSnapshot> sessions)
    {
        // Paused siblings must not disqualify the only active tab. Multiple
        // active tabs still require an explicit identity, never pick one by order.
        if (sessions.Where(s => s.IsPlaying).Take(2).ToArray() is not [{ SourceId: "egolite" } active] ||
            string.IsNullOrWhiteSpace(active.Title) || string.IsNullOrWhiteSpace(active.Artist))
            return null;

        return MediaSnapshot.Disconnected with
        {
            SourceId = active.SourceId,
            IsPlaying = true,
            Title = active.Title,
            Artist = active.Artist,
            Duration = active.Duration, PlaybackRate = active.PlaybackRate
        };
    }

    private async void ReadAsync(string[]? discover)
    {
        if (_disposed) return;
        _reading = true;
        var previous = _page;
        var lastProgressBeforeRead = _lastClockProgressUtc;
        var now = DateTimeOffset.UtcNow;
        var forceRebind = discover is null && previous is not null &&
            (YouTubeMusicWebPollPolicy.IsClockStalled(previous.Track, lastProgressBeforeRead, now) ||
             (!previous.Track.IsPlaying && _suppressedStalledRawSignature is not null));
        YouTubeMusicPage? next = null;
        IReadOnlyList<BrowserSmtcSnapshot>? browserSmtc = null;
        try
        {
            var token = _stop.Token;
            next = await Task.Run(() => discover is not null
                ? YouTubeMusicFavorite.FindPage(discover, null, token)
                : previous is null ? null : ReadSelectedPage(previous, forceRebind, token), token);

            // If cached Document returned an identical frozen reading while stalled, force one fresh window rebind immediately.
            if (discover is null && previous is not null && !forceRebind &&
                YouTubeMusicWebPollPolicy.ShouldForceDocumentRebind(previous, next, lastProgressBeforeRead, DateTimeOffset.UtcNow))
            {
                forceRebind = true;
                next = await Task.Run(() => ReadSelectedPage(previous, forceRebind: true, token), token);
            }

            // An Ego space can hide the tab title. Only inspect its own windows on a live, unambiguous music hint.
            if (next is null && _catalog is not null && (discover?.Contains("ego") == true || discover?.Contains("egolite") == true) &&
                GetEgoDiscoveryTrack(await _catalog.ReadBrowserSmtcSessionsAsync("ego", token)) is { } expected)
            {
                next = await Task.Run(() => YouTubeMusicFavorite.FindPage(discover.Where(b => b is "ego" or "egolite").ToArray(), expected, token), token);
                if (next is not { Track.IsPlaying: true }) next = null;
            }

            // Cross-check the same browser's live SMTC session only on stall, suppressed frozen sample, or null UIA read.
            if (_catalog is not null && (next ?? previous) is { } activePage &&
                (next is null || previous is null || !YouTubeMusicWebPollPolicy.IsSameRecording(previous, next) ||
                 YouTubeMusicWebPollPolicy.ShouldCheckBrowserClock(previous, next,
                     _suppressedStalledRawSignature, lastProgressBeforeRead, DateTimeOffset.UtcNow)) &&
                YouTubeMusicFavorite.TryGetWebBrowserName(activePage.Track.SourceId) is { } browserFamily)
            {
                browserSmtc = await _catalog.ReadBrowserSmtcSessionsAsync(MediaSourceKindPolicy.GetBrowserFamily(browserFamily) ?? browserFamily, token);
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException
            or OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("YouTubeMusicWeb", $"Read failed: {ex.GetType().Name}");
        }
        finally { _reading = false; }

        if (_disposed || _prunedSuspended) return;
        ApplyReadResult(previous, next, browserSmtc, DateTimeOffset.UtcNow);
    }

    private void ApplyReadResult(
        YouTubeMusicPage? previous,
        YouTubeMusicPage? next,
        IReadOnlyList<BrowserSmtcSnapshot>? browserSmtc,
        DateTimeOffset completedAt)
    {
        if (completedAt < _lastClockProgressUtc) _lastClockProgressUtc = completedAt;
        if (next is not null)
        {
            if (previous is { VideoId.Length: > 0 } && next.VideoId.Length == 0 &&
                previous.Window == next.Window && previous.Track.SourceId == next.Track.SourceId &&
                !RecordingAlbum.Conflicts(previous.Album, next.Album) &&
                YouTubeMusicFavorite.MatchesTrack(next.Track, next.Artists, previous.Track))
                next = next with { VideoId = previous.VideoId };
            var match = browserSmtc?.FirstOrDefault(m => YouTubeMusicFavorite.MatchesSmtcTrack(next, m));
            if (match is not null || YouTubeMusicWebPollPolicy.IsSameRecording(previous, next))
                next = next with { Track = next.Track with { PlaybackRate = match?.PlaybackRate ?? previous!.Track.PlaybackRate } };
        }
        if (next is null && _selected && previous is not null)
        {
            var nowTick = Environment.TickCount64;
            if (_nullHoldStartedTick == 0)
                _nullHoldStartedTick = nowTick;

            if (YouTubeMusicWebPollPolicy.ShouldHoldNullRead(previous, browserSmtc, nowTick - _nullHoldStartedTick))
            {
                UpdateTimerInterval();
                ScheduleDeferredRecheckIfNeeded();
                return;
            }
        }

        if (next is not null)
        {
            _nullHoldStartedTick = 0;
        }

        if (next is null && previous is null)
        {
            ScheduleDeferredRecheckIfNeeded();
            return;
        }

        if (next is null)
        {
            _page = null;
            _nullHoldStartedTick = 0;
            _lastClockProgressUtc = default;
            _suppressedStalledRawSignature = null;
            NoteRecentDisconnect(previous?.Track.SourceId);
            if (_recentDisconnectedBrowser is not null) ScheduleRecovery(2500);
            // Allow immediate re-discovery when track #2 finishes loading or user returns to the tab.
            _nextDiscovery = 0;
            ResetCurrentArtworkState();
            SnapshotChanged?.Invoke(this, null);
            ScheduleDeferredRecheckIfNeeded();
            return;
        }

        // Ignore the exact frozen UIA sample previously dismissed by ClearStalePage across both Discover and Poll paths
        // so a stale background/detached tab cannot trigger a 2.5s disconnect <-> reconnect flicker loop.
        if (YouTubeMusicWebPollPolicy.IsDismissedStalledSample(next, _dismissedStalledRawSignature))
        {
            ScheduleDeferredRecheckIfNeeded();
            return;
        }

        _dismissedStalledRawSignature = null;

        // Keep the last verified correction while the document repeats exactly the
        // same frozen sample, including when SMTC moved forward or looped to zero.
        var suppressed = YouTubeMusicWebPollPolicy.IsSuppressedStalledSample(next, _suppressedStalledRawSignature);
        if (previous is not null && (suppressed || !YouTubeMusicWebPollPolicy.HasTrackOrClockChanged(previous, next)))
        {
            var stallResolution = YouTubeMusicWebPollPolicy.ResolveStalledSnapshot(
                next with { Track = previous.Track },
                browserSmtc,
                _lastClockProgressUtc,
                completedAt,
                suppressed);

            switch (stallResolution.Kind)
            {
                case YouTubeMusicStallResolutionKind.ClearStalePage:
                    DismissStalledPage(next);
                    ScheduleDeferredRecheckIfNeeded();
                    return;

                case YouTubeMusicStallResolutionKind.PublishUpdated when stallResolution.UpdatedTrack is { } updated:
                    if (stallResolution.ClockAdvanced)
                        _lastClockProgressUtc = completedAt;
                    _suppressedStalledRawSignature = YouTubeMusicWebPollPolicy.BuildRawSampleSignature(next);
                    _page = next with { Track = updated };
                    UpdateTimerInterval();
                    SnapshotChanged?.Invoke(this, updated);
                    ScheduleDeferredRecheckIfNeeded();
                    return;

                default:
                    // Keep the verified snapshot identity in sync with the last published provider sample.
                    _page = next with { Track = previous.Track };
                    UpdateTimerInterval();
                    ScheduleDeferredRecheckIfNeeded();
                    return;
            }
        }

        _suppressedStalledRawSignature = null;
        // Clear old artwork immediately on recording change so the outgoing cover never bleeds onto the incoming track.
        if (!YouTubeMusicWebPollPolicy.IsSameRecording(previous, next))
        {
            ResetCurrentArtworkState();
        }

        _page = next;
        _nullHoldStartedTick = 0;
        _stallRecoveryTimer.Stop();
        ClearRecentDisconnect();
        _lastClockProgressUtc = completedAt;
        UpdateTimerInterval();
        SnapshotChanged?.Invoke(this, next.Track);
        ScheduleDeferredRecheckIfNeeded();
    }

    private void DismissStalledPage(YouTubeMusicPage frozenSample)
    {
        _page = null;
        _nullHoldStartedTick = 0;
        _lastClockProgressUtc = default;
        _suppressedStalledRawSignature = null;
        _dismissedStalledRawSignature = YouTubeMusicWebPollPolicy.BuildRawSampleSignature(frozenSample);
        NoteRecentDisconnect(frozenSample.Track.SourceId);
        double multiplier = Math.Max(1.0, HardwarePerformanceTierPolicy.CurrentBudget.MediaPollIntervalMultiplier);
        int baseCooldown = _idlePruned ? IdleDiscoveryCooldownMilliseconds : ActiveDiscoveryCooldownMilliseconds;
        long cooldownMs = (long)Math.Round(baseCooldown * multiplier);
        _nextDiscovery = Environment.TickCount64 + cooldownMs;
        // Song B's SMTC metadata event can arrive before the 2.5s stall window expires; schedule one non-repeating
        // recovery probe after the cooldown so Song B can self-heal once Chromium updates the DOM.
        if (!_disposed && !_prunedSuspended && _recentDisconnectedBrowser is not null)
        {
            ScheduleRecovery(cooldownMs + 100);
        }
        ResetCurrentArtworkState();
        SnapshotChanged?.Invoke(this, null);
    }

    private void ScheduleDeferredRecheckIfNeeded()
    {
        if (!_recheckRequested || _disposed || _prunedSuspended)
            return;

        _recheckRequested = false;
        if (_selected && _page is not null && !_reading)
            ReadAsync(discover: null);
    }

    private static YouTubeMusicPage? ReadSelectedPage(
        YouTubeMusicPage previous,
        bool forceRebind,
        CancellationToken token)
    {
        if (!forceRebind)
        {
            try
            {
                var current = YouTubeMusicFavorite.ReadPage(previous.Document, previous.Track.SourceId, previous.Window);
                if (current is not null)
                    return current;
            }
            catch (Exception ex) when (YouTubeMusicFavorite.IsUnavailable(ex))
            {
                // Chromium replaced or invalidated the accessible Document during track transition or tab focus change.
            }
        }

        var browsers = YouTubeMusicFavorite.BrowserProcesses(previous.Track.SourceId);
        // Rebind to the verified music.youtube.com tab in the same browser window first without rejecting a newly advanced track/VideoId.
        var rebound = YouTubeMusicFavorite.FindPage(browsers, expected: null, token, onlyWindow: previous.Window);
        if (rebound is not null)
            return rebound;

        // If the tab moved to another window of the same browser, re-verify across that browser's visible windows.
        return YouTubeMusicFavorite.FindPage(browsers, expected: null, token, onlyWindow: 0);
    }

    public async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default)
    {
        if (!_selected || _page is not { } page || _disposed) return false;
        try { return await Task.Run(() => YouTubeMusicFavorite.Transport(page, command), cancellationToken); }
        catch (Exception ex) when (YouTubeMusicFavorite.IsUnavailable(ex)) { return false; }
    }

    public Task<bool> TrySeekAsync(MediaSnapshot track, double positionSeconds, Func<bool>? stillSelected = null,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    private bool TryGetCachedArtwork(string key, out CachedWebArtwork artwork)
    {
        lock (_artworkCacheGate)
        {
            if (_artworkCache is not null && _artworkCache.TryGetValue(key, out artwork))
                return true;
        }

        artwork = default;
        return false;
    }

    private void SetCachedArtwork(string key, CachedWebArtwork artwork)
    {
        lock (_artworkCacheGate)
        {
            (_artworkCache ??= new LruCache<string, CachedWebArtwork>(ArtworkCacheCapacity)).Set(key, artwork);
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

    private void ResetCurrentArtworkState()
    {
        CancelArtworkLookup();
        _refreshArtwork = false;
        _artworkTrackKey = null;
        _currentArtwork = null;
        _currentArtworkHash = 0;
        _artworkAttempts = 0;
        _nextArtworkRetryTick = 0;
    }

    private void CancelArtworkLookup()
    {
        var pending = _artworkLookup;
        _artworkLookup = null;
        if (pending is null)
            return;

        try
        {
            pending.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= PollSelected;
        _stallRecoveryTimer.Stop();
        _stallRecoveryTimer.Tick -= OnStallRecoveryTick;
        _nullHoldStartedTick = 0;
        ClearRecentDisconnect();
        _suppressedStalledRawSignature = null;
        _dismissedStalledRawSignature = null;
        ResetCurrentArtworkState();
        ClearArtworkCache();
        if (_lyrics is not null)
        {
            _lyrics.EnrichmentCompleted -= OnLyricsReady;
            _lyrics.DisposeStandaloneLyrics();
        }
        _stop.Cancel();
        _stop.Dispose();
    }
}
