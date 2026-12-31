using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using Windows.Media.Control;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 从选中的 SMTC 会话构建统一媒体快照，并异步补充歌词。
/// Builds the unified media snapshot from a selected SMTC session and enriches it with lyrics asynchronously.
/// </summary>
public sealed class MediaSnapshotBuilder : IMemoryPrunable, IPanelIdleMemoryPrunable
{
    /// <summary>
    /// 无法识别来源时的回退名称，按快照构建时的语言取值：它不能是常量，否则切换语言后来源名会停在启动时的语言上。
    /// Fallback name for an unrecognized source, read while the snapshot is built: it cannot be a constant, because a
    /// language switch would otherwise leave the source name in the language the application started in.
    /// </summary>
    private static string UnknownSourceName => Translations.Get("Service.MediaSource.Unknown");

    private const int ArtworkCacheCapacity = 4;
    private static readonly TimeSpan OnlineArtworkMissCooldown = TimeSpan.FromSeconds(15);

    private readonly LyricsService _lyricsService;
    private readonly Func<string, string, string?, CancellationToken, Task<BitmapImage?>> _getOnlineArtwork;
    private readonly LyricsCache _lyricsCache = new();
    private readonly object _artworkCacheGate = new();
    private LruCache<string, ImageSource?>? _artworkCache;
    private readonly Dictionary<string, long> _onlineArtworkMissUntil = new(StringComparer.Ordinal);
    private CancellationTokenSource? _lyricsLookup;
    private sealed record ArtworkLookup(string Key, CancellationTokenSource Cancellation);
    private ArtworkLookup? _onlineArtworkLookup;
    private CancellationTokenSource? _smtcArtworkLookup;
    private object? _loadingArtworkProperties;
    private string? _lastSmtcArtworkIdentity;
    private string? _lastSmtcAlbumTitle;
    private ImageSource? _lastSmtcArtwork;
    private LyricsResult? _lyricPreview;
    private LyricsResult? _spotifyContinuation;
    private string? _selectedLyricsSessionId;
    private LyricsRequest? _selectedLyricsRequest;
    private readonly HashSet<(string Key, int Generation)> _scheduledDelayedLyrics = [];
    private string? _selectedLyricsKey;
    internal QQMusicTrackTimeline QQTimeline { get; } = new();
    private readonly AppleMusicTimeline _appleMusicTimeline = new();

    /// <summary>
    /// 缓存代次：设置变化清空缓存时自增，让仍在飞行中的取词结果写不回来（否则它会把按旧设置取到的歌词塞进新缓存）。
    /// Cache generation: incremented when a settings change clears the cache, so a retrieval still in flight cannot write back
    /// (otherwise it would push lyrics fetched under the old settings into the new cache).
    /// </summary>
    private int _lyricsCacheGeneration;

    public event Action? EnrichmentCompleted;

    /// <summary>参与者名称，只用于诊断。/ Participant name, used for diagnostics only.</summary>
    public string PruneParticipantName => "lyrics-cache";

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
    internal SpwLyricsSubscription? SpwLyrics { get; set; }

    internal void StopSupersededSaltLookup()
    {
        if (_lyricsLookup is not null && _selectedLyricsRequest is { } request &&
            SpwLyrics?.ReplacesLookup(request) == true)
            CancelLyricsLookup();
    }
    internal bool HasInFlightSmtcArtworkRead => _smtcArtworkLookup is not null;
    internal SemaphoreSlim SmtcArtworkGate => _thumbnailReaders.Values.FirstOrDefault() ?? _firstThumbnailReader;
    private readonly SemaphoreSlim _firstThumbnailReader = new(1, 1);

    /// <summary>
    /// 丢开歌词缓存。空闲档位就做这件事：此时既没有在播的媒体、用户也已经离开，缓存的歌词文本与解析结果只会占着内存，
    /// 而重新取回它们的代价只是一次网络请求，发生在用户真的回来播放之后。
    /// Drops the lyric cache. This is the whole job at the idle level: nothing is playing and the user is gone, so cached lyric text and parse
    /// results only occupy memory, while fetching them again costs one network request that happens after the user is genuinely back.
    ///
    /// 代次自增与设置变化时一致：仍在飞行中的取词结果会因此被丢弃，而不是把剪枝前的歌词写回新缓存。
    /// The generation is bumped exactly as a settings change does, so a retrieval still in flight is discarded instead of writing pre-prune lyrics
    /// back into the fresh cache.
    /// </summary>
    /// <param name="level">目标档位。/ The target level.</param>
    public void Prune(MemoryPruneLevel level)
    {
        if (level < MemoryPruneLevel.Idle)
        {
            return;
        }

        CancelLyricsLookup();
        CancelOnlineArtworkLookup();
        _lyricsCache.Clear();
        _lyricsCacheGeneration++;
        ClearOnlineArtworkCache();
        ClearSmtcArtwork();

        // 封面缩略图与主色缓存也归本构建器管：它们是本类在构建快照时填进去的（见 Build），因此也由本类丢弃，
        // 而不是让某个"清理服务"隔着模块去动别人的静态缓存。
        // The thumbnail and dominant-color caches belong to this builder as well: this class fills them while building a snapshot (see Build), so it
        // drops them too, instead of some cleanup service reaching into another module's static cache.
        ArtworkLoader.ClearCache();
        BitmapHelper.ClearCache();
    }

    /// <inheritdoc />
    void IPanelIdleMemoryPrunable.PruneAfterPanelIdle() => PruneAfterPanelIdleCore();

