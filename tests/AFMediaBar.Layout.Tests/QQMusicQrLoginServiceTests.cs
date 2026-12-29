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

    private static HttpResponseMessage Redirect(string location, HttpStatusCode status = HttpStatusCode.Found)
    {
        var response = new HttpResponseMessage(status);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    [TestMethod]
    [DataRow("qm_keyst", "object", true)]
    [DataRow("qqmusic_key", "object", true)]
    [DataRow("musickey", "object", true)]
    [DataRow("musickey", "absent", true)]
    [DataRow("qm_keyst", "null", true)]
    [DataRow("qm_keyst", "malformed", false)]
    [DataRow("qm_keyst", "noRootCode", false)]
    [DataRow("qqmusic_key", "rejected", false)]
    [DataRow("delete", "object", false)]
    [DataRow("unchanged", "object", false)]
    [DataRow("copied", "object", false)]
    public async Task Bug1392_OnlyNewMusicTicketsFromSuccessfulExchangeCanBind(
        string issued, string shape, bool expected)
    {
        const string ticket = "fresh_fixture";
        var login = new Uri(QQMusicQrLoginService.QQMusicLoginUrl);
        using var session = CreateMockSession((request, cookies) =>
        {
            if (request.RequestUri!.AbsolutePath == "/check_sig")
            {
                cookies.SetCookies(login, "qm_keyst=first_old; Path=/; Secure");
                cookies.SetCookies(login, "qqmusic_key=second_old; Path=/; Secure");
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (request.RequestUri.AbsoluteUri == QQMusicQrLoginService.OAuthAuthorizeUrl)
                return Redirect(QQMusicQrLoginService.OAuthRedirectUri + "&code=OK&state=state");
            if (request.RequestUri != login) return new HttpResponseMessage(HttpStatusCode.NotFound);
            switch (issued)
            {
                case "delete": cookies.SetCookies(login, "qm_keyst=; Max-Age=0; Path=/; Secure"); break;
                case "unchanged": break;
                case "copied": cookies.SetCookies(login, "qm_keyst=second_old; Path=/; Secure"); break;
                default: cookies.SetCookies(login, $"{issued}={ticket}; Secure; HttpOnly"); break;
            }
            string body = shape switch
            {
                "absent" => """{"code":0,"req":{"code":0}}""",
                "null" => """{"code":"0","req":{"code":0,"data":null}}""",
                "malformed" => """{"code":0,"req":{"code":0,"data":[]}}""",
                "noRootCode" => """{"req":{"code":0,"data":{}}}""",
                "rejected" => """{"code":0,"req":{"code":-1,"data":{}}}""",
                _ => """{"code":0,"req":{"code":0,"data":{"musicid":1234}}}"""
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        });
        var result = await QQMusicQrLoginService.ParsePollResponseAsync(
            "ptuiCB('0','0','https://ptlogin2.graph.qq.com/check_sig','0','ok','')", session, default);
        Assert.AreEqual(expected ? QQMusicQrPhase.Success : QQMusicQrPhase.Error, result.Phase);
        if (!expected) Assert.AreEqual(string.Empty, result.RawCookie);
        else
        {
            var fields = QQMusicCookiePolicy.ParseFields(result.RawCookie);
            foreach (string key in new[] { "qm_keyst", "qqmusic_key", "musickey" })
                Assert.AreEqual(ticket, fields[key]);
        }
    }

    [TestMethod]
    public void Bug1392_QQLoginAlsoRecognizesTheLegacyJsonTicket()
    {
        var data = QQMusicQrLoginService.ParseQQLoginResponse(
            """{"code":0,"req":{"code":0,"data":{"qqmusic_key":"valid_fixture","musicid":1234}}}""");
        Assert.AreEqual("valid_fixture", data?.MusicKey);
        Assert.AreEqual("1234", data?.MusicId);
    }

    [TestMethod]
    [DataRow("login_type=1", "code=GOOD&state=state", "GOOD")]
    [DataRow("code=GOOD", "login_type=1", "GOOD")]
    [DataRow("code=GOOD", "code=GOOD", "GOOD")]
    [DataRow("code=FIRST", "code=SECOND", "")]
    [DataRow("code=GOOD", "error=denied", "")]
    [DataRow("code=GOOD&state=wrong", "code=GOOD", "")]
    [DataRow("error=denied", "code=GOOD", "")]
    [DataRow("login_type=1", "login_type=1", "")]
    public void Bug1392_IgnoreAnEmptyRedirectTemplateButNeverConflictingResults(
        string first, string second, string expected)
    {
        const string address = "https://y.qq.com/portal/wx_redirect.html?";
        var html = $"<script>const target='{address}{first}';window.location='{address}{second}';</script>";
        using var ok = new HttpResponseMessage(HttpStatusCode.OK);
        Assert.AreEqual(expected, QQMusicQrLoginService.ExtractOAuthCode(ok, html));
    }

    [TestMethod]
    [DataRow("https://ssl.ptlogin2.graph.qq.com/check_sig?uin=1234", false, false)]
    [DataRow("https://ptlogin2.graph.qq.com/check_sig?uin=1234", true, false)]
    [DataRow("https://ptlogin2.graph.qq.com/check_sig?uin=1234", false, true)]
    [DataRow("https://ssl.ptlogin2.graph.qq.com/check_sig?uin=1234", true, true)]
    public async Task Bug1388_QQConfirmationHandlesTrustedHandoffsWithoutForwardingTheCode(
        string callback, bool checkHop, bool authHop)
    {
        var steps = new List<string>();
        const string ticket = "Q_H_L_fresh";
        const string redirect = "https://y.qq.com/portal/wx_redirect.html?login_type=1&code=AUTH%2BTEST&state=state";
        string form = "", body = "";
        using var session = CreateMockSession((request, cookies) =>
        {
            var uri = request.RequestUri!;
            steps.Add($"{request.Method} {uri.Host}{uri.AbsolutePath}");
            if (uri.AbsoluteUri == callback && checkHop)
                return Redirect("https://graph.qq.com/oauth2.0/login_jump?stage=scan");
            if (uri.AbsoluteUri == callback || uri.Query == "?stage=scan")
            {
                cookies.Add(new Uri("https://graph.qq.com/oauth2.0/authorize"),
                    new Cookie("p_skey", "scoped", checkHop ? "/oauth2.0/" : "/", "graph.qq.com"));
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (uri.AbsoluteUri == QQMusicQrLoginService.OAuthAuthorizeUrl)
            {
                form = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return authHop ? Redirect("/oauth2.0/login_jump?stage=approved", HttpStatusCode.SeeOther) : Redirect(redirect);
            }
            if (uri.Query == "?stage=approved" && request.Method == HttpMethod.Get && request.Content == null)
                return Redirect(redirect);
            if (uri.AbsoluteUri == QQMusicQrLoginService.QQMusicLoginUrl)
            {
                body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"code":0,"req":{"code":0,"data":{"musickey":"Q_H_L_fresh","musicid":1234}}}""")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });
        var result = await QQMusicQrLoginService.ParsePollResponseAsync(
            $"ptuiCB('0','0','{callback}','0','confirmed','')", session, default);
        Assert.AreEqual(QQMusicQrPhase.Success, result.Phase);
        Assert.AreEqual(ticket, QQMusicCookiePolicy.Parse(result.RawCookie).MusicTicket);
        var expected = new List<string> { $"GET {new Uri(callback).Host}/check_sig" };
        if (checkHop) expected.Add("GET graph.qq.com/oauth2.0/login_jump");
        expected.Add("POST graph.qq.com/oauth2.0/authorize");
        if (authHop) expected.Add("GET graph.qq.com/oauth2.0/login_jump");
        expected.Add("POST u.y.qq.com/cgi-bin/musicu.fcg");
        CollectionAssert.AreEqual(expected, steps);
        StringAssert.Contains(form, $"g_tk={QQMusicCookiePolicy.ComputeGtk("scoped")}");
        using var parsed = JsonDocument.Parse(body);
        Assert.AreEqual("AUTH+TEST", parsed.RootElement.GetProperty("req").GetProperty("param").GetProperty("code").GetString());
    }

    [TestMethod]
    [DataRow("https://ssl.ptlogin2.graph.qq.com.invalid/check_sig")]
    [DataRow("https://ssl.ptlogin2.graph.qq.com@other.invalid/check_sig")]
    [DataRow("https://ssl.ptlogin2.graph.qq.com:444/check_sig")]
    [DataRow("http://ssl.ptlogin2.graph.qq.com/check_sig")]
    [DataRow("https://ssl.ptlogin2.graph.qq.com/other")]
    public void Bug1388_UseExactQQCallbackOriginAndPath(string url) =>
        Assert.IsFalse(QQMusicQrLoginService.IsCheckSigAddress(url));

    [TestMethod]
    [DataRow("https://other.invalid/portal/wx_redirect.html?code=DENIED")]
    [DataRow("http://y.qq.com/portal/wx_redirect.html?code=DENIED")]
    [DataRow("https://y.qq.com/other?code=DENIED")]
    [DataRow("https://y.qq.com/portal/wx_redirect.html?login_type=2&code=DENIED")]
    [DataRow("https://y.qq.com/portal/wx_redirect.html?code=DENIED&state=wrong")]
    [DataRow("https://y.qq.com/portal/wx_redirect.html?code=A&code=B")]
    [DataRow("https://y.qq.com/portal/wx_redirect.html?code=A&state=state&state=wrong")]
    [DataRow("https://y.qq.com/portal/wx_redirect.html?error=denied&code=A")]
    public void Bug1388_RejectMisdirectedAuthorizationCode(string location)
    {
        using var redirect = Redirect(location);
        Assert.AreEqual("", QQMusicQrLoginService.ExtractOAuthCode(redirect));
        using var ok = new HttpResponseMessage(HttpStatusCode.OK);
        Assert.AreEqual("", QQMusicQrLoginService.ExtractOAuthCode(ok, $"<script>location='{location}'</script>"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Bug1388_ScopedTicketRequiresSuccessfulExchange(bool success)
    {
        var visited = new List<string>();
        using var session = CreateMockSession((request, cookies) =>
        {
            var uri = request.RequestUri!;
            visited.Add(uri.AbsoluteUri);
            if (uri.AbsolutePath == "/check_sig")
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            if (uri.AbsoluteUri == QQMusicQrLoginService.OAuthAuthorizeUrl)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(@"<script>location='https:\/\/y.qq.com\/portal\/wx_redirect.html?login_type=1&amp;code=GOOD\u0026state=state'</script>")
                };

            cookies.SetCookies(uri, "qm_keyst=Q_H_L_scoped; Secure; HttpOnly");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(success
                    ? """{"code":0,"req":{"code":0,"data":{"musicid":1234}}}"""
                    : """{"code":0,"req":{"code":12,"data":{"musicid":1234}}}""")
            };
        });
        var result = await QQMusicQrLoginService.ParsePollResponseAsync(
            @"ptuiCB('0','0','https:\/\/ssl.ptlogin2.graph.qq.com\/check_sig?a=a%26b\x26b=2\u0026c=3','0','ok','')",
            session, default);
        CollectionAssert.AreEqual(new[] { "https://ssl.ptlogin2.graph.qq.com/check_sig?a=a%26b&b=2&c=3",
            QQMusicQrLoginService.OAuthAuthorizeUrl, QQMusicQrLoginService.QQMusicLoginUrl }, visited);
        Assert.AreEqual(success ? QQMusicQrPhase.Success : QQMusicQrPhase.Error, result.Phase);
        Assert.AreEqual(success ? "Q_H_L_scoped" : "", QQMusicCookiePolicy.Parse(result.RawCookie).MusicTicket);
    }

    [TestMethod]
    [DataRow(307, 1)]
    [DataRow(308, 1)]
    [DataRow(302, 4)]
    public async Task Bug1388_RejectReplayAndLimitOAuthHops(int status, int expectedRequests)
    {
        int hops = 0;
        using var session = CreateMockSession((request, cookies) =>
        {
            if (request.RequestUri!.AbsolutePath == "/check_sig")
            {
                cookies.SetCookies(new Uri("https://y.qq.com/"), "qm_keyst=previous; Path=/");
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            return Redirect("/oauth2.0/login_jump?step=" + (++hops), (HttpStatusCode)status);
        });
        var result = await QQMusicQrLoginService.ParsePollResponseAsync(
            "ptuiCB('0','0','https://ptlogin2.graph.qq.com/check_sig','0','ok','')", session, default);
        Assert.AreEqual(expectedRequests, hops);
        Assert.AreEqual(QQMusicQrPhase.Error, result.Phase);
        Assert.AreEqual("", result.RawCookie);
    }

    [TestMethod]
    [DataRow("https://other.invalid/check_sig", false)]
    [DataRow("http://graph.qq.com/oauth2.0/login_jump", false)]
    [DataRow("https://graph.qq.com/unrelated", false)]
    [DataRow("https://graph.qq.com/oauth2.0/login_jump", true)]
    public async Task Bug1388_RejectUntrustedCheckRedirectOrLoopWithoutContinuing(string next, bool loop)
    {
        var calls = new List<string>();
        using var session = CreateMockSession((request, _) =>
        {
            calls.Add(request.RequestUri!.AbsoluteUri);
            return Redirect(next);
        });
        var result = await QQMusicQrLoginService.ParsePollResponseAsync(
            "ptuiCB('0','0','https://ptlogin2.graph.qq.com/check_sig','0','ok','')", session, default);
        Assert.AreEqual(QQMusicQrPhase.Error, result.Phase);
        Assert.AreEqual("", result.RawCookie);
        Assert.AreEqual(loop ? 2 : 1, calls.Count);
        if (loop) Assert.AreEqual(next, calls[1]);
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
            AllowAutoRedirect = false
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
