using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 社区高频缺陷修复的单元测试：酷狗宽松匹配、低清封面升级阈值、网易云后台播控按钮匹配、
/// QQ 音乐旧版客户端检测与 Apple Music 歌词源提权及后缀清洗。
/// Unit tests for community high-confidence bug fixes: Kugou loose matching, low-resolution artwork upgrade thresholds,
/// NetEase background transport button resolution, QQ Music legacy version diagnostics, and Apple Music lyrics prioritization/cleaning.
/// </summary>
[TestClass]
public sealed class CommunityFixesTests
{
    [TestCleanup]
    public void TearDown()
    {
        QQMusicProgress.ResetClientVersionStateForTests();
        SettingsManager.ResetAll();
    }

    // ---- FIX 1: 酷狗标题/歌手/窗口标题宽松匹配 & 在线封面低清升级 ----

    [DataTestMethod]
    [DataRow("晴天", "晴天", true)]
    [DataRow("晴天 (Live)", "晴天", true)]
    [DataRow("晴天（伴奏）", "晴天", true)]
    [DataRow("晴天", "晴天 [Remaster]", true)]
    [DataRow("晴天 (Live) [2024]", "晴天（纯享版）", true)]
    [DataRow("  Blinding   Lights  ", "blinding lights", true)]
    [DataRow("Don’t Stop Me Now", "Don't Stop Me Now", true)]
    [DataRow("你好，世界", "你好,世界", true)]
    [DataRow("很长很长的歌曲名字...", "很长很长的歌曲名字完整版", true)]
    [DataRow("Blinding Lig…", "Blinding Lights", true)]
    [DataRow("告白...", "告白气球", true)]
    [DataRow("(G)I-DLE", "(G)I-DLE", true)]
    // 严格防误判 / False-positive guards
    [DataRow("七里香", "晴天", false)]
    [DataRow("Melo QA sample B", "Melo QA sample A", false)]
    [DataRow("Love", "Love Story", false)]
    [DataRow("elo Kugou QA 1", "Melo Kugou QA 1", false)]
    [DataRow("A...", "Apple", false)]
    [DataRow("Th...", "The Nights", false)]
    [DataRow("一...", "一路向北", false)]
    [DataRow("", "晴天", false)]
    [DataRow("晴天", "   ", false)]
    public void KugouTitlesMatchLooselyHandlesSubtitlesTruncationAndRejectsUnrelatedTracks(
        string candidate,
        string expectedTitle,
        bool expected)
    {
        Assert.AreEqual(expected, KugouClientControls.TitlesMatchLoosely(candidate, expectedTitle));
    }

    [DataTestMethod]
    [DataRow("周杰伦 / 费玉清", "周杰伦、费玉清", true)]
    [DataRow("周杰伦 & 费玉清", "周杰伦, 费玉清", true)]
    [DataRow("周杰伦，费玉清", "费玉清 / 周杰伦", true)]
    [DataRow("周杰伦 (Jay Chou) / 费玉清", "周杰伦、费玉清", true)]
    [DataRow("周杰伦、费玉清...", "周杰伦 / 费玉清 / 林俊杰", true)]
    [DataRow("Taylor Swift & Bon Iver", "Taylor Swift / Bon Iver", true)]
    [DataRow("林俊杰", "周杰伦", false)]
    [DataRow("周杰伦", "周杰伦 / 费玉清", false)]
    [DataRow("周杰伦 / 林俊杰", "周杰伦 / 费玉清", false)]
    public void KugouArtistsMatchLooselyNormalizesSeparatorsAndRejectsMismatches(
        string candidate,
        string expectedArtist,
        bool expected)
    {
        Assert.AreEqual(expected, KugouClientControls.ArtistsMatchLoosely(candidate, expectedArtist));
    }