    internal void PruneAfterPanelIdleCore()
    {
        bool hasActiveSession = _lastSmtcArtworkIdentity is not null || _selectedLyricsKey is not null;
        if (!hasActiveSession)
        {
            ClearOnlineArtworkCache();
            _lyricsCache.Clear();
            ArtworkLoader.ClearCache();
            BitmapHelper.ClearCache();
            return;
        }

        if (_selectedLyricsKey is { } activeLyricsKey)
        {
            _lyricsCache.TryGetValue(activeLyricsKey, out _);
            _lyricsCache.TrimToCount(1);
        }
        else
        {
            _lyricsCache.Clear();
        }

        TrimOnlineArtworkCache(maxEntries: 1);
        ArtworkLoader.TrimCacheToActive();
        BitmapHelper.TrimCacheToActive(ArtworkLoader.CurrentThumbnailHash);
    }

    /// <summary>
    /// 创建快照构建器，并使用歌词与在线封面服务执行与当前曲目版本绑定的异步补全。
    /// Creates the snapshot builder and uses the lyrics and online artwork services for asynchronous enrichment tied to the current track version.
    /// </summary>
    public MediaSnapshotBuilder(LyricsService lyricsService, OnlineArtworkService? onlineArtworkService = null)
        : this((onlineArtworkService ?? new OnlineArtworkService()).GetArtworkAsync, lyricsService)
    {
    }

