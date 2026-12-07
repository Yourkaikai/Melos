using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.NetEaseMusic;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.QQMusic;

public sealed partial class QQMusicFavoriteService
{
    private static readonly TimeSpan NetEaseCacheLifetime = TimeSpan.FromSeconds(30);

    private long? _resolvedNetEaseSongId;
    private readonly HashSet<long> _netEaseLikedIds = [];
    private DateTime _lastNetEaseCacheRefreshUtc = DateTime.MinValue;

    /// <summary>
    /// 校验当前保存的网易云凭据并刷新全量红心缓存。
    /// Verifies the stored NetEase credential and refreshes the liked-song ID cache.
    /// </summary>
    public async Task<(QQMusicFavoriteOutcome Outcome, string DisplayIdentity)> VerifyNetEaseCredentialsAsync(
        CancellationToken cancellationToken = default)
    {
        var creds = NetEaseCookieVault.Load(SettingsManager.Current.NetEaseFavorite.CookieCipher);
        if (creds is null)
        {
            return (QQMusicFavoriteOutcome.NotLoggedIn, string.Empty);
        }

        var sync = await NetEaseCloudFavoriteClient.SyncLikeListAsync(_http, creds, cancellationToken).ConfigureAwait(false);
        if (sync.Outcome == QQMusicFavoriteOutcome.Success)
        {
            lock (_gate)
            {
                _netEaseLikedIds.Clear();
                foreach (var id in sync.LikedSongIds)
                {
                    _netEaseLikedIds.Add(id);
                }
                _lastNetEaseCacheRefreshUtc = DateTime.UtcNow;
            }

            // 如果之前缺少 UID 或昵称，补全后回写加密凭据。
            if ((!string.IsNullOrEmpty(sync.Uid) && string.IsNullOrEmpty(creds.Uid)) ||
                (!string.IsNullOrEmpty(sync.NickName) && string.IsNullOrEmpty(creds.NickName)))
            {
                var updatedRaw = NetEaseCookiePolicy.BuildCookieString(
                    creds.MusicU,
                    creds.Csrf,
                    string.IsNullOrEmpty(sync.Uid) ? creds.Uid : sync.Uid,
                    string.IsNullOrEmpty(sync.NickName) ? creds.NickName : sync.NickName,
                    string.IsNullOrEmpty(sync.StarPlaylistId) ? creds.StarPlaylistId : sync.StarPlaylistId);
                var cipher = NetEaseCookieVault.Save(updatedRaw);
                if (cipher is not null)
                {
                    Interlocked.Exchange(ref _suppressCredentialSettingsChanged, 1);
                    try
                    {
                        SettingsManager.SetNetEaseFavoriteSettings(
                            SettingsManager.Current.NetEaseFavorite with { CookieCipher = cipher });
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _suppressCredentialSettingsChanged, 0);
                    }
                }
            }

            var display = !string.IsNullOrWhiteSpace(sync.NickName)
                ? sync.NickName
                : (!string.IsNullOrWhiteSpace(creds.DisplayIdentity) ? creds.DisplayIdentity : sync.Uid);
            return (QQMusicFavoriteOutcome.Success, display);
        }

