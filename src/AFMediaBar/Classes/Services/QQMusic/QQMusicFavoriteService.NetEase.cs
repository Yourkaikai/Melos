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
        var initialCipher = SettingsManager.Current.NetEaseFavorite.CookieCipher;
        var creds = NetEaseCookieVault.Load(initialCipher);
        if (creds is null)
            return (QQMusicFavoriteOutcome.NotLoggedIn, string.Empty);

        var sync = await NetEaseCloudFavoriteClient.SyncLikeListAsync(_http, creds, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed || SettingsManager.Current.NetEaseFavorite.CookieCipher != initialCipher)
            return (QQMusicFavoriteOutcome.Failed, string.Empty);
        if (sync.Outcome != QQMusicFavoriteOutcome.Success)
            return (sync.Outcome, creds.DisplayIdentity);

        if (!await CommitSyncAsync(initialCipher, creds, sync, cancellationToken).ConfigureAwait(false))
            return (QQMusicFavoriteOutcome.Failed, string.Empty);
        var display = !string.IsNullOrWhiteSpace(sync.NickName)
            ? sync.NickName
            : (!string.IsNullOrWhiteSpace(creds.DisplayIdentity) ? creds.DisplayIdentity : sync.Uid);
        return (QQMusicFavoriteOutcome.Success, display);
    }

    private async Task<bool> CommitSyncAsync(string? initialCipher, NetEaseCookieCredentials creds,
        NetEaseLikeListSyncResult sync, CancellationToken cancellationToken, int? generation = null)
    {
        if (_disposed || SettingsManager.Current.NetEaseFavorite.CookieCipher != initialCipher) return false;
        if (string.IsNullOrEmpty(sync.StarPlaylistId) && !string.IsNullOrEmpty(sync.Uid))
        {
            var pid = await NetEaseQrLoginService.TryFetchStarPlaylistIdAsync(_http, creds.MusicU,
                creds.Csrf, sync.Uid, cancellationToken).ConfigureAwait(false);
            sync = sync with { StarPlaylistId = pid };
        }
        string? updatedCipher = null;
        if ((!string.IsNullOrEmpty(sync.Uid) && string.IsNullOrEmpty(creds.Uid)) ||
            (!string.IsNullOrEmpty(sync.StarPlaylistId) && string.IsNullOrEmpty(creds.StarPlaylistId)) ||
            (!string.IsNullOrEmpty(sync.NickName) && string.IsNullOrEmpty(creds.NickName)))
        {
            var updatedRaw = NetEaseCookiePolicy.BuildCookieString(
                creds.MusicU, creds.Csrf,
                string.IsNullOrEmpty(sync.Uid) ? creds.Uid : sync.Uid,
                string.IsNullOrEmpty(sync.NickName) ? creds.NickName : sync.NickName,
                string.IsNullOrEmpty(sync.StarPlaylistId) ? creds.StarPlaylistId : sync.StarPlaylistId);
            updatedCipher = NetEaseCookieVault.Save(updatedRaw);
        }

        // Serialize profile enrichment with sign-out, reset and replacement on the settings dispatcher.
        bool ApplyVerification()
        {
            var settings = SettingsManager.Current.NetEaseFavorite;
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed || settings.CookieCipher != initialCipher || generation.HasValue && generation != _generation) return false;
                ReplaceNetEaseCacheUnlocked(sync);
            }

            if (updatedCipher is not null)
            {
                Interlocked.Exchange(ref _suppressNetEaseSettingsChanged, 1);
                try { SettingsManager.SetNetEaseFavoriteSettings(settings with { CookieCipher = updatedCipher }); }
                finally { Interlocked.Exchange(ref _suppressNetEaseSettingsChanged, 0); }
            }
            return true;
        }

        var accepted = _dispatcher.CheckAccess() ? ApplyVerification() :
            await _dispatcher.InvokeAsync(ApplyVerification, System.Windows.Threading.DispatcherPriority.Normal,
                cancellationToken).Task.ConfigureAwait(false);
        return accepted;
    }

    private void ReplaceNetEaseCacheUnlocked(NetEaseLikeListSyncResult sync)
    {
        _netEaseLikedIds.Clear();
        _netEaseLikedIds.UnionWith(sync.LikedSongIds);
        _lastNetEaseCacheRefreshUtc = DateTime.UtcNow;
    }

    internal static string NetEaseCloudKey(MediaSnapshot snapshot) =>
        WithNetEaseRecording(
            QQMusicFavoriteResolveKey.Build("NetEaseCloud", snapshot.Title, snapshot.Artist, snapshot.Duration), snapshot);

    // 同名同长的录音也可能有不同红心。 / Identical labels and durations can have different hearts.
    private static string WithNetEaseRecording(string key, MediaSnapshot snapshot)
    {
        if (PlaybackIdentity.From(snapshot).NetEaseRecordingId is { } id)
        {
            key = $"{key}\u001f{id}";
            if (!id.StartsWith(NetEaseMediaProvider.CaptionIdentityPrefix, StringComparison.Ordinal)) return key;
        }
        // A caption-derived ID contains only title and artist, just like an SMTC track without an ID.
        var album = RecordingAlbum.From(snapshot.LyricsAlbum);
        return album.Name is null ? key : $"{key}\u001falbum\u001f{album.Name}\u001f{album.Rating}";
    }

    internal static bool SupportsNetEaseCloud(string? source) => NetEaseTransport.IsSource(source) ||
        (MediaSourceKindPolicy.IsDedicatedMusicWebApp(source) && MediaSourceKindPolicy.TryResolveCanonicalFamily(source) == "netease");

    private bool EvaluateNetEaseCloudFavoriteUnlocked(MediaSnapshot snapshot, AppSettings settings)
    {
        if (!SupportsNetEaseCloud(snapshot.SourceId))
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
            if (NetEaseTransport.IsSource(snapshot.SourceId)) return false;
            SetInactiveUnlocked(QQMusicFavoritePhase.Unconfigured);
            return true;
        }

        var key = NetEaseCloudKey(snapshot);
        if (string.Equals(_resolvedTrackKey, key, StringComparison.Ordinal))
        {
            return true;
        }

        InvalidateResolutionUnlocked();
        if (_noMatchDeferredKey != key)
        {
            _noMatchDeferredKey = key;
            _noMatchDeferredCount = 0;
        }
        _resolvedTrackKey = key;
        _resolveCts = new CancellationTokenSource();
        var token = _resolveCts.Token;
        var generation = _generation;
        var request = new LyricsRequest(
            snapshot.Title,
            snapshot.Artist,
            snapshot.LyricsAlbum ?? string.Empty,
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
                ScheduleNoMatchDeferredRetry(key, generation, token);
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
        var initialCipher = SettingsManager.Current.NetEaseFavorite.CookieCipher;
        token.ThrowIfCancellationRequested();

        bool needCacheRefresh;
        lock (_gate)
        {
            needCacheRefresh = DateTime.UtcNow < _lastNetEaseCacheRefreshUtc || _lastNetEaseCacheRefreshUtc == DateTime.MinValue ||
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
            if (syncResult.Outcome == QQMusicFavoriteOutcome.Success &&
                !await CommitSyncAsync(initialCipher, creds, syncResult, token, generation).ConfigureAwait(false))
                return;
        }

        var resolved = await NetEaseCloudFavoriteClient.ResolveSongIdAsync(snapshot, request, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        if (resolved is null)
        {
            PublishNetEaseCloudState(generation, new QQMusicFavoriteState(QQMusicFavoritePhase.NoMatch) { ClientName = snapshot.SourceName });
            ScheduleNoMatchDeferredRetry(NetEaseCloudKey(snapshot), generation, token);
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
                ScheduleNoMatchDeferredRetry(NetEaseCloudKey(snapshot), generation, token);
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
        if (_resolveCts is null) return;
        var writeToken = CloudWriteTokenUnlocked();
        var revision = _libraryRevision;
        var originalKey = _resolvedTrackKey;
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
                outcome = await NetEaseCloudFavoriteClient.SetLikedAsync(_http, creds, songId, target, writeToken)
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
                    if (_disposed || revision != _libraryRevision) return;
                    if (outcome == QQMusicFavoriteOutcome.Success)
                    {
                        if (target) _netEaseLikedIds.Add(songId);
                        else _netEaseLikedIds.Remove(songId);
                    }
                    _lastNetEaseCacheRefreshUtc = DateTime.MinValue;
                    RefreshReturnedTrackUnlocked(originalKey);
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
