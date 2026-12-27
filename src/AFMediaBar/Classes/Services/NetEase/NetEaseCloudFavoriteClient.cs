using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.QQMusic;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services.NetEaseMusic;

/// <summary>网易云凭据校验与红心列表同步结果。/ Result of verifying NetEase credentials and syncing liked song IDs.</summary>
public sealed record NetEaseLikeListSyncResult(
    QQMusicFavoriteOutcome Outcome,
    string Uid,
    string NickName,
    string StarPlaylistId,
    HashSet<long> LikedSongIds);

/// <summary>
/// 网易云音乐云端红心读写客户端（基于桌面原生 EAPI，不依赖网易云窗口状态，支持托盘最小化与网页版网易云）。
/// Cloud heart read/write client for NetEase Cloud Music via native desktop EAPI — independent of client window state,
/// supporting minimized-to-tray desktop NetEase and web NetEase alike.
/// </summary>
public sealed class NetEaseCloudFavoriteClient
{
    internal const string LikeListUrl = "https://interface.music.163.com/eapi/song/like/get";
    internal const string LikeListApiPath = "/api/song/like/get";
    internal const string RadioLikeUrl = "https://interface.music.163.com/eapi/radio/like";
    internal const string RadioLikeApiPath = "/api/radio/like";
    internal const string PlaylistManipulateUrl = "https://interface.music.163.com/eapi/playlist/manipulate/tracks";
    internal const string PlaylistManipulateApiPath = "/api/playlist/manipulate/tracks";

    /// <summary>
    /// 校验凭据并拉取当前账号的全量红心 songId 集合（缺失 UID 时自动查账户接口补全）。
    /// Verifies credentials and fetches the account's full liked songId set (resolving missing UID via account/get).
    /// </summary>
    public static async Task<NetEaseLikeListSyncResult> SyncLikeListAsync(
        HttpClient http,
        NetEaseCookieCredentials credentials,
        CancellationToken cancellationToken)
    {
        if (!credentials.HasMusicU)
        {
            return new NetEaseLikeListSyncResult(QQMusicFavoriteOutcome.NotLoggedIn, string.Empty, string.Empty, string.Empty, []);
        }

        var uid = credentials.Uid;
        var nick = credentials.NickName;
        var starPid = credentials.StarPlaylistId;

        if (string.IsNullOrEmpty(uid))
        {
            var (profileOutcome, fetchedUid, fetchedNick) = await FetchAccountAsync(http, credentials, cancellationToken).ConfigureAwait(false);
            if (profileOutcome == QQMusicFavoriteOutcome.NotLoggedIn)
            {
                return new NetEaseLikeListSyncResult(QQMusicFavoriteOutcome.NotLoggedIn, string.Empty, string.Empty, string.Empty, []);
            }
            if (profileOutcome != QQMusicFavoriteOutcome.Success || string.IsNullOrEmpty(fetchedUid))
            {
                return new NetEaseLikeListSyncResult(QQMusicFavoriteOutcome.Failed, string.Empty, string.Empty, string.Empty, []);
            }
            uid = fetchedUid;
            if (!string.IsNullOrWhiteSpace(fetchedNick)) nick = fetchedNick;
        }

        var payload = JsonSerializer.Serialize(new
        {
            uid,
            header = NetEaseEapiCrypto.BuildHeaderJson()
        });
        var body = await PostEapiAsync(http, LikeListUrl, LikeListApiPath, payload, credentials, cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return new NetEaseLikeListSyncResult(QQMusicFavoriteOutcome.Failed, uid, nick, starPid, []);
        }

        var (outcome, ids) = ParseLikeListResponse(body);
        return new NetEaseLikeListSyncResult(outcome, uid, nick, starPid, ids);
    }

    /// <summary>
    /// 云端点亮或取消红心：优先走 <c>/eapi/radio/like</c>，若非登录态错误且已知「我喜欢」歌单 ID，则回退 <c>/eapi/playlist/manipulate/tracks</c>。
    /// Sets cloud favorite state via <c>/eapi/radio/like</c>, falling back to <c>/eapi/playlist/manipulate/tracks</c> when a star playlist ID is known.
    /// </summary>
    public static async Task<QQMusicFavoriteOutcome> SetLikedAsync(
        HttpClient http,
        NetEaseCookieCredentials credentials,
        long songId,
        bool liked,
        CancellationToken cancellationToken)
    {
        if (!credentials.HasMusicU || songId <= 0)
        {
            return QQMusicFavoriteOutcome.NotLoggedIn;
        }

        var payload = JsonSerializer.Serialize(new
        {
            alg = "itembased",
            trackId = songId,
            like = liked,
            time = "3",
            header = NetEaseEapiCrypto.BuildHeaderJson()
        });
        var body = await PostEapiAsync(http, RadioLikeUrl, RadioLikeApiPath, payload, credentials, cancellationToken).ConfigureAwait(false);
        var outcome = ParseWriteResponse(body);
        if (outcome is QQMusicFavoriteOutcome.Success or QQMusicFavoriteOutcome.NotLoggedIn)
        {
            return outcome;
        }

        if (!string.IsNullOrEmpty(credentials.StarPlaylistId))
        {
            var manipulatePayload = JsonSerializer.Serialize(new
            {
                op = liked ? "add" : "del",
                pid = credentials.StarPlaylistId,
                trackIds = $"[{songId.ToString(CultureInfo.InvariantCulture)}]",
                imme = "true",
                header = NetEaseEapiCrypto.BuildHeaderJson()
            });
            var fallbackBody = await PostEapiAsync(
                http,
                PlaylistManipulateUrl,
                PlaylistManipulateApiPath,
                manipulatePayload,
                credentials,
                cancellationToken).ConfigureAwait(false);
            return ParseWriteResponse(fallbackBody);
        }

        return outcome;
    }