    [TestMethod]
    public void KugouMatchesCaptionNormalizedHandlesSeparatorsSubtitlesEllipsisAndMarquee()
    {
        Assert.IsTrue(KugouClientControls.MatchesCaptionNormalized("千里之外 - 周杰伦、费玉清 - 酷狗音乐", "千里之外", "周杰伦 / 费玉清"));
        Assert.IsTrue(KugouClientControls.MatchesCaptionNormalized("周杰伦 & 费玉清 - 千里之外 - 酷狗音乐", "千里之外", "周杰伦, 费玉清"));
        Assert.IsTrue(KugouClientControls.MatchesCaptionNormalized("晴天 (Live) - 周杰伦 - 酷狗音乐", "晴天", "周杰伦"));
        Assert.IsTrue(KugouClientControls.MatchesCaptionNormalized("晴天（伴奏） - 周杰伦 - 酷狗音乐", "晴天", "周杰伦"));
        Assert.IsTrue(KugouClientControls.MatchesCaptionNormalized("Blinding Lig… - The Weeknd - 酷狗音乐", "Blinding Lights", "The Weeknd"));

        const string marquee = "千里之外 (Live) - 周杰伦、费玉清 - 酷狗音乐 ";
        var rotated = marquee[7..] + marquee[..7];
        Assert.IsTrue(KugouClientControls.MatchesCaptionNormalized(rotated, "千里之外", "周杰伦 / 费玉清"));

        // 严格防误判：换歌、换歌手、非酷狗窗口均不得匹配
        Assert.IsFalse(KugouClientControls.MatchesCaptionNormalized("七里香 - 周杰伦 - 酷狗音乐", "晴天", "周杰伦"));
        Assert.IsFalse(KugouClientControls.MatchesCaptionNormalized("晴天 - 林俊杰 - 酷狗音乐", "晴天", "周杰伦"));
        Assert.IsFalse(KugouClientControls.MatchesCaptionNormalized("晴天 - 周杰伦 - Chrome", "晴天", "周杰伦"));
        Assert.IsFalse(KugouClientControls.MatchesCaptionNormalized("桌面歌词 - 酷狗音乐", "晴天", "周杰伦"));
        Assert.IsFalse(KugouClientControls.MatchesCaptionNormalized(rotated, "七里香", "周杰伦 / 费玉清"));
    }

    [TestMethod]
    public async Task OnlineArtworkServiceIdentifiesLowResolutionThumbnailsAndSkipsSharpArtwork()
    {
        Assert.AreEqual(200, OnlineArtworkService.MinimumAcceptableThumbnailPixels);
        Assert.IsTrue(OnlineArtworkService.IsLowResolutionThumbnail(0, 0));
        Assert.IsTrue(OnlineArtworkService.IsLowResolutionThumbnail(64, 64));
        Assert.IsTrue(OnlineArtworkService.IsLowResolutionThumbnail(120, 120));
        Assert.IsTrue(OnlineArtworkService.IsLowResolutionThumbnail(199, 199));
        Assert.IsFalse(OnlineArtworkService.IsLowResolutionThumbnail(200, 200));
        Assert.IsFalse(OnlineArtworkService.IsLowResolutionThumbnail(256, 144));
        Assert.IsFalse(OnlineArtworkService.IsLowResolutionThumbnail(300, 300));
        Assert.IsTrue(OnlineArtworkService.NeedsResolutionUpgrade(null));

        var sharpBitmap = BitmapSource.Create(
            200,
            200,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            new byte[200 * 200 * 4],
            200 * 4);
        sharpBitmap.Freeze();
        Assert.IsFalse(OnlineArtworkService.NeedsResolutionUpgrade(sharpBitmap));

        var service = new OnlineArtworkService();
        var upgraded = await service.UpgradeLowResolutionArtworkAsync(sharpBitmap, "晴天", "周杰伦", null, CancellationToken.None);
        Assert.IsNull(upgraded);
    }

    // ---- FIX 2: 网易云后台播控按钮识别与幂等分发 ----

    [DataTestMethod]
    [DataRow("pre", "Previous")]
    [DataRow("上一首", "Previous")]
    [DataRow("next", "Next")]
    [DataRow("下一首", "Next")]
    [DataRow("play", "Play")]
    [DataRow("播放", "Play")]
    [DataRow("pause", "Pause")]
    [DataRow("暂停", "Pause")]
    [DataRow("播放/暂停", "PlayPause")]
    [DataRow("playlist", "Unknown")]
    [DataRow("播放列表", "Unknown")]
    [DataRow("order", "Unknown")]
    [DataRow("loop", "Unknown")]
    public void NetEaseTransportClassifiesTransportButtonsWithoutFalsePositives(
        string buttonName,
        string expected)
    {
        Assert.AreEqual(
            Enum.Parse<NetEaseTransportButtonKind>(expected),
            NetEaseTransport.ClassifyTransportButton(buttonName));
    }

