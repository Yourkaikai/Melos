using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Services.QQMusic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QQMusicQrLoginServiceTests
{
    [TestMethod]
    public void QrUrlsUseActiveQQMusicAppIdAndNeverUseRevokedAppId()
    {
        var showUrl = QQMusicQrLoginService.BuildPtqrShowUrl(0.42);
        var loginUrl = QQMusicQrLoginService.BuildPtqrLoginUrl(123456, 1730000000000L, "sig_abc+1");
        var xloginUrl = QQMusicQrLoginService.XloginUrl;

        foreach (var url in new[] { showUrl, loginUrl, xloginUrl })
        {
            Assert.IsFalse(url.Contains("102015885", StringComparison.Ordinal), $"Revoked app id found in {url}");
            Assert.IsTrue(url.Contains("pt_3rd_aid=100497308", StringComparison.Ordinal), $"Missing QQ Music app id in {url}");
            Assert.IsTrue(url.Contains("daid=383", StringComparison.Ordinal), $"Missing daid=383 in {url}");
        }

        Assert.IsTrue(showUrl.Contains("appid=716027609", StringComparison.Ordinal));
        Assert.IsTrue(showUrl.Contains("u1=https%3A%2F%2Fgraph.qq.com%2Foauth2.0%2Flogin_jump", StringComparison.Ordinal));

        Assert.IsTrue(loginUrl.Contains("aid=716027609", StringComparison.Ordinal));
        Assert.IsTrue(loginUrl.Contains("ptqrtoken=123456", StringComparison.Ordinal));
        Assert.IsTrue(loginUrl.Contains("action=0-0-1730000000000", StringComparison.Ordinal));
        Assert.IsTrue(loginUrl.Contains("login_sig=sig_abc%2B1", StringComparison.Ordinal));
        Assert.IsTrue(loginUrl.Contains("u1=https%3A%2F%2Fgraph.qq.com%2Foauth2.0%2Flogin_jump", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ComputePtqrTokenMatchesKnownHash33Values()
    {
        Assert.AreEqual(0, QQMusicQrLoginService.ComputePtqrToken(string.Empty));
        Assert.AreEqual(0, QQMusicQrLoginService.ComputePtqrToken(null!));

        // hash33("abc"): ((0 + 97) * 33 + 98) * 33 + 99 = 108966
        Assert.AreEqual(108966, QQMusicQrLoginService.ComputePtqrToken("abc"));

        var token = QQMusicQrLoginService.ComputePtqrToken("test_qrsig_value_987654321");
        Assert.IsTrue(token >= 0);
        Assert.AreEqual(token, QQMusicQrLoginService.ComputePtqrToken("test_qrsig_value_987654321"));
    }

    [TestMethod]
    public void ParsePtuiCallbackHandlesAllStatusCodesAndMalformedInput()
    {
        var waiting = QQMusicQrLoginService.ParsePtuiCallback("ptuiCB('66','0','','0','二维码未失效。', '')");
        Assert.IsNotNull(waiting);
        Assert.AreEqual("66", waiting.Code);
        Assert.AreEqual("二维码未失效。", waiting.Message);
        Assert.AreEqual(string.Empty, waiting.Url);

        var scanned = QQMusicQrLoginService.ParsePtuiCallback("ptuiCB('67','0','','0','二维码认证中。', '')");
        Assert.IsNotNull(scanned);
        Assert.AreEqual("67", scanned.Code);

        var expired = QQMusicQrLoginService.ParsePtuiCallback("ptuiCB('65','0','','0','二维码已失效。', '')");
        Assert.IsNotNull(expired);
        Assert.AreEqual("65", expired.Code);

        var success = QQMusicQrLoginService.ParsePtuiCallback(
            "ptuiCB('0','0','https://ptlogin2.graph.qq.com/check_sig?pttype=1&uin=12345678','0','登录成功！', 'MelosUser')");
        Assert.IsNotNull(success);
        Assert.AreEqual("0", success.Code);
        Assert.AreEqual("https://ptlogin2.graph.qq.com/check_sig?pttype=1&uin=12345678", success.Url);
        Assert.AreEqual("登录成功！", success.Message);
        Assert.AreEqual("MelosUser", success.NickName);

        var err = QQMusicQrLoginService.ParsePtuiCallback("ptuiCB('10008','0','','0','请求的应用不存在', '')");
        Assert.IsNotNull(err);
        Assert.AreEqual("10008", err.Code);
        Assert.AreEqual("请求的应用不存在", err.Message);

        Assert.IsNull(QQMusicQrLoginService.ParsePtuiCallback("not a callback"));
        Assert.IsNull(QQMusicQrLoginService.ParsePtuiCallback("ptuiCB('66','0')"));
    }

    [TestMethod]
    public async Task ParsePollResponseMapsNonTerminalAndErrorCodes()
    {
        using var session = CreateMockSession((_, _) => new HttpResponseMessage(HttpStatusCode.OK));

        var waiting = await QQMusicQrLoginService.ParsePollResponseAsync(
            "ptuiCB('66','0','','0','二维码未失效。', '')", session, CancellationToken.None);
        Assert.AreEqual(QQMusicQrPhase.WaitingForScan, waiting.Phase);

        var scanned = await QQMusicQrLoginService.ParsePollResponseAsync(
            "ptuiCB('67','0','','0','二维码认证中。', '')", session, CancellationToken.None);
        Assert.AreEqual(QQMusicQrPhase.Scanned, scanned.Phase);

        var expired = await QQMusicQrLoginService.ParsePollResponseAsync(
            "ptuiCB('65','0','','0','二维码已失效。', '')", session, CancellationToken.None);
        Assert.AreEqual(QQMusicQrPhase.Expired, expired.Phase);

        var apiError = await QQMusicQrLoginService.ParsePollResponseAsync(
            "ptuiCB('10008','0','','0','请求的应用不存在', '')", session, CancellationToken.None);
        Assert.AreEqual(QQMusicQrPhase.Error, apiError.Phase);
        Assert.AreEqual("请求的应用不存在", apiError.Message);

        var malformed = await QQMusicQrLoginService.ParsePollResponseAsync(
            "unexpected html", session, CancellationToken.None);
        Assert.AreEqual(QQMusicQrPhase.Error, malformed.Phase);
    }

    [TestMethod]
    public void ExtractOAuthCodeSupportsLocationHeaderFinalUriAndBodyFallback()
    {
        using var redirectResp = new HttpResponseMessage(HttpStatusCode.Found);
        redirectResp.Headers.Location = new Uri(
            "https://y.qq.com/portal/wx_redirect.html?login_type=1&surl=https%3A%2F%2Fy.qq.com%2F&code=CODE_FROM_LOC&state=state");
        Assert.AreEqual("CODE_FROM_LOC", QQMusicQrLoginService.ExtractOAuthCode(redirectResp));

        using var followedResp = new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = new HttpRequestMessage(
                HttpMethod.Get,
                "https://y.qq.com/portal/wx_redirect.html?login_type=1&surl=https%3A%2F%2Fy.qq.com%2F&code=CODE_FROM_URI&state=state")
        };
        Assert.AreEqual("CODE_FROM_URI", QQMusicQrLoginService.ExtractOAuthCode(followedResp));

        using var bodyResp = new HttpResponseMessage(HttpStatusCode.OK);
        var html = "<script>window.location='https://y.qq.com/portal/wx_redirect.html?login_type=1&code=CODE_FROM_BODY&state=state';</script>";
        Assert.AreEqual("CODE_FROM_BODY", QQMusicQrLoginService.ExtractOAuthCode(bodyResp, html));

        using var emptyResp = new HttpResponseMessage(HttpStatusCode.OK);
        Assert.AreEqual(string.Empty, QQMusicQrLoginService.ExtractOAuthCode(emptyResp, "<html>no code</html>"));
    }

    [TestMethod]
    public void ParseQQLoginResponseParsesValidExchangePayloadAndRejectsErrors()
    {
        const string validJson = """
        {
          "code": 0,
          "req": {
            "code": 0,
            "data": {
              "musickey": "Q_H_L_63k3N7ticket",
              "musicid": 12345678,
              "str_musicid": "12345678",
              "openid": "OPENID_ABC",
              "access_token": "ACCESS_TOKEN_1",
              "refresh_token": "REFRESH_TOKEN_1",
              "refresh_key": "REFRESH_KEY_1",
              "expired_at": 1890000000,
              "loginType": 2,
              "nick": "QQMusicUser"
            }
          }
        }
        """;

        var parsed = QQMusicQrLoginService.ParseQQLoginResponse(validJson);
        Assert.IsNotNull(parsed);
        Assert.AreEqual("Q_H_L_63k3N7ticket", parsed.MusicKey);
        Assert.AreEqual("12345678", parsed.MusicId);
        Assert.AreEqual("OPENID_ABC", parsed.OpenId);
        Assert.AreEqual("ACCESS_TOKEN_1", parsed.AccessToken);
        Assert.AreEqual("REFRESH_TOKEN_1", parsed.RefreshToken);
        Assert.AreEqual("REFRESH_KEY_1", parsed.RefreshKey);
        Assert.AreEqual(1890000000L, parsed.ExpiredAt);
        Assert.AreEqual("2", parsed.LoginType);
        Assert.AreEqual("QQMusicUser", parsed.Nick);

        Assert.IsNull(QQMusicQrLoginService.ParseQQLoginResponse("""{"code":0,"req":{"code":1000,"data":{"musickey":""}}}"""));
        Assert.IsNull(QQMusicQrLoginService.ParseQQLoginResponse("""{"code":0,"req":{"code":0,"data":{"musickey":""}}}"""));
        Assert.IsNull(QQMusicQrLoginService.ParseQQLoginResponse("not-json"));
    }

    [TestMethod]
    public async Task ParsePollResponseSuccessCompletesOAuthAndQQLoginExchange()
    {
        string? capturedAuthorizeBody = null;
        string? capturedMusicuBody = null;
        const string graphPskey = "graph_pskey_sample_value";
        var expectedGtk = QQMusicCookiePolicy.ComputeGtk(graphPskey);

        using var session = CreateMockSession((request, cookies) =>
        {
            var url = request.RequestUri!.ToString();
            if (url.StartsWith("https://ptlogin2.graph.qq.com/check_sig", StringComparison.Ordinal))
            {
                cookies.Add(new Uri("https://graph.qq.com"), new Cookie("p_skey", graphPskey, "/", "graph.qq.com"));
                cookies.Add(new Uri("https://graph.qq.com"), new Cookie("p_uin", "o12345678", "/", "graph.qq.com"));
                cookies.Add(new Uri("https://qq.com"), new Cookie("skey", "@skey123", "/", ".qq.com"));
                cookies.Add(new Uri("https://qq.com"), new Cookie("uin", "o12345678", "/", ".qq.com"));
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            if (url == QQMusicQrLoginService.OAuthAuthorizeUrl)
            {
                capturedAuthorizeBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(
                    "https://y.qq.com/portal/wx_redirect.html?login_type=1&surl=https%3A%2F%2Fy.qq.com%2F&code=OAUTH_CODE_999&state=state");
                return redirect;
            }

            if (url == QQMusicQrLoginService.QQMusicLoginUrl)
            {
                capturedMusicuBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                cookies.Add(new Uri("https://y.qq.com"), new Cookie("qm_keyst", "Q_H_L_exchanged_ticket", "/", ".y.qq.com"));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                    {
                      "code": 0,
                      "req": {
                        "code": 0,
                        "data": {
                          "musickey": "Q_H_L_exchanged_ticket",
                          "musicid": 12345678,
                          "str_musicid": "12345678",
                          "openid": "OPENID_LIVE",
                          "access_token": "AT_LIVE",
                          "refresh_token": "RT_LIVE",
                          "refresh_key": "RK_LIVE",
                          "expired_at": 1899999999,
                          "loginType": 2,
                          "nick": "ExchangeNick"
                        }
                      }
                    }
                    """, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var result = await QQMusicQrLoginService.ParsePollResponseAsync(
            "ptuiCB('0','0','https://ptlogin2.graph.qq.com/check_sig?pttype=1&uin=12345678','0','登录成功！', 'ScanNick')",
            session,
            CancellationToken.None);

        Assert.AreEqual(QQMusicQrPhase.Success, result.Phase);
        Assert.AreEqual("12345678", result.Uin);
        Assert.AreEqual("ScanNick", result.NickName);

        Assert.IsNotNull(capturedAuthorizeBody);
        Assert.IsTrue(capturedAuthorizeBody.Contains("client_id=100497308", StringComparison.Ordinal));
        Assert.IsTrue(capturedAuthorizeBody.Contains("response_type=code", StringComparison.Ordinal));
        Assert.IsTrue(capturedAuthorizeBody.Contains($"g_tk={expectedGtk}", StringComparison.Ordinal));

        Assert.IsNotNull(capturedMusicuBody);
        using (var doc = JsonDocument.Parse(capturedMusicuBody))
        {
            var req = doc.RootElement.GetProperty("req");
            Assert.AreEqual("QQConnectLogin.LoginServer", req.GetProperty("module").GetString());
            Assert.AreEqual("QQLogin", req.GetProperty("method").GetString());
            Assert.AreEqual("OAUTH_CODE_999", req.GetProperty("param").GetProperty("code").GetString());
        }

        var creds = QQMusicCookiePolicy.Parse(result.RawCookie);
        Assert.IsTrue(creds.HasMusicTicket);
        Assert.AreEqual("12345678", creds.Uin);
        Assert.AreEqual("Q_H_L_exchanged_ticket", creds.MusicTicket);
        Assert.IsTrue(result.RawCookie.Contains("qm_keyst=Q_H_L_exchanged_ticket", StringComparison.Ordinal));
        Assert.IsTrue(result.RawCookie.Contains("qqmusic_key=Q_H_L_exchanged_ticket", StringComparison.Ordinal));
        Assert.IsTrue(result.RawCookie.Contains("openid=OPENID_LIVE", StringComparison.Ordinal));
        Assert.IsTrue(result.RawCookie.Contains("refresh_token=RT_LIVE", StringComparison.Ordinal));
        Assert.IsTrue(result.RawCookie.Contains("refresh_key=RK_LIVE", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ParsePollResponseReturnsErrorWhenNoCredentialsObtainedAfterScan()
    {
        using var session = CreateMockSession((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var result = await QQMusicQrLoginService.ParsePollResponseAsync(
            "ptuiCB('0','0','https://ptlogin2.graph.qq.com/check_sig?pttype=1','0','登录成功！', '')",
            session,
            CancellationToken.None);

        Assert.AreEqual(QQMusicQrPhase.Error, result.Phase);
        Assert.AreEqual(string.Empty, result.RawCookie);
    }

    [TestMethod]
    public async Task ParsePollResponseReturnsErrorWhenCheckSigSetsSkeyButOAuthExchangeFails()
    {
        using var session = CreateMockSession((request, cookies) =>
        {
            var url = request.RequestUri?.AbsoluteUri ?? string.Empty;
            if (url.StartsWith("https://ptlogin2.graph.qq.com/check_sig", StringComparison.Ordinal))
            {
                cookies.Add(new Uri("https://qq.com"), new Cookie("uin", "o12345678", "/", ".qq.com"));
                cookies.Add(new Uri("https://qq.com"), new Cookie("skey", "@graph_skey", "/", ".qq.com"));
                cookies.Add(new Uri("https://graph.qq.com"), new Cookie("p_skey", "graph_pskey_only", "/", "graph.qq.com"));
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        });

        var result = await QQMusicQrLoginService.ParsePollResponseAsync(
            "ptuiCB('0','0','https://ptlogin2.graph.qq.com/check_sig?pttype=1&uin=12345678','0','登录成功！', 'ScanNick')",
            session,
            CancellationToken.None);

        Assert.AreEqual(QQMusicQrPhase.Error, result.Phase);
        Assert.AreEqual(string.Empty, result.RawCookie);
    }

    [TestMethod]
    public void BuildFinalCookieStringPrioritizesYqqCookiesAndExchangeTicket()
    {
        var cookies = new CookieContainer();
        cookies.Add(new Uri("https://graph.qq.com"), new Cookie("p_skey", "graph_only_pskey", "/", "graph.qq.com"));
        cookies.Add(new Uri("https://y.qq.com"), new Cookie("p_skey", "yqq_pskey", "/", ".y.qq.com"));
        cookies.Add(new Uri("https://qq.com"), new Cookie("skey", "@qq_skey", "/", ".qq.com"));

        var exchange = new QQMusicLoginExchangeData(
            MusicKey: "Q_H_L_fresh",
            MusicId: "87654321",
            OpenId: "OID",
            AccessToken: "AT",
            RefreshToken: "RT",
            RefreshKey: "RK",
            ExpiredAt: 1900000000,
            LoginType: "2",
            Nick: "Tester");

        var raw = QQMusicQrLoginService.BuildFinalCookieString(cookies, exchange);
        var creds = QQMusicCookiePolicy.Parse(raw);

        Assert.IsTrue(creds.HasMusicTicket);
        Assert.AreEqual("Q_H_L_fresh", creds.MusicTicket);
        Assert.AreEqual("87654321", creds.Uin);
        Assert.AreEqual("@qq_skey", creds.Skey);
        Assert.IsTrue(raw.Contains("p_skey=yqq_pskey", StringComparison.Ordinal));
        Assert.IsFalse(raw.Contains("p_skey=graph_only_pskey", StringComparison.Ordinal));
    }

    private static QQMusicQrSession CreateMockSession(Func<HttpRequestMessage, CookieContainer, HttpResponseMessage> responder)
    {
        var handler = new HttpClientHandler
        {
            UseCookies = true,
            AllowAutoRedirect = true
        };
        var mock = new DelegateHttpMessageHandler(req => responder(req, handler.CookieContainer));
        var client = new HttpClient(mock);
        return new QQMusicQrSession([], "mock_qrsig", 12345, client, handler, "mock_login_sig");
    }

    private sealed class DelegateHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