    /// <summary>
    /// 本地播放列表或曲库严格匹配后，排除与已知数字录音标识冲突的候选。
    /// Check the local list first, then a strict catalog match. Reject candidates that contradict a known numeric recording ID.
    /// </summary>
    public static async Task<(long SongId, string MatchedTitle, string MatchedArtist)?> ResolveSongIdAsync(
        MediaSnapshot snapshot,
        LyricsRequest request,
        CancellationToken cancellationToken)
    {
        var localDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Netease",
            "CloudMusic",
            "webdata",
            "file");
        var localId = NetEaseClientFavorite.ResolveSongId(localDir, snapshot);
        if (localId is > 0)
        {
            return (localId.Value, snapshot.Title.Trim(), snapshot.Artist.Trim());
        }

        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Artist))
        {
            return null;
        }

        var track = LyricsSearch.ToTrackMetadata(request);
        var match = await LyricsSearch.MatchWithFallbackAsync(
            track,
            Searchers.Netease,
            CompareHelper.MatchType.High,
            cancellationToken,
            request.ArtistSeparators).ConfigureAwait(false);

        return FromCatalogMatch(snapshot, match);
    }

    internal static (long SongId, string MatchedTitle, string MatchedArtist)? FromCatalogMatch(
        MediaSnapshot snapshot, ISearchResult? match)
    {
        if (match is NeteaseSearchResult netease &&
            long.TryParse(netease.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var songId) &&
            NetEaseClientFavorite.AcceptsSongId(snapshot, songId) &&
            !RecordingAlbum.Conflicts(snapshot.LyricsAlbum, netease.Album))
        {
            var matchedArtists = netease.Artists is { Length: > 0 }
                ? string.Join(" / ", netease.Artists.Where(a => !string.IsNullOrWhiteSpace(a)))
                : snapshot.Artist.Trim();
            return (songId, string.IsNullOrWhiteSpace(netease.Title) ? snapshot.Title.Trim() : netease.Title, matchedArtists);
        }

        return null;
    }

    internal static (QQMusicFavoriteOutcome Outcome, HashSet<long> Ids) ParseLikeListResponse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return (QQMusicFavoriteOutcome.Failed, []);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var code = MusicJsonNumber.ReadInt(root, "code");
            if (code == 301)
            {
                return (QQMusicFavoriteOutcome.NotLoggedIn, []);
            }
            if (code != 200 || !root.TryGetProperty("ids", out var idsEl) || idsEl.ValueKind != JsonValueKind.Array)
            {
                return (QQMusicFavoriteOutcome.Failed, []);
            }

            var set = new HashSet<long>();
            foreach (var item in idsEl.EnumerateArray())
            {
                // Publishing a partial list would silently mark omitted favorites as unsaved.
                if (MusicJsonNumber.ReadLong(item) is not long id || id <= 0)
                    return (QQMusicFavoriteOutcome.Failed, []);
                set.Add(id);
            }
            return (QQMusicFavoriteOutcome.Success, set);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return (QQMusicFavoriteOutcome.Failed, []);
        }
    }

    internal static QQMusicFavoriteOutcome ParseWriteResponse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return QQMusicFavoriteOutcome.Failed;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var code = MusicJsonNumber.ReadInt(root, "code");
            return code switch
            {
                200 => QQMusicFavoriteOutcome.Success,
                301 => QQMusicFavoriteOutcome.NotLoggedIn,
                _ => QQMusicFavoriteOutcome.Failed
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return QQMusicFavoriteOutcome.Failed;
        }
    }

    private static async Task<(QQMusicFavoriteOutcome Outcome, string Uid, string Nick)> FetchAccountAsync(
        HttpClient http,
        NetEaseCookieCredentials credentials,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new { header = NetEaseEapiCrypto.BuildHeaderJson() });
        var body = await PostEapiAsync(
            http,
            NetEaseQrLoginService.AccountUrl,
            NetEaseQrLoginService.AccountApiPath,
            payload,
            credentials,
            cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return (QQMusicFavoriteOutcome.Failed, string.Empty, string.Empty);
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var code = MusicJsonNumber.ReadInt(doc.RootElement, "code");
            if (code == 301) return (QQMusicFavoriteOutcome.NotLoggedIn, string.Empty, string.Empty);
            if (code != 200) return (QQMusicFavoriteOutcome.Failed, string.Empty, string.Empty);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return (QQMusicFavoriteOutcome.Failed, string.Empty, string.Empty);
        }

        var (uid, nick) = NetEaseQrLoginService.ParseAccountProfile(body);
        if (string.IsNullOrEmpty(uid))
        {
            return (QQMusicFavoriteOutcome.NotLoggedIn, string.Empty, string.Empty);
        }
        return (QQMusicFavoriteOutcome.Success, uid, nick);
    }

    private static async Task<string?> PostEapiAsync(
        HttpClient http,
        string url,
        string apiPath,
        string jsonPayload,
        NetEaseCookieCredentials credentials,
        CancellationToken cancellationToken)
    {
        try
        {
            var encrypted = NetEaseEapiCrypto.EncryptParams(apiPath, jsonPayload);
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.TryAddWithoutValidation("User-Agent", NetEaseEapiCrypto.BrowserUserAgent);
            req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
            req.Headers.TryAddWithoutValidation("Origin", "https://music.163.com");
            req.Headers.TryAddWithoutValidation("Cookie", NetEaseEapiCrypto.BuildPcCookieHeader(credentials.MusicU, credentials.Csrf));
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["params"] = encrypted });

            using var resp = await http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }
            return await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("NetEaseLike", $"EAPI 请求异常 ({apiPath}): {ex.Message}");
            return null;
        }
    }
}