    [TestMethod]
    public void NetEaseTransportResolvesButtonsIdempotentlyAndSupportsStructuralFallback()
    {
        var playingStrip = new (string ButtonName, string? ImageName)[]
        {
            ("pre", "pre"),
            ("pause", "pause"),
            ("next", "next"),
            ("loop", "loop")
        };

        Assert.AreEqual(0, NetEaseTransport.ResolveTargetButtonIndex(playingStrip, "previous", out var alreadyPrev));
        Assert.IsFalse(alreadyPrev);

        Assert.AreEqual(1, NetEaseTransport.ResolveTargetButtonIndex(playingStrip, "pause", out var alreadyPause));
        Assert.IsFalse(alreadyPause);

        // 已经在播放时再收 play 命令，应识别为幂等成功而不误点成暂停
        Assert.AreEqual(-1, NetEaseTransport.ResolveTargetButtonIndex(playingStrip, "play", out var alreadyPlaying));
        Assert.IsTrue(alreadyPlaying);

        Assert.AreEqual(2, NetEaseTransport.ResolveTargetButtonIndex(playingStrip, "next", out var alreadyNext));
        Assert.IsFalse(alreadyNext);

        var pausedWithIconOnly = new (string ButtonName, string? ImageName)[]
        {
            ("pre", null),
            ("", "play"),
            ("next", null)
        };
        Assert.AreEqual(1, NetEaseTransport.ResolveTargetButtonIndex(pausedWithIconOnly, "play", out var alreadyPausedPlay));
        Assert.IsFalse(alreadyPausedPlay);
        Assert.AreEqual(-1, NetEaseTransport.ResolveTargetButtonIndex(pausedWithIconOnly, "pause", out var alreadyPaused));
        Assert.IsTrue(alreadyPaused);

        // 当按钮名在某子版本变化但位于 pre 与 next 之间时，结构化兜底仍能准确命中中间播控按钮
        var unnamedCenterStrip = new (string ButtonName, string? ImageName)[]
        {
            ("pre", null),
            ("center_action", null),
            ("next", null)
        };
        Assert.AreEqual(1, NetEaseTransport.ResolveTargetButtonIndex(unnamedCenterStrip, "play", out var alreadyCenter));
        Assert.IsFalse(alreadyCenter);
    }

    // ---- FIX 3: QQ 音乐旧版客户端 (< v20) 版本检测与去重日志 ----

    [TestMethod]
    public void QQMusicProgressDetectsLegacyClientsUnderV20AndAcceptsV20AndAbove()
    {
        QQMusicProgress.ResetClientVersionStateForTests();

        Assert.IsFalse(QQMusicProgress.IsSupportedClientVersion(19, "QQMusic.exe", "Tencent Technology", out var legacy19));
        Assert.IsTrue(legacy19);

        Assert.IsFalse(QQMusicProgress.IsSupportedClientVersion(0, "QQMusic.exe", "Tencent Technology", out var legacy0));
        Assert.IsFalse(legacy0);

        Assert.IsTrue(QQMusicProgress.IsSupportedClientVersion(20, "QQMusic.exe", "Tencent Technology", out var legacy20));
        Assert.IsFalse(legacy20);

        Assert.IsTrue(QQMusicProgress.IsSupportedClientVersion(21, "QQMusic.exe", "Tencent Technology", out var legacy21));
        Assert.IsFalse(legacy21);

        Assert.IsFalse(QQMusicProgress.IsSupportedClientVersion(18, "OtherApp.exe", "Other Corp", out var legacyOther));
        Assert.IsFalse(legacyOther);

        Assert.IsFalse(QQMusicProgress.EvaluateClientVersion(19, "19.57.0.0", "QQMusic.exe", "Tencent Technology"));
        Assert.IsTrue(QQMusicProgress.IsLegacyClientDetected);
        Assert.AreEqual("19.57.0.0", QQMusicProgress.LegacyClientVersion);

        Assert.IsTrue(QQMusicProgress.EvaluateClientVersion(20, "20.43.0.0", "QQMusic.exe", "Tencent Technology"));
        Assert.IsFalse(QQMusicProgress.IsLegacyClientDetected);
        Assert.IsNull(QQMusicProgress.LegacyClientVersion);
    }

