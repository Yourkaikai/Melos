using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Lyricify.Lyrics.Searchers;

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
    private readonly object _gate = new();

    private QQMusicFavoriteState _state = QQMusicFavoriteState.Disabled;
    private string? _resolvedTrackKey;
    private string? _resolvedMid;
    private string? _resolvedId;
    private MediaSnapshot? _qqClientTrack;
    private bool _qqRequireTrackNumber;
    private CancellationTokenSource? _resolveCts;
    // A cloud write targets an identified song, not the current player window.
    // Only changing credentials or disposing the service retires that authority.
    private CancellationTokenSource? _cloudWrites;
    private CancellationToken CloudWriteTokenUnlocked() =>
        _disposed ? new CancellationToken(true) : (_cloudWrites ??= new()).Token;

    private void RetireCloudWritesUnlocked()
    {
        if (_cloudWrites is not { } pending) return;
        _cloudWrites = null;
        _ = CancelAndDisposeAsync(pending);

        static async Task CancelAndDisposeAsync(CancellationTokenSource source)
        {
            try { await source.CancelAsync().ConfigureAwait(false); }
            catch (AggregateException ex) { Debug.WriteLine(ex); }
            finally { source.Dispose(); }
        }
    }
    private int _generation;
    // Saved-login checks can outlive a track and may run with no active playback at all.
    private int _libraryRevision;
    private bool _disposed;
    private bool _displayOff;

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
    private int _suppressNetEaseSettingsChanged;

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

    internal QQMusicFavoriteService(MediaSessionService mediaSessions, Dispatcher dispatcher, HttpMessageHandler? handler = null)
    {
        _mediaSessions = mediaSessions;
        _dispatcher = dispatcher;
        _http = new HttpClient(handler ?? new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            // UseCookies=false：Cookie 完全由我们按请求注入（用户的登录凭据），不能让容器自己管理 Cookie
            // 把别的响应 Set-Cookie 混进来污染鉴权头。
            // UseCookies=false: cookies are injected per request by us (the user's login credential); the container must not
            // manage a cookie jar that could mix other responses' Set-Cookie into the auth header.
            MaxResponseContentBufferSize = 8 * 1024 * 1024,
            Timeout = TimeSpan.FromSeconds(8)
        };
        _mediaSessions.SnapshotChanged += OnSnapshotChanged;
        AFMediaBar.Resources.Translations.LanguageChanged += OnSourceLanguageChanged;
        SpotifyTransport.Current.ConnectionChanged += OnSpotifyAuthorizationChanged;
        SettingsManager.SettingsChanged += OnSettingsChanged;
        if (_mediaSessions.CurrentSnapshot is { IsConnected: true }) EvaluateNow();
    }

    /// <summary>参与者名称，只用于诊断。/ Participant name, used for diagnostics only.</summary>
    public string PruneParticipantName => "qqmusic-favorites";

    /// <inheritdoc />
    public void Prune(MemoryPruneLevel level)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            var wasOff = _displayOff;
            _displayOff = level >= MemoryPruneLevel.DisplayOff;
            if (_displayOff)
                SetInactiveUnlocked(QQMusicFavoritePhase.Disabled);
            else if (wasOff && !_displayOff)
                EvaluateNow();

            if (level < MemoryPruneLevel.Idle)
                return;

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
        AFMediaBar.Resources.Translations.LanguageChanged -= OnSourceLanguageChanged;
        SpotifyTransport.Current.ConnectionChanged -= OnSpotifyAuthorizationChanged;
        SettingsManager.SettingsChanged -= OnSettingsChanged;
        lock (_gate)
        {
            _disposed = true;
            RetireCloudWritesUnlocked();
            InvalidateResolutionUnlocked();
            _state = QQMusicFavoriteState.Disabled;
        }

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
            _sessionCredentials = null;
            _lastMusickeyRefreshUtc = DateTime.MinValue;
            if (_resolveCts is not null)
            {
                InvalidateResolutionUnlocked();
            }
            _noMatchDeferredKey = null;
            _noMatchDeferredCount = 0;
            RetireCloudWritesUnlocked();
            _libraryRevision++;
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
        int revision;
        string? originalKey;
        bool target;
        bool previous;
        MediaSnapshot? qqTrack;
        CancellationToken writeToken;
        lock (_gate)
        {
            var before = _state;
            if (!before.CanToggle || (expectedState is not null && !ReferenceEquals(before, expectedState)))
            {
                return;
            }

            if (_clientTrack is { } nativeTrack)
            {
                // CurrentSnapshot is published before the change notification reaches us.
                if (IsCurrentClientSelection()) StartClientFavoriteUnlocked(nativeTrack, !before.Liked!.Value);
                return;
            }

            if (_resolvedNetEaseSongId is { } netEaseSongId)
            {
                if (_mediaSessions.CurrentSnapshot is { IsConnected: true } selectedCloud &&
                    SupportsNetEaseCloud(selectedCloud.SourceId) && NetEaseCloudKey(selectedCloud) == _resolvedTrackKey)
                    StartNetEaseCloudToggleUnlocked(netEaseSongId, before.Liked == true, before);
                return;
            }

            if (_resolvedMid is not { Length: > 0 } resolvedMid ||
                _resolvedId is not { } resolvedId || !int.TryParse(resolvedId, out songId) || songId <= 0)
            {
                AppLogService.Current?.Info("QQMusicLike", "红心切换缺少 mid/songId，放弃 / heart toggle missing mid/songId, aborted");
                return;
            }

            if (_qqClientTrack is { } selected && (_mediaSessions.CurrentSnapshot is not { } current ||
                !QQMusicFavoriteResolveKey.SameRecording(selected, current)))
                return;

            mid = resolvedMid;
            id = resolvedId;
            generation = _generation;
            revision = _libraryRevision;
            originalKey = _resolvedTrackKey;
            qqTrack = _qqClientTrack;
            if (_resolveCts is null) return;
            writeToken = qqTrack is null ? CloudWriteTokenUnlocked() : _resolveCts.Token;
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
            // A dismissed dialog can mean Cancel. Remember that possibility through the account readback.
            var prompted = false;
            void OnConfirmationChanged(bool waiting)
            {
                if (waiting)
                {
                    prompted = true;
                    AppLogService.Current?.Info("QQMusicLike", $"QQ confirmation requested: liked={target} id={songId}");
                }
                lock (_gate)
                {
                    if (generation == _generation)
                        PublishUnlocked(_state with { AwaitingClientConfirmation = waiting });
                }
            }

            var outcome = QQMusicFavoriteOutcome.Failed;
            try
            {
                outcome = await SendSetLikedAsync(liked: target, mid, songId, generation, qqTrack, writeToken,
                    OnConfirmationChanged).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLogService.Current?.Info("QQMusicLike", $"异步写红心异常 / async heart write error: {ex.Message}");
            }
            lock (_gate)
            {
                if (generation != _generation)
                {
                    if (revision != _libraryRevision || _disposed) return;
                    // A click may have reached the server before the song changed or verification was cancelled.
                    _lastCacheRefreshUtc = DateTime.MinValue;
                    _lastKnownSongNum = -1;
                    if (outcome == QQMusicFavoriteOutcome.Success) ApplyLikedCacheUnlocked(mid, id, target);
                    RefreshReturnedTrackUnlocked(originalKey);
                    return;
                }
                FinishToggle(generation, mid, id, target, previous, outcome, prompted);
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
        QQMusicFavoriteOutcome outcome,
        bool prompted)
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

            if (!prompted)
                AppLogService.Current?.Info("QQMusicLike", $"红心写后校验失败，已回滚 / heart write verify failed, rolled back: target={target}");
            PublishUnlocked(_state with
            {
                IsBusy = false,
                Liked = previous,
                PendingLiked = null,
                AwaitingClientConfirmation = false,
                WriteUnconfirmed = _qqClientTrack is not null && !prompted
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

    private QQMusicFavoriteSettings _lastQQSettings = SettingsManager.Current.QQMusicFavorite;
    private NetEaseFavoriteSettings _lastNetEaseSettings = SettingsManager.Current.NetEaseFavorite;
    private LyricsMatchStrictness _strictness = SettingsManager.Current.LyricsMatchStrictness;
    private IReadOnlyList<string> _artistSeparators = SettingsManager.Current.LyricsArtistSeparators.Separators ?? [];

    private void RefreshReturnedTrackUnlocked(string? originalKey)
    {
        if (_disposed || _displayOff || _state.IsBusy || originalKey is null || originalKey != _resolvedTrackKey) return;
        InvalidateResolutionUnlocked();
        _ = _dispatcher.BeginInvoke(EvaluateNow);
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName is not (null or nameof(AppSettings.QQMusicFavorite) or nameof(AppSettings.NetEaseFavorite)
            or nameof(AppSettings.LyricsArtistSeparators) or nameof(AppSettings.LyricsMatchStrictness))) return;
        var settings = SettingsManager.Current;
        bool credentialsChanged;
        lock (_gate)
        {
            if (_disposed) return;
            credentialsChanged = _lastQQSettings != settings.QQMusicFavorite && Volatile.Read(ref _suppressCredentialSettingsChanged) == 0 ||
                _lastNetEaseSettings != settings.NetEaseFavorite && Volatile.Read(ref _suppressNetEaseSettingsChanged) == 0;
            _lastQQSettings = settings.QQMusicFavorite;
            _lastNetEaseSettings = settings.NetEaseFavorite;
            bool matchingChanged = !_artistSeparators.SequenceEqual(settings.LyricsArtistSeparators.Separators ?? []) ||
                _strictness != settings.LyricsMatchStrictness;
            _artistSeparators = settings.LyricsArtistSeparators.Separators ?? [];
            _strictness = settings.LyricsMatchStrictness;
            if (!credentialsChanged && !matchingChanged) return;
            if (!credentialsChanged) InvalidateResolutionUnlocked();
        }
        if (credentialsChanged) ResetAndRefresh();
        else EvaluateNow();
    }

    private void EvaluateNow() => _ = EvaluateAsync();

    // An error click can only request another read, even if a queued response just made the heart actionable.
    internal Task InvokeFavoriteAsync(QQMusicFavoriteState displayed) =>
        displayed.Phase == QQMusicFavoritePhase.Error ? EvaluateCurrentAsync(displayed) : ToggleLikeAsync(displayed);

    private Task EvaluateAsync() => EvaluateCurrentAsync(null);

    private async Task EvaluateCurrentAsync(QQMusicFavoriteState? retry)
    {
        QQMusicCookieCredentials credentials;
        LyricsRequest request;
        QQMusicFavoriteEdition edition;
        int libraryRevision;
        string key;
        int generation;
        CancellationToken cancellationToken;
        lock (_gate)
        {
            if (_disposed || _displayOff)
            {
                return;
            }

            var snapshot = _mediaSessions.CurrentSnapshot ?? MediaSnapshot.Disconnected;
            var settings = SettingsManager.Current;
            if (retry is not null)
            {
                // A snapshot can change before its notification. Never retry a different recording,
                // and never restart the per-track budget of scheduled QQ lookups.
                if (!ReferenceEquals(retry, _state) || retry.IsBusy || _displayOff || _resolveCts is null ||
                    !settings.QQMusicFavorite.Enabled || !snapshot.IsConnected)
                    return;

                if (SupportsNetEaseCloud(snapshot.SourceId))
                {
                    if (!settings.NetEaseFavorite.Enabled || _resolvedTrackKey != NetEaseCloudKey(snapshot))
                        return;
                    ClearNetEaseCloudCacheUnlocked();
                }
                else
                {
                    if (!QQMusicFavoriteResolveKey.SupportsCloud(snapshot.SourceId) ||
                        _resolvedTrackKey != QQMusicFavoriteResolveKey.Build(snapshot))
                        return;
                    // Revalidate the library revision before reusing the cached song list.
                    _lastCacheRefreshUtc = DateTime.MinValue;
                }
                _resolvedTrackKey = null;
            }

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
            if (!QQMusicFavoriteResolveKey.SupportsCloud(snapshot.SourceId))
            {
                SetInactiveUnlocked(QQMusicFavoritePhase.Disabled);
                return;
            }

            // QQ initially reports a zero-length timeline and fills it in a moment later.
            // Keep observing a pending click on that recording, including its confirmation.
            if (_state.IsBusy && _qqClientTrack is { } pending &&
                QQMusicFavoriteResolveKey.SameRecording(pending, snapshot))
                return;

            // The duration bucket lets a corrected timeline trigger resolution after a track switch.
            key = QQMusicFavoriteResolveKey.Build(snapshot);

            if (string.Equals(key, _resolvedTrackKey, StringComparison.Ordinal))
            {
                return;
            }

            if (LoadCredentials() is not { HasMusicTicket: true } configuredCredentials)
            {
                SetInactiveUnlocked(QQMusicFavoritePhase.Unconfigured);
                return;
            }

            credentials = configuredCredentials;
            libraryRevision = _libraryRevision;
            request = new LyricsRequest(snapshot.Title, snapshot.Artist, snapshot.QQAlbumTitle ?? string.Empty,
                snapshot.Duration > 0 ? snapshot.Duration : null, null, settings.LyricsMatchStrictness,
                SourceAppId: snapshot.SourceId, ArtistSeparators: settings.LyricsArtistSeparators.Separators)
                { QQTrackNumber = snapshot.QQTrackNumber };
            edition = QQMusicFavoriteEdition.For(request,
                QQMusicFavoriteEdition.NeedsNumber(snapshot, _qqClientTrack, _qqRequireTrackNumber));

            if (!string.Equals(key, _noMatchDeferredKey, StringComparison.Ordinal))
            {
                _noMatchDeferredKey = key;
                _noMatchDeferredCount = 0;
            }

            InvalidateResolutionUnlocked();
            _resolvedTrackKey = key;
            _qqRequireTrackNumber = edition.RequireTrackNumber;
            _qqClientTrack = MediaRepeatAvailability.IsQQMusic(snapshot.SourceId) ? snapshot : null;
            _resolveCts = new CancellationTokenSource();
            cancellationToken = _resolveCts.Token;
            generation = _generation;
            PublishUnlocked(new QQMusicFavoriteState(QQMusicFavoritePhase.Resolving));
        }

        var title = request.Title;
        var artist = request.Artist;
        try
        {
            // QQ 切歌瞬态会先推送 pos=0.0/0.0（Duration<=0），约 300–600ms 后才到达真实时长。
            // 短暂退让等待真实时长快照取消本轮零时长试探，避免每首歌重复触发两次红心识别与曲库请求。
            // QQ Music initially publishes a transient 0.0/0.0 timeline on track changes before sending the real duration ~300–600ms later;
            // defer briefly so the real-duration snapshot cancels this zero-duration probe instead of resolving twice per song.
            if (QQMusicFavoriteResolveKey.SupportsCloud(request.SourceAppId) &&
                (request.DurationSeconds is null or <= 0))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(380), cancellationToken).ConfigureAwait(false);
            }

            var cacheOutcome = await EnsureFavoritesCacheAsync(credentials, libraryRevision, cancellationToken);
            if (cacheOutcome == QQMusicFavoriteOutcome.NotLoggedIn &&
                await EnsureFreshCredentialsAsync(cancellationToken, forceRefresh: true, observed: credentials) is { } renewed &&
                renewed.RawCookie != credentials.RawCookie)
            {
                credentials = renewed;
                cacheOutcome = await EnsureFavoritesCacheAsync(renewed, libraryRevision, cancellationToken, forceRefresh: true);
            }
            if (cacheOutcome != QQMusicFavoriteOutcome.Success)
            {
                if (cacheOutcome == QQMusicFavoriteOutcome.NotLoggedIn)
                    Publish(generation, QQMusicFavoritePhase.LoginExpired);
                else
                {
                    Publish(generation, QQMusicFavoritePhase.Error);
                    ScheduleNoMatchDeferredRetry(key, generation, cancellationToken);
                }
                return;
            }

            var playingFromQq = QQMusicFavoriteResolveKey.SupportsCloud(request.SourceAppId);

            List<QQMusicFavoriteLikedTrack> likedSnapshot;
            HashSet<string>? likedMidsSnapshot;
            HashSet<long>? likedIdsSnapshot;
            lock (_gate)
            {
                likedSnapshot = _likedTracks.Count == 0 ? [] : _likedTracks.ToList();
                likedMidsSnapshot = _likedMids.Count == 0 ? null : new HashSet<string>(_likedMids, StringComparer.OrdinalIgnoreCase);
                likedIdsSnapshot = _likedIds.Count == 0 ? null : new HashSet<long>(_likedIds);
            }

            // 阶段 0：优先在已拉取的「我喜欢」曲库缓存中直接寻找唯一高置信命中，跳过在线搜索与限流风险。
            // Stage 0: check the already-fetched "I like" playlist cache first for a unique high-confidence hit.
            QQMusicTrackCandidate? resolvedCandidate = null;
            var resolvedFromLikedCache = false;
            var matchSummary = string.Empty;

            if (QQMusicFavoriteLikedAliasPolicy.FindDirectMatch(
                    likedSnapshot, title, artist, request.DurationSeconds, request.ArtistSeparators, edition) is { } directLiked)
            {
                resolvedCandidate = new QQMusicTrackCandidate(
                    Mid: directLiked.Mid,
                    Id: directLiked.Id,
                    Title: string.IsNullOrEmpty(directLiked.Title) ? title : directLiked.Title,
                    Artists: string.IsNullOrWhiteSpace(directLiked.Artist)
                        ? []
                        : directLiked.Artist.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    Album: directLiked.Release.Name,
                    DurationMs: directLiked.IntervalSeconds is > 0 and <= int.MaxValue / 1000
                        ? directLiked.IntervalSeconds.Value * 1000 : null);
                resolvedFromLikedCache = true;
                matchSummary = "stage0=liked-cache";
                AppLogService.Current?.Info(
                    "QQMusicLike",
                    $"已喜欢曲库直达命中 / direct hit from liked cache: \"{title}\" - \"{artist}\" => mid={directLiked.Mid}, id={directLiked.Id}");
            }
            else
            {
                // 阶段 1 + 2：多通道查询瀑布（直连 DoSearchForQQMusicMobile + Smartbox 详情补全 + SDK 兜底）+ 四维评分消歧。
                // Stage 1 + 2: multi-channel query waterfall (direct mobile search + smartbox hydration + SDK fallback) + four-dimension scorer.
                var report = await QQMusicCatalogSearcher.SearchAsync(
                    _http,
                    request,
                    playingFromQq,
                    likedMidsSnapshot,
                    likedIdsSnapshot,
                    cancellationToken, edition.RequireTrackNumber).ConfigureAwait(false);

                if (report.Selection.Best is not { Id: > 0 and <= int.MaxValue } matched)
                {
                    AppLogService.Current?.Info(
                        "QQMusicLike",
                        $"曲目未匹配 / no match: \"{title}\" - \"{artist}\" ambiguous={report.Selection.IsAmbiguous} candidates={report.CandidateCount} queries={report.QueriesTried.Count} reason={report.Selection.Reason}");
                    Publish(generation, QQMusicFavoritePhase.NoMatch);
                    if (!report.Selection.IsAmbiguous)
                    {
                        ScheduleNoMatchDeferredRetry(key, generation, cancellationToken);
                    }
                    return;
                }

                resolvedCandidate = matched;
                matchSummary = $"ch={report.Channel} q={report.QueriesTried.Count} cand={report.CandidateCount} score={report.Selection.BestScore?.TotalScore:F1}({report.Selection.BestScore?.Confidence})";
            }

            var songId = (int)resolvedCandidate.Id;
            var resolvedMid = resolvedCandidate.Mid;
            var resolvedId = songId.ToString(CultureInfo.InvariantCulture);
            var matchedTitle = string.IsNullOrEmpty(resolvedCandidate.Title) ? title : resolvedCandidate.Title;
            var matchedArtist = resolvedCandidate.Artists.Count > 0
                ? string.Join(", ", resolvedCandidate.Artists)
                : artist;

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

            // 同名多版本：搜索 mid 未红心时，在「我喜欢」里按曲名+歌手+版本回绑用户真正收藏的那条。
            // Duplicate catalog versions: when the search mid is not hearted, remap onto the liked entry by title+artist+edition.
            if (!isLiked && !resolvedFromLikedCache)
            {
                lock (_gate)
                {
                    likedSnapshot = _likedTracks.Count == 0
                        ? []
                        : _likedTracks.ToList();
                }

                QQMusicFavoriteLikedTrack? alias = null;
                if (playingFromQq && resolvedCandidate.DurationMs is > 0)
                {
                    var searchProjection = new QQMusicSearchResult(
                        resolvedCandidate.Title,
                        resolvedCandidate.Artists.ToArray(),
                        resolvedCandidate.Album ?? string.Empty,
                        null,
                        resolvedCandidate.DurationMs.Value,
                        resolvedId,
                        resolvedMid);
                    var (nativeAlias, ambiguousAlias) = FindNativeAlias(request, searchProjection, likedSnapshot, edition.RequireTrackNumber);
                    if (ambiguousAlias)
                    {
                        Publish(generation, QQMusicFavoritePhase.NoMatch);
                        return;
                    }
                    alias = nativeAlias;
                }

                var effectiveDuration = request.DurationSeconds is > 0
                    ? request.DurationSeconds
                    : (resolvedCandidate.DurationMs is > 0 ? resolvedCandidate.DurationMs.Value / 1000d : (double?)null);

                if (!playingFromQq) alias ??= QQMusicFavoriteLikedAliasPolicy.FindBestAlias(
                        likedSnapshot, title, artist, effectiveDuration, request.ArtistSeparators, edition)
                    ?? QQMusicFavoriteLikedAliasPolicy.FindBestAlias(
                        likedSnapshot, matchedTitle, matchedArtist, effectiveDuration, request.ArtistSeparators, edition);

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
                $"曲目已识别 / track resolved: \"{title}\" - \"{artist}\" => liked={isLiked}, mid={resolvedMid}, id={resolvedId} ({matchSummary})");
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

    internal static (QQMusicFavoriteLikedTrack? Alias, bool Ambiguous) FindNativeAlias(
        LyricsRequest request, QQMusicSearchResult candidate, IReadOnlyList<QQMusicFavoriteLikedTrack> liked,
        bool requireTrackNumber = false)
    {
        if (candidate.DurationMs is not > 0)
        {
            return (null, false);
        }

        // Validate the release with the same rules as the catalog, then check the full
        // credits and the catalog duration before binding a write to any different ID.
        var edition = QQMusicFavoriteEdition.For(request, requireTrackNumber);
        var recording = request with { Album = string.Empty, DurationSeconds = candidate.DurationMs.Value / 1000d };
        var aliases = liked.Where(item =>
                item.Id is > 0 and <= int.MaxValue && !string.IsNullOrWhiteSpace(item.Mid) &&
                !string.Equals(item.Mid, candidate.Mid, StringComparison.OrdinalIgnoreCase) &&
                edition.Accepts(item) &&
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

    private async Task<QQMusicFavoriteOutcome> EnsureFavoritesCacheAsync(
        QQMusicCookieCredentials credentials, int libraryRevision, CancellationToken cancellationToken, bool forceRefresh = false)
    {
        bool probe;
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || libraryRevision != _libraryRevision) return QQMusicFavoriteOutcome.Failed;
            probe = !forceRefresh && _lastKnownSongNum >= 0;
            if (probe && DateTime.UtcNow >= _lastCacheRefreshUtc && DateTime.UtcNow - _lastCacheRefreshUtc < TimeSpan.FromSeconds(30))
                return QQMusicFavoriteOutcome.Success;
        }

        var gtk = QQMusicCookiePolicy.ComputeGtk(credentials.Skey);
        var url = $"https://u.y.qq.com/cgi-bin/musicu.fcg?g_tk={gtk}";
        try
        {
            if (probe)
            {
                using var doc = await PostJsonAsync(url, QQMusicFavoriteRequestBuilder.BuildGetDissRequest(credentials, 0, 1),
                    credentials, cancellationToken).ConfigureAwait(false);
                var (root, req) = ReadMusicuCodes(doc);
                var outcome = QQMusicFavoriteResponsePolicy.FromMusicu(root, req);
                if (outcome != QQMusicFavoriteOutcome.Success) return outcome;
                if (doc.RootElement.TryGetProperty("req", out var request) && request.ValueKind == JsonValueKind.Object &&
                    request.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty("dirinfo", out var info) && info.ValueKind == JsonValueKind.Object)
                {
                    lock (_gate)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (_disposed || libraryRevision != _libraryRevision) return QQMusicFavoriteOutcome.Failed;
                        if (MusicJsonNumber.ReadInt(info, "songnum") == _lastKnownSongNum && MusicJsonNumber.ReadLong(info, "mtime") == _lastKnownMTime)
                        {
                            _lastCacheRefreshUtc = DateTime.UtcNow;
                            return QQMusicFavoriteOutcome.Success;
                        }
                    }
                }
            }

            var (status, playlist) = await ReadLikedPlaylistAsync((offset, count) =>
                PostJsonAsync(url, QQMusicFavoriteRequestBuilder.BuildGetDissRequest(credentials, offset, count),
                    credentials, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (playlist is null) return status;

            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed || libraryRevision != _libraryRevision) return QQMusicFavoriteOutcome.Failed;
                _likedMids.Clear();
                _likedMids.UnionWith(playlist.Tracks.Select(track => track.Mid));
                _likedIds.Clear();
                _likedIds.UnionWith(playlist.Tracks.Where(track => track.Id > 0).Select(track => track.Id));
                _likedTracks.Clear();
                _likedTracks.AddRange(playlist.Tracks);
                _lastKnownSongNum = playlist.Count;
                _lastKnownMTime = playlist.Modified;
                _lastCacheRefreshUtc = DateTime.UtcNow;
            }
            return QQMusicFavoriteOutcome.Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("QQMusicLike", $"读取我喜欢歌单失败 / liked playlist read failed: {ex.Message}");
            return QQMusicFavoriteOutcome.Failed;
        }
    }

    internal sealed record LikedPlaylist(List<QQMusicFavoriteLikedTrack> Tracks, int Count, long Modified);

    internal static async Task<(QQMusicFavoriteOutcome Outcome, LikedPlaylist? Playlist)> ReadLikedPlaylistAsync(
        Func<int, int, Task<JsonDocument>> readPage, CancellationToken cancellationToken)
    {
        const int pageSize = 2000;
        var mids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tracks = new List<QQMusicFavoriteLikedTrack>();
        int offset = 0, pages = 0;
        int? total = null;
        long? modified = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++pages > 128) return (QQMusicFavoriteOutcome.Failed, null);
            using var doc = await readPage(offset, pageSize).ConfigureAwait(false);
            var (root, req) = ReadMusicuCodes(doc);
            var outcome = QQMusicFavoriteResponsePolicy.FromMusicu(root, req);
            if (outcome != QQMusicFavoriteOutcome.Success) return (outcome, null);

            if (!doc.RootElement.GetProperty("req").TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Object)
                return (QQMusicFavoriteOutcome.Failed, null);
            if (data.TryGetProperty("dirinfo", out var info))
            {
                var count = MusicJsonNumber.ReadInt(info, "songnum");
                var mtime = MusicJsonNumber.ReadLong(info, "mtime");
                if (offset > 0 && ((total.HasValue && total != count) || (modified.HasValue && modified != mtime)))
                    return (QQMusicFavoriteOutcome.Failed, null);
                total = count;
                modified = mtime;
            }
            if (!data.TryGetProperty("songlist", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                if (offset == 0 && total == 0) break;
                return (QQMusicFavoriteOutcome.Failed, null);
            }

            int previousCount = mids.Count;
            foreach (var item in list.EnumerateArray())
            {
                var mid = QQMusicJson.ReadNonEmptyString(item, "mid") ?? QQMusicJson.ReadNonEmptyString(item, "songmid");
                if (string.IsNullOrEmpty(mid) || !mids.Add(mid)) continue;
                var id = MusicJsonNumber.ReadLong(item, "id") ?? MusicJsonNumber.ReadLong(item, "songid") ?? 0;
                var title = QQMusicJson.ReadNonEmptyString(item, "title") ?? QQMusicJson.ReadNonEmptyString(item, "name") ?? QQMusicJson.ReadNonEmptyString(item, "songname") ?? "";
                tracks.Add(new QQMusicFavoriteLikedTrack(mid, id, QQMusicTrackMatchScorer.StripHtml(title).Trim(),
                    string.Join("/", QQMusicJson.ReadArtists(item)), MusicJsonNumber.ReadInt(item, "interval"))
                {
                    Release = RecordingAlbum.From(QQMusicJson.ReadAlbum(item)),
                    TrackNumber = QQMusicJson.ReadTrackNumber(item)
                });
            }

            var received = list.GetArrayLength();
            if (offset > 0 && received > 0 && mids.Count == previousCount)
                return (QQMusicFavoriteOutcome.Failed, null);
            offset += received;
            if (total.HasValue ? offset >= total.Value : received < pageSize) break;
            if (received == 0)
            {
                // Unavailable tracks can count towards dirinfo without a corresponding visible row.
                if (tracks.Count > 0 && data.TryGetProperty("dirinfo", out _)) break;
                return (QQMusicFavoriteOutcome.Failed, null);
            }
        }
        return (QQMusicFavoriteOutcome.Success, new LikedPlaylist(tracks, total ?? offset, modified ?? -1));
    }


    private void InvalidateResolutionUnlocked()
    {
        _clientTrack = null;
        _applyPlayerFavorite = null;
        _webDocument = null;
        _nextClientRead = 0;
        _clientSpotifyTrack = null;
        _clientReading = false;
        _clientRead?.Cancel();
        _clientRead?.Dispose();
        _clientRead = null;
        _playlistReadPending = false;
        _qqClientTrack = null;
        _qqRequireTrackNumber = false;
        _resolvedNetEaseSongId = null;
        _resolvedTrackKey = null;
        _resolvedMid = null;
        _resolvedId = null;
        _generation++;
        var oldResolution = _resolveCts;
        _resolveCts = null;
        if (oldResolution is not null)
        {
            try { oldResolution.Cancel(); }
            finally { oldResolution.Dispose(); }
        }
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

    private void OnSourceLanguageChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (!_disposed && _state.ClientName.Length > 0) PublishUnlocked(_state);
        }
    }

    private void PublishUnlocked(QQMusicFavoriteState state)
    {
        if (state.ClientName.Length > 0 && _mediaSessions.CurrentSnapshot is { IsConnected: true } active &&
            !YouTubeMusicFavorite.Supports(active))
        {
            var translated = MediaSourceNameFormatter.Localize(active.SourceId, state.ClientName);
            if (translated != state.ClientName) state = state with { ClientName = translated };
        }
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
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>读取 musicu 应答的两级 code：根 code 是网关层，req.code 是业务层；缺哪层都按结构异常处理。/ Reads musicu's two-level codes: the root code is the gateway layer, req.code the business layer; a missing level counts as structural trouble.</summary>
    private static (int? RootCode, int? ReqCode) ReadMusicuCodes(JsonDocument document)
    {
        var root = document.RootElement;
        int? reqCode = null;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("req", out var req) && req.ValueKind == JsonValueKind.Object)
        {
            reqCode = MusicJsonNumber.ReadInt(req, "code");
        }

        return (MusicJsonNumber.ReadInt(root, "code"), reqCode);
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
        CancellationToken cancellationToken,
        Action<bool> confirmationChanged,
        bool retryExpired = true)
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
            if (_disposed || cancellationToken.IsCancellationRequested || (qqTrack is not null &&
                (generation != _generation || _mediaSessions.CurrentSnapshot is not { } current ||
                 !QQMusicFavoriteResolveKey.SameRecording(qqTrack, current))))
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
            if (!await QQMusicClientFavorite.TrySetResolvedAsync(qqTrack, songId, liked, cancellationToken,
                    confirmationChanged).ConfigureAwait(false))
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
                if (retryExpired && await EnsureFreshCredentialsAsync(cancellationToken,
                    forceRefresh: true, observed: credentials).ConfigureAwait(false) is { } renewed &&
                    renewed.RawCookie != credentials.RawCookie)
                {
                    return await SendSetLikedAsync(liked, mid, songId, generation, null,
                        cancellationToken, confirmationChanged, retryExpired: false).ConfigureAwait(false);
                }
                return QQMusicFavoriteOutcome.NotLoggedIn;
            }

            if (writeOutcome == QQMusicFavoriteOutcome.Failed)
            {
                // 业务拒绝（如 80105）仍走写后读，避免误杀幂等成功。/ Business reject (e.g. 80105) still write-then-reads in case of idempotent success.
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // Timeout after dispatch: read back instead of sending a second toggle.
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
            int libraryRevision;
            lock (_gate)
            {
                if (_disposed || nativeClient && generation != _generation) return QQMusicFavoriteOutcome.Failed;
                libraryRevision = _libraryRevision;
                // Cloud readback belongs to the original click and account, even after a song change.
                credentials = _sessionCredentials ?? credentials;
            }

            var retry = QQMusicFavoriteWriteVerifyPolicy.ShouldRetryVerify(attempt);
            var verified = await TryVerifyLikedAsync(credentials, libraryRevision, mid, songId, liked,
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
        int libraryRevision,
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
        credentials = LoadCredentials() ?? credentials;
        var cacheOutcome = await EnsureFavoritesCacheAsync(credentials, libraryRevision, cancellationToken, forceRefresh: true).ConfigureAwait(false);
        if (cacheOutcome != QQMusicFavoriteOutcome.Success) return cacheOutcome;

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
            var fresh = await EnsureFreshCredentialsAsync(cancellationToken, forceRefresh: true, observed: credentials).ConfigureAwait(false);
            if (fresh is null)
            {
                return result;
            }

            return await QueryIsSongFanOnceAsync(fresh, songMid, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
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
    private readonly SemaphoreSlim _ticketRefreshGate = new(1, 1);

    private int _ticketRefreshVersion;
    private int _manualLoginVersion;

    private async Task<QQMusicCookieCredentials?> EnsureFreshCredentialsAsync(CancellationToken cancellationToken,
        bool forceRefresh = false, QQMusicCookieCredentials? observed = null)
    {
        var version = Volatile.Read(ref _ticketRefreshVersion);
        await _ticketRefreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CancellationToken account;
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                account = CloudWriteTokenUnlocked();
            }
            // A completed rotation must survive a track change. Retire it on account change only.
            var result = await RefreshTicketAsync(account, forceRefresh, version, observed).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally { _ticketRefreshGate.Release(); }
    }

    private async Task<QQMusicCookieCredentials?> RefreshTicketAsync(CancellationToken cancellationToken,
        bool forceRefresh, int version, QQMusicCookieCredentials? observed)
    {
        QQMusicCookieCredentials credentials;
        string? initialCipher;
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            initialCipher = SettingsManager.Current.QQMusicFavorite.CookieCipher;
            if ((_sessionCredentials ?? QQMusicCookieVault.Load(initialCipher)) is not { HasMusicTicket: true } current)
                return null;
            credentials = current;
            if (version != _ticketRefreshVersion || observed is not null && observed.RawCookie != current.RawCookie)
                return current;
            if (!forceRefresh && _lastMusickeyRefreshUtc != DateTime.MinValue
                && DateTime.UtcNow >= _lastMusickeyRefreshUtc && DateTime.UtcNow - _lastMusickeyRefreshUtc < TimeSpan.FromMinutes(30))
            {
                return credentials;
            }

            // Failed refreshes leave the credential eligible for the next request.
            _lastMusickeyRefreshUtc = DateTime.MinValue;
        }

        try
        {
            var refreshed = await QQMusicSessionRefresh.TryRefreshAsync(_http, credentials, cancellationToken).ConfigureAwait(false);
            if (refreshed is null || string.IsNullOrEmpty(refreshed.MusicTicket))
            {
                return credentials;
            }

            if (refreshed.RawCookie == credentials.RawCookie)
            {
                lock (_gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_disposed || SettingsManager.Current.QQMusicFavorite.CookieCipher != initialCipher) return null;
                    _lastMusickeyRefreshUtc = DateTime.UtcNow;
                    _ticketRefreshVersion++;
                }
                return credentials;
            }

            // Apply on the same dispatcher as account changes and resets. A late refresh from
            // the previous login must never restore that account or overwrite its replacement.
            var cipher = QQMusicCookieVault.Save(refreshed.RawCookie);
            return await _dispatcher.InvokeAsync<QQMusicCookieCredentials?>(() =>
            {
                var settings = SettingsManager.Current.QQMusicFavorite;
                lock (_gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_disposed || settings.CookieCipher != initialCipher) return null;
                    _sessionCredentials = refreshed;
                    _ticketRefreshVersion++;
                    _lastMusickeyRefreshUtc = DateTime.UtcNow;
                }
                if (cipher is not null)
                {
                    Interlocked.Exchange(ref _suppressCredentialSettingsChanged, 1);
                    try { SettingsManager.SetQQMusicFavoriteSettings(settings with { CookieCipher = cipher }); }
                    finally { Interlocked.Exchange(ref _suppressCredentialSettingsChanged, 0); }
                }
                return refreshed;
            }, DispatcherPriority.Normal, cancellationToken).Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lock (_gate)
            {
                if (SettingsManager.Current.QQMusicFavorite.CookieCipher == initialCipher)
                    _lastMusickeyRefreshUtc = DateTime.MinValue;
            }
            throw;
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("QQMusicLike", $"musickey 刷新失败 / musickey refresh failed: {ex.Message}");
            return credentials;
        }
    }

    /// <summary>手动录入先独立核验，通过后才替换已保存的账号。 / Verify a manual login separately before replacing the saved account.</summary>
    internal async Task<QQMusicFavoriteVerification> VerifyAndSaveAsync(string input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var failed = new QQMusicFavoriteVerification(QQMusicFavoriteOutcome.Failed, string.Empty);
        var initialCipher = SettingsManager.Current.QQMusicFavorite.CookieCipher;
        var version = Interlocked.Increment(ref _manualLoginVersion);
        var revision = Volatile.Read(ref _libraryRevision);
        var candidate = QQMusicCookiePolicy.Parse(input);
        if (!candidate.HasMusicTicket || _disposed) return failed;

        try
        {
            // A draft must not refresh the active login, install a partial library or take
            // over an in-flight heart operation. Only read the first row for verification.
            candidate = await QQMusicSessionRefresh.TryRefreshAsync(_http, candidate, cancellationToken)
                .ConfigureAwait(false) ?? candidate;
            var result = await CheckFavoriteAccessAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (result != QQMusicFavoriteOutcome.Success)
                return new QQMusicFavoriteVerification(result, string.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            AppLogService.Current?.Info("QQMusicLike", $"登录验证未完成 / login check incomplete: {error.GetType().Name}");
            return failed;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var cipher = QQMusicCookieVault.Save(candidate.RawCookie);
        if (cipher is null) return failed;
        QQMusicFavoriteVerification Commit()
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = SettingsManager.Current.QQMusicFavorite;
            if (_disposed || revision != Volatile.Read(ref _libraryRevision) ||
                version != Volatile.Read(ref _manualLoginVersion)) return failed;
            if (current.CookieCipher != initialCipher)
            {
                var before = QQMusicCookieVault.Load(initialCipher);
                var after = QQMusicCookieVault.Load(current.CookieCipher);
                if (before is not { Uin.Length: > 0 } || before.Uin != after?.Uin ||
                    after != _sessionCredentials) return failed;
            }
            SettingsManager.SetQQMusicFavoriteSettings(current with { CookieCipher = cipher });
            return new QQMusicFavoriteVerification(QQMusicFavoriteOutcome.Success, candidate.Uin);
        }
        return _dispatcher.CheckAccess() ? Commit() :
            await _dispatcher.InvokeAsync(Commit, DispatcherPriority.Normal, cancellationToken).Task.ConfigureAwait(false);
    }

    private async Task<QQMusicFavoriteOutcome> CheckFavoriteAccessAsync(
        QQMusicCookieCredentials credentials, CancellationToken cancellationToken)
    {
        var url = $"https://u.y.qq.com/cgi-bin/musicu.fcg?g_tk={QQMusicCookiePolicy.ComputeGtk(credentials.Skey)}";
        using var doc = await PostJsonAsync(url, QQMusicFavoriteRequestBuilder.BuildGetDissRequest(credentials, 0, 1),
            credentials, cancellationToken).ConfigureAwait(false);
        var (root, req) = ReadMusicuCodes(doc);
        var outcome = QQMusicFavoriteResponsePolicy.FromMusicu(root, req);
        if (outcome != QQMusicFavoriteOutcome.Success) return outcome;

        if (!doc.RootElement.GetProperty("req").TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object) return QQMusicFavoriteOutcome.Failed;

        var count = data.TryGetProperty("dirinfo", out var info) ? MusicJsonNumber.ReadInt(info, "songnum") : null;
        if (count is < 0) return QQMusicFavoriteOutcome.Failed;
        if (!data.TryGetProperty("songlist", out var songs))
            return count == 0 ? QQMusicFavoriteOutcome.Success : QQMusicFavoriteOutcome.Failed;
        if (songs.ValueKind != JsonValueKind.Array) return QQMusicFavoriteOutcome.Failed;
        if (songs.GetArrayLength() == 0)
            return count == 0 ? QQMusicFavoriteOutcome.Success : QQMusicFavoriteOutcome.Failed;

        return count != 0 && (QQMusicJson.ReadNonEmptyString(songs[0], "mid") ??
            QQMusicJson.ReadNonEmptyString(songs[0], "songmid")) is not null
            ? QQMusicFavoriteOutcome.Success : QQMusicFavoriteOutcome.Failed;
    }

    /// <summary>
    /// 设置页复验已保存的账号：解密设置里的 Cookie，通过拉取「我喜欢」歌单（CgiGetDiss）验证登录态并初始化缓存。
    /// The credential check behind the settings page's "save and verify": decrypt the cookie from settings and verify
    /// by fetching the "I like" playlist (CgiGetDiss), simultaneously initializing the cache.
    /// </summary>
    public async Task<QQMusicFavoriteVerification> VerifyCredentialsAsync(CancellationToken cancellationToken = default)
    {
        int libraryRevision;
        lock (_gate) libraryRevision = _libraryRevision;
        var credentials = await EnsureFreshCredentialsAsync(cancellationToken).ConfigureAwait(false);
        if (credentials is null || !credentials.HasMusicTicket)
        {
            return new QQMusicFavoriteVerification(QQMusicFavoriteOutcome.NotLoggedIn, string.Empty);
        }

        var outcome = await EnsureFavoritesCacheAsync(credentials, libraryRevision, cancellationToken, forceRefresh: true);
        lock (_gate)
        {
            return _disposed || libraryRevision != _libraryRevision
                ? new QQMusicFavoriteVerification(QQMusicFavoriteOutcome.Failed, string.Empty)
                : new QQMusicFavoriteVerification(outcome, credentials.Uin);
        }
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
        return MusicJsonNumber.ReadInt(data, "retCode");
    }

    #endregion
}
