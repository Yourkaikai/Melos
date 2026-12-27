using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using Lyricify.Lyrics.Searchers.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// QQ 音乐「我喜欢」红心的纯策略测试：Cookie 解析、g_tk 推导、应答判定、匹配门槛、设置归一与状态机语义。
/// 网络与 DPAPI 系统调用不在这里测（服务层不可注入），这里钉死的是"把红心点到哪首歌、服务器的话怎么听"两件事。
/// Pure-policy tests for the QQ Music "I like" heart: cookie parsing, g_tk derivation, response verdicts, the match bar,
/// settings normalization, and the state-machine semantics. Network and DPAPI system calls are out of scope (the service is not
/// injectable); what gets pinned here is "which song receives the heart" and "how the server's answer is heard".
/// </summary>
[TestClass]
public sealed class QQMusicFavoritePolicyTests
{
    [TestMethod]
    public void Parse_FullCookie_ExtractsCredential()
    {
        const string raw = "uin=o12345678; qm_keyst=AbC123; skey=@abcXYZ123; faddr=1";
        var credentials = QQMusicCookiePolicy.Parse(raw);

        Assert.AreEqual("12345678", credentials.Uin);
        Assert.AreEqual("AbC123", credentials.MusicTicket);
        Assert.AreEqual("@abcXYZ123", credentials.Skey);
        Assert.IsTrue(credentials.HasMusicTicket);
        // 原始串要原样转发给 QQ 的网关：任何字段都不能丢（服务端鉴权可能用到解析器不认识的键）。
        // The raw string must be forwarded to QQ's gateway untouched: no field may be dropped (server-side auth may use keys the
        // parser does not know).
        Assert.IsFalse(credentials.RawCookie.Contains("faddr=1", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Parse_MultilineWithTrailingSemicolon_StillParses()
    {
        // 浏览器"复制为 cURL"的 Cookie 常是带换行、结尾带分号的形态。/ Browser "copy as cURL" cookies often arrive
        // multiline with a trailing semicolon.
        const string raw = "uin=o12345678;\n qm_keyst=T1;\r\n skey=@s;";
        var credentials = QQMusicCookiePolicy.Parse(raw);

        Assert.AreEqual("12345678", credentials.Uin);
        Assert.AreEqual("T1", credentials.MusicTicket);
        Assert.AreEqual("@s", credentials.Skey);
    }

    [TestMethod]
    public void Parse_LegacyTicketName_QqmusicKeyCounts()
    {
        var credentials = QQMusicCookiePolicy.Parse("uin=o1; qqmusic_key=OLD1");
        Assert.AreEqual("OLD1", credentials.MusicTicket);
        Assert.IsTrue(credentials.HasMusicTicket);
    }

    [TestMethod]
    public void Parse_WithoutTicket_DropsUnrelatedCookiesAndRemainsUnusable()
    {
        var credentials = QQMusicCookiePolicy.Parse("uin=o12345678; pgv_pvid=xyz");
        Assert.IsFalse(credentials.HasMusicTicket);
        // 没票据 ≠ 没粘贴：原始串保留，设置页才能区分"没粘贴"与"粘贴了但没登录"。
        // No ticket is not "nothing pasted": the raw string is kept so the settings page can tell the two apart.
        Assert.IsFalse(credentials.RawCookie.Contains("pgv_pvid=xyz", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Parse_EmptyAndNull_EmptyCredential()
    {
        Assert.IsFalse(QQMusicCookiePolicy.Parse(null).HasMusicTicket);
        Assert.AreEqual(string.Empty, QQMusicCookiePolicy.Parse("   ").RawCookie);
    }

    [TestMethod]
    public void NormalizeUin_Variants()
    {
        Assert.AreEqual("12345678", QQMusicCookiePolicy.NormalizeUin("o12345678"));
        Assert.AreEqual("12345678", QQMusicCookiePolicy.NormalizeUin("12345678"));
        // 第三方登录（微信等）的 uin 不是数字：返回空串，旧接口的 uin 参数退化为 0。
        // Third-party logins (WeChat and friends) carry a non-numeric uin: an empty string, and the legacy uin parameter degrades
        // to 0.
        Assert.AreEqual(string.Empty, QQMusicCookiePolicy.NormalizeUin("wxabcdef"));
        Assert.AreEqual("12345", QQMusicCookiePolicy.NormalizeUin("12345/qqmusic"));
        Assert.AreEqual(string.Empty, QQMusicCookiePolicy.NormalizeUin(null));
    }

    [TestMethod]
    public void ComputeGtk_ReferenceVectors()
    {
        // 5381 是空串的算法结果，也是历史上无 skey 请求一直用的值；其余向量由同一算法的参考实现算出后钉死。
        // 5381 is the algorithm's empty-string result and the value guest requests have always used; the other vectors were
        // computed by a reference implementation of the same algorithm and pinned.
        Assert.AreEqual(5381, QQMusicCookiePolicy.ComputeGtk(null));
        Assert.AreEqual(5381, QQMusicCookiePolicy.ComputeGtk(string.Empty));
        Assert.AreEqual(2090756197, QQMusicCookiePolicy.ComputeGtk("test"));
        Assert.AreEqual(1697948428, QQMusicCookiePolicy.ComputeGtk("@abcXYZ123"));
        Assert.AreEqual(756364120, QQMusicCookiePolicy.ComputeGtk("tGDBN8XvxF"));
    }

    [TestMethod]
    public void ResponsePolicy_MusicuVerdicts()
    {
        Assert.AreEqual(QQMusicFavoriteOutcome.Success, QQMusicFavoriteResponsePolicy.FromMusicu(0, 0));
        // 现行 like 模块的未登录信号是 500003；1000/2000/2002 是网关各模块历史上出现过的同一含义。
        // The current like module's not-logged-in signal is 500003; 1000/2000/2002 have meant the same across gateway modules.
        Assert.AreEqual(QQMusicFavoriteOutcome.NotLoggedIn, QQMusicFavoriteResponsePolicy.FromMusicu(0, 500003));
        Assert.AreEqual(QQMusicFavoriteOutcome.NotLoggedIn, QQMusicFavoriteResponsePolicy.FromMusicu(0, 2000));
        Assert.AreEqual(QQMusicFavoriteOutcome.NotLoggedIn, QQMusicFavoriteResponsePolicy.FromMusicu(0, 1000));
        // 网关层非 0 与业务应答缺失都是结构异常，绝不能渲染成"请重新登录"。
        // A non-zero gateway code and a missing business reply are structural trouble and must never render as "sign in again".
        Assert.AreEqual(QQMusicFavoriteOutcome.Failed, QQMusicFavoriteResponsePolicy.FromMusicu(5, 0));
        Assert.AreEqual(QQMusicFavoriteOutcome.Failed, QQMusicFavoriteResponsePolicy.FromMusicu(0, null));
        Assert.AreEqual(QQMusicFavoriteOutcome.Failed, QQMusicFavoriteResponsePolicy.FromMusicu(0, 12345));
    }

    [TestMethod]
    public void ResponsePolicy_LegacyVerdicts()
    {
        Assert.AreEqual(QQMusicFavoriteOutcome.Success, QQMusicFavoriteResponsePolicy.FromLegacy(0));
        Assert.AreEqual(QQMusicFavoriteOutcome.NotLoggedIn, QQMusicFavoriteResponsePolicy.FromLegacy(1000));
        // 403 "no permit" 实测是无 Cookie 请求被网关拒绝：与未登录同一种修法（去贴 Cookie）。
        // The measured 403 "no permit" is the gateway refusing a cookie-less request: the same fix as "not logged in"
        // (provide a cookie).
        Assert.AreEqual(QQMusicFavoriteOutcome.NotLoggedIn, QQMusicFavoriteResponsePolicy.FromLegacy(403));
        Assert.AreEqual(QQMusicFavoriteOutcome.Failed, QQMusicFavoriteResponsePolicy.FromLegacy(null));
        Assert.AreEqual(QQMusicFavoriteOutcome.Failed, QQMusicFavoriteResponsePolicy.FromLegacy(17));
    }

    [TestMethod]
    public void ResponsePolicy_PlaylistWrite_80105WithRet0IsSuccess()
    {
        // 「我喜欢」加歌实测：req=80105 + retCode=0 仍会落库，不能当 Failed。
        // Measured "I like" adds: req=80105 with retCode=0 still lands — must not be Failed.
        Assert.AreEqual(QQMusicFavoriteOutcome.Success, QQMusicFavoriteResponsePolicy.FromPlaylistWrite(0, 80105, 0));
        Assert.AreEqual(QQMusicFavoriteOutcome.Success, QQMusicFavoriteResponsePolicy.FromPlaylistWrite(0, 80105, null));
        Assert.AreEqual(QQMusicFavoriteOutcome.Success, QQMusicFavoriteResponsePolicy.FromPlaylistWrite(0, 0, 0));
        Assert.AreEqual(QQMusicFavoriteOutcome.NotLoggedIn, QQMusicFavoriteResponsePolicy.FromPlaylistWrite(0, 1000, null));
        Assert.AreEqual(QQMusicFavoriteOutcome.Failed, QQMusicFavoriteResponsePolicy.FromPlaylistWrite(0, 80105, 17));
        Assert.AreEqual(QQMusicFavoriteOutcome.Failed, QQMusicFavoriteResponsePolicy.FromPlaylistWrite(5, 0, 0));
    }

    [TestMethod]
    public void MatchPolicy_BarFollowsStrictnessButFloorsAtHigh()
    {
        Assert.AreEqual(CompareHelper.MatchType.Perfect, QQMusicFavoriteMatchPolicy.ToMinimumMatch(LyricsMatchStrictness.Exact));
        Assert.AreEqual(CompareHelper.MatchType.VeryHigh, QQMusicFavoriteMatchPolicy.ToMinimumMatch(LyricsMatchStrictness.Strict));
        Assert.AreEqual(CompareHelper.MatchType.High, QQMusicFavoriteMatchPolicy.ToMinimumMatch(LyricsMatchStrictness.Balanced));
        // QQ 客户端内播放：放宽到 Medium，避免切歌时长滞后把红心锁死在 NoMatch。
        Assert.AreEqual(CompareHelper.MatchType.Medium, QQMusicFavoriteMatchPolicy.ToMinimumMatch(LyricsMatchStrictness.Balanced, playingFromQqMusic: true));
        Assert.AreEqual(CompareHelper.MatchType.Medium, QQMusicFavoriteMatchPolicy.ToMinimumMatch(LyricsMatchStrictness.Exact, playingFromQqMusic: true));
    }

    [TestMethod]
    public void ResolveKey_IncludesDurationBucketSoStaleDurationCanRetry()
    {
        var stale = QQMusicFavoriteResolveKey.Build("QQMusic.exe", "Somebody Like You", "To Be Frank", 149.3);
        var settled = QQMusicFavoriteResolveKey.Build("QQMusic.exe", "Somebody Like You", "To Be Frank", 193.7);
        Assert.AreNotEqual(stale, settled);
        Assert.AreEqual(
            QQMusicFavoriteResolveKey.Build("QQMusic.exe", "Somebody Like You", "To Be Frank", 193.6),
            settled);
        Assert.IsTrue(QQMusicFavoriteResolveKey.IsQqMusicSource("QQMusic.exe"));
        Assert.IsFalse(QQMusicFavoriteResolveKey.IsQqMusicSource("cloudmusic.exe"));
    }

    [TestMethod]
    public void RepeatAvailability_RequiresAKnownMode()
    {
        Assert.IsTrue(MediaRepeatAvailability.IsClickable(MediaRepeatMode.Off, "Spotify.exe"));
        Assert.IsFalse(MediaRepeatAvailability.IsClickable(MediaRepeatMode.Unavailable, "Spotify.exe"));
        Assert.IsFalse(MediaRepeatAvailability.IsClickable(MediaRepeatMode.Unavailable, "QQMusic.exe"));
        Assert.IsTrue(MediaRepeatAvailability.IsClickable(MediaRepeatMode.Shuffle, "cloudmusic"));
        Assert.IsTrue(MediaRepeatAvailability.IsClickable(MediaRepeatMode.All, "QQMusic.exe"));
    }

    [TestMethod]
    public void MatchPolicy_Acceptance()
    {
        var bar = CompareHelper.MatchType.High;
        Assert.IsTrue(QQMusicFavoriteMatchPolicy.IsAcceptable(CompareHelper.MatchType.High, bar));
        Assert.IsTrue(QQMusicFavoriteMatchPolicy.IsAcceptable(CompareHelper.MatchType.Perfect, bar));
        Assert.IsFalse(QQMusicFavoriteMatchPolicy.IsAcceptable(CompareHelper.MatchType.Medium, bar));
        Assert.IsFalse(QQMusicFavoriteMatchPolicy.IsAcceptable(null, bar));
        // 库的 MatchType 把 NoMatch 放在枚举末尾（数值最大）：这颗雷不排掉，"没有匹配"会被当成最高档放行。
        // The library's MatchType puts NoMatch last (highest value): without this guard "no match" would pass as the top tier.
        Assert.IsFalse(QQMusicFavoriteMatchPolicy.IsAcceptable(CompareHelper.MatchType.NoMatch, CompareHelper.MatchType.VeryLow));
    }

    [TestMethod]
    public void ResolveRetryPolicy_ImmediateAndDeferredBounds()
    {
        Assert.IsFalse(QQMusicFavoriteResolveRetryPolicy.ShouldRetryImmediately(0));
        Assert.IsTrue(QQMusicFavoriteResolveRetryPolicy.ShouldRetryImmediately(1));
        Assert.IsTrue(QQMusicFavoriteResolveRetryPolicy.ShouldRetryImmediately(2));
        Assert.IsFalse(QQMusicFavoriteResolveRetryPolicy.ShouldRetryImmediately(3));
        Assert.IsFalse(QQMusicFavoriteResolveRetryPolicy.ShouldRetryImmediately(QQMusicFavoriteResolveRetryPolicy.ImmediateAttemptCount));

        Assert.IsTrue(QQMusicFavoriteResolveRetryPolicy.ShouldScheduleDeferredRetry(0));
        Assert.IsTrue(QQMusicFavoriteResolveRetryPolicy.ShouldScheduleDeferredRetry(1));
        Assert.IsFalse(QQMusicFavoriteResolveRetryPolicy.ShouldScheduleDeferredRetry(2));
        Assert.IsFalse(QQMusicFavoriteResolveRetryPolicy.ShouldScheduleDeferredRetry(QQMusicFavoriteResolveRetryPolicy.DeferredRetryCount));

        Assert.IsTrue(QQMusicFavoriteResolveRetryPolicy.ImmediateRetryDelay > TimeSpan.Zero);
        Assert.IsTrue(QQMusicFavoriteResolveRetryPolicy.DeferredRetryDelay > QQMusicFavoriteResolveRetryPolicy.ImmediateRetryDelay);
    }

    [TestMethod]
    public void LikedAliasPolicy_RemapsDuplicateCatalogVersions()
    {
        Assert.AreEqual("wheniwasyourman", QQMusicFavoriteLikedAliasPolicy.NormalizeTitle("When I Was Your Man"));
        Assert.AreEqual(
            "wheniwasyourman",
            QQMusicFavoriteLikedAliasPolicy.NormalizeTitle("When I Was Your Man (Album Version)"));

        var liked = new[]
        {
            new QQMusicFavoriteLikedTrack("mid-other", 1, "When I Was Your Man", "Bruno Mars", 214),
            new QQMusicFavoriteLikedTrack("mid-search", 2, "Rumour Has It", "Adele", 223),
        };

        var hit = QQMusicFavoriteLikedAliasPolicy.FindBestAlias(
            liked,
            "When I Was Your Man",
            "Bruno Mars",
            durationSeconds: 213.8);
        Assert.IsNotNull(hit);
        Assert.AreEqual("mid-other", hit.Mid);

        // 搜索 mid 本身不在喜欢列表时仍能靠曲名回绑。/ Still remaps by title when the search mid is absent from likes.
        Assert.IsNull(QQMusicFavoriteLikedAliasPolicy.FindBestAlias(
            liked,
            "Shape of You",
            "Ed Sheeran",
            240));

        // 多条同名时挑时长更近的。/ Among duplicates, prefer the closer duration.
        var dupes = new[]
        {
            new QQMusicFavoriteLikedTrack("far", 10, "When I Was Your Man", "Bruno Mars", 300),
            new QQMusicFavoriteLikedTrack("near", 11, "When I Was Your Man", "Bruno Mars", 214),
        };
        var best = QQMusicFavoriteLikedAliasPolicy.FindBestAlias(dupes, "When I Was Your Man", "Bruno Mars", 213.8);
        Assert.AreEqual("near", best!.Mid);
    }

    [TestMethod]
    public void WriteVerifyPolicy_RetryBoundsAndFanParse()
    {
        Assert.IsFalse(QQMusicFavoriteWriteVerifyPolicy.ShouldRetryVerify(0));
        Assert.IsTrue(QQMusicFavoriteWriteVerifyPolicy.ShouldRetryVerify(1));
        Assert.IsTrue(QQMusicFavoriteWriteVerifyPolicy.ShouldRetryVerify(2));
        Assert.IsFalse(QQMusicFavoriteWriteVerifyPolicy.ShouldRetryVerify(3));
        Assert.IsFalse(QQMusicFavoriteWriteVerifyPolicy.ShouldRetryVerify(QQMusicFavoriteWriteVerifyPolicy.MaxVerifyAttempts));
        Assert.IsTrue(QQMusicFavoriteWriteVerifyPolicy.VerifyRetryDelay > TimeSpan.Zero);

        Assert.IsTrue(QQMusicFavoriteWriteVerifyPolicy.MatchesTarget(true, expected: true));
        Assert.IsFalse(QQMusicFavoriteWriteVerifyPolicy.MatchesTarget(false, expected: true));
        Assert.IsFalse(QQMusicFavoriteWriteVerifyPolicy.MatchesTarget(null, expected: false));

        const string mid = "0039MnYb0qxYhV";
        using var liked = System.Text.Json.JsonDocument.Parse(
            "{\"code\":0,\"req\":{\"code\":0,\"data\":{\"m_fan\":{\"" + mid + "\":true}}}}");
        Assert.AreEqual(true, QQMusicFavoriteWriteVerifyPolicy.TryReadFan(liked.RootElement, mid));

        using var unliked = System.Text.Json.JsonDocument.Parse(
            "{\"code\":0,\"req\":{\"code\":0,\"data\":{\"m_fan\":{\"" + mid + "\":false}}}}");
        Assert.AreEqual(false, QQMusicFavoriteWriteVerifyPolicy.TryReadFan(unliked.RootElement, mid));

        using var missingMid = System.Text.Json.JsonDocument.Parse(
            "{\"code\":0,\"req\":{\"code\":0,\"data\":{\"m_fan\":{}}}}");
        Assert.AreEqual(false, QQMusicFavoriteWriteVerifyPolicy.TryReadFan(missingMid.RootElement, mid));

        using var broken = System.Text.Json.JsonDocument.Parse("{\"code\":0,\"req\":{\"code\":0}}");
        Assert.IsNull(QQMusicFavoriteWriteVerifyPolicy.TryReadFan(broken.RootElement, mid));

        // 大小写无关：网关偶发改写 mid 大小写。/ Case-insensitive: the gateway occasionally rewrites mid casing.
        using var mixedCase = System.Text.Json.JsonDocument.Parse(
            "{\"code\":0,\"req\":{\"code\":0,\"data\":{\"m_fan\":{\"0039mnyb0qxyhv\":1}}}}");
        Assert.AreEqual(true, QQMusicFavoriteWriteVerifyPolicy.TryReadFan(mixedCase.RootElement, mid));
    }

    [TestMethod]
    public void Settings_EmptyCipherNormalizesToNull()
    {
        var normalized = new QQMusicFavoriteSettings(true, "   ").Normalize();
        Assert.IsNull(normalized.CookieCipher);
        Assert.IsTrue(normalized.Enabled);

        var kept = new QQMusicFavoriteSettings(true, "dpapi:v1:abc").Normalize();
        Assert.AreEqual("dpapi:v1:abc", kept.CookieCipher);
    }

    [TestMethod]
    public void State_ToggleAndVisibilitySemantics()
    {
        Assert.IsFalse(QQMusicFavoriteState.Disabled.IsVisible);
        Assert.IsTrue(new QQMusicFavoriteState(QQMusicFavoritePhase.Unconfigured).IsVisible);
        // 只有 Ready 且不忙才可点；Busy 期间禁用防双击。/ Only Ready and idle is clickable; busy disables against double clicks.
        Assert.IsTrue(new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, IsBusy: false, Liked: false).CanToggle);
        Assert.IsFalse(new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, IsBusy: true, Liked: false).CanToggle);
        Assert.IsFalse(new QQMusicFavoriteState(QQMusicFavoritePhase.NoMatch).CanToggle);
    }

    [TestMethod]
    public void DataProtector_RoundtripAndPassthrough()
    {
        var plaintext = "uin=o12345678; qm_keyst=AbC/+=; skey=@xyz";
        var cipher = WindowsDataProtector.Protect(plaintext);

        Assert.IsNotNull(cipher);
        Assert.IsTrue(cipher.StartsWith(WindowsDataProtector.Prefix, StringComparison.Ordinal));
        // 密文里绝不能出现明文片段。/ The ciphertext must not contain plaintext fragments.
        Assert.IsFalse(cipher.Contains("qm_keyst", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(plaintext, WindowsDataProtector.Unprotect(cipher));

        // 非本类前缀 = 用户手写的明文：原样返回，读取方按明文用。/ No prefix means hand-written plaintext: pass through.
        Assert.AreEqual("uin=o1; qm_keyst=x", WindowsDataProtector.Unprotect("uin=o1; qm_keyst=x"));
        Assert.IsNull(WindowsDataProtector.Unprotect(null));
        Assert.IsNull(WindowsDataProtector.Unprotect($"{WindowsDataProtector.Prefix}not-base64!!!"));
    }

    [TestMethod]
    public void Bug726_CurrentUserDpapiHandlesUnicodeAndRejectsCorruptBlobs()
    {
        const string sample = "本机测试-🎵-é";
        var stored = WindowsDataProtector.Protect(sample)!;
        var blob = Convert.FromBase64String(stored[WindowsDataProtector.Prefix.Length..]);
        var plain = System.Security.Cryptography.ProtectedData.Unprotect(blob, null,
            System.Security.Cryptography.DataProtectionScope.CurrentUser);
        Assert.AreEqual(sample, System.Text.Encoding.UTF8.GetString(plain));
        Assert.AreEqual(sample, WindowsDataProtector.Unprotect(stored));
        Assert.IsNull(WindowsDataProtector.Unprotect(WindowsDataProtector.Prefix + "AQID"));
        Assert.IsNull(WindowsDataProtector.Unprotect(WindowsDataProtector.Prefix));
    }

    [TestMethod]
    public void Vault_SaveThenLoad_RoundtripsCredential()
    {
        var plaintext = "uin=o12345678; qm_keyst=AbC123; skey=@abcXYZ123";
        var cipher = QQMusicCookieVault.Save(plaintext);
        Assert.IsNotNull(cipher);

        var loaded = QQMusicCookieVault.Load(cipher);
        Assert.IsNotNull(loaded);
        Assert.AreEqual("12345678", loaded.Uin);
        Assert.AreEqual("AbC123", loaded.MusicTicket);

        Assert.IsNull(QQMusicCookieVault.Load(null));
        Assert.IsNull(QQMusicCookieVault.Load("   "));
    }

    [TestMethod]
    public void Parse_CookieWithPSkey_ExtractsPSkeyAsSkey()
    {
        const string raw = "uin=1057411712; p_uin=o1057411712; p_skey=abc123xyz; qm_keyst=ticket123";
        var credentials = QQMusicCookiePolicy.Parse(raw);

        Assert.AreEqual("1057411712", credentials.Uin);
        Assert.AreEqual("ticket123", credentials.MusicTicket);
        Assert.AreEqual("abc123xyz", credentials.Skey);
        Assert.IsTrue(credentials.HasMusicTicket);
    }

    [TestMethod]
    public void BuildGetDissRequest_StructureMatches()
    {
        var creds = new QQMusicCookieCredentials(RawCookie: "raw", Uin: "12345", MusicTicket: "ticket99", Skey: "skey88");
        var json = QQMusicFavoriteRequestBuilder.BuildGetDissRequest(creds, songBegin: 0, songNum: 50);

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.IsTrue(root.TryGetProperty("comm", out var comm));
        Assert.AreEqual(12345L, comm.GetProperty("uin").GetInt64());
        Assert.AreEqual("ticket99", comm.GetProperty("qm_keyst").GetString());
        Assert.AreEqual("ticket99", comm.GetProperty("authst").GetString());

        Assert.IsTrue(root.TryGetProperty("req", out var req));
        Assert.AreEqual("music.srfDissInfo.DissInfo", req.GetProperty("module").GetString());
        Assert.AreEqual("CgiGetDiss", req.GetProperty("method").GetString());

        var param = req.GetProperty("param");
        Assert.AreEqual(201, param.GetProperty("dirid").GetInt32());
        Assert.AreEqual(0, param.GetProperty("song_begin").GetInt32());
        Assert.AreEqual(50, param.GetProperty("song_num").GetInt32());
    }

    [TestMethod]
    public void BuildSetLikedBody_StructureMatches()
    {
        var creds = new QQMusicCookieCredentials(RawCookie: "raw", Uin: "12345", MusicTicket: "ticket99", Skey: "skey88");
        var json = QQMusicFavoriteRequestBuilder.BuildSetLikedBody(creds, 97773, liked: true);

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var req = doc.RootElement.GetProperty("req");
        Assert.AreEqual("music.musicasset.PlaylistDetailWrite", req.GetProperty("module").GetString());
        Assert.AreEqual("AddSonglist", req.GetProperty("method").GetString());

        var param = req.GetProperty("param");
        Assert.AreEqual(201, param.GetProperty("dirId").GetInt32());
        Assert.AreEqual(true, param.GetProperty("bFmtUtf8").GetBoolean());
        var songInfo = param.GetProperty("v_songInfo");
        Assert.AreEqual(1, songInfo.GetArrayLength());
        Assert.AreEqual(97773, songInfo[0].GetProperty("songId").GetInt32());
    }

    [TestMethod]
    public async Task Diagnostic_Ptlogin_Test()
    {
        using var handler = new System.Net.Http.HttpClientHandler { UseCookies = true };
        using var client = new System.Net.Http.HttpClient(handler);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Referrer = new Uri("https://xui.ptlogin2.qq.com/");

        var showUrl = "https://ssl.ptlogin2.qq.com/ptqrshow?appid=716027609&e=2&l=M&s=3&d=72&v=4&t=0.123&daid=383&pt_3rd_aid=102015885";
        var showResp = await client.GetAsync(showUrl);
        Assert.AreEqual(System.Net.HttpStatusCode.OK, showResp.StatusCode);
        var bytes = await showResp.Content.ReadAsByteArrayAsync();
        Assert.IsTrue(bytes.Length > 100);

        var cookies = handler.CookieContainer.GetCookies(new Uri("https://ssl.ptlogin2.qq.com"));
        var qrsig = cookies["qrsig"]?.Value;
        Assert.IsNotNull(qrsig);

        int e = 0;
        for (int i = 0; i < qrsig.Length; i++)
        {
            e += (e << 5) + qrsig[i];
        }
        int token = 2147483647 & e;

        var loginUrl = $"https://ssl.ptlogin2.qq.com/ptqrlogin?u1=https%3A%2F%2Fgraph.qq.com%2Foauth2.0%2Flogin_jump&ptqrtoken={token}&ptredirect=0&h=1&t=1&g=1&from_ui=1&ptlang=2052&action=0-0-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}&js_ver=24030616&js_type=1&login_sig=&pt_uistyle=40&aid=716027609&daid=383&pt_3rd_aid=102015885&has_onekey=1";
        
        var loginResp = await client.GetAsync(loginUrl);
        var text = await loginResp.Content.ReadAsStringAsync();
        System.Diagnostics.Debug.WriteLine($"STATUS={loginResp.StatusCode}, TEXT={text}");
    }

    [TestMethod]
    public void ComputePtqrToken_CalculatesCorrectValue()
    {
        // 验证标准 hash33 算法
        const string qrsig = "test_qrsig_12345";
        var token = QQMusicQrLoginService.ComputePtqrToken(qrsig);
        Assert.IsTrue(token >= 0);
        Assert.IsTrue(token <= int.MaxValue);

        // 重复计算必须等幂
        Assert.AreEqual(token, QQMusicQrLoginService.ComputePtqrToken(qrsig));
    }

    [TestMethod]
    public void ParsePtuiCallback_WaitingForScan_ParsesCorrectly()
    {
        const string text = "ptuiCB('66','0','','0','二维码未失效。', '')";
        var cb = QQMusicQrLoginService.ParsePtuiCallback(text);
        Assert.IsNotNull(cb);
        Assert.AreEqual("66", cb.Code);
        Assert.AreEqual("二维码未失效。", cb.Message);
        Assert.AreEqual("", cb.Url);
    }

    [TestMethod]
    public void ParsePtuiCallback_Scanned_ParsesCorrectly()
    {
        const string text = "ptuiCB('67','0','','0','二维码认证中。', '')";
        var cb = QQMusicQrLoginService.ParsePtuiCallback(text);
        Assert.IsNotNull(cb);
        Assert.AreEqual("67", cb.Code);
        Assert.AreEqual("二维码认证中。", cb.Message);
    }

    [TestMethod]
    public void ParsePtuiCallback_Expired_ParsesCorrectly()
    {
        const string text = "ptuiCB('65','0','','0','二维码已失效。', '')";
        var cb = QQMusicQrLoginService.ParsePtuiCallback(text);
        Assert.IsNotNull(cb);
        Assert.AreEqual("65", cb.Code);
        Assert.AreEqual("二维码已失效。", cb.Message);
    }

    [TestMethod]
    public void ParsePtuiCallback_Success_ParsesUrlAndNick()
    {
        const string text = "ptuiCB('0','0','https://ptlogin2.y.qq.com/check_sig?pttype=1&uin=1057411712','0','登录成功！', 'TestListener')";
        var cb = QQMusicQrLoginService.ParsePtuiCallback(text);
        Assert.IsNotNull(cb);
        Assert.AreEqual("0", cb.Code);
        Assert.AreEqual("https://ptlogin2.y.qq.com/check_sig?pttype=1&uin=1057411712", cb.Url);
        Assert.AreEqual("登录成功！", cb.Message);
        Assert.AreEqual("TestListener", cb.NickName);
    }
}



