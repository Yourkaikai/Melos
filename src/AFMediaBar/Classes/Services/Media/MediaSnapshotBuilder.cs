using System.Runtime.InteropServices;
using System.Windows.Media;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using Windows.Media.Control;
using WindowsMediaController;
using static WindowsMediaController.MediaManager;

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

    private readonly LyricsService _lyricsService;
    private readonly OnlineArtworkService _onlineArtworkService;
    private readonly LyricsCache _lyricsCache = new();
    private readonly object _artworkCacheGate = new();
    private LruCache<string, ImageSource?>? _artworkCache;
    private CancellationTokenSource? _lyricsLookup;
    private CancellationTokenSource? _onlineArtworkLookup;
    private CancellationTokenSource? _smtcArtworkLookup;
    private GlobalSystemMediaTransportControlsSessionMediaProperties? _loadingArtworkProperties;
    private string? _lastSmtcArtworkIdentity;
    private string? _lastSmtcAlbumTitle;
    private ImageSource? _lastSmtcArtwork;
    private LyricsResult? _lyricPreview;
    private LyricsRequest? _selectedLyricsRequest;
    private readonly HashSet<string> _pendingArtwork = new(StringComparer.Ordinal);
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
        MusicPlayer2ClientControls.ClearKnownTrackCache();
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
            MusicPlayer2ClientControls.ClearKnownTrackCache();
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
        MusicPlayer2ClientControls.TrimKnownTrackCache(maxEntries: 8);
    }

    /// <summary>
    /// 创建快照构建器，并使用歌词与在线封面服务执行与当前曲目版本绑定的异步补全。
    /// Creates the snapshot builder and uses the lyrics and online artwork services for asynchronous enrichment tied to the current track version.
    /// </summary>
    public MediaSnapshotBuilder(LyricsService lyricsService, OnlineArtworkService? onlineArtworkService = null)
    {
        _lyricsService = lyricsService;
        _onlineArtworkService = onlineArtworkService ?? new OnlineArtworkService();
        SettingsManager.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>
    /// 取词相关设置变化时清空缓存并立即重取当前曲目。
    /// Clears the cache and immediately refetches the current track after a retrieval-related settings change.
    /// </summary>
    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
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
        bool refreshArtwork = true)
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

        // 第三方库可能在选中之后关闭会话并清除 ControlSession；本次构建跳过，关闭事件会安排下一次刷新。
        // The third-party library can close the session and clear ControlSession after selection; skip this build and let
        // the close event schedule the next refresh.
        if (controlSession is null)
        {
            return null;
        }

        if (songInfo is null)
        {
            return null;
        }

        GlobalSystemMediaTransportControlsSessionPlaybackInfo? playbackInfo;
        GlobalSystemMediaTransportControlsSessionTimelineProperties? timelineProperties;
        try
        {
            playbackInfo = controlSession.GetPlaybackInfo();
            timelineProperties = controlSession.GetTimelineProperties();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
        if (playbackInfo is null)
            return null;

        var duration = timelineProperties is null ? 0 :
            Math.Max(0, (timelineProperties.EndTime - timelineProperties.StartTime).TotalSeconds);
        var position = timelineProperties is null ? 0 :
            Math.Clamp((timelineProperties.Position - timelineProperties.StartTime).TotalSeconds, 0, duration > 0 ? duration : double.MaxValue);
        var sourceId = controlSession.SourceAppUserModelId ?? string.Empty;
        var title = songInfo.Title ?? string.Empty;
        var artist = songInfo.Artist ?? string.Empty;
        var updatedAt = timelineProperties?.LastUpdatedTime ?? default;
        var isQQMusic = string.Equals(sourceId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase);
        QQTimeline.Select(isQQMusic ? session : null, title, artist, songInfo.AlbumTitle ?? "", songInfo.TrackNumber);
        if (isQQMusic)
        {
            var timeline = QQTimeline.Observe(new(position, duration, updatedAt));
            position = timeline?.Position ?? 0;
            duration = timeline?.Duration ?? 0;
            updatedAt = timeline?.UpdatedAt ?? default;
        }
        var effectiveAlbumTitle = ResolveEffectiveAlbumTitle(sourceId, songInfo.AlbumTitle, songInfo.AlbumArtist);
        var normalized = TrackMetadataNormalizer.NormalizeForEnrichment(title, artist, sourceId, effectiveAlbumTitle);
        var enrichmentTitle = string.IsNullOrWhiteSpace(normalized.Title) ? title : normalized.Title;
        var enrichmentArtist = normalized.Artist;
        var smtcArtworkIdentity = BuildSmtcTrackIdentity(session.Id, title, artist);
        var smtcAlbumTitle = effectiveAlbumTitle;
        var sameArtworkIdentity = string.Equals(_lastSmtcArtworkIdentity, smtcArtworkIdentity, StringComparison.Ordinal);
        var albumTitleChanged = !string.Equals(_lastSmtcAlbumTitle, smtcAlbumTitle, StringComparison.Ordinal);
        if (!sameArtworkIdentity)
        {
            CancelOnlineArtworkLookup();
            ClearSmtcArtwork();
            _lastSmtcArtworkIdentity = smtcArtworkIdentity;
        }
        _lastSmtcAlbumTitle = smtcAlbumTitle;

        if ((refreshArtwork || !sameArtworkIdentity || albumTitleChanged) &&
            (_smtcArtworkLookup is null || !ReferenceEquals(_loadingArtworkProperties, songInfo)))
        {
            CancelSmtcArtworkRead();
            if (songInfo.Thumbnail is { } thumbnail)
            {
                var lookup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                _smtcArtworkLookup = lookup;
                _loadingArtworkProperties = songInfo;
                _ = LoadSmtcArtworkAsync(thumbnail, lookup);
            }
            else
            {
                // 同首歌中途若播放器二次推送了不带缩略图的 SMTC 属性，保留已解码封面，避免闪一下后回落默认唱片。
                // When the player re-publishes SMTC properties without a thumbnail mid-track, keep the decoded artwork instead of flashing back to the placeholder disc.
                _lastSmtcArtwork = SelectRetainedArtworkAfterEmptyRefresh(_lastSmtcArtwork, sameArtworkIdentity);
            }
        }

        var artwork = _lastSmtcArtwork;
        if ((artwork is null || OnlineArtworkService.NeedsResolutionUpgrade(artwork, ArtworkLoader.ResolveDecodePixelWidth())) &&
            _smtcArtworkLookup is null &&
            !string.IsNullOrWhiteSpace(enrichmentTitle))
        {
            var artworkKey = BuildArtworkKey(session.Id, enrichmentTitle, enrichmentArtist);
            artwork = GetOnlineArtwork(
                artworkKey,
                enrichmentTitle,
                enrichmentArtist,
                string.IsNullOrEmpty(effectiveAlbumTitle) ? songInfo.AlbumTitle : effectiveAlbumTitle) ?? artwork;
        }
        var lyrics = GetLyrics(session.Id, sourceId, enrichmentTitle, enrichmentArtist, effectiveAlbumTitle,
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
            updatedAt);
        return _appleMusicTimeline.Apply(snapshot, session, songInfo.AlbumTitle ?? string.Empty, songInfo.TrackNumber,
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

    private static string BuildArtworkKey(string sessionId, string title, string artist) =>
        $"{sessionId}\u001f{title}\u001f{artist}";

    internal static string BuildSmtcTrackIdentity(string sessionId, string title, string artist) =>
        $"{sessionId}\u001f{title}\u001f{artist}";

    internal static ImageSource? SelectRetainedArtworkAfterEmptyRefresh(ImageSource? existingArtwork, bool sameTrack) =>
        sameTrack ? existingArtwork : null;

    internal static ImageSource? SelectRetainedArtworkAfterDecode(ImageSource? existingArtwork, ImageSource? decodedArtwork) =>
        decodedArtwork ?? existingArtwork;

    private void ClearSmtcArtwork()
    {
        CancelSmtcArtworkRead();
        _lastSmtcArtworkIdentity = null;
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

    private async Task LoadSmtcArtworkAsync(Windows.Storage.Streams.IRandomAccessStreamReference thumbnail,
        CancellationTokenSource lookup)
    {
        try
        {
            var token = lookup.Token;
            var (image, hash) = await Task.Run(
                () => ArtworkLoader.ReadThumbnailAsync(thumbnail, token),
                token).WaitAsync(token);
            if (_smtcArtworkLookup != lookup || token.IsCancellationRequested) return;
            _lastSmtcArtwork = SelectRetainedArtworkAfterDecode(_lastSmtcArtwork, image);
            if (image is not null && hash != 0)
            {
                ArtworkLoader.SetCurrentHash(hash);
                BitmapHelper.GetDominantColorsForHash(hash, 1);
            }
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested) { }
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
            lookup.Dispose();
            if (notify)
            {
                EnrichmentCompleted?.Invoke();
            }
        }
    }

    private ImageSource? GetOnlineArtwork(string key, string title, string artist, string? album)
    {
        if (TryGetOnlineArtworkCached(key, out var cached))
        {
            if (ArtworkLoader.TryGetThumbnailHash(cached, out var cachedHash))
            {
                ArtworkLoader.SetCurrentHash(cachedHash);
                BitmapHelper.GetDominantColorsForHash(cachedHash, 1);
            }

            return cached;
        }

        if (_pendingArtwork.Contains(key))
        {
            return null;
        }

        _pendingArtwork.Add(key);
        CancelOnlineArtworkLookup();
        var lookup = new CancellationTokenSource();
        _onlineArtworkLookup = lookup;
        _ = LoadOnlineArtworkAsync(key, title, artist, album, lookup);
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

    private void ClearOnlineArtworkCache()
    {
        lock (_artworkCacheGate)
        {
            _artworkCache?.Clear();
            _artworkCache = null;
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
        var previous = _onlineArtworkLookup;
        _onlineArtworkLookup = null;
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

    private async Task LoadOnlineArtworkAsync(string key, string title, string artist, string? album, CancellationTokenSource lookup)
    {
        var generation = _lyricsCacheGeneration;
        try
        {
            var image = await _onlineArtworkService.GetArtworkAsync(title, artist, album, lookup.Token);
            if (!lookup.IsCancellationRequested && generation == _lyricsCacheGeneration)
            {
                SetOnlineArtworkCached(key, image);
                if (ReferenceEquals(_onlineArtworkLookup, lookup) &&
                    ArtworkLoader.TryGetThumbnailHash(image, out var onlineHash))
                {
                    ArtworkLoader.SetCurrentHash(onlineHash);
                    BitmapHelper.GetDominantColorsForHash(onlineHash, 1);
                }
            }
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested)
        {
        }
        catch
        {
            if (!lookup.IsCancellationRequested && generation == _lyricsCacheGeneration)
            {
                SetOnlineArtworkCached(key, null);
            }
        }
        finally
        {
            var cancelled = lookup.IsCancellationRequested;
            _pendingArtwork.Remove(key);
            if (ReferenceEquals(_onlineArtworkLookup, lookup))
            {
                _onlineArtworkLookup = null;
            }
            lookup.Dispose();
            if (!cancelled)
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
        var key = SelectLyrics(sessionId, sourceId, title, artist, album, duration);
        if (_lyricsCache.TryGetValue(key, out var cached))
            return cached;
        if (_lyricsLookup is not null || IsProvidedBySourceProvider(sourceId) || string.IsNullOrWhiteSpace(title))
            return _lyricPreview;

        var request = _selectedLyricsRequest!;
        if (waitingForTrack || !LyricsFetchGatePolicy.ShouldFetch(position, duration))
        {
            var generation = _lyricsCacheGeneration;
            if (_scheduledDelayedLyrics.Add((key, generation)))
                _ = LoadDelayedLyricsAsync(key, request with { DurationSeconds = null }, generation, waitingForTrack
                    ? QQMusicTrackTimeline.HandoverWindow + TimeSpan.FromMilliseconds(500)
                    : TimeSpan.FromMilliseconds(500));
            return null;
        }

        StartLyricsLookup(key, request);
        return _lyricsCache.TryGetValue(key, out cached) ? cached : _lyricPreview;
    }

    private string SelectLyrics(string sessionId, string sourceId, string title, string artist, string album, double duration)
    {
        // SMTC often supplies the album or the real duration in a later snapshot. Rounded seconds
        // absorb harmless clock jitter while still distinguishing recordings and unknown duration.
        var key = $"{sessionId}\u001f{sourceId}\u001f{title}\u001f{artist}\u001f{album}\u001f{(duration > 0 ? Math.Round(duration) : -1)}";
        if (key != _selectedLyricsKey)
        {
            _selectedLyricsKey = key;
            _selectedLyricsRequest = new LyricsRequest(title, artist, album, duration > 0 ? duration : null,
                NetEaseSongId: null, SourceAppId: sourceId);
            CancelLyricsLookup();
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

    private void CancelLyricsLookup()
    {
        var previous = _lyricsLookup;
        _lyricsLookup = null;
        _lyricPreview = null;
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
        var lookup = new CancellationTokenSource();
        _lyricsLookup = lookup;
        _ = LoadLyricsAsync(key, request, lookup);
    }

    private async Task LoadLyricsAsync(string key, LyricsRequest request, CancellationTokenSource lookup)
    {
        try
        {
            var result = await _lyricsService.GetLyricsAsync(request, lookup.Token, preview =>
            {
                if (lookup != _lyricsLookup) return;
                _lyricPreview = preview;
                EnrichmentCompleted?.Invoke();
            });
            if (lookup == _lyricsLookup) _lyricsCache.Set(key, result);
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested)
        {
        }
        catch
        {
            if (lookup == _lyricsLookup) _lyricsCache.Set(key, null);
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
