using System.Text.Json;

namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// musicu.fcg 请求体的构造器：全部为纯函数，输出与 y.qq.com 网页版播放器**逐字节同构**的请求 JSON。
///
/// 模块与方法名不是猜的，是从网页版播放器的发布产物里逐字挖出来的（profile/common chunk，2026-10-10 抓取）：
/// 点红心 = <c>music.musicasset.PlaylistDetailWrite</c> 的 <c>AddSonglist</c>/<c>DelSonglist</c>（dirId=201 即「我喜欢」，
/// v_songInfo 元素是 <c>{songType, songId}</c>）；读红心态 = <c>music.musicasset.SongFavRead</c> 的
/// <c>IsSongFanByMid</c>（param <c>{v_songMid:[...]}</c>，应答 <c>data.m_fan[mid]=bool</c>）。
/// 网页版遇到 req.code=1000 弹登录框——这就是"未登录"的权威信号，判定在
/// <see cref="QQMusicFavoriteResponsePolicy"/>。
///
/// Builds musicu.fcg request bodies: pure functions producing JSON byte-for-byte shaped like the y.qq.com web player's own.
///
/// The module and method names are not guesses — they were dug verbatim out of the web player's published bundles
/// (profile/common chunks, fetched 2026-10-10): the heart toggle is <c>music.musicasset.PlaylistDetailWrite</c>'s
/// <c>AddSonglist</c>/<c>DelSonglist</c> (dirId=201 is "I like"; a v_songInfo element is <c>{songType, songId}</c>), and the
/// heart state read is <c>music.musicasset.SongFavRead</c>'s <c>IsSongFanByMid</c> (param <c>{v_songMid:[...]}</c>, answered by
/// <c>data.m_fan[mid]=bool</c>). The web page opens its login dialog on req.code=1000 — that is the authoritative
/// "not signed in" signal, and the verdict lives in <see cref="QQMusicFavoriteResponsePolicy"/>.
/// </summary>
public static class QQMusicFavoriteRequestBuilder
{
    /// <summary>「我喜欢」歌单的固定目录 id。/ The fixed directory id of the "I like" playlist.</summary>
    public const int LikedDirId = 201;

    /// <summary>
    /// 构造 musicu 网关请求体。comm 携带 uin 与 qm_keyst 票据（网页版同款字段），业务请求挂在 req 键下。
    /// Builds one musicu gateway body. comm carries the uin and the qm_keyst ticket (the web player's own fields); the business
    /// call rides under the req key.
    /// </summary>
    public static string Build(QQMusicCookieCredentials credentials, string module, string method, object param)
    {
        if (credentials.IsWeChatLogin)
        {
            return JsonSerializer.Serialize(new
            {
                comm = new
                {
                    ct = 24,
                    cv = 4747474,
                    uin = ToUinLong(credentials.Uin),
                    format = "json",
                    qm_keyst = credentials.MusicTicket,
                    authst = credentials.MusicTicket,
                    tmeAppID = "qqmusic",
                    tmeLoginType = 1
                },
                req = new { module, method, @param }
            });
        }

        return JsonSerializer.Serialize(new
        {
            comm = new
            {
                ct = 24,
                cv = 4747474,
                uin = ToUinLong(credentials.Uin),
                format = "json",
                qm_keyst = credentials.MusicTicket,
                authst = credentials.MusicTicket
            },
            req = new { module, method, @param }
        });
    }

    /// <summary>
    /// 读取「我喜欢」歌单详情与歌曲列表（CgiGetDiss）：dirid=201 即「我喜欢」。
    /// Reads "I like" playlist details and song list (CgiGetDiss): dirid=201 is "I like".
    /// </summary>
    public static string BuildGetDissRequest(QQMusicCookieCredentials credentials, int songBegin = 0, int songNum = 2000) =>
        Build(
            credentials,
            "music.srfDissInfo.DissInfo",
            "CgiGetDiss",
            new
            {
                disstid = 0,
                dirid = LikedDirId,
                song_begin = songBegin,
                song_num = songNum
            });

    /// <summary>
    /// 构造写通道（musics.fcg + zzc 签名）的请求体：与 musicu 网关同构的 JSON，但**必须**
    /// 以 <see cref="QQMusicRequestSigner.ZzcSign"/> 签名后发往 musics.fcg——同一份 body 发往
    /// 无签名通道会被写模块以 80105 拒绝（实测，与 Cookie 无关）。
    /// Builds the write-channel body (musics.fcg + zzc signature): JSON shaped like the musicu gateway, but it **must** go to
    /// musics.fcg signed via <see cref="QQMusicRequestSigner.ZzcSign"/> — the same body posted to the unsigned channel is
    /// rejected by write modules with 80105 (measured, independent of the cookie).
    /// </summary>
    /// <summary>
    /// 写通道 body。songType 默认 13：CgiGetDiss「我喜欢」列表里曲目的 songtype 实测全是 13
    /// （曲库详情 type 常为 0；自定义歌单用 13 可写通，用 0 会 80105）。
    /// Write-channel body. songType defaults to 13: every track in CgiGetDiss "I like" measured songtype=13
    /// (catalog detail type is often 0; custom playlists accept 13 and reject 0 with 80105).
    /// </summary>
    public static string BuildSetLikedBody(QQMusicCookieCredentials credentials, int songId, bool liked, int songType = 13) =>
        Build(
            credentials,
            "music.musicasset.PlaylistDetailWrite",
            liked ? "AddSonglist" : "DelSonglist",
            new
            {
                dirId = LikedDirId,
                tid = 0,
                bFmtUtf8 = true,
                v_songInfo = new[] { new { songType, songId } }
            });

    /// <summary>
    /// 读一首歌的红心态：IsSongFanByMid 按 mid 批量查询，应答 data.m_fan 是 mid→bool 映射。
    /// Reads one song's heart state: IsSongFanByMid queries by mid in bulk and answers data.m_fan as a mid-to-bool map.
    /// </summary>
    public static string BuildIsSongFanRequest(QQMusicCookieCredentials credentials, string songMid) =>
        Build(credentials, "music.musicasset.SongFavRead", "IsSongFanByMid", new
        {
            v_songMid = new[] { songMid }
        });

    /// <summary>
    /// 点亮/熄灭红心：AddSonglist/DelSonglist 把歌加进/移出「我喜欢」目录。songType 普通歌曲恒为 0（网页版取
    /// song.type 原值）。必须给数字 songId——这个模块不认 songmid，mid 的场景走旧版 fcg 接口。
    /// Hearts or un-hearts: AddSonglist/DelSonglist moves the song into or out of the "I like" directory. songType stays 0 for
    /// normal songs (the web page passes song.type through). A numeric songId is mandatory — this module does not accept
    /// songmid; mid-shaped callers use the legacy fcg endpoint instead.
    /// </summary>
    public static string BuildSetLikedRequest(QQMusicCookieCredentials credentials, int songId, bool liked, int songType = 13) =>
        Build(
            credentials,
            "music.musicasset.PlaylistDetailWrite",
            liked ? "AddSonglist" : "DelSonglist",
            new
            {
                dirId = LikedDirId,
                v_songInfo = new[] { new { songType, songId } }
            });

    private static long ToUinLong(string uin) => long.TryParse(uin, out var value) ? value : 0;
}
