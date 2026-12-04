using System.Text.Json;
using AFMediaBar.Classes.Services.QQMusic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// musicu 请求体构造器的形状测试：断言的是"与 y.qq.com 网页版播放器逐字同构"这一契约。
/// 模块名、方法名、参数键都从网页版发布产物里挖出（2026-10-10），服务器对形状敏感——
/// 参数键拼错不会报错，只会安静地失败，所以形状必须钉死在测试里。
/// Shape tests for the musicu request builder: the contract under test is "byte-for-byte like the y.qq.com web player's own".
/// Module names, method names, and parameter keys were dug out of the web player's published bundles (2026-10-10). The server is
/// sensitive to shape — a mistyped parameter key does not error, it fails silently — so the shape has to be pinned here.
/// </summary>
[TestClass]
public sealed class QQMusicFavoriteRequestBuilderTests
{
    private static readonly QQMusicCookieCredentials Credentials =
        new("uin=o12345678; qm_keyst=T", "12345678", "T", "@skey");

    private static JsonDocument Parse(string json) => JsonDocument.Parse(json);

    [TestMethod]
    public void SetLikedRequest_AddSonglistWithDirId201()
    {
        using var document = Parse(QQMusicFavoriteRequestBuilder.BuildSetLikedBody(Credentials, 97773, liked: true));
        var root = document.RootElement;

        Assert.AreEqual(12345678L, root.GetProperty("comm").GetProperty("uin").GetInt64());
        Assert.AreEqual("T", root.GetProperty("comm").GetProperty("qm_keyst").GetString());

        var req = root.GetProperty("req");
        Assert.AreEqual("music.musicasset.PlaylistDetailWrite", req.GetProperty("module").GetString());
        Assert.AreEqual("AddSonglist", req.GetProperty("method").GetString());

        var param = req.GetProperty("param");
        Assert.AreEqual(201, param.GetProperty("dirId").GetInt32());
        var song = param.GetProperty("v_songInfo")[0];
        Assert.AreEqual(13, song.GetProperty("songType").GetInt32());
        Assert.AreEqual(97773, song.GetProperty("songId").GetInt32());
    }

    [TestMethod]
    public void SetLikedRequest_UnlikeUsesDelSonglist()
    {
        using var document = Parse(QQMusicFavoriteRequestBuilder.BuildSetLikedBody(Credentials, 97773, liked: false));
        Assert.AreEqual("DelSonglist", document.RootElement.GetProperty("req").GetProperty("method").GetString());
    }

    [TestMethod]
    public void IsSongFanRequest_UsesMidArray()
    {
        using var document = Parse(QQMusicFavoriteRequestBuilder.BuildIsSongFanRequest(Credentials, "0039MnYb0qxYhV"));
        var req = document.RootElement.GetProperty("req");
        Assert.AreEqual("music.musicasset.SongFavRead", req.GetProperty("module").GetString());
        Assert.AreEqual("IsSongFanByMid", req.GetProperty("method").GetString());
        Assert.AreEqual("0039MnYb0qxYhV", req.GetProperty("param").GetProperty("v_songMid")[0].GetString());
    }

    [TestMethod]
    public void GuestUinWithoutDigits_SerializesAsZero()
    {
        // 微信等第三方登录的 uin 解不出数字：comm.uin 落到 0，登录态完全由 Cookie 鉴权承担。
        // A third-party login's uin has no digits: comm.uin lands on 0 and the cookie alone carries the authentication.
        var wx = new QQMusicCookieCredentials("uin=wxabc; qm_keyst=T", string.Empty, "T", string.Empty);
        using var document = Parse(QQMusicFavoriteRequestBuilder.BuildSetLikedBody(wx, 1, liked: true));
        Assert.AreEqual(0L, document.RootElement.GetProperty("comm").GetProperty("uin").GetInt64());
    }
}