        return (sync.Outcome, creds.DisplayIdentity);
    }

    private bool EvaluateNetEaseCloudFavoriteUnlocked(MediaSnapshot snapshot, AppSettings settings)
    {
        if (!NetEaseTransport.IsSource(snapshot.SourceId))
        {
            return false;
        }

        if (!settings.NetEaseFavorite.Enabled)
        {
            SetInactiveUnlocked(QQMusicFavoritePhase.Disabled);
            return true;
        }

        var creds = NetEaseCookieVault.Load(settings.NetEaseFavorite.CookieCipher);
        if (creds is null)
        {
            // 未扫码绑定云端账号时，退回免登录客户端模式（已修复冷启动与多歌手匹配）。
            return false;
        }

        var key = QQMusicFavoriteResolveKey.Build("NetEaseCloud", snapshot.Title, snapshot.Artist, snapshot.Duration);
        if (string.Equals(_resolvedTrackKey, key, StringComparison.Ordinal))
        {
            return true;
        }

        InvalidateResolutionUnlocked();
        _resolvedTrackKey = key;
        _resolveCts = new CancellationTokenSource();
        var token = _resolveCts.Token;
        var generation = _generation;
        var request = new LyricsRequest(
            snapshot.Title,
            snapshot.Artist,
            string.Empty,
            snapshot.Duration > 0 ? snapshot.Duration : null,
            null,
            settings.LyricsMatchStrictness,
            SourceAppId: snapshot.SourceId,
            ArtistSeparators: settings.LyricsArtistSeparators.Separators);

        PublishUnlocked(new QQMusicFavoriteState(QQMusicFavoritePhase.Resolving) { ClientName = snapshot.SourceName });

        _ = Task.Run(async () =>
        {
            try
            {
                await ResolveNetEaseCloudTrackAsync(snapshot, request, creds, generation, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Info("NetEaseLike", $"网易云云端红心识别异常 / cloud resolve error: {ex.Message}");
                PublishNetEaseCloudState(generation, new QQMusicFavoriteState(QQMusicFavoritePhase.Error) { ClientName = snapshot.SourceName });
            }
        }, token);

        return true;
    }

    private async Task ResolveNetEaseCloudTrackAsync(
        MediaSnapshot snapshot,
        LyricsRequest request,
        NetEaseCookieCredentials creds,
        int generation,
        CancellationToken token)
    {
        var resolvedTask = NetEaseCloudFavoriteClient.ResolveSongIdAsync(snapshot, request, token);

        bool needCacheRefresh;
        lock (_gate)
        {
            needCacheRefresh = _lastNetEaseCacheRefreshUtc == DateTime.MinValue ||
                (DateTime.UtcNow - _lastNetEaseCacheRefreshUtc) > NetEaseCacheLifetime;
        }

        NetEaseLikeListSyncResult? syncResult = null;
        if (needCacheRefresh)
        {
            syncResult = await NetEaseCloudFavoriteClient.SyncLikeListAsync(_http, creds, token).ConfigureAwait(false);
            if (syncResult.Outcome == QQMusicFavoriteOutcome.NotLoggedIn)
            {
                PublishNetEaseCloudState(generation, new QQMusicFavoriteState(QQMusicFavoritePhase.LoginExpired) { ClientName = snapshot.SourceName });
                return;
            }
            if (syncResult.Outcome == QQMusicFavoriteOutcome.Success)
            {
                lock (_gate)
                {
                    _netEaseLikedIds.Clear();
                    foreach (var id in syncResult.LikedSongIds)
                    {
                        _netEaseLikedIds.Add(id);
                    }
                    _lastNetEaseCacheRefreshUtc = DateTime.UtcNow;
                }
            }
        }

        var resolved = await resolvedTask.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        if (resolved is null)
        {
            PublishNetEaseCloudState(generation, new QQMusicFavoriteState(QQMusicFavoritePhase.NoMatch) { ClientName = snapshot.SourceName });
            return;
        }

        bool hasCache;
        bool liked;
        lock (_gate)
        {
            if (generation != _generation)
            {
                return;
            }

            hasCache = _lastNetEaseCacheRefreshUtc != DateTime.MinValue;
            if (!hasCache)
            {
                PublishUnlocked(new QQMusicFavoriteState(QQMusicFavoritePhase.Error) { ClientName = snapshot.SourceName });
                return;
            }

            _resolvedNetEaseSongId = resolved.Value.SongId;
            liked = _netEaseLikedIds.Contains(resolved.Value.SongId);
            AppLogService.Current?.Info(
                "NetEaseLike",
                $"云端曲目已识别 / cloud track resolved: \"{resolved.Value.MatchedTitle}\" - \"{resolved.Value.MatchedArtist}\" => id={resolved.Value.SongId}, liked={liked}");
            PublishUnlocked(new QQMusicFavoriteState(
                QQMusicFavoritePhase.Ready,
                Liked: liked,
                MatchedTitle: resolved.Value.MatchedTitle,
                MatchedArtist: resolved.Value.MatchedArtist)
            {
                ClientName = snapshot.SourceName
            });
        }
    }

    private void StartNetEaseCloudToggleUnlocked(long songId, bool previous, QQMusicFavoriteState before)
    {
        var generation = _generation;
        var target = !previous;
        var creds = NetEaseCookieVault.Load(SettingsManager.Current.NetEaseFavorite.CookieCipher);
        if (creds is null)
        {
            PublishUnlocked(new QQMusicFavoriteState(QQMusicFavoritePhase.LoginExpired) { ClientName = before.ClientName });
            return;
        }

        PublishUnlocked(before with { IsBusy = true, Liked = target, PendingLiked = null, WriteUnconfirmed = false });

        _ = Task.Run(async () =>
        {
            QQMusicFavoriteOutcome outcome;
            try
            {
                outcome = await NetEaseCloudFavoriteClient.SetLikedAsync(_http, creds, songId, target, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogService.Current?.Info("NetEaseLike", $"云端写红心异常 / cloud heart write error: {ex.Message}");
                outcome = QQMusicFavoriteOutcome.Failed;
            }

            lock (_gate)
            {
                if (generation != _generation)
                {
                    return;
                }

                if (outcome == QQMusicFavoriteOutcome.Success)
                {
                    if (target) _netEaseLikedIds.Add(songId);
                    else _netEaseLikedIds.Remove(songId);
                    _lastNetEaseCacheRefreshUtc = DateTime.MinValue; // 下次切歌/刷新重新同步云端
                    AppLogService.Current?.Info("NetEaseLike", $"云端红心已同步 / cloud heart synced: id={songId}, liked={target}");
                    PublishUnlocked(_state with { IsBusy = false, Liked = target });
                    return;
                }

                if (outcome == QQMusicFavoriteOutcome.NotLoggedIn)
                {
                    PublishUnlocked(new QQMusicFavoriteState(QQMusicFavoritePhase.LoginExpired) { ClientName = before.ClientName });
                    return;
                }

                AppLogService.Current?.Info("NetEaseLike", $"云端红心写入失败，已回滚 / cloud heart write failed, rolled back: id={songId}, target={target}");
                PublishUnlocked(_state with { IsBusy = false, Liked = previous });
            }
        });
    }

    private void PublishNetEaseCloudState(int generation, QQMusicFavoriteState state)
    {
        lock (_gate)
        {
            if (generation == _generation)
            {
                PublishUnlocked(state);
            }
        }
    }

    private void ClearNetEaseCloudCacheUnlocked()
    {
        _netEaseLikedIds.Clear();
        _lastNetEaseCacheRefreshUtc = DateTime.MinValue;
    }
}
