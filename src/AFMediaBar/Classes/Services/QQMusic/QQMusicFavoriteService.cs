using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Lyricify.Lyrics.Providers.Web.QQMusic;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// QQ 音乐「我喜欢」红心协调器：跟着媒体快照识别当前曲目，维护红心状态缓存，把 UI 的点赞/取消请求
/// 打到 QQ 音乐的登录态接口，并向订阅方发布 <see cref="QQMusicFavoriteState"/>。
///
/// 为什么需要"识别"这一步：SMTC 只报曲名与歌手，不带 QQ 音乐的曲目 id；红心接口要数字 songId（新网关）
/// 或 songmid（旧接口），因此每次换歌都要按「曲名+歌手」在 QQ 音乐曲库里搜一次，匹配等级由
/// <see cref="QQMusicFavoriteMatchPolicy"/> 把关——写操作宁缺毋滥。
///
/// 接口策略（模块与方法名取自网页版播放器发布产物，见 <see cref="QQMusicFavoriteRequestBuilder"/>）：
/// 写：先 <see cref="QQMusicSessionRefresh"/> 刷新 musickey，再签名 musics.fcg 上的
/// <c>PlaylistDetailWrite</c> <c>AddSonglist</c>/<c>DelSonglist</c>（明文回包按业务码判定），再用
/// <c>SongFavRead/IsSongFanByMid</c> 写后读校验（见 <see cref="QQMusicFavoriteWriteVerifyPolicy"/>）；
/// 读红心态同样走 IsSongFanByMid，歌单缓存仅作登录探活与读失败回退。
///
/// The QQ Music "I like" heart coordinator: it resolves the current track as the media snapshot moves, lands the UI's
/// like/unlike requests on QQ Music's authenticated endpoints, and publishes <see cref="QQMusicFavoriteState"/> to subscribers.
///
/// Why "resolve" exists: SMTC reports title and artist only, without any QQ Music track id, while the heart endpoints want the
/// numeric songId (new gateway) or the songmid (legacy endpoints) — so every track change searches the QQ Music catalog by
/// title+artist once, gated by <see cref="QQMusicFavoriteMatchPolicy"/>; a write prefers missing out over mis-targeting.
///
/// Endpoint strategy (module/method names from the web player's bundles, see <see cref="QQMusicFavoriteRequestBuilder"/>):
/// write after <see cref="QQMusicSessionRefresh"/>, on signed musics.fcg via <c>PlaylistDetailWrite</c>
/// <c>AddSonglist</c>/<c>DelSonglist</c> (plaintext reply judged by business codes), then write-then-read with
/// <c>SongFavRead/IsSongFanByMid</c> (see <see cref="QQMusicFavoriteWriteVerifyPolicy"/>);
/// heart state reads use IsSongFanByMid too, with the playlist cache only for login probes and read fallbacks.
/// </summary>
public sealed partial class QQMusicFavoriteService : IDisposable, IMemoryPrunable
{
    private readonly MediaSessionService _mediaSessions;
    private readonly Dispatcher _dispatcher;
    private readonly HttpClient _http;
    private readonly Api _catalogApi = new();
    private readonly object _gate = new();

    private QQMusicFavoriteState _state = QQMusicFavoriteState.Disabled;
    private string? _resolvedTrackKey;
    private string? _resolvedMid;
    private string? _resolvedId;
    private MediaSnapshot? _qqClientTrack;
    private CancellationTokenSource? _resolveCts;
    private int _generation;
    private bool _disposed;

    /// <summary>当前去重键上已安排过的 NoMatch 延迟再搜次数；换键时清零。/ Deferred NoMatch retries already scheduled for the current dedup key; reset when the key changes.</summary>
    private string? _noMatchDeferredKey;
    private int _noMatchDeferredCount;

    private readonly HashSet<string> _likedMids = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<long> _likedIds = new();
    private readonly List<QQMusicFavoriteLikedTrack> _likedTracks = new();
    private DateTime _lastCacheRefreshUtc = DateTime.MinValue;
    private DateTime _lastMusickeyRefreshUtc = DateTime.MinValue;
    private int _lastKnownSongNum = -1;
    private long _lastKnownMTime = -1;
    /// <summary>进程内已刷新的凭据；优先于磁盘密文，避免每次 Login 换票写盘触发设置风暴。/ In-process refreshed credentials; preferred over the on-disk cipher so each Login ticket rotate does not storm settings.</summary>
    private QQMusicCookieCredentials? _sessionCredentials;
    /// <summary>为 true 时忽略 Cookie 落盘引起的 SettingsChanged，防止 ResetAndRefresh 死循环。/ When true, ignore SettingsChanged from cookie persist to avoid a ResetAndRefresh loop.</summary>
    private int _suppressCredentialSettingsChanged;

    /// <summary>最新发布的状态；UI 构造时同步读它一次。/ The latest published state; the UI reads it once at construction.</summary>
    public QQMusicFavoriteState CurrentState
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>状态变化时在 UI 线程触发。/ Raised on the UI thread when the state changes.</summary>
    public event EventHandler<QQMusicFavoriteState>? StateChanged;

    public QQMusicFavoriteService(MediaSessionService mediaSessions)
        : this(mediaSessions, Application.Current.Dispatcher)
    {
    }

    internal QQMusicFavoriteService(MediaSessionService mediaSessions, Dispatcher dispatcher)
    {
        _mediaSessions = mediaSessions;
        _dispatcher = dispatcher;
        _http = new HttpClient(new HttpClientHandler { UseCookies = false })
        {
            // UseCookies=false：Cookie 完全由我们按请求注入（用户的登录凭据），不能让容器自己管理 Cookie
            // 把别的响应 Set-Cookie 混进来污染鉴权头。
            // UseCookies=false: cookies are injected per request by us (the user's login credential); the container must not
            // manage a cookie jar that could mix other responses' Set-Cookie into the auth header.
            Timeout = TimeSpan.FromSeconds(8)
        };
        _mediaSessions.SnapshotChanged += OnSnapshotChanged;
        SpotifyTransport.Current.ConnectionChanged += OnSpotifyAuthorizationChanged;
        SettingsManager.SettingsChanged += OnSettingsChanged;
        if (_mediaSessions.CurrentSnapshot is { IsConnected: true }) EvaluateNow();
    }

    /// <summary>参与者名称，只用于诊断。/ Participant name, used for diagnostics only.</summary>
    public string PruneParticipantName => "qqmusic-favorites";