    internal MediaSnapshotBuilder(Func<string, string, string?, CancellationToken, Task<BitmapImage?>> getOnlineArtwork,
        LyricsService lyricsService)
    {
        _lyricsService = lyricsService;
        _getOnlineArtwork = getOnlineArtwork;
        SettingsManager.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>
    /// 取词相关设置变化时清空缓存并立即重取当前曲目。
    /// Clears the cache and immediately refetches the current track after a retrieval-related settings change.
    /// </summary>
    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.SongLyricsChoices))
        {
            if (_lyricsCache.ConsumeChoiceChange(_selectedLyricsRequest) &&
                _selectedLyricsRequest is { } request && _selectedLyricsKey is { } key)
            {
                var restored = SongLyricsChoice.Match(SettingsManager.Current.SongLyricsChoices, request) is null;
                if (restored) CancelLyricsLookup();
                if (restored || _lyricsCache.TryGetValue(key, out _)) EnrichmentCompleted?.Invoke();
            }
            return;
        }
        if (!LyricsCacheInvalidationPolicy.ShouldClearCache(e.PropertyName, e.ResetScope))
        {
            return;
        }

        CancelLyricsLookup();
        _lyricsCache.Clear();
        _lyricsCacheGeneration++;
        EnrichmentCompleted?.Invoke();
    }

    /// <summary>
    /// 从一个稳定会话读取不可变媒体快照；异步封面或歌词结果通过补全事件另行发布。
    /// Builds an immutable media snapshot from a stable session; asynchronous artwork or lyrics results are published separately.
    /// </summary>
    public MediaSnapshot? Build(MediaSession? session, bool isStarted,
        GlobalSystemMediaTransportControlsSessionMediaProperties? songInfo,
        GlobalSystemMediaTransportControlsSession? freshControlSession = null,
        bool refreshArtwork = true, bool pendingNetEaseTrack = false) =>
        BuildCore(session, isStarted, songInfo, freshControlSession, refreshArtwork, pendingNetEaseTrack, null);

    internal MediaSnapshot? BuildCore(MediaSession? session, bool isStarted,
        GlobalSystemMediaTransportControlsSessionMediaProperties? songInfo,
        GlobalSystemMediaTransportControlsSession? freshControlSession, bool refreshArtwork,
        bool pendingNetEaseTrack, NativeMediaTransport.DisplayReadback? readback)
    {
        if (session is null || !isStarted)
        {
            _selectedLyricsKey = null;
            _selectedLyricsRequest = null;
            ClearOnlineArtworkCache();
            ClearSmtcArtwork();
            CancelLyricsLookup();
            CancelOnlineArtworkLookup();
            QQTimeline.Select(null, string.Empty, string.Empty);
            _appleMusicTimeline.Reset();
            return MediaSnapshot.Disconnected;
        }

        var controlSession = freshControlSession ?? session.ControlSession;

        // A retired session has no control. Its close notification will schedule another refresh.
        if (controlSession is null)
        {
            return null;
        }

        if (songInfo is null && !pendingNetEaseTrack)
        {
            return null;
        }

        GlobalSystemMediaTransportControlsSessionPlaybackInfo? playbackInfo;
        GlobalSystemMediaTransportControlsSessionTimelineProperties? timelineProperties;
        try
        {
            using (new UiFreezeWatchdog.Operation("Media.PlaybackInfo"))
                playbackInfo = readback is null ? controlSession.GetPlaybackInfo() : readback.Playback;
            using (new UiFreezeWatchdog.Operation("Media.Timeline"))
                timelineProperties = readback is null ? controlSession.GetTimelineProperties() : readback.Timeline;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
        if (playbackInfo is null)
            return null;

        var duration = timelineProperties is null ? 0 :
            MediaSessionGuard.Duration(timelineProperties.StartTime, timelineProperties.EndTime);
        var position = timelineProperties is null ? 0 :
            MediaSessionGuard.Position(timelineProperties.Position, timelineProperties.StartTime, duration);
        var sourceId = readback?.SourceId ?? controlSession.SourceAppUserModelId ?? string.Empty;
        var title = TrackText.Clean(songInfo?.Title);
        var artist = TrackText.Clean(songInfo?.Artist);
        // A later timeline tick must not turn a previously verified placeholder
        // into a credited song. Only a fresh metadata read can clear that state.
        bool loadingShell = pendingNetEaseTrack ||
            NetEaseMediaProvider.NeedsTrackRecovery(sourceId, title, artist, songInfo?.AlbumTitle, duration);
        if (loadingShell)
        {
            title = artist = string.Empty;
            duration = position = 0;
        }
        var updatedAt = timelineProperties?.LastUpdatedTime ?? default;
        if (MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(updatedAt)) updatedAt = default;
        var isQQMusic = string.Equals(sourceId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase);
        QQTimeline.Select(isQQMusic ? session : null, title, artist, songInfo?.AlbumTitle ?? "", songInfo?.TrackNumber ?? 0);
        if (isQQMusic)
        {
            var timeline = QQTimeline.Observe(new(position, duration, updatedAt));
            position = timeline?.Position ?? 0;
            duration = timeline?.Duration ?? 0;
            updatedAt = timeline?.UpdatedAt ?? default;
        }
        var effectiveAlbumTitle = isQQMusic ? QQTimeline.Album :
            ResolveEffectiveAlbumTitle(sourceId, songInfo?.AlbumTitle, songInfo?.AlbumArtist);
        int? qqRecordingVersion = isQQMusic ? QQTimeline.RecordingVersion : null;
        var cacheId = isQQMusic ? QQTimeline.RecordingCacheKey(session.Id) : session.Id;
        var normalized = TrackMetadataNormalizer.NormalizeForEnrichment(title, artist, sourceId, effectiveAlbumTitle);
        var enrichmentTitle = string.IsNullOrWhiteSpace(normalized.Title) ? title : normalized.Title;
        var enrichmentArtist = normalized.Artist;
        var smtcArtworkIdentity = BuildSmtcTrackIdentity(session.Id, title, artist, qqRecordingVersion);
        var smtcAlbumTitle = effectiveAlbumTitle;
        var sameArtworkIdentity = string.Equals(_lastSmtcArtworkIdentity, smtcArtworkIdentity, StringComparison.Ordinal);
        var albumTitleChanged = !string.Equals(_lastSmtcAlbumTitle, smtcAlbumTitle, StringComparison.Ordinal);
        // A missing album can fill in late. Two known, incompatible editions must not
        // share a retained thumbnail, even when the song and artist are identical.
        if (albumTitleChanged &&
            RecordingAlbum.Conflicts(_lastSmtcAlbumTitle, smtcAlbumTitle))
            sameArtworkIdentity = false;
        if (!sameArtworkIdentity || albumTitleChanged)
        {
            CancelOnlineArtworkLookup();
        }
        if (!sameArtworkIdentity)
        {
            ClearSmtcArtwork();
            _lastSmtcArtworkIdentity = smtcArtworkIdentity;
        }
        _lastSmtcAlbumTitle = smtcAlbumTitle;

        var onlineAlbum = string.IsNullOrEmpty(effectiveAlbumTitle) ? songInfo?.AlbumTitle : effectiveAlbumTitle;
        var isKugou = KugouClientControls.IsSource(sourceId);
        var artwork = UpdateSmtcArtworkAndResolve(
            loadingShell,
            refreshArtwork,
            sameArtworkIdentity,
            albumTitleChanged,
            songInfo,
            songInfo?.Thumbnail,
            cacheId,
            enrichmentTitle,
            enrichmentArtist,
            onlineAlbum, session.Id, deferOnline: isKugou);
        // KuGou needs the selected client clock and verified duet credits before
        // forming the cache key. Do not race that lookup with incomplete metadata.
        var lyrics = isKugou ? null : GetLyrics(cacheId, sourceId, enrichmentTitle, enrichmentArtist, effectiveAlbumTitle,
            position, duration, isQQMusic && QQTimeline.WaitingForTrack);

        var snapshot = new MediaSnapshot(
            true,
            playbackInfo.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            playbackInfo.Controls?.IsPlayPauseToggleEnabled == true ||
                (playbackInfo.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                    ? playbackInfo.Controls?.IsPauseEnabled : playbackInfo.Controls?.IsPlayEnabled) == true,
            playbackInfo.Controls?.IsPreviousEnabled ?? false,
            playbackInfo.Controls?.IsNextEnabled ?? false,
            title,
            artist,
            sourceId,
            MediaSourceNameFormatter.GetDisplayName(sourceId, UnknownSourceName),
            artwork,
            lyrics,
            position,
            duration,
            duration > 0 && (!isQQMusic || QQTimeline.CanSeek(duration)) &&
                (playbackInfo.Controls?.IsPlaybackPositionEnabled ?? false),
            (playbackInfo.Controls?.IsRepeatEnabled == true && playbackInfo.AutoRepeatMode.HasValue) ||
                (playbackInfo.Controls?.IsShuffleEnabled == true && playbackInfo.IsShuffleActive.HasValue),
            SystemPlaybackModePolicy.From(playbackInfo.AutoRepeatMode, playbackInfo.IsShuffleActive),
            playbackInfo.PlaybackRate is > 0 ? playbackInfo.PlaybackRate.Value : 1,
            updatedAt)
        {
            IsPlaybackChanging = playbackInfo.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing,
            KugouSession = isKugou ? (cacheId, effectiveAlbumTitle) : null,
            QQRecordingVersion = qqRecordingVersion,
            QQAlbumTitle = isQQMusic ? effectiveAlbumTitle : null,
            LyricsAlbum = effectiveAlbumTitle,
            NormalizeLyricsMetadata = true,
            QQTrackNumber = isQQMusic ? QQTimeline.TrackNumber : 0
        };
        return _appleMusicTimeline.Apply(snapshot, session, songInfo?.AlbumTitle ?? string.Empty, songInfo?.TrackNumber ?? 0,
            DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// 解析用于在线封面与歌词补全的有效专辑名：当酷狗音乐未填写 <c>AlbumTitle</c>、却将专辑名以书名号
    /// <c>《...》</c> 形式写入 <c>AlbumArtist</c> 时，剥离书名号作为专辑名回退。
    /// Resolves the effective album title for online artwork and lyrics enrichment: when KuGou leaves
    /// <c>AlbumTitle</c> empty and places a guillemet-wrapped album name (<c>《...》</c>) in <c>AlbumArtist</c>,
    /// unwraps it as the fallback album title.
    /// </summary>
    internal static string ResolveEffectiveAlbumTitle(string sourceId, string? albumTitle, string? albumArtist)
    {
        if (!string.IsNullOrWhiteSpace(albumTitle))
        {
            return albumTitle;
        }

        if (!KugouClientControls.IsSource(sourceId) || string.IsNullOrWhiteSpace(albumArtist))
        {
            return string.Empty;
        }

        var trimmed = albumArtist.Trim();
        if (trimmed.Length > 2 && trimmed[0] == '《' && trimmed[^1] == '》')
        {
            return trimmed[1..^1].Trim();
        }

        return string.Empty;
    }

    internal static string BuildSmtcTrackIdentity(string sessionId, string title, string artist, int? qqRecordingVersion = null) =>
        qqRecordingVersion is { } version ? $"{sessionId}\u001f{title}\u001f{artist}\u001f{version}" :
            $"{sessionId}\u001f{title}\u001f{artist}";

    internal static string BuildOnlineArtworkKey(string sessionId, string title, string artist, string? album) =>
        $"{sessionId}\u001f{title}\u001f{artist}\u001f{album}";

    internal static bool ShouldPreserveInFlightSmtcRead(
        bool loadingShell, bool sameArtworkIdentity, bool albumTitleChanged, bool hasThumbnail, bool hasInFlightSmtcRead) =>
        !loadingShell && sameArtworkIdentity && !hasThumbnail && hasInFlightSmtcRead;

    internal static ImageSource? SelectRetainedArtworkAfterEmptyRefresh(ImageSource? existingArtwork, bool sameTrack) =>
        sameTrack ? existingArtwork : null;

    internal static ImageSource? SelectRetainedArtworkAfterDecode(ImageSource? existingArtwork, ImageSource? decodedArtwork) =>
        decodedArtwork ?? existingArtwork;

    internal ImageSource? UpdateSmtcArtworkAndResolve(
        bool loadingShell,
        bool refreshArtwork,
        bool sameArtworkIdentity,
        bool albumTitleChanged,
        object? thumbnailPropertiesToken,
        Windows.Storage.Streams.IRandomAccessStreamReference? thumbnail,
        string cacheId,
        string enrichmentTitle,
        string enrichmentArtist,
        string? onlineAlbum, string? readerSource = null, bool deferOnline = false)
    {
        if (!sameArtworkIdentity || albumTitleChanged)
        {
            CancelOnlineArtworkLookup();
        }
        if (!sameArtworkIdentity)
        {
            CancelSmtcArtworkRead();
            _lastSmtcArtwork = null;
        }

        var decodeCap = ArtworkLoader.ResolveDecodePixelWidth();
        var onlineArtworkKey = !loadingShell && !string.IsNullOrWhiteSpace(enrichmentTitle)
            ? BuildOnlineArtworkKey(cacheId, enrichmentTitle, enrichmentArtist, onlineAlbum)
            : null;
        ImageSource? cachedOnlineForInFlight = null;
        var reuseCachedOnlineDuringSmtcRead = sameArtworkIdentity && !albumTitleChanged &&
            onlineArtworkKey is not null &&
            (_lastSmtcArtwork is null || OnlineArtworkService.NeedsResolutionUpgrade(_lastSmtcArtwork, decodeCap)) &&
            TryGetOnlineArtworkCached(onlineArtworkKey, out cachedOnlineForInFlight) &&
            cachedOnlineForInFlight is not null;

        if ((refreshArtwork || !sameArtworkIdentity || albumTitleChanged) &&
            (_smtcArtworkLookup is null || !ReferenceEquals(_loadingArtworkProperties, thumbnailPropertiesToken)))
        {
            if (ShouldPreserveInFlightSmtcRead(
                loadingShell, sameArtworkIdentity, albumTitleChanged, thumbnail is not null, _smtcArtworkLookup is not null))
            {
                // 同曲目首张 SMTC 缩略图仍在异步解码期间收到无缩略图元数据刷新时，不打断在途解码，避免封面被清空。
                // Keep an in-flight same-track SMTC thumbnail decode alive when a thumbnail-less metadata refresh arrives.
            }
            else
            {
                CancelSmtcArtworkRead();
                if (!loadingShell && thumbnail is not null)
                {
                    var lookup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    _smtcArtworkLookup = lookup;
                    _loadingArtworkProperties = thumbnailPropertiesToken;
                    _ = LoadSmtcArtworkAsync(thumbnail, lookup, onlineArtworkKey, reuseCachedOnlineDuringSmtcRead, readerSource ?? cacheId);
                }
                else
                {
                    // 同首歌中途若播放器二次推送了不带缩略图的 SMTC 属性，保留已解码封面，避免闪一下后回落默认唱片。
                    // When the player re-publishes SMTC properties without a thumbnail mid-track, keep the decoded artwork instead of flashing back to the placeholder disc.
                    _lastSmtcArtwork = SelectRetainedArtworkAfterEmptyRefresh(_lastSmtcArtwork, sameArtworkIdentity);
                }
            }
        }

        var artwork = _lastSmtcArtwork;
        if (!deferOnline && !loadingShell && (artwork is null || OnlineArtworkService.NeedsResolutionUpgrade(artwork, decodeCap)) &&
            !string.IsNullOrWhiteSpace(enrichmentTitle))
        {
            if (_smtcArtworkLookup is null)
            {
                artwork = GetOnlineArtwork(cacheId, enrichmentTitle, enrichmentArtist, onlineAlbum) ?? artwork;
            }
            else if (reuseCachedOnlineDuringSmtcRead)
            {
                // BUG-725: 在线高清封面已命中缓存时，同曲目冗余 SMTC 缩略图在途解码期间维持已缓存的高清封面，避免双闪回退糊图。
                // Keep the cached HD online cover during an in-flight same-track SMTC refresh so redundant low-res updates never flash back to a blurry thumbnail.
                artwork = cachedOnlineForInFlight;
            }
        }

        return artwork;
    }

    private void ClearSmtcArtwork()
    {
        CancelSmtcArtworkRead();
        _lastSmtcArtworkIdentity = null;
        ArtworkLoader.SetCurrentHash(0);
        _lastSmtcAlbumTitle = null;
        _lastSmtcArtwork = null;
    }

    private void CancelSmtcArtworkRead()
    {
        var pending = _smtcArtworkLookup;
        _smtcArtworkLookup = null;
        _loadingArtworkProperties = null;
        if (pending is null)
        {
            return;
        }

        try
        {
            pending.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private readonly Dictionary<string, SemaphoreSlim> _thumbnailReaders = new(StringComparer.OrdinalIgnoreCase);

    internal SemaphoreSlim? GetThumbnailReader(string source)
    {
        // One outstanding RPC per source. A retired read keeps its own slot until WinRT returns.
        if (_thumbnailReaders.TryGetValue(source, out var gate)) return gate;
        foreach (var idle in _thumbnailReaders.Where(pair => pair.Value.CurrentCount != 0).ToArray())
        {
            _thumbnailReaders.Remove(idle.Key);
            if (idle.Value != _firstThumbnailReader) idle.Value.Dispose();
        }
        if (_thumbnailReaders.Count >= 4) return null;
        return _thumbnailReaders[source] = _thumbnailReaders.Count == 0 ? _firstThumbnailReader : new SemaphoreSlim(1, 1);
    }

    /// <summary>
    /// 通过单通道信号量串行执行 SMTC 缩略图读取，并在底层任务真正结束前绝不提前释放信号量或取消令牌源，
    /// 防止快速切歌/超时取消在 NPSMSvc 与播放器端堆叠并发未释放的 WinRT 流句柄。
    /// Serializes SMTC thumbnail reads through a single-flight semaphore and never releases the gate or CTS before
    /// the inner read completes, preventing stacked concurrent WinRT stream handles in NPSMSvc and media players.
    /// </summary>
    internal static async Task<T> RunSerializedThumbnailReadAsync<T>(
        SemaphoreSlim gate,
        CancellationTokenSource lookup,
        Func<CancellationToken, Task<T>> readAsync)
    {
        var token = lookup.Token;
        var acquired = false;
        Task<T>? innerTask = null;
        try
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            acquired = true;
            token.ThrowIfCancellationRequested();
            innerTask = Task.Run(() => readAsync(token), token);
            return await innerTask.WaitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            if (innerTask is not null && !innerTask.IsCompleted)
            {
                var capturedAcquired = acquired;
                _ = innerTask.ContinueWith(
                    t =>
                    {
                        _ = t.Exception;
                        if (capturedAcquired) gate.Release();
                        lookup.Dispose();
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            else
            {
                if (acquired) gate.Release();
                lookup.Dispose();
            }
        }
    }

    private async Task LoadSmtcArtworkAsync(
        Windows.Storage.Streams.IRandomAccessStreamReference thumbnail,
        CancellationTokenSource lookup,
        string? onlineArtworkKey = null,
        bool preservedCachedOnline = false,
        string source = "")
    {
        var token = lookup.Token;
        var suppressNotify = false;
        try
        {
            if (GetThumbnailReader(source) is not { } gate)
            {
                lookup.Dispose();
                return;
            }
            var (image, hash) = await RunSerializedThumbnailReadAsync(
                gate,
                lookup,
                ct => ArtworkLoader.ReadThumbnailAsync(thumbnail, ct));
            if (_smtcArtworkLookup != lookup || token.IsCancellationRequested) return;
            _lastSmtcArtwork = SelectRetainedArtworkAfterDecode(_lastSmtcArtwork, image);
            var hasSharpSmtc = image is not null &&
                !OnlineArtworkService.NeedsResolutionUpgrade(image, ArtworkLoader.ResolveDecodePixelWidth());
            if (hasSharpSmtc)
                CancelOnlineArtworkLookup();
            var supersededByCachedOnline = !hasSharpSmtc &&
                onlineArtworkKey is not null &&
                TryGetOnlineArtworkCached(onlineArtworkKey, out var cachedOnline) &&
                cachedOnline is not null;
            if (image is not null && hash != 0 && !supersededByCachedOnline)
            {
                ArtworkLoader.SetCurrentHash(hash);
            }

            suppressNotify = preservedCachedOnline && supersededByCachedOnline;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            AppLogService.Current?.Warn("Artwork", $"Failed to apply SMTC thumbnail: {ex.Message}");
        }
        finally
        {
            var notify = _smtcArtworkLookup == lookup;
            if (notify)
            {
                _smtcArtworkLookup = null;
                _loadingArtworkProperties = null;
            }
            if (notify && !suppressNotify)
            {
                EnrichmentCompleted?.Invoke();
            }
        }
    }

    internal MediaSnapshot EnrichKugouSession(MediaSnapshot track, KugouClientState? clock)
    {
        if (track.KugouSession is not { } session) return track;
        var missingArtist = KugouClientControls.IsMissingLyricsArtist(track.Artist);
        var artist = !missingArtist && clock?.VerifiedCredits is { } credits &&
                     (track.Duration <= 0 || Math.Abs(track.Duration - clock.Duration) < 1.5)
            ? credits : track.Artist;
        // Caption-only credits belong to the lyrics query, never to a transport command.
        var lyricArtist = artist;
        if (missingArtist)
            lyricArtist = clock?.CaptionLyricsArtist is { } recovered && !KugouClientControls.IsMissingLyricsArtist(recovered) &&
                Math.Abs(track.Duration - clock.Duration) < 1.5 ? recovered : string.Empty;
        var metadata = TrackMetadataNormalizer.NormalizeForEnrichment(track.Title, lyricArtist, track.SourceId, session.Album);
        return track with
        {
            Artist = artist,
            Artwork = lyricArtist.Length != 0 && _smtcArtworkLookup is null &&
                (track.Artwork is null || OnlineArtworkService.NeedsResolutionUpgrade(track.Artwork, ArtworkLoader.ResolveDecodePixelWidth()))
                ? GetOnlineArtwork(session.SessionId, metadata.Title, metadata.Artist, session.Album) ?? track.Artwork
                : track.Artwork,
            NormalizeLyricsMetadata = true,
            LyricsAlbum = session.Album,
            LyricsArtist = missingArtist && lyricArtist.Length != 0 ? lyricArtist : null,
            Lyrics = GetLyrics(session.SessionId, track.SourceId, metadata.Title, metadata.Artist,
                session.Album, track.Position, track.Duration, waitingForTrack: false)
        };
    }

    internal MediaSnapshot EnrichStandaloneTrack(MediaSnapshot track)
    {
        var metadata = TrackMetadataNormalizer.NormalizeForEnrichment(track.Title, track.Artist, track.SourceId, track.LyricsAlbum);
        var upgrade = OnlineArtworkService.NeedsResolutionUpgrade(track.Artwork, ArtworkLoader.ResolveDecodePixelWidth());
        if (!upgrade) CancelOnlineArtworkLookup();
        return track with
        {
            Artwork = upgrade ? GetOnlineArtwork(track.SourceId, metadata.Title, metadata.Artist, track.LyricsAlbum) ?? track.Artwork : track.Artwork,
            NormalizeLyricsMetadata = true,
            Lyrics = track.Lyrics ?? GetLyrics(track.SourceId, track.SourceId, metadata.Title, metadata.Artist,
                track.LyricsAlbum ?? string.Empty, track.Position, track.Duration, waitingForTrack: false)
        };
    }

    internal ImageSource? GetOnlineArtwork(string sessionId, string title, string artist, string? album)
    {
        // Only the current request can publish. Retire it even on a cache hit or a miss
        // cooldown, without waiting for the cancelled provider to finish unwinding.
        var key = BuildOnlineArtworkKey(sessionId, title, artist, album);
        if (_onlineArtworkLookup?.Key == key) return null;
        CancelOnlineArtworkLookup();
        if (TryGetOnlineArtworkCached(key, out var cached))
        {
            if (ArtworkLoader.TryGetThumbnailHash(cached, out var cachedHash))
            {
                ArtworkLoader.SetCurrentHash(cachedHash);
            }

            return cached;
        }

        lock (_artworkCacheGate)
        {
            if (_onlineArtworkMissUntil.TryGetValue(key, out var retryAfter) && Environment.TickCount64 < retryAfter)
            {
                return null;
            }
            _onlineArtworkMissUntil.Remove(key);
        }

        var lookup = new ArtworkLookup(key, new CancellationTokenSource());
        _onlineArtworkLookup = lookup;
        _ = LoadOnlineArtworkAsync(title, artist, album, lookup);
        return null;
    }

    private bool TryGetOnlineArtworkCached(string key, out ImageSource? artwork)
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

    private void SetOnlineArtworkCached(string key, ImageSource? artwork)
    {
        lock (_artworkCacheGate)
        {
            (_artworkCache ??= new LruCache<string, ImageSource?>(ArtworkCacheCapacity)).Set(key, artwork);
        }
    }

    private void RecordOnlineArtworkMiss(string key)
    {
        lock (_artworkCacheGate)
        {
            if (_onlineArtworkMissUntil.Count >= 32)
            {
                var now = Environment.TickCount64;
                var expired = _onlineArtworkMissUntil.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToArray();
                foreach (var k in expired) _onlineArtworkMissUntil.Remove(k);
                if (_onlineArtworkMissUntil.Count >= 32)
                    _onlineArtworkMissUntil.Clear();
            }
            _onlineArtworkMissUntil[key] = Environment.TickCount64 + (long)OnlineArtworkMissCooldown.TotalMilliseconds;
        }
    }

    private void ClearOnlineArtworkCache()
    {
        lock (_artworkCacheGate)
        {
            _artworkCache?.Clear();
            _artworkCache = null;
            _onlineArtworkMissUntil.Clear();
        }
    }

    private void TrimOnlineArtworkCache(int maxEntries)
    {
        lock (_artworkCacheGate)
        {
            if (_artworkCache is null)
            {
                return;
            }

            _artworkCache.TrimToCount(maxEntries);
            if (_artworkCache.Count == 0)
            {
                _artworkCache = null;
            }
        }
    }

    private void CancelOnlineArtworkLookup()
    {
        var previous = Interlocked.Exchange(ref _onlineArtworkLookup, null);
        if (previous is null)
        {
            return;
        }

        try
        {
            previous.Cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task LoadOnlineArtworkAsync(string title, string artist, string? album, ArtworkLookup lookup)
    {
        var key = lookup.Key;
        var generation = _lyricsCacheGeneration;
        var token = lookup.Cancellation.Token;
        bool IsCurrent() => ReferenceEquals(_onlineArtworkLookup, lookup) &&
            !token.IsCancellationRequested && generation == _lyricsCacheGeneration;
        try
        {
            var image = await _getOnlineArtwork(title, artist, album, token);
            if (IsCurrent())
            {
                if (image is not null)
                {
                    SetOnlineArtworkCached(key, image);
                    lock (_artworkCacheGate) _onlineArtworkMissUntil.Remove(key);
                    if (ArtworkLoader.TryGetThumbnailHash(image, out var onlineHash))
                    {
                        ArtworkLoader.SetCurrentHash(onlineHash);
                    }
                }
                else
                {
                    // BUG-102: Never permanently poison _artworkCache with null on transient network miss;
                    // apply a short retry cooldown so returning to the track can recover artwork cleanly.
                    RecordOnlineArtworkMiss(key);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch
        {
            if (IsCurrent())
            {
                RecordOnlineArtworkMiss(key);
            }
        }
        finally
        {
            var completed = Interlocked.CompareExchange(ref _onlineArtworkLookup, null, lookup);
            lookup.Cancellation.Dispose();
            if (ReferenceEquals(completed, lookup) && !token.IsCancellationRequested)
            {
                EnrichmentCompleted?.Invoke();
            }
        }
    }

    internal LyricsResult? GetLyrics(
        string sessionId,
        string sourceId,
        string title,
        string artist,
        string album,
        double position,
        double duration,
        bool waitingForTrack)
    {
        // An outgoing clock is not evidence about the incoming recording. A confirmed
        // duration, including one near the end of a song, must survive a delayed lookup.
        var key = SelectLyrics(sessionId, sourceId, title, artist, album, waitingForTrack ? 0 : duration);
        if (_lyricsCache.TryGetValue(key, out var cached))
            return cached ?? _spotifyContinuation;
        if (_lyricsLookup is not null || IsProvidedBySourceProvider(sourceId) || string.IsNullOrWhiteSpace(title))
            return _lyricPreview ?? _spotifyContinuation;

        var request = _selectedLyricsRequest!;
        if (SpwLyrics?.WaitForLocal(request) == true) return null;
        if (waitingForTrack || !LyricsFetchGatePolicy.ShouldFetch(position, duration))
        {
            var generation = _lyricsCacheGeneration;
            if (_scheduledDelayedLyrics.Add((key, generation)))
                _ = LoadDelayedLyricsAsync(key, request, generation, waitingForTrack
                    ? QQMusicTrackTimeline.HandoverWindow + TimeSpan.FromMilliseconds(500)
                    : TimeSpan.FromMilliseconds(500));
            return _spotifyContinuation;
        }

        StartLyricsLookup(key, request);
        return (_lyricsCache.TryGetValue(key, out cached) ? cached : _lyricPreview) ?? _spotifyContinuation;
    }

    // Spotify can supply album and duration only after playback starts. Keep the
    // confirmed, synchronized text on screen during that refinement, without
    // promoting it to a hit for a different cache key or suppressing retries.
    private LyricsResult? ContinueSpotifyLyrics(
        string sessionId, string sourceId, string title, string artist, string album, double duration)
    {
        if (_selectedLyricsKey is null || _selectedLyricsRequest is not { } prior ||
            sessionId != _selectedLyricsSessionId || string.IsNullOrEmpty(sessionId) ||
            prior.SourceAppId != sourceId || !SpotifyTransport.IsDesktopSource(sourceId) ||
            prior.Title != title || prior.Artist != artist || string.IsNullOrWhiteSpace(artist) ||
            string.IsNullOrWhiteSpace(title) ||
            (prior.DurationSeconds is { } known && Math.Round(known) != Math.Round(duration)) ||
            (RecordingAlbum.From(prior.Album) is { Name: not null } previous && previous != RecordingAlbum.From(album)))
            return null;

        _lyricsCache.TryGetValue(_selectedLyricsKey, out var cached);
        var lyrics = cached ?? _lyricPreview ?? _spotifyContinuation;
        return lyrics is { MatchScore: 100, Document.SyncType: >= LyricsSyncType.LineSynced, Document.Lines.Count: > 0 } &&
            (duration <= 0 || lyrics.Document.Lines[^1].Start < duration) ? lyrics : null;
    }

    private string SelectLyrics(string sessionId, string sourceId, string title, string artist, string album, double duration)
    {
        // SMTC often supplies the album or the real duration in a later snapshot. Rounded seconds
        // absorb harmless clock jitter while still distinguishing recordings and unknown duration.
        var key = $"{sessionId}\u001f{sourceId}\u001f{title}\u001f{artist}\u001f{album}\u001f{LyricsRequest.DurationKey(duration)}";
        if (key != _selectedLyricsKey)
        {
            var continuation = ContinueSpotifyLyrics(sessionId, sourceId, title, artist, album, duration);
            // Recheck the active file on re-selection, even after a cached online hit or miss.
            // Ordinary clock ticks keep the existing result without touching the disk.
            if (MusicPlayer2LocalLyrics.Supports(sourceId) || MyPlayerGoAudio.IsSource(sourceId))
                _lyricsCache.Remove(key);
            _selectedLyricsKey = key;
            _selectedLyricsSessionId = sessionId;
            _selectedLyricsRequest = new LyricsRequest(title, artist, album, duration > 0 ? duration : null,
                NetEaseSongId: null, SourceAppId: sourceId)
            {
                QQTrackNumber = string.Equals(sourceId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase)
                    ? QQTimeline.TrackNumber : 0
            };
            CancelLyricsLookup();
            _spotifyContinuation = continuation;
        }
        return key;
    }

    private async Task LoadDelayedLyricsAsync(string key, LyricsRequest request, int generation, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay);
            if (generation == _lyricsCacheGeneration && key == _selectedLyricsKey &&
                _lyricsLookup is null && !_lyricsCache.TryGetValue(key, out _))
                StartLyricsLookup(key, request);
        }
        finally
        {
            _scheduledDelayedLyrics.Remove((key, generation));
        }
    }

    private static bool IsProvidedBySourceProvider(string sourceId) =>
        NetEaseTransport.IsSource(sourceId);

    /// <summary>Retries the selected SMTC recording with its original album and duration when the native reader is unavailable.</summary>
    internal void RequestSelectedOnlineLyrics()
    {
        if (_selectedLyricsKey is { } key && _selectedLyricsRequest is { } request &&
            !string.IsNullOrWhiteSpace(request.Title) && _lyricsLookup is null && !_lyricsCache.TryGetValue(key, out _))
            StartLyricsLookup(key, request);
    }

    public void RequestOnlineLyrics(string sessionId, string title, string artist, double? durationSeconds, string? sourceId = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(title)) return;
        SelectLyrics(sessionId, sourceId ?? string.Empty, title, artist, string.Empty, durationSeconds ?? 0);
        RequestSelectedOnlineLyrics();
    }

    internal void ResetSelectedLyrics()
    {
        _selectedLyricsKey = null;
        _selectedLyricsRequest = null;
        CancelLyricsLookup();
    }

    // A web provider owns only this lyric cache. Do not evict the active desktop player's shared images.
    internal void PruneStandaloneLyrics(bool suspended)
    {
        if (suspended)
        {
            ResetSelectedLyrics();
            _lyricsCacheGeneration++;
            _lyricsCache.Clear();
        }
        else if (_selectedLyricsKey is { } key && _lyricsCache.TryGetValue(key, out _))
            _lyricsCache.TrimToCount(1);
        else
            _lyricsCache.Clear();
    }

    internal void DisposeStandaloneLyrics()
    {
        SettingsManager.SettingsChanged -= OnSettingsChanged;
        ResetSelectedLyrics();
        _lyricsCache.Clear();
        CancelOnlineArtworkLookup();
        ClearOnlineArtworkCache();
    }

    private void CancelLyricsLookup()
    {
        var previous = _lyricsLookup;
        _lyricsLookup = null;
        _lyricPreview = null;
        _spotifyContinuation = null;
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

    private void StartLyricsLookup(string key, LyricsRequest request)
    {
        if (SpwLyrics?.WaitForLocal(request) == true) return;
        var lookup = new CancellationTokenSource();
        _lyricsLookup = lookup;
        _ = LoadLyricsAsync(key, request, lookup);
    }

    internal static bool CanRetryHandoverLyrics(string? source, AppSettings settings) =>
        source is not null &&
        (MediaSourceKindPolicy.IsBrowser(source) || KugouClientControls.IsSource(source) ||
         MediaSourceKindPolicy.MatchesSourceId(source, MediaSourceKindPolicy.Listen1IdFragments)) &&
        (settings.LyricsEnabled || settings.FullPanelPresentation.LyricsVisible || settings.DesktopCard.LyricsVisible);

    private async Task LoadLyricsAsync(string key, LyricsRequest request, CancellationTokenSource lookup)
    {
        var binding = new LyricsCache.Binding(request);
        try
        {
            void Preview(LyricsResult preview)
            {
                if (lookup != _lyricsLookup) return;
                _lyricPreview = preview;
                EnrichmentCompleted?.Invoke();
            }

            var result = await _lyricsService.GetLyricsAsync(request, lookup.Token, Preview);
            // The browser or KuGou can hand over the track before its lyrics source is ready. Retry once
            // under the same selection token before putting a miss in the normal 30s cache.
            if (result is null && _lyricPreview is null && lookup == _lyricsLookup &&
                (!KugouClientControls.IsSource(request.SourceAppId) || !string.IsNullOrWhiteSpace(request.Artist)) &&
                CanRetryHandoverLyrics(request.SourceAppId, SettingsManager.Current))
            {
                await Task.Delay(TimeSpan.FromSeconds(3), lookup.Token);
                if (lookup == _lyricsLookup && CanRetryHandoverLyrics(request.SourceAppId, SettingsManager.Current))
                    result = await _lyricsService.GetLyricsAsync(request, lookup.Token, Preview);
            }

            if (lookup == _lyricsLookup)
            {
                _lyricsCache.Set(key, result, binding);
                if (result is not null) _spotifyContinuation = null;
            }
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested)
        {
        }
        catch
        {
            if (lookup == _lyricsLookup) _lyricsCache.Set(key, null, binding);
        }
        finally
        {
            var notify = lookup == _lyricsLookup;
            if (notify)
            {
                _lyricsLookup = null;
                _lyricPreview = null;
            }
            lookup.Dispose();
            if (notify)
            {
                EnrichmentCompleted?.Invoke();
            }
        }
    }

}
