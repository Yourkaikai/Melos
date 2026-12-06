using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.NetEaseMusic;
using AFMediaBar.Classes.Services.QQMusic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class NetEaseAndWeChatLoginTests
{
    [TestMethod]
    public void WeChatQrUrlsAndUuidExtractionMatchOfficialContract()
    {
        var connectUrl = QQMusicQrLoginService.BuildWeChatQrConnectUrl();
        Assert.IsTrue(connectUrl.Contains("appid=wx48db31d50e334801", StringComparison.Ordinal));
        Assert.IsTrue(connectUrl.Contains("wx_redirect.html", StringComparison.Ordinal));
        Assert.IsTrue(connectUrl.Contains("login_type%3D2", StringComparison.Ordinal));

        var html = """<img class="qrcode lightBorder" src="/connect/qrcode/061i1OVA1YRmFa1O" />""";
        Assert.AreEqual("061i1OVA1YRmFa1O", QQMusicQrLoginService.ExtractWeChatUuid(html));
        Assert.AreEqual(string.Empty, QQMusicQrLoginService.ExtractWeChatUuid("<html>none</html>"));

        Assert.AreEqual(
            "https://open.weixin.qq.com/connect/qrcode/061i1OVA1YRmFa1O",
            QQMusicQrLoginService.BuildWeChatQrImageUrl("061i1OVA1YRmFa1O"));
        Assert.AreEqual(
            "https://lp.open.weixin.qq.com/connect/l/qrconnect?uuid=abc&_=123",
            QQMusicQrLoginService.BuildWeChatPollUrl("abc", 123));
        Assert.AreEqual(
            "https://lp.open.weixin.qq.com/connect/l/qrconnect?uuid=abc&last=404&_=123",
            QQMusicQrLoginService.BuildWeChatPollUrl("abc", 123, "404"));
    }

    [TestMethod]
    public void WeChatPollCallbackAndLoginBodyParseAndFormatCorrectly()
    {
        var waiting = QQMusicQrLoginService.ParseWeChatPollCallback("window.wx_errcode=408;window.wx_code='';");
        Assert.IsNotNull(waiting);
        Assert.AreEqual(408, waiting.Value.ErrCode);
        Assert.AreEqual(string.Empty, waiting.Value.Code);

        var ok = QQMusicQrLoginService.ParseWeChatPollCallback("window.wx_errcode=405;window.wx_code='021WxAuthCode99';");
        Assert.IsNotNull(ok);
        Assert.AreEqual(405, ok.Value.ErrCode);
        Assert.AreEqual("021WxAuthCode99", ok.Value.Code);

        using var doc = JsonDocument.Parse(QQMusicQrLoginService.BuildWeChatLoginRequestBody("021WxAuthCode99"));
        var comm = doc.RootElement.GetProperty("comm");
        Assert.AreEqual("qqmusic", comm.GetProperty("tmeAppID").GetString());
        Assert.AreEqual("1", comm.GetProperty("tmeLoginType").GetString());
        var req = doc.RootElement.GetProperty("req");
        Assert.AreEqual("music.login.LoginServer", req.GetProperty("module").GetString());
        Assert.AreEqual("Login", req.GetProperty("method").GetString());
        Assert.AreEqual("wx48db31d50e334801", req.GetProperty("param").GetProperty("strAppid").GetString());
        Assert.AreEqual("021WxAuthCode99", req.GetProperty("param").GetProperty("code").GetString());
    }

    [TestMethod]
    public async Task WeChatPollEndToEndExchangesCodeAndSetsWeChatCredentials()
    {
        var handler = new StubHttpHandler((req, _) =>
        {
            Assert.AreEqual("https://u.y.qq.com/cgi-bin/musicu.fcg", req.RequestUri?.AbsoluteUri);
            const string json = """
            {
              "code": 0,
              "req": {
                "code": 0,
                "data": {
                  "musickey": "W_X_TICKET_12345",
                  "musicid": 11529215049988,
                  "str_musicid": "11529215049988",
                  "openid": "oWxOpenId999",
                  "access_token": "wx_at",
                  "refresh_token": "wx_rt",
                  "refresh_key": "wx_rk",
                  "expired_at": 1890000000,
                  "nick": "WeChatListener"
                }
              }
            }
            """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });
        using var client = new HttpClient(handler);
        using var dummyHandler = new HttpClientHandler();
        using var session = new QQMusicQrSession(
            [1, 2, 3], string.Empty, 0, client, dummyHandler, string.Empty, QQMusicQrLoginMethod.WeChat, "uuid-1");

        var scanned = await QQMusicQrLoginService.ParseWeChatPollResponseAsync(
            "window.wx_errcode=404;window.wx_code='';", session, CancellationToken.None);
        Assert.AreEqual(QQMusicQrPhase.Scanned, scanned.Phase);
        Assert.AreEqual("404", session.WeChatLastCode);

        var success = await QQMusicQrLoginService.ParseWeChatPollResponseAsync(
            "window.wx_errcode=405;window.wx_code='WX_CODE_OK';", session, CancellationToken.None);
        Assert.AreEqual(QQMusicQrPhase.Success, success.Phase);
        Assert.AreEqual("11529215049988", success.Uin);
        Assert.AreEqual("WeChatListener", success.NickName);

        var parsed = QQMusicCookiePolicy.Parse(success.RawCookie);
        Assert.IsTrue(parsed.IsWeChatLogin);
        Assert.AreEqual("1", parsed.TmeLoginType);
        Assert.AreEqual("W_X_TICKET_12345", parsed.MusicTicket);
        Assert.AreEqual("11529215049988", parsed.Uin);

        using var reqDoc = JsonDocument.Parse(QQMusicFavoriteRequestBuilder.BuildSetLikedBody(parsed, 97773, liked: true));
        var comm = reqDoc.RootElement.GetProperty("comm");
        Assert.AreEqual("qqmusic", comm.GetProperty("tmeAppID").GetString());
        Assert.AreEqual(1, comm.GetProperty("tmeLoginType").GetInt32());
    }

    [TestMethod]
    public void NetEaseCryptoCookiePolicyAndQrEncoderWorkEndToEnd()
    {
        var enc = NetEaseEapiCrypto.EncryptParams("/api/song/like/get", "{\"uid\":\"123\"}");
        Assert.IsTrue(enc.Length > 32 && enc.Length % 32 == 0);
        Assert.IsTrue(enc.All(ch => ch is (>= '0' and <= '9') or (>= 'A' and <= 'F')));

        var pcCookie = NetEaseEapiCrypto.BuildPcCookieHeader("MUSIC_U_TOKEN", "csrf123");
        Assert.IsTrue(pcCookie.Contains("os=pc", StringComparison.Ordinal));
        Assert.IsTrue(pcCookie.Contains("MUSIC_U=MUSIC_U_TOKEN", StringComparison.Ordinal));
        Assert.IsTrue(pcCookie.Contains("__csrf=csrf123", StringComparison.Ordinal));

        var raw = NetEaseCookiePolicy.BuildCookieString("MUSIC_U_TOKEN", "csrf123", "450813915", "网易听歌人", "651260011");
        var creds = NetEaseCookiePolicy.Parse(raw);
        Assert.IsTrue(creds.HasMusicU);
        Assert.AreEqual("MUSIC_U_TOKEN", creds.MusicU);
        Assert.AreEqual("csrf123", creds.Csrf);
        Assert.AreEqual("450813915", creds.Uid);
        Assert.AreEqual("网易听歌人", creds.NickName);
        Assert.AreEqual("651260011", creds.StarPlaylistId);
        Assert.AreEqual("网易听歌人", creds.DisplayIdentity);

        var qrUrl = NetEaseQrLoginService.BuildQrUrl("4a604163-7a67-4579-b908-6a55d5d93e34");
        var matrix = CompactQrCodeEncoder.EncodeMatrix(qrUrl);
        Assert.AreEqual(37, matrix.GetLength(0)); // Version 5-M for 68-byte URL
        Assert.IsTrue(matrix[0, 0] && matrix[3, 3] && matrix[6, 6]); // Top-left finder
        Assert.IsTrue(matrix[37 - 8, 8]); // Fixed dark module

        var bmp = CompactQrCodeEncoder.EncodeBmp(qrUrl, pixelsPerModule: 6, quietZoneModules: 4);
        Assert.AreEqual((byte)'B', bmp[0]);
        Assert.AreEqual((byte)'M', bmp[1]);
        Assert.IsTrue(bmp.Length > 50_000);
    }

    [TestMethod]
    public async Task NetEaseQrPollAndCloudFavoriteParsersHandleAllStates()
    {
        var handler = new StubHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("nuser/account/get", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"code":200,"account":{"id":450813915},"profile":{"userId":450813915,"nickname":"MelosNetEase"}}""",
                        Encoding.UTF8, "application/json")
                };
            }
            if (req.RequestUri.AbsolutePath.Contains("user/playlist", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"code":200,"playlist":[{"id":651260011,"userId":450813915,"specialType":5}]}""",
                        Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        using var dummyHandler = new HttpClientHandler();
        using var session = new NetEaseQrSession([66, 77], "key-1", "https://music.163.com/login?codekey=key-1", client, dummyHandler);

        var waiting = await NetEaseQrLoginService.ParsePollResponseAsync(
            """{"code":801,"message":"等待扫码"}""", null, session, CancellationToken.None);
        Assert.AreEqual(QQMusicQrPhase.WaitingForScan, waiting.Phase);

        var expired = await NetEaseQrLoginService.ParsePollResponseAsync(
            """{"code":800,"message":"二维码不存在或已过期"}""", null, session, CancellationToken.None);
        Assert.AreEqual(QQMusicQrPhase.Expired, expired.Phase);

        using var okResp = new HttpResponseMessage(HttpStatusCode.OK);
        okResp.Headers.TryAddWithoutValidation("Set-Cookie", "MUSIC_U=REAL_MUSIC_U_99; Path=/; HttpOnly");
        okResp.Headers.TryAddWithoutValidation("Set-Cookie", "__csrf=CSRF_88; Path=/");

        var success = await NetEaseQrLoginService.ParsePollResponseAsync(
            """{"code":803,"message":"授权登陆成功"}""", okResp, session, CancellationToken.None);
        Assert.AreEqual(QQMusicQrPhase.Success, success.Phase);
        Assert.AreEqual("450813915", success.Uin);
        Assert.AreEqual("MelosNetEase", success.NickName);
        var creds = NetEaseCookiePolicy.Parse(success.RawCookie);
        Assert.AreEqual("REAL_MUSIC_U_99", creds.MusicU);
        Assert.AreEqual("651260011", creds.StarPlaylistId);

        var (listOutcome, ids) = NetEaseCloudFavoriteClient.ParseLikeListResponse("""{"code":200,"ids":[541648644,12345]}""");
        Assert.AreEqual(QQMusicFavoriteOutcome.Success, listOutcome);
        Assert.IsTrue(ids.Contains(541648644) && ids.Contains(12345));

        Assert.AreEqual(QQMusicFavoriteOutcome.NotLoggedIn, NetEaseCloudFavoriteClient.ParseLikeListResponse("""{"code":301}""").Outcome);
        Assert.AreEqual(QQMusicFavoriteOutcome.Success, NetEaseCloudFavoriteClient.ParseWriteResponse("""{"code":200}"""));
        Assert.AreEqual(QQMusicFavoriteOutcome.NotLoggedIn, NetEaseCloudFavoriteClient.ParseWriteResponse("""{"code":301}"""));
        Assert.AreEqual(QQMusicFavoriteOutcome.Failed, NetEaseCloudFavoriteClient.ParseWriteResponse("""{"code":-460}"""));
    }

    [TestMethod]
    public void NetEaseClientFavoriteMatchesSplitMultiArtistAndBadgeNodes()
    {
        Assert.IsTrue(NetEaseClientFavorite.MatchesTrackLabels(
            ["一半一半", "Top Barry", "INDEcompany"],
            "一半一半",
            "Top Barry/INDEcompany"));

        Assert.IsTrue(NetEaseClientFavorite.MatchesTrackLabels(
            ["小孩", "VIP", "SQ", "罗森涛"],
            "小孩",
            "罗森涛"));

        Assert.IsFalse(NetEaseClientFavorite.MatchesTrackLabels(
            ["另一首歌", "Top Barry", "INDEcompany"],
            "一半一半",
            "Top Barry/INDEcompany"));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request, cancellationToken));
    }
}