    /// <inheritdoc />
    public void Prune(MemoryPruneLevel level)
    {
        if (level < MemoryPruneLevel.Idle)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _likedMids.Clear();
            _likedIds.Clear();
            _likedTracks.Clear();
            _lastCacheRefreshUtc = DateTime.MinValue;
            _lastKnownSongNum = -1;
            _lastKnownMTime = -1;
            ClearNetEaseCloudCacheUnlocked();
        }
    }

    /// <summary>解除快照与设置的订阅并释放 HttpClient。/ Unsubscribes from snapshots and settings and disposes the HttpClient.</summary>
    public void Dispose()
    {
        _mediaSessions.SnapshotChanged -= OnSnapshotChanged;
        SpotifyTransport.Current.ConnectionChanged -= OnSpotifyAuthorizationChanged;
        SettingsManager.SettingsChanged -= OnSettingsChanged;
        CancellationTokenSource? lastCts;
        lock (_gate)
        {
            _disposed = true;
            lastCts = _resolveCts;
            InvalidateResolutionUnlocked();
            _state = QQMusicFavoriteState.Disabled;
        }

        lastCts?.Dispose();
        _http.Dispose();
    }

    /// <summary>
    /// 设置页「保存并验证」后的显式刷新入口：清掉旧 Cookie 的曲目识别结果，按当前快照重新评估。
    /// 没有这一步，换过 Cookie 后界面会继续显示旧凭据的登录态直到下次换歌。
    /// The explicit refresh entry after the settings page saves: drops the track resolution that belonged to the old credential
    /// and re-evaluates against the current snapshot. Without this the interface keeps showing the old credential's login state
    /// until the next track change.
    /// </summary>
    public void ResetAndRefresh()
    {
        lock (_gate)
        {
            if (_resolveCts is not null)
            {
                InvalidateResolutionUnlocked();
            }
            _noMatchDeferredKey = null;
            _noMatchDeferredCount = 0;
            _likedMids.Clear();
            _likedIds.Clear();
            _likedTracks.Clear();
            _lastCacheRefreshUtc = DateTime.MinValue;
            _lastKnownSongNum = -1;
            _lastKnownMTime = -1;
            ClearNetEaseCloudCacheUnlocked();
        }

        EvaluateNow();
    }

    /// <summary>
    /// 点亮/熄灭当前曲目的红心（按当前状态取反）。乐观更新 UI，后台走签名写通道，再用
    /// <c>IsSongFanByMid</c> 写后读校验；校验失败则回滚红心，成功后再更新本地缓存。
    /// Hearts or un-hearts the current track (inverting on the current state). Optimistic UI, then the signed write channel,
    /// then <c>IsSongFanByMid</c> write-then-read. The heart rolls back on failure, and the cache follows verified writes.
    /// </summary>
    public Task ToggleLikeAsync() => ToggleLikeAsync(expectedState: null);

    /// <summary>仅在按钮仍展示当前状态时执行切换。/ Toggles only while the button still displays the current state.</summary>
    public async Task ToggleLikeAsync(QQMusicFavoriteState? expectedState)
    {
        string mid;
        string id;
        int songId;
        int generation;
        bool target;
        bool previous;
        MediaSnapshot? qqTrack;
        CancellationToken nativeTrackToken;
        lock (_gate)
        {
            var before = _state;
            if (!before.CanToggle || (expectedState is not null && !ReferenceEquals(before, expectedState)))
            {
                return;
            }

            if (_clientTrack is { } nativeTrack)
            {
                StartClientFavoriteUnlocked(nativeTrack, !before.Liked!.Value);
                return;
            }

            if (_resolvedNetEaseSongId is { } netEaseSongId)
            {
                StartNetEaseCloudToggleUnlocked(netEaseSongId, before.Liked == true, before);
                return;
            }

            if (_resolvedMid is not { Length: > 0 } resolvedMid ||
                _resolvedId is not { } resolvedId || !int.TryParse(resolvedId, out songId) || songId <= 0)
            {
                AppLogService.Current?.Info("QQMusicLike", "红心切换缺少 mid/songId，放弃 / heart toggle missing mid/songId, aborted");
                return;
            }

            mid = resolvedMid;
            id = resolvedId;
            generation = _generation;
            qqTrack = _qqClientTrack;
            nativeTrackToken = qqTrack is null ? CancellationToken.None : _resolveCts!.Token;
            previous = before.Liked == true;
            target = !previous;
            PublishUnlocked(before with
            {
                IsBusy = true,
                Liked = qqTrack is null ? target : previous,
                PendingLiked = qqTrack is null ? null : target,
                WriteUnconfirmed = false
            });
        }

        // A native confirmation belongs to the displayed recording. A track change cancels
        // observation of that dialog and publishes the new track's state independently.
        _ = Task.Run(async () =>
        {
            try
            {
                var outcome = await SendSetLikedAsync(liked: target, mid, songId, generation, qqTrack, nativeTrackToken)
                    .ConfigureAwait(false);
                FinishToggle(generation, mid, id, target, previous, outcome);
            }
            catch (OperationCanceledException)
            {
                FinishToggle(generation, mid, id, target, previous, QQMusicFavoriteOutcome.Failed);
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Info("QQMusicLike", $"异步写红心异常 / async heart write error: {ex.Message}");
                FinishToggle(generation, mid, id, target, previous, QQMusicFavoriteOutcome.Failed);
            }
        });

        await Task.CompletedTask;
    }

    /// <summary>
    /// 写后收尾：同代才动 UI。成功则落定目标态并让歌单缓存尽快再探活；未登录提示重贴 Cookie；其余失败回滚。
    /// Post-write finish: only the same generation may touch the UI. Success settles the target and nudges the playlist
    /// cache to re-probe soon; not-logged-in asks for a fresh cookie; every other failure rolls back.
    /// </summary>
    private void FinishToggle(
        int generation,
        string mid,
        string id,
        bool target,
        bool previous,
        QQMusicFavoriteOutcome outcome)
    {
        lock (_gate)
        {
            if (generation != _generation)
            {
                return;
            }

            if (outcome == QQMusicFavoriteOutcome.Success)
            {
                // 迫使下次评估重新探活/拉全量，避免 30s 缓存窗口内把 App 端变更盖掉。
                // Force the next evaluation to re-probe/full-sync so a 30s cache window cannot overwrite app-side changes.
                _lastCacheRefreshUtc = DateTime.MinValue;
                ApplyLikedCacheUnlocked(mid, id, target);
                PublishUnlocked(_state with { IsBusy = false, Liked = target, PendingLiked = null, AwaitingClientConfirmation = false });
                return;
            }

            if (outcome == QQMusicFavoriteOutcome.NotLoggedIn)
            {
                PublishUnlocked(new QQMusicFavoriteState(QQMusicFavoritePhase.LoginExpired));
                return;
            }

            AppLogService.Current?.Info("QQMusicLike", $"红心写后校验失败，已回滚 / heart write verify failed, rolled back: target={target}");
            PublishUnlocked(_state with
            {
                IsBusy = false,
                Liked = previous,
                PendingLiked = null,
                AwaitingClientConfirmation = false,
                WriteUnconfirmed = _qqClientTrack is not null && !_state.AwaitingClientConfirmation
            });
        }
    }

    /// <summary>调用方已持 <see cref="_gate"/>。/ Caller already holds <see cref="_gate"/>.</summary>
    private void ApplyLikedCacheUnlocked(string? mid, string? id, bool liked)
    {
        if (long.TryParse(id, out var songIdLong) && songIdLong > 0)
        {
            if (liked) _likedIds.Add(songIdLong);
            else _likedIds.Remove(songIdLong);
        }

        if (!string.IsNullOrEmpty(mid))
        {
            if (liked)
            {
                _likedMids.Add(mid);
            }
            else
            {
                _likedMids.Remove(mid);
                _likedTracks.RemoveAll(t => string.Equals(t.Mid, mid, StringComparison.OrdinalIgnoreCase));
            }
        }
    }


    private void OnSnapshotChanged(object? sender, MediaSnapshot snapshot) => EvaluateNow();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (Volatile.Read(ref _suppressCredentialSettingsChanged) != 0
            && e.PropertyName is nameof(AppSettings.QQMusicFavorite) or nameof(AppSettings.NetEaseFavorite))
        {
            return;
        }

        if (e.PropertyName is nameof(AppSettings.QQMusicFavorite) or nameof(AppSettings.NetEaseFavorite) or null ||
            e.ResetScope is SettingsResetScope.ExtraFeatures or SettingsResetScope.All)
        {
            lock (_gate)
            {
                _sessionCredentials = null;
                _lastMusickeyRefreshUtc = DateTime.MinValue;
            }

            ResetAndRefresh();
        }
    }

    /// <summary>按最新快照发起一轮评估（fire-and-forget；异常只进日志，不得打断媒体管线）。/ Starts one evaluation against the latest snapshot (fire-and-forget; exceptions only log and must not break the media pipeline).</summary>
    private void EvaluateNow() => _ = EvaluateAsync();

    private async Task EvaluateAsync()
    {
        QQMusicCookieCredentials credentials;
        LyricsRequest request;
        string key;
        int generation;
        CancellationToken cancellationToken;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var snapshot = _mediaSessions.CurrentSnapshot ?? MediaSnapshot.Disconnected;
            var settings = SettingsManager.Current;
            if (!settings.QQMusicFavorite.Enabled || !snapshot.IsConnected || string.IsNullOrWhiteSpace(snapshot.Title))
            {
                SetInactiveUnlocked(QQMusicFavoritePhase.Disabled);
                return;
            }

            if (EvaluateNetEaseCloudFavoriteUnlocked(snapshot, settings))
                return;

            if (EvaluateClientFavoriteUnlocked(snapshot))
                return;

            // The panel heart always belongs to the displayed service's library.
            if (!MediaRepeatAvailability.IsQQMusic(snapshot.SourceId))
            {
                SetInactiveUnlocked(QQMusicFavoritePhase.Disabled);
                return;
            }

            // QQ initially reports a zero-length timeline and fills it in a moment later.
            // Keep observing a pending click on that recording, including its confirmation.
            if (_state.IsBusy && _qqClientTrack is { } pending && pending.Title == snapshot.Title &&
                pending.Artist == snapshot.Artist && string.Equals(pending.SourceId, snapshot.SourceId, StringComparison.OrdinalIgnoreCase) &&
                (pending.Duration <= 0 || snapshot.Duration <= 0))
                return;

            // The duration bucket lets a corrected timeline trigger resolution after a track switch.
            key = QQMusicFavoriteResolveKey.Build(snapshot.SourceId, snapshot.Title, snapshot.Artist, snapshot.Duration);

            if (string.Equals(key, _resolvedTrackKey, StringComparison.Ordinal))
            {
                return;
            }

            if (QQMusicCookieVault.Load(settings.QQMusicFavorite.CookieCipher) is not { HasMusicTicket: true } configuredCredentials)
            {
                SetInactiveUnlocked(QQMusicFavoritePhase.Unconfigured);
                return;
            }

            credentials = configuredCredentials;
            request = new LyricsRequest(snapshot.Title, snapshot.Artist, string.Empty,
                snapshot.Duration > 0 ? snapshot.Duration : null, null, settings.LyricsMatchStrictness,
                SourceAppId: snapshot.SourceId, ArtistSeparators: settings.LyricsArtistSeparators.Separators);

            if (!string.Equals(key, _noMatchDeferredKey, StringComparison.Ordinal))
            {
                _noMatchDeferredKey = key;
                _noMatchDeferredCount = 0;
            }

            InvalidateResolutionUnlocked();
            _resolvedTrackKey = key;
            _qqClientTrack = QQMusicFavoriteResolveKey.IsQqMusicSource(snapshot.SourceId) ? snapshot : null;
            _resolveCts = new CancellationTokenSource();
            cancellationToken = _resolveCts.Token;
            generation = _generation;
            PublishUnlocked(new QQMusicFavoriteState(QQMusicFavoritePhase.Resolving));
        }

        var title = request.Title;
        var artist = request.Artist;
        try
        {
            var cacheOk = await EnsureFavoritesCacheAsync(credentials, cancellationToken);
            if (!cacheOk)
            {
                Publish(generation, QQMusicFavoritePhase.LoginExpired);
                return;
            }

            var playingFromQq = QQMusicFavoriteResolveKey.IsQqMusicSource(request.SourceAppId);
            var (qq, ambiguous) = playingFromQq
                ? await FindNativeTrackAsync(request, cancellationToken)
                : (await SearchTracksAsync(request, cancellationToken), false);

            if (qq is null)
            {
                AppLogService.Current?.Info("QQMusicLike",
                    $"曲目未匹配 / no match: \"{title}\" - \"{artist}\" ambiguous={ambiguous}");
                Publish(generation, QQMusicFavoritePhase.NoMatch);
                if (!ambiguous)
                {
                    ScheduleNoMatchDeferredRetry(key, generation, cancellationToken);
                }
                return;
            }

            int.TryParse(qq.Id, out var songId);
            var resolvedMid = qq.Mid;
            var resolvedId = qq.Id;
            var matchedTitle = string.IsNullOrEmpty(qq.Title) ? title : qq.Title;
            var matchedArtist = string.Join(", ", qq.Artists ?? []);

            // 红心态优先走 IsSongFanByMid（与网页/App 红心同读口）；失败再退回本地歌单缓存。
            // 登录是否有效已由上方 EnsureFavoritesCacheAsync（CgiGetDiss）裁决——IsSongFan 偶发 1000/500003
            // 不得整颗心打成 LoginExpired（实测歌单还能拉、却误报「登录已过期」）。
            // Heart state prefers IsSongFanByMid (same read path as the web/app heart); on failure fall back to the local
            // playlist cache. Login validity is already judged by EnsureFavoritesCacheAsync (CgiGetDiss) above — a transient
            // 1000/500003 from IsSongFan must not paint the whole heart as LoginExpired (measured: diss still loads while
            // the UI falsely said "login expired").
            bool isLiked;
            if (!string.IsNullOrEmpty(resolvedMid))
            {
                var (fanOutcome, isFan) = await QueryIsSongFanAsync(credentials, resolvedMid, cancellationToken).ConfigureAwait(false);
                if (fanOutcome == QQMusicFavoriteOutcome.NotLoggedIn)
                {
                    AppLogService.Current?.Info(
                        "QQMusicLike",
                        $"IsSongFan 报未登录，改用歌单缓存 / IsSongFan says not-logged-in, falling back to liked-diss cache: mid={resolvedMid}");
                }

                if (isFan is { } fan)
                {
                    isLiked = fan;
                }
                else
                {
                    lock (_gate)
                    {
                        isLiked = _likedMids.Contains(resolvedMid) || (songId > 0 && _likedIds.Contains(songId));
                    }
                }
            }
            else
            {
                lock (_gate)
                {
                    isLiked = songId > 0 && _likedIds.Contains(songId);
                }
            }

            // 同名多版本：搜索 mid 未红心时，在「我喜欢」里按曲名+歌手回绑用户真正收藏的那条。
            // Duplicate catalog versions: when the search mid is not hearted, remap onto the liked entry by title+artist.
            if (!isLiked)
            {
                List<QQMusicFavoriteLikedTrack> likedSnapshot;
                lock (_gate)
                {
                    likedSnapshot = _likedTracks.Count == 0
                        ? []
                        : _likedTracks.ToList();
                }

                QQMusicFavoriteLikedTrack? alias;
                if (playingFromQq)
                {
                    var (nativeAlias, ambiguousAlias) = FindNativeAlias(request, qq, likedSnapshot);
                    if (ambiguousAlias)
                    {
                        Publish(generation, QQMusicFavoritePhase.NoMatch);
                        return;
                    }
                    alias = nativeAlias;
                }
                else
                {
                    alias = QQMusicFavoriteLikedAliasPolicy.FindBestAlias(likedSnapshot, title, artist, request.DurationSeconds)
                        ?? QQMusicFavoriteLikedAliasPolicy.FindBestAlias(likedSnapshot, matchedTitle, matchedArtist, request.DurationSeconds);
                }

                if (alias is { Id: > 0 and <= int.MaxValue }
                    && !string.Equals(alias.Mid, resolvedMid, StringComparison.OrdinalIgnoreCase))
                {
                    AppLogService.Current?.Info(
                        "QQMusicLike",
                        $"同名回绑我喜欢版本 / remapped to liked alias: searchMid={resolvedMid} → likedMid={alias.Mid} id={alias.Id}");
                    resolvedMid = alias.Mid;
                    resolvedId = alias.Id.ToString(CultureInfo.InvariantCulture);
                    matchedTitle = string.IsNullOrEmpty(alias.Title) ? matchedTitle : alias.Title;
                    matchedArtist = string.IsNullOrEmpty(alias.Artist) ? matchedArtist : alias.Artist;
                    isLiked = true;
                }
            }

            lock (_gate)
            {
                if (generation != _generation)
                {
                    return;
                }

                _resolvedMid = resolvedMid;
                _resolvedId = resolvedId;
                _noMatchDeferredCount = 0;
                ApplyLikedCacheUnlocked(resolvedMid, resolvedId, isLiked);
                PublishUnlocked(new QQMusicFavoriteState(
                    QQMusicFavoritePhase.Ready,
                    Liked: isLiked,
                    MatchedTitle: matchedTitle,
                    MatchedArtist: matchedArtist) { ClientName = _qqClientTrack?.SourceName ?? "" });
            }

            AppLogService.Current?.Info(
                "QQMusicLike",
                $"曲目已识别 / track resolved: \"{title}\" - \"{artist}\" => liked={isLiked}, mid={resolvedMid}, id={resolvedId}");
        }

        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 换歌导致的取消由新一代评估接管，这里什么都不发布。/ A track-switch cancellation is taken over by the newer
            // generation; nothing is published here.
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("QQMusicLike", $"识别失败 / resolve failed: {ex.Message}");
            Publish(generation, QQMusicFavoritePhase.Error);
            ScheduleNoMatchDeferredRetry(key, generation, cancellationToken);
        }
    }

    private async Task<(QQMusicSearchResult? Candidate, bool Ambiguous)> FindNativeTrackAsync(
        LyricsRequest request, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(3));
        var minimum = QQMusicFavoriteMatchPolicy.ToMinimumMatch(request.MatchStrictness);

        try
        {
            var (candidate, ambiguous) = await QQMusicCatalogLookup.FindWithStatusAsync(_catalogApi, request, budget.Token);
            if (ambiguous)
            {
                return (null, true);
            }
            if (CanResolveTrack(candidate, minimum))
            {
                return (candidate, false);
            }

            var search = LyricsSearch.MatchAsync(LyricsSearch.ToTrackMetadata(request), Searchers.QQMusic, minimum, budget.Token);
            candidate = await search.WaitAsync(budget.Token) as QQMusicSearchResult;
            return (CanResolveTrack(candidate, minimum) && QQMusicCatalogLookup.MatchesRecording(request, candidate)
                ? candidate : null, false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, false);
        }
    }

    private static async Task<QQMusicSearchResult?> SearchTracksAsync(
        LyricsRequest request, CancellationToken cancellationToken)
    {
        var minimum = QQMusicFavoriteMatchPolicy.ToMinimumMatch(request.MatchStrictness);
        var track = LyricsSearch.ToTrackMetadata(request);
        for (var attempt = 1; ; attempt++)
        {
            var match = await LyricsSearch.MatchWithFallbackAsync(
                track, Searchers.QQMusic, minimum, cancellationToken, request.ArtistSeparators);
            if (match is QQMusicSearchResult candidate)
            {
                return CanResolveTrack(candidate, minimum) ? candidate : null;
            }
            if (!QQMusicFavoriteResolveRetryPolicy.ShouldRetryImmediately(attempt))
            {
                return null;
            }

            await Task.Delay(QQMusicFavoriteResolveRetryPolicy.ImmediateRetryDelay, cancellationToken);
        }
    }

    private static bool CanResolveTrack(
        [NotNullWhen(true)] QQMusicSearchResult? candidate, CompareHelper.MatchType minimum) =>
        candidate is { Mid.Length: > 0 } && int.TryParse(candidate.Id, out var id) && id > 0
        && QQMusicFavoriteMatchPolicy.IsAcceptable(candidate.MatchType, minimum);

    internal static (QQMusicFavoriteLikedTrack? Alias, bool Ambiguous) FindNativeAlias(
        LyricsRequest request, QQMusicSearchResult candidate, IReadOnlyList<QQMusicFavoriteLikedTrack> liked)
    {
        if (candidate.DurationMs is not > 0)
        {
            return (null, false);
        }

        // The playlist has no album metadata. Validate the original credits and the
        // catalog recording's duration before binding a write to any different ID.
        var recording = request with { DurationSeconds = candidate.DurationMs.Value / 1000d };
        var aliases = liked.Where(item =>
                item.Id is > 0 and <= int.MaxValue && !string.IsNullOrWhiteSpace(item.Mid) &&
                !string.Equals(item.Mid, candidate.Mid, StringComparison.OrdinalIgnoreCase) &&
                QQMusicCatalogLookup.MatchesRecording(recording, item.Title, item.Artist.Split('/'),
                    album: null, durationMs: item.IntervalSeconds * 1000d))
            .DistinctBy(item => item.Mid, StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return aliases.Length switch
        {
            1 => (aliases[0], false),
            2 => (null, true),
            _ => (null, false)
        };
    }

    /// <summary>
    /// NoMatch/Error 后延迟清掉去重键并再评估一次：接口空窗过去后同一首歌还能再搜，而不是整曲发灰。
    /// After NoMatch/Error, clears the dedup key later and re-evaluates once so a brief empty window does not grey the
    /// heart for the whole track.
    /// </summary>
    private void ScheduleNoMatchDeferredRetry(string key, int generation, CancellationToken cancellationToken)
    {
        int deferredCount;
        lock (_gate)
        {
            if (generation != _generation)
            {
                return;
            }

            if (!QQMusicFavoriteResolveRetryPolicy.ShouldScheduleDeferredRetry(_noMatchDeferredCount))
            {
                return;
            }

            deferredCount = ++_noMatchDeferredCount;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(QQMusicFavoriteResolveRetryPolicy.DeferredRetryDelay, cancellationToken);
                lock (_gate)
                {
                    if (generation != _generation)
                    {
                        return;
                    }

                    if (!string.Equals(key, _resolvedTrackKey, StringComparison.Ordinal))
                    {
                        return;
                    }

                    if (_state.Phase is not (QQMusicFavoritePhase.NoMatch or QQMusicFavoritePhase.Error))
                    {
                        return;
                    }

                    // 清键让下一次 EvaluateAsync 重新搜；世代不变则快照未变，仍走同一曲。
                    // Clearing the key lets the next EvaluateAsync search again; with an unchanged generation the snapshot
                    // is still the same track.
                    _resolvedTrackKey = null;
                }

                AppLogService.Current?.Info(
                    "QQMusicLike",
                    $"NoMatch 延迟再搜 / deferred re-resolve {deferredCount}/{QQMusicFavoriteResolveRetryPolicy.DeferredRetryCount}");
                EvaluateNow();
            }
            catch (OperationCanceledException)
            {
                // 换歌取消。 / Cancelled by a track switch.
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Info("QQMusicLike", $"延迟再搜异常 / deferred re-resolve error: {ex.Message}");
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// 确保「我喜欢」歌单缓存有效。
    /// 策略：
    /// 1. 缓存为空或 forceRefresh 时，请求 CgiGetDiss (song_begin: 0, song_num: 2000) 拉取全量歌单；
    /// 2. 缓存距上次刷新超过 30 秒时，轻量请求 CgiGetDiss (song_begin: 0, song_num: 1) 读取 dirinfo.songnum 与 mtime；
    ///    若发生变动，再触发全量同步。
    /// Ensures the "I like" playlist cache is fresh.
    /// Strategy:
    /// 1. When the cache is empty or on forceRefresh, requests CgiGetDiss to pull the full playlist;
    /// 2. When the cache is older than 30s, probes CgiGetDiss (song_num: 1) for dirinfo.songnum and mtime;
    ///    triggers a full sync if changes are detected.
    /// </summary>
    private async Task<bool> EnsureFavoritesCacheAsync(
        QQMusicCookieCredentials credentials,
        CancellationToken cancellationToken,
        bool forceRefresh = false)
    {
        var now = DateTime.UtcNow;
        lock (_gate)
        {
            if (!forceRefresh && _likedMids.Count > 0 && (now - _lastCacheRefreshUtc) < TimeSpan.FromSeconds(30))
            {
                return true;
            }
        }

        var gtk = QQMusicCookiePolicy.ComputeGtk(credentials.Skey);
        var url = $"https://u.y.qq.com/cgi-bin/musicu.fcg?g_tk={gtk}";

        bool needFull = forceRefresh;
        lock (_gate)
        {
            if (_likedMids.Count == 0)
            {
                needFull = true;
            }
        }

        if (!needFull)
        {
            try
            {
                var probeBody = QQMusicFavoriteRequestBuilder.BuildGetDissRequest(credentials, songBegin: 0, songNum: 1);
                using var probeDoc = await PostJsonAsync(url, probeBody, credentials, cancellationToken);
                var (rootCode, reqCode) = ReadMusicuCodes(probeDoc);
                if (rootCode != 0 || reqCode != 0)
                {
                    if (reqCode is 1000 or 500003 or 2000 or 2002)
                    {
                        return false;
                    }
                    return false;
                }

                if (probeDoc.RootElement.TryGetProperty("req", out var req) &&
                    req.TryGetProperty("data", out var data) &&
                    data.TryGetProperty("dirinfo", out var dirinfo))
                {
                    var songNum = ReadInt(dirinfo, "songnum") ?? 0;
                    var mtime = ReadLong(dirinfo, "mtime") ?? 0;
                    lock (_gate)
                    {
                        if (songNum == _lastKnownSongNum && mtime == _lastKnownMTime)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            _lastCacheRefreshUtc = now;
                            return true;
                        }
                    }
                }
                needFull = true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Info("QQMusicLike", $"探活我喜欢歌单异常 / probe liked diss error: {ex.Message}");
                lock (_gate)
                {
                    if (_likedMids.Count > 0)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        if (needFull)
        {
            try
            {
                var fullBody = QQMusicFavoriteRequestBuilder.BuildGetDissRequest(credentials, songBegin: 0, songNum: 2000);
                using var fullDoc = await PostJsonAsync(url, fullBody, credentials, cancellationToken);
                var (rootCode, reqCode) = ReadMusicuCodes(fullDoc);
                if (rootCode != 0 || reqCode != 0)
                {
                    if (reqCode is 1000 or 500003 or 2000 or 2002)
                    {
                        return false;
                    }
                    return false;
                }

                var tempMids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var tempIds = new HashSet<long>();
                var tempTracks = new List<QQMusicFavoriteLikedTrack>();
                int songNum = 0;
                long mtime = 0;

                if (fullDoc.RootElement.TryGetProperty("req", out var req) &&
                    req.TryGetProperty("data", out var data))
                {
                    if (data.TryGetProperty("dirinfo", out var dirinfo))
                    {
                        songNum = ReadInt(dirinfo, "songnum") ?? 0;
                        mtime = ReadLong(dirinfo, "mtime") ?? 0;
                    }

                    if (data.TryGetProperty("songlist", out var songlist) && songlist.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in songlist.EnumerateArray())
                        {
                            var mid = ReadString(item, "mid") ?? ReadString(item, "songmid");
                            if (string.IsNullOrEmpty(mid))
                            {
                                continue;
                            }

                            tempMids.Add(mid);
                            var id = ReadLong(item, "id") ?? ReadLong(item, "songid") ?? 0;
                            if (id > 0)
                            {
                                tempIds.Add(id);
                            }

                            var songTitle = ReadString(item, "name")
                                ?? ReadString(item, "songname")
                                ?? ReadString(item, "title")
                                ?? string.Empty;
                            var songArtist = ReadSingerNames(item);
                            var interval = ReadInt(item, "interval");
                            tempTracks.Add(new QQMusicFavoriteLikedTrack(mid, id, songTitle, songArtist, interval));
                        }
                    }
                }

                lock (_gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _likedMids.Clear();
                    foreach (var m in tempMids) _likedMids.Add(m);

                    _likedIds.Clear();
                    foreach (var i in tempIds) _likedIds.Add(i);

                    _likedTracks.Clear();
                    _likedTracks.AddRange(tempTracks);

                    _lastKnownSongNum = songNum;
                    _lastKnownMTime = mtime;
                    _lastCacheRefreshUtc = DateTime.UtcNow;
                }

                AppLogService.Current?.Info("QQMusicLike", $"已刷新我喜欢歌单缓存 / liked diss cache refreshed: count={tempMids.Count}, songnum={songNum}");
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Info("QQMusicLike", $"拉取我喜欢歌单异常 / fetch liked diss error: {ex.Message}");
                return false;
            }
        }

        return true;
    }


    private void InvalidateResolutionUnlocked()
    {
        _clientTrack = null;
        _applyPlayerFavorite = null;
        _webDocument = null;
        _nextClientRead = 0;
        _clientSpotifyTrack = null;
        _clientReading = false;
        _qqClientTrack = null;
        _resolvedNetEaseSongId = null;
        _resolvedTrackKey = null;
        _resolvedMid = null;
        _resolvedId = null;
        _generation++;
        var oldResolution = _resolveCts;
        _resolveCts = null;
        // Cancel without synchronously disposing while in-flight async readers may still pass the token
        // into CreateLinkedTokenSource or Task.Delay; plain un-timered CancellationTokenSource holds no kernel handles.
        oldResolution?.Cancel();
    }

    private void SetInactiveUnlocked(QQMusicFavoritePhase phase)
    {
        if (_resolveCts is not null)
        {
            InvalidateResolutionUnlocked();
            _noMatchDeferredKey = null;
            _noMatchDeferredCount = 0;
        }

        if (_state.Phase != phase)
        {
            PublishUnlocked(new QQMusicFavoriteState(phase));
        }
    }

    private void Publish(int generation, QQMusicFavoritePhase phase)
    {
        lock (_gate)
        {
            if (generation == _generation)
            {
                PublishUnlocked(new QQMusicFavoriteState(phase));
            }
        }
    }

    private void PublishUnlocked(QQMusicFavoriteState state)
    {
        _state = state;
        var generation = _generation;
        _ = _dispatcher.BeginInvoke(() =>
        {
            lock (_gate)
            {
                if (generation == _generation && ReferenceEquals(state, _state))
                {
                    StateChanged?.Invoke(this, state);
                }
            }
        }, DispatcherPriority.Normal);
    }

    #region HTTP

    /// <summary>请求共同的浏览器化头：QQ 的网关会按 Referer/UA 做基础风控。/ The shared browser-ish headers: QQ gateways do basic risk checks on Referer/UA.</summary>
    private void ApplyBrowserHeaders(HttpRequestMessage request, string referer) 
    {
        request.Headers.TryAddWithoutValidation("Referer", referer);
        request.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
    }

    private async Task<JsonDocument> PostJsonAsync(string url, string jsonBody, QQMusicCookieCredentials credentials, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        ApplyBrowserHeaders(request, "https://y.qq.com/");
        request.Headers.TryAddWithoutValidation("Cookie", credentials.RawCookie);
        request.Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    /// <summary>读取 musicu 应答的两级 code：根 code 是网关层，req.code 是业务层；缺哪层都按结构异常处理。/ Reads musicu's two-level codes: the root code is the gateway layer, req.code the business layer; a missing level counts as structural trouble.</summary>
    private static (int? RootCode, int? ReqCode) ReadMusicuCodes(JsonDocument document)
    {
        var root = document.RootElement;
        int? reqCode = null;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("req", out var req) && req.ValueKind == JsonValueKind.Object)
        {
            reqCode = ReadInt(req, "code");
        }

        return (ReadInt(root, "code"), reqCode);
    }

    /// <summary>
    /// 写通道：musics.fcg + zzc 签名（<see cref="QQMusicRequestSigner"/>），写后读优先
    /// <c>IsSongFanByMid</c>，不行再强制刷新「我喜欢」歌单用 mid/id 对账（IsSongFan 对本账号常误报未登录）。
    /// The write channel: musics.fcg + zzc signature (see <see cref="QQMusicRequestSigner"/>); post-write verify prefers
    /// <c>IsSongFanByMid</c>, then force-refreshes the liked diss and checks mid/id (IsSongFan often false-alarms not-logged-in).
    /// </summary>
    private async Task<QQMusicFavoriteOutcome> SendSetLikedAsync(
        bool liked,
        string? mid,
        int songId,
        int generation,
        MediaSnapshot? qqTrack,
        CancellationToken cancellationToken)
    {
        var credentials = qqTrack is null
            ? await EnsureFreshCredentialsAsync(cancellationToken).ConfigureAwait(false)
            : LoadCredentials();
        if (credentials is not { HasMusicTicket: true })
        {
            return QQMusicFavoriteOutcome.NotLoggedIn;
        }

        lock (_gate)
        {
            if (generation != _generation)
            {
                return QQMusicFavoriteOutcome.Failed;
            }
        }

        if (string.IsNullOrEmpty(mid) || songId <= 0)
        {
            return QQMusicFavoriteOutcome.Failed;
        }

        if (qqTrack is not null)
        {
            var started = Stopwatch.GetTimestamp();
            void OnConfirmationRequested()
            {
                AppLogService.Current?.Info("QQMusicLike", $"QQ confirmation requested: liked={liked} id={songId}");
                lock (_gate)
                {
                    if (generation == _generation)
                        PublishUnlocked(_state with { AwaitingClientConfirmation = true });
                }
            }
            if (!await QQMusicClientFavorite.TrySetResolvedAsync(qqTrack, songId, liked, cancellationToken,
                    OnConfirmationRequested).ConfigureAwait(false))
                return QQMusicFavoriteOutcome.Failed;
            AppLogService.Current?.Info("QQMusicLike", $"QQ client command finished: liked={liked} id={songId} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}");
            return await VerifyAfterWriteAsync(credentials, mid, songId, liked, generation, cancellationToken, nativeClient: true).ConfigureAwait(false);
        }

        var body = QQMusicFavoriteRequestBuilder.BuildSetLikedBody(credentials, songId, liked);
        var sign = QQMusicRequestSigner.ZzcSign(body);
        try
        {
            var writeOutcome = await PostSignedWriteAsync(
                $"https://u6.y.qq.com/cgi-bin/musics.fcg?_={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}&sign={sign}",
                body,
                credentials,
                cancellationToken).ConfigureAwait(false);
            AppLogService.Current?.Info(
                "QQMusicLike",
                $"红心写入回包 / heart write reply: liked={liked} mid={mid} id={songId} outcome={writeOutcome}");
            if (writeOutcome == QQMusicFavoriteOutcome.NotLoggedIn)
            {
                // 票据刚刷过仍 1000：按未登录处理。/ Still 1000 after a refresh: treat as not logged in.
                return QQMusicFavoriteOutcome.NotLoggedIn;
            }

            if (writeOutcome == QQMusicFavoriteOutcome.Failed)
            {
                // 业务拒绝（如 80105）仍走写后读，避免误杀幂等成功。/ Business reject (e.g. 80105) still write-then-reads in case of idempotent success.
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("QQMusicLike", $"签名写通道异常 / signed write error: {ex.Message}");
            return QQMusicFavoriteOutcome.Failed;
        }

        return await VerifyAfterWriteAsync(credentials, mid, songId, liked, generation, cancellationToken).ConfigureAwait(false);
    }

    private async Task<QQMusicFavoriteOutcome> VerifyAfterWriteAsync(QQMusicCookieCredentials credentials,
        string mid, int songId, bool liked, int generation, CancellationToken cancellationToken, bool nativeClient = false)
    {
        // 写后读：最多 MaxVerifyAttempts 次；IsSongFan 可用则用之，否则拉歌单对账。
        // Write-then-read: up to MaxVerifyAttempts; use IsSongFan when it works, else reconcile via liked-diss pull.
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (generation != _generation)
                {
                    return QQMusicFavoriteOutcome.Failed;
                }
            }

            var retry = QQMusicFavoriteWriteVerifyPolicy.ShouldRetryVerify(attempt);
            var verified = await TryVerifyLikedAsync(credentials, mid, songId, liked,
                checkPlaylistOnMismatch: !nativeClient || !retry, cancellationToken).ConfigureAwait(false);
            if (verified == QQMusicFavoriteOutcome.Success)
            {
                AppLogService.Current?.Info("QQMusicLike", $"红心写后校验通过 / heart write verified: liked={liked} mid={mid} attempt={attempt}");
                return QQMusicFavoriteOutcome.Success;
            }

            if (verified == QQMusicFavoriteOutcome.NotLoggedIn)
            {
                return QQMusicFavoriteOutcome.NotLoggedIn;
            }

            if (!retry)
            {
                AppLogService.Current?.Info("QQMusicLike",
                    $"红心写后校验未对齐 / heart write not confirmed: liked={liked} mid={mid} attempts={attempt}");
                return QQMusicFavoriteOutcome.Failed;
            }

            // The desktop client can take a second to sync. Give its single-track read
            // time to catch up before fetching the full playlist on the final attempt.
            var delay = nativeClient && attempt == 2
                ? TimeSpan.FromSeconds(1.2) : QQMusicFavoriteWriteVerifyPolicy.VerifyRetryDelay;
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 写后对账：IsSongFan 命中目标即成功；否则强制刷新 CgiGetDiss，以歌单里是否含 mid/id 为准。
    /// Post-write reconcile: IsSongFan matching the target wins; otherwise force-refresh CgiGetDiss and judge by mid/id membership.
    /// </summary>
    private async Task<QQMusicFavoriteOutcome> TryVerifyLikedAsync(
        QQMusicCookieCredentials credentials,
        string mid,
        int songId,
        bool liked,
        bool checkPlaylistOnMismatch,
        CancellationToken cancellationToken)
    {
        var (_, isFan) = await QueryIsSongFanAsync(credentials, mid, cancellationToken).ConfigureAwait(false);
        if (QQMusicFavoriteWriteVerifyPolicy.MatchesTarget(isFan, liked))
        {
            return QQMusicFavoriteOutcome.Success;
        }
        if (isFan.HasValue && !checkPlaylistOnMismatch)
            return QQMusicFavoriteOutcome.Failed;

        // IsSongFan 报未登录/失败不代表 Cookie 死了——改拉「我喜欢」歌单（与设置页验证同口）。
        // IsSongFan not-logged-in/failure does not mean the cookie is dead — pull the liked diss (same path as settings verify).
        var cacheOk = await EnsureFavoritesCacheAsync(credentials, cancellationToken, forceRefresh: true).ConfigureAwait(false);
        if (!cacheOk)
        {
            return QQMusicFavoriteOutcome.NotLoggedIn;
        }

        bool inCache;
        lock (_gate)
        {
            inCache = _likedMids.Contains(mid) || (songId > 0 && _likedIds.Contains(songId));
        }

        return inCache == liked ? QQMusicFavoriteOutcome.Success : QQMusicFavoriteOutcome.Failed;
    }

    /// <summary>
    /// 单曲红心查询：musicu 无签名读通道 + SongFavRead/IsSongFanByMid。
    /// Single-track heart query: unsigned musicu read channel + SongFavRead/IsSongFanByMid.
    /// </summary>
    private async Task<(QQMusicFavoriteOutcome Outcome, bool? IsFan)> QueryIsSongFanAsync(
        QQMusicCookieCredentials credentials,
        string songMid,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await QueryIsSongFanOnceAsync(credentials, songMid, cancellationToken).ConfigureAwait(false);
            if (result.Outcome != QQMusicFavoriteOutcome.NotLoggedIn)
            {
                return result;
            }

            // 1000：强制换票再查一次（绕过 30 分钟节流）。
            // 1000: force one refresh and retry (bypass the 30-minute throttle).
            _lastMusickeyRefreshUtc = DateTime.MinValue;
            var fresh = await EnsureFreshCredentialsAsync(cancellationToken).ConfigureAwait(false);
            if (fresh is null)
            {
                return result;
            }

            return await QueryIsSongFanOnceAsync(fresh, songMid, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("QQMusicLike", $"IsSongFan 查询异常 / IsSongFan query error: {ex.Message}");
            return (QQMusicFavoriteOutcome.Failed, null);
        }
    }

    private async Task<(QQMusicFavoriteOutcome Outcome, bool? IsFan)> QueryIsSongFanOnceAsync(
        QQMusicCookieCredentials credentials,
        string songMid,
        CancellationToken cancellationToken)
    {
        var gtk = QQMusicCookiePolicy.ComputeGtk(credentials.Skey);
        var url = $"https://u.y.qq.com/cgi-bin/musicu.fcg?g_tk={gtk}";
        var body = QQMusicFavoriteRequestBuilder.BuildIsSongFanRequest(credentials, songMid);
        using var document = await PostJsonAsync(url, body, credentials, cancellationToken).ConfigureAwait(false);
        var (rootCode, reqCode) = ReadMusicuCodes(document);
        var outcome = QQMusicFavoriteResponsePolicy.FromMusicu(rootCode, reqCode);
        if (outcome != QQMusicFavoriteOutcome.Success)
        {
            return (outcome, null);
        }

        return (QQMusicFavoriteOutcome.Success, QQMusicFavoriteWriteVerifyPolicy.TryReadFan(document.RootElement, songMid));
    }

    /// <summary>
    /// 签名写请求：未带 encoding=ag-1 时回包是明文 JSON（实测），按 musicu 两级 code 判定；
    /// HTTP 非成功或非 JSON 视为失败。加密 ag-1 回包暂未解码，同样按失败处理。
    /// Signed write: without encoding=ag-1 the reply is plaintext JSON (measured) and judged by musicu's two-level codes;
    /// non-success HTTP or non-JSON counts as failure. Encrypted ag-1 replies are not decoded yet and also count as failure.
    /// </summary>
    private async Task<QQMusicFavoriteOutcome> PostSignedWriteAsync(
        string url,
        string jsonBody,
        QQMusicCookieCredentials credentials,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        ApplyBrowserHeaders(request, "https://y.qq.com/");
        request.Headers.TryAddWithoutValidation("Origin", "https://y.qq.com");
        request.Headers.TryAddWithoutValidation("Cookie", credentials.RawCookie);
        request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"signed write HTTP {(int)response.StatusCode}");
        }

        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var trimmed = text.TrimStart();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            AppLogService.Current?.Info("QQMusicLike", $"签名写回包非 JSON / signed write non-JSON len={text.Length}");
            return QQMusicFavoriteOutcome.Failed;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var (rootCode, reqCode) = ReadMusicuCodes(document);
            var retCode = TryReadWriteRetCode(document.RootElement);
            AppLogService.Current?.Info(
                "QQMusicLike",
                $"签名写业务码 / signed write codes: root={rootCode} req={reqCode} ret={retCode}");
            // PlaylistDetailWrite 对「我喜欢」常回 req=80105 但 retCode=0，且加歌实测会落库——交给写后读裁决。
            // PlaylistDetailWrite often answers req=80105 with retCode=0 for "I like", and adds do land — defer to write-then-read.
            return QQMusicFavoriteResponsePolicy.FromPlaylistWrite(rootCode, reqCode, retCode);
        }
        catch (JsonException)
        {
            return QQMusicFavoriteOutcome.Failed;
        }
    }

    /// <summary>
    /// 写前刷新 musickey：过期票据会导致 musicasset 一律 1000，而 CgiGetDiss 仍可读，表现为「读通写不通」。
    /// 同一进程内 30 分钟内不重复打 Login（避免换歌刷爆）。
    /// Refreshes musickey before writes: a stale ticket makes every musicasset call answer 1000 while CgiGetDiss still works —
    /// the "reads work, writes don't" symptom. At most once per 30 minutes in-process (avoid hammering Login on track changes).
    /// </summary>
    private async Task<QQMusicCookieCredentials?> EnsureFreshCredentialsAsync(CancellationToken cancellationToken)
    {
        var credentials = LoadCredentials();
        if (credentials is null || !credentials.HasMusicTicket)
        {
            return null;
        }

        lock (_gate)
        {
            if (_lastMusickeyRefreshUtc != DateTime.MinValue
                && DateTime.UtcNow - _lastMusickeyRefreshUtc < TimeSpan.FromMinutes(30))
            {
                return _sessionCredentials ?? credentials;
            }

            // 先占位节流，避免并发 Login → 写盘 → SettingsChanged 风暴。
            // Claim the throttle slot first so concurrent Logins cannot storm settings via SettingsChanged.
            _lastMusickeyRefreshUtc = DateTime.UtcNow;
        }

        try
        {
            var refreshed = await QQMusicSessionRefresh.TryRefreshAsync(_http, credentials, cancellationToken).ConfigureAwait(false);
            if (refreshed is null || string.IsNullOrEmpty(refreshed.MusicTicket))
            {
                return credentials;
            }

            if (string.Equals(refreshed.MusicTicket, credentials.MusicTicket, StringComparison.Ordinal))
            {
                lock (_gate) { _sessionCredentials = credentials; }
                return credentials;
            }

            lock (_gate) { _sessionCredentials = refreshed; }

            // 静默落盘：更新 Cookie 密文但不触发 ResetAndRefresh。
            // Persist quietly: update the cipher without ResetAndRefresh.
            var cipher = QQMusicCookieVault.Save(refreshed.RawCookie);
            if (!string.IsNullOrEmpty(cipher))
            {
                Interlocked.Exchange(ref _suppressCredentialSettingsChanged, 1);
                try
                {
                    SettingsManager.SetQQMusicFavoriteSettings(
                        SettingsManager.Current.QQMusicFavorite with { CookieCipher = cipher });
                }
                finally
                {
                    Interlocked.Exchange(ref _suppressCredentialSettingsChanged, 0);
                }

                AppLogService.Current?.Info(
                    "QQMusicLike",
                    $"已刷新 musickey / musickey refreshed: oldLen={credentials.MusicTicket.Length} newLen={refreshed.MusicTicket.Length}");
            }

            return refreshed;
        }
        catch (OperationCanceledException)
        {
            lock (_gate) { _lastMusickeyRefreshUtc = DateTime.MinValue; }
            throw;
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("QQMusicLike", $"musickey 刷新失败 / musickey refresh failed: {ex.Message}");
            return credentials;
        }
    }

    /// <summary>
    /// 设置页「保存并验证」用的凭据核验：解密设置里的 Cookie，通过拉取「我喜欢」歌单（CgiGetDiss）验证登录态并初始化缓存。
    /// The credential check behind the settings page's "save and verify": decrypt the cookie from settings and verify
    /// by fetching the "I like" playlist (CgiGetDiss), simultaneously initializing the cache.
    /// </summary>
    public async Task<QQMusicFavoriteVerification> VerifyCredentialsAsync(CancellationToken cancellationToken = default)
    {
        var credentials = await EnsureFreshCredentialsAsync(cancellationToken).ConfigureAwait(false);
        if (credentials is null || !credentials.HasMusicTicket)
        {
            return new QQMusicFavoriteVerification(QQMusicFavoriteOutcome.NotLoggedIn, string.Empty);
        }

        var ok = await EnsureFavoritesCacheAsync(credentials, cancellationToken, forceRefresh: true);
        var outcome = ok ? QQMusicFavoriteOutcome.Success : QQMusicFavoriteOutcome.NotLoggedIn;
        return new QQMusicFavoriteVerification(outcome, credentials.Uin);
    }

    private QQMusicCookieCredentials? LoadCredentials()
    {
        lock (_gate)
        {
            if (_sessionCredentials is not null)
            {
                return _sessionCredentials;
            }
        }

        return QQMusicCookieVault.Load(SettingsManager.Current.QQMusicFavorite.CookieCipher);
    }

    private static int? TryReadWriteRetCode(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("req", out var req) || req.ValueKind != JsonValueKind.Object) return null;
        if (!req.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
        return ReadInt(data, "retCode");
    }

    /// <summary>读取 JSON 对象上的整数字段；缺失或类型不符返回 null。/ Reads an integer property; missing or mistyped returns null.</summary>
    private static int? ReadInt(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (element.TryGetProperty(propertyName, out var value))
        {
            if (value.TryGetInt32(out var number)) return number;
            if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed)) return parsed;
        }

        return null;
    }

    private static long? ReadLong(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (element.TryGetProperty(propertyName, out var value))
        {
            if (value.TryGetInt64(out var num)) return num;
            if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out var parsed)) return parsed;
        }

        return null;
    }

    private static string? ReadString(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    /// <summary>从歌单项读歌手名：支持 singer 数组 / 字符串 / singername。/ Reads artist names from a song item: singer array/string or singername.</summary>
    private static string ReadSingerNames(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        if (item.TryGetProperty("singer", out var singer))
        {
            if (singer.ValueKind == JsonValueKind.Array)
            {
                var names = new List<string>();
                foreach (var entry in singer.EnumerateArray())
                {
                    var name = ReadString(entry, "name") ?? ReadString(entry, "title");
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        names.Add(name);
                    }
                }

                if (names.Count > 0)
                {
                    return string.Join("/", names);
                }
            }
            else if (singer.ValueKind == JsonValueKind.String)
            {
                return singer.GetString() ?? string.Empty;
            }
        }

        return ReadString(item, "singername")
            ?? ReadString(item, "artist")
            ?? string.Empty;
    }

    #endregion
}