    [TestMethod]
    public void QQMusicLegacyClientWarningIsLoggedOnceAndDeduplicated()
    {
        QQMusicProgress.ResetClientVersionStateForTests();
        var directory = Path.Combine(Path.GetTempPath(), "AFMediaBar.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            using (var log = new AppLogService(directory))
            {
                Assert.IsFalse(QQMusicProgress.EvaluateClientVersion(19, "19.57.0.0", "QQMusic.exe", "Tencent Technology"));
                Assert.IsFalse(QQMusicProgress.EvaluateClientVersion(19, "19.57.0.0", "QQMusic.exe", "Tencent Technology"));
                log.Flush(TimeSpan.FromSeconds(2));
            }

            var lines = File.ReadAllLines(Path.Combine(directory, "app.log"));
            var legacyWarnings = lines.Where(line => line.Contains("[QQMusic]", StringComparison.Ordinal) &&
                line.Contains("v19.57.0.0", StringComparison.Ordinal)).ToArray();
            Assert.AreEqual(1, legacyWarnings.Length);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    // ---- FIX 5: 美区 / 网页版 Apple Music 歌词源 LRCLIB 提权与后缀清洗 ----

    [DataTestMethod]
    [DataRow("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", true)]
    [DataRow("music.apple.com", true)]
    [DataRow("Apple Music", true)]
    [DataRow("QQMusic.exe", false)]
    [DataRow("cloudmusic.exe", false)]
    [DataRow("Spotify.exe", false)]
    [DataRow("", false)]
    public void LyricsSourceCatalogRecognizesDesktopAndWebAppleMusicSources(string sourceAppId, bool expected)
    {
        Assert.AreEqual(expected, LyricsSourceCatalog.IsAppleMusicSource(sourceAppId));
    }

    [TestMethod]
    public void AppleMusicBoostsLrclibAlongsidePrimarySourcesWithoutReEnablingDisabledSources()
    {
        var allProviders = LyricsSourceCatalog.DefaultOrder.Select(id => (ILyricsProvider)new StubLyricsProvider(id)).ToArray();
        var runtimeAppleProviders = allProviders.Where(p => p.SourceName != LyricsSourceCatalog.NetEase).ToArray();

        // 运行时 Apple Music 链路：LRCLIB 紧邻 QQMusic 排第 2 位，而非沉底第 6 位
        var desktopOrder = LyricsSourcePolicy.ResolveActive(
            runtimeAppleProviders,
            LyricsSourceSettings.Default,
            "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App").Select(p => p.SourceName).ToArray();
        CollectionAssert.AreEqual(
            new[] { LyricsSourceCatalog.QQMusic, LyricsSourceCatalog.Lrclib, LyricsSourceCatalog.NetEaseSearch, LyricsSourceCatalog.Kugou, LyricsSourceCatalog.SodaMusic },
            desktopOrder);

        var webOrder = LyricsSourcePolicy.ResolveActive(
            runtimeAppleProviders,
            LyricsSourceSettings.Default,
            "music.apple.com").Select(p => p.SourceName).ToArray();
        CollectionAssert.AreEqual(desktopOrder, webOrder);

        // Catalog 纯顺序接口同样提权 LRCLIB
        var catalogOrder = LyricsSourceCatalog.GetPreferredOrderForSource("Apple Music");
        Assert.AreEqual(LyricsSourceCatalog.Lrclib, catalogOrder[2]);

        // 无 QQ 音乐时，LRCLIB 提权到首位
        var withoutQQ = LyricsSourcePolicy.ResolveActive(
            runtimeAppleProviders,
            new LyricsSourceSettings([LyricsSourceCatalog.NetEaseSearch, LyricsSourceCatalog.Kugou, LyricsSourceCatalog.Lrclib]),
            "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App").Select(p => p.SourceName).ToArray();
        CollectionAssert.AreEqual(
            new[] { LyricsSourceCatalog.Lrclib, LyricsSourceCatalog.NetEaseSearch, LyricsSourceCatalog.Kugou },
            withoutQQ);

        // 用户显式关闭 LRCLIB 时不得强行加回
        var lrclibDisabled = LyricsSourcePolicy.ResolveActive(
            runtimeAppleProviders,
            new LyricsSourceSettings([LyricsSourceCatalog.QQMusic, LyricsSourceCatalog.Kugou]),
            "music.apple.com").Select(p => p.SourceName).ToArray();
        CollectionAssert.AreEqual(new[] { LyricsSourceCatalog.QQMusic, LyricsSourceCatalog.Kugou }, lrclibDisabled);

        // Spotify 与 Apple Music 同属海外曲库来源：同样提权 LRCLIB 至紧邻 QQ 音乐
        var spotifyOrder = LyricsSourcePolicy.ResolveActive(
            runtimeAppleProviders,
            LyricsSourceSettings.Default,
            "Spotify.exe").Select(p => p.SourceName).ToArray();
        Assert.AreEqual(LyricsSourceCatalog.Lrclib, spotifyOrder[1]);

        // 非海外曲库来源（如 foobar2000）保持默认顺序（LRCLIB 仍在末尾）
        var localOrder = LyricsSourcePolicy.ResolveActive(
            runtimeAppleProviders,
            LyricsSourceSettings.Default,
            "foobar2000.exe").Select(p => p.SourceName).ToArray();
        Assert.AreEqual(LyricsSourceCatalog.Lrclib, localOrder[^1]);
    }

    [TestMethod]
    public async Task AppleMusicLyricsServicePrefersLrclibOnTiedInternationalFallbackWhileKeepingVerifiedQQMusic()
    {
        var tiedService = new LyricsService(
            TimeSpan.FromMilliseconds(120),
            TimeSpan.FromMilliseconds(500),
            new StubLyricsProvider(LyricsSourceCatalog.QQMusic, _ => Task.FromResult<LyricsResult?>(null)),
            new StubLyricsProvider(LyricsSourceCatalog.NetEaseSearch, _ => Task.FromResult<LyricsResult?>(new LyricsResult(LyricsSourceCatalog.NetEaseSearch, LyricDocument.Empty, 70))),
            new StubLyricsProvider(LyricsSourceCatalog.Lrclib, _ => Task.FromResult<LyricsResult?>(new LyricsResult(LyricsSourceCatalog.Lrclib, LyricDocument.Empty, 70))));

        var tiedWinner = await tiedService.GetLyricsAsync(
            new LyricsRequest("Pink Pony Club", "Chappell Roan", "The Rise and Fall of a Midwest Princess", 258, NetEaseSongId: null, SourceAppId: "music.apple.com"),
            CancellationToken.None);
        Assert.AreEqual(LyricsSourceCatalog.Lrclib, tiedWinner?.Source);

        var verifiedQQService = new LyricsService(
            TimeSpan.FromMilliseconds(120),
            TimeSpan.FromMilliseconds(500),
            new StubLyricsProvider(LyricsSourceCatalog.QQMusic, _ => Task.FromResult<LyricsResult?>(new LyricsResult(LyricsSourceCatalog.QQMusic, LyricDocument.Empty, 100))),
            new StubLyricsProvider(LyricsSourceCatalog.Lrclib, _ => Task.FromResult<LyricsResult?>(new LyricsResult(LyricsSourceCatalog.Lrclib, LyricDocument.Empty, 70))));

        var qqWinner = await verifiedQQService.GetLyricsAsync(
            new LyricsRequest("晴天", "周杰伦", "叶惠美", 269, NetEaseSongId: null, SourceAppId: "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App"),
            CancellationToken.None);
        Assert.AreEqual(LyricsSourceCatalog.QQMusic, qqWinner?.Source);
    }

    [DataTestMethod]
    [DataRow("Blinding Lights - Apple Music", "Blinding Lights")]
    [DataRow("Blinding Lights | Apple Music", "Blinding Lights")]
    [DataRow("Blinding Lights (Web Player)", "Blinding Lights")]
    [DataRow("Blinding Lights（Web Player）", "Blinding Lights")]
    [DataRow("Blinding Lights - Apple Music (Web Player)", "Blinding Lights")]
    [DataRow("Blinding Lights | Apple Music (Web Player)", "Blinding Lights")]
    [DataRow("Blinding Lights - music.apple.com", "Blinding Lights")]
    [DataRow("Blinding Lights | music.apple.com", "Blinding Lights")]
    [DataRow("Blank Space (Taylor's Version) - Apple Music", "Blank Space (Taylor's Version)")]
    public void StripsAppleMusicAndWebPlayerSuffixesDuringLookupNormalization(string rawTitle, string expectedTitle)
    {
        Assert.AreEqual(expectedTitle, LyricsSourceCatalog.CleanLookupTitle(rawTitle));

        var normalized = TrackMetadataNormalizer.NormalizeForEnrichment(rawTitle, "The Weeknd", "music.apple.com");
        Assert.AreEqual(expectedTitle, normalized.Title);
    }

    // ---- FIX 6: 同首歌 SMTC 二次空封面保活 & 原生播放器合并防清空封面 ----

    [TestMethod]
    public void MediaSnapshotBuilderRetainsSameTrackArtworkAcrossEmptyRefreshAndNullDecode()
    {
        var cover = CreateSolidBitmap(0x44, 0x88, 0xCC);
        var updatedCover = CreateSolidBitmap(0xCC, 0x66, 0x33);

        // Track identity stays stable even if AlbumTitle arrives late mid-track.
        Assert.AreEqual(
            MediaSnapshotBuilder.BuildSmtcTrackIdentity("cloudmusic.exe", "孩子都在", "陈粒"),
            MediaSnapshotBuilder.BuildSmtcTrackIdentity("cloudmusic.exe", "孩子都在", "陈粒"));

        // Same-track refresh with null thumbnail preserves already-decoded artwork; track change clears it.
        Assert.AreSame(cover, MediaSnapshotBuilder.SelectRetainedArtworkAfterEmptyRefresh(cover, sameTrack: true));
        Assert.IsNull(MediaSnapshotBuilder.SelectRetainedArtworkAfterEmptyRefresh(cover, sameTrack: false));

        // Transient decode failure returning null preserves existing artwork; valid decode replaces it.
        Assert.AreSame(cover, MediaSnapshotBuilder.SelectRetainedArtworkAfterDecode(cover, decodedArtwork: null));
        Assert.AreSame(updatedCover, MediaSnapshotBuilder.SelectRetainedArtworkAfterDecode(cover, decodedArtwork: updatedCover));
    }

    [TestMethod]
    public void MediaSessionServiceMergedArtworkFallsBackToSmtcOnSameTrackAndPreventsCrossTrackLeak()
    {
        var smtcCover = CreateSolidBitmap(0x22, 0x66, 0xAA);
        var providerCover = CreateSolidBitmap(0xEE, 0x55, 0x22);

        var smtc = new MediaSnapshot(true, true, true, true, true, "晴天", "周杰伦", "cloudmusic.exe", "网易云音乐",
            smtcCover, null, 12, 269, true, false, MediaRepeatMode.Unavailable, 1.0, DateTimeOffset.UtcNow);

        // Provider artwork always wins when present.
        var withProviderArt = smtc with { Artwork = providerCover };
        Assert.AreSame(providerCover, MediaSessionService.ResolveMergedProviderArtwork(smtc, withProviderArt, allowMismatchedFallback: false));

        // NetEase / Foobar (already recording-matched upstream) keeps SMTC cover when provider cover is null.
        var missingArt = smtc with { Artwork = null };
        Assert.AreSame(smtcCover, MediaSessionService.ResolveMergedProviderArtwork(smtc, missingArt, allowMismatchedFallback: true));

        // Other native providers (Bodian / LX / AIMP / YTM) keep SMTC cover when titles match (including normalized suffixes).
        var sameTitleMissingArt = smtc with { SourceId = "lx-music-desktop.exe", Title = "晴天 ", Artwork = null };
        Assert.AreSame(smtcCover, MediaSessionService.ResolveMergedProviderArtwork(smtc, sameTitleMissingArt, allowMismatchedFallback: false));

        // Never paste Track A's SMTC cover onto Track B when a native provider has already switched tracks.
        var nextTrackMissingArt = smtc with { SourceId = "lx-music-desktop.exe", Title = "稻香", Artwork = null };
        Assert.IsNull(MediaSessionService.ResolveMergedProviderArtwork(smtc, nextTrackMissingArt, allowMismatchedFallback: false));
    }

    // ---- FIX 7: 不激活任务栏胶囊 Shift+滚轮异步按键兜底 & 横向滚轮折算 ----

    [TestMethod]
    public void GlobalWheelGesturePolicyDetectsAsyncShiftAndNormalizesHorizontalShiftWheel()
    {
        Assert.IsFalse(GlobalWheelGesturePolicy.IsShiftHeld(wpfShiftDown: false, asyncShiftDown: false));
        Assert.IsTrue(GlobalWheelGesturePolicy.IsShiftHeld(wpfShiftDown: true, asyncShiftDown: false));
        Assert.IsTrue(GlobalWheelGesturePolicy.IsShiftHeld(wpfShiftDown: false, asyncShiftDown: true));
        Assert.IsTrue(GlobalWheelGesturePolicy.IsShiftHeld(wpfShiftDown: true, asyncShiftDown: true));

        // Shift+WheelUp translated to horizontal left (-120) -> positive (+120) previous track.
        Assert.AreEqual(120, GlobalWheelGesturePolicy.NormalizeShiftHorizontalWheelDelta(-120));
        // Shift+WheelDown translated to horizontal right (+120) -> negative (-120) next track.
        Assert.AreEqual(-120, GlobalWheelGesturePolicy.NormalizeShiftHorizontalWheelDelta(120));
        // Guard against int.MinValue overflow.
        Assert.AreEqual(int.MaxValue, GlobalWheelGesturePolicy.NormalizeShiftHorizontalWheelDelta(int.MinValue));
    }

    [STATestMethod]
    public void TaskbarMediaControlDispatchesShiftHorizontalWheelAsChordSkip()
    {
        SettingsManager.Replace(new AppSettings());
        var control = new TaskBarMediaControl();
        PlayerSurfaceWheelEventArgs? received = null;
        control.WheelRequested += (_, args) => received = args;

        // Disconnected state ignores horizontal Shift+Wheel.
        Assert.IsFalse(control.TryHandleShiftHorizontalWheel(120));
        Assert.IsNull(received);

        var playing = new MediaSnapshot(true, true, true, true, true, "夜曲", "周杰伦", "QQMusic.exe", "QQ 音乐",
            null, null, 20, 226, true, false, MediaRepeatMode.Unavailable, 1.0, DateTimeOffset.UtcNow);
        control.UpdateSongInfo(playing);

        // Connected taskbar capsule dispatches WM_MOUSEHWHEEL (+120 right -> -120 next track) with Shift=true.
        Assert.IsTrue(control.TryHandleShiftHorizontalWheel(120));
        Assert.IsNotNull(received);
        Assert.AreEqual(-120, received.Delta);
        Assert.IsTrue(received.IsShiftDown);

        // Respects ChordWheelAction == Disabled.
        received = null;
        SettingsManager.Replace(new AppSettings
        {
            Interaction = GlobalInteractionSettings.Default with { ChordWheelAction = WheelAction.Disabled }
        });
        Assert.IsFalse(control.TryHandleShiftHorizontalWheel(-120));
        Assert.IsNull(received);
    }

    private static BitmapSource CreateSolidBitmap(byte r, byte g, byte b)
    {
        var pixels = new byte[] { b, g, r, 0xFF };
        var bmp = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 4);
        bmp.Freeze();
        return bmp;
    }

    private sealed class StubLyricsProvider(
        string sourceName,
        Func<CancellationToken, Task<LyricsResult?>>? handler = null) : ILyricsProvider
    {
        public string SourceName { get; } = sourceName;

        public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken) =>
            handler is null ? Task.FromResult<LyricsResult?>(null) : handler(cancellationToken);
    }
}
