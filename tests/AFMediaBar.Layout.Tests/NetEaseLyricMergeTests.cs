using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Lyricify.Lyrics.Providers.Web.Netease;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 网易云两个取词端点的合并测试。
/// Tests for merging NetEase's two retrieval endpoints.
///
/// 夹具直接来自对真实接口的实测（2026-09-17）：新端点的 <c>Yrc</c> 是"署名 JSON 行 + YRC 逐字行"的混合文本，<c>Lrc</c>
/// 只有署名 JSON，<c>Ytlrc</c> 是逐字中文译文。这条回归曾经让网易云歌词整体丢失并回落到其他来源，因此必须有夹具守住。
/// The fixtures come from calls against the real endpoints (2026-09-17): the new endpoint's <c>Yrc</c> mixes credit JSON lines with
/// YRC syllable lines, its <c>Lrc</c> carries only credit JSON, and <c>Ytlrc</c> carries the syllable Chinese translation. This
/// regression once lost NetEase lyrics entirely and fell back to other sources, so a fixture has to guard it.
/// </summary>
[TestClass]
public sealed class NetEaseLyricMergeTests
{
    /// <summary>新端点的逐字字段（实测样本裁剪）：前两行署名 JSON，之后是逐字行。
    /// The new endpoint's syllable field (trimmed real sample): two credit JSON lines followed by syllable lines.</summary>
    private const string WordLevelYrc =
        "{\"t\":0,\"c\":[{\"tx\":\"作词: \"},{\"tx\":\"Taylor Swift\"}]}\n" +
        "{\"t\":30,\"c\":[{\"tx\":\"作曲: \"},{\"tx\":\"Taylor Swift\"}]}\n" +
        "[120,2910](120,120,0)I (240,420,0)promise (660,150,0)that\n" +
        "[3450,2520](3450,120,0)I (3570,210,0)know (3780,210,0)that";

    private const string LegacyLrc =
        "[00:00.12]I promise that\n[00:03.45]I know that";

    private const string WordLevelTranslation =
        "[00:00.120]我保证\n[00:03.450]我知道";

    private static LyricsRequest Request() => new("ME!", "Taylor Swift", "Lover", 200, NetEaseSongId: null);

    private static LyricResult Payload(
        string? lrc = null,
        string? tlyric = null,
        string? romalrc = null,
        string? yrc = null,
        string? ytlrc = null,
        bool nolyric = false) =>
        new()
        {
            Code = 200,
            Nolyric = nolyric,
            Lrc = lrc is null ? null : new Lyrics { Lyric = lrc },
            Tlyric = tlyric is null ? null : new Lyrics { Lyric = tlyric },
            Romalrc = romalrc is null ? null : new Lyrics { Lyric = romalrc },
            Yrc = yrc is null ? null : new Lyrics { Lyric = yrc },
            Ytlrc = ytlrc is null ? null : new Lyrics { Lyric = ytlrc }
        };

    [TestMethod]
    public void HybridWordLevelPayloadWinsAndKeepsTranslation()
    {
        var result = NetEaseLyricMerge.Resolve(
            "Netease",
            100,
            Payload(lrc: LegacyLrc, tlyric: "[00:00.12]旧译文"),
            Payload(lrc: "{\"t\":0,\"c\":[{\"tx\":\"作词: \"}]}", yrc: WordLevelYrc, ytlrc: WordLevelTranslation),
            Request());

        Assert.IsNotNull(result);
        var lines = result!.Document.Lines;

        // 署名行被信息行过滤丢弃，逐字行保留音节时间轴。
        // Credit lines are dropped by the info-line filter while the syllable lines keep their timeline.
        Assert.AreEqual(2, lines.Count);
        Assert.AreEqual("I promise that", lines[0].Text);
        Assert.AreEqual(3, lines[0].Words.Count);
        Assert.AreEqual("我保证", lines[0].Translation);
        Assert.AreEqual("我知道", lines[1].Translation);
        // 该载荷本身混了署名行与逐字行，库因此判定为混合同步；署名行被过滤后剩下的行仍带音节时间轴。
        // The payload itself mixes credit lines with syllable lines, which is why the library reports mixed sync; the lines that
        // survive the credit filter still carry their syllable timeline.
        Assert.AreEqual(LyricsSyncType.MixedSynced, result.Document.SyncType);
    }

    [TestMethod]
    public void UnrecognizableWordLevelFallsBackToTheLegacyLineLevelBody()
    {
        var result = NetEaseLyricMerge.Resolve(
            "Netease",
            100,
            Payload(lrc: LegacyLrc, tlyric: "[00:00.12]行级译文"),
            Payload(lrc: "{\"t\":0,\"c\":[{\"tx\":\"作词: \"}]}", yrc: "{\"unrelated\":true}"),
            Request());

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result!.Document.Lines.Count);
        Assert.AreEqual("I promise that", result.Document.Lines[0].Text);
        Assert.AreEqual("行级译文", result.Document.Lines[0].Translation);
        Assert.AreEqual(0, result.Document.Lines[0].Words.Count);
    }

    [TestMethod]
    public void WordLevelPayloadAloneIsEnough()
    {
        var result = NetEaseLyricMerge.Resolve(
            "Netease",
            100,
            legacy: null,
            Payload(yrc: WordLevelYrc, ytlrc: WordLevelTranslation),
            Request());

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result!.Document.Lines.Count);
        Assert.AreEqual(3, result.Document.Lines[0].Words.Count);
        Assert.AreEqual("我保证", result.Document.Lines[0].Translation);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Bug1372_AlignedRomanizationsPreferPlainReadingAcrossTimingJitter(bool numberedFirst)
    {
        const string main = "[00:01.00]你好\n[00:03.00]早晨\n[00:05.00]再見";
        const string numbered = "[00:01.00]nei5 hou2\n[00:03.05]zou2 san4\n[00:05.00]zoi3 gin3";
        const string plain = "[00:01.05]nei hou\n[00:03.00]zou san\n[00:05.80]zoi gin";
        var result = NetEaseLyricMerge.Resolve("Netease", 100,
            Payload(lrc: main, romalrc: numberedFirst ? plain : numbered),
            new LyricResult { Code = 200, Lrc = new Lyrics { Lyric = main },
                Yromalrc = new Lyrics { Lyric = numberedFirst ? numbered : plain } }, Request());
        Assert.IsNotNull(result);
        var lines = result.Document.Lines;
        Assert.AreEqual("nei hou", lines[0].Romanization);
        Assert.AreEqual("zou san", lines[1].Romanization);
        Assert.AreEqual("zoi3 gin3", lines[2].Romanization);
        Assert.AreEqual(3d, lines[1].Start);
    }

    [TestMethod]
    public void Bug1372_OneEndpointCanAlreadyCarryBothReadings()
    {
        var payload = new LyricResult
        {
            Code = 200, Lrc = new Lyrics { Lyric = "[00:01.00]今日天氣好" },
            Romalrc = new Lyrics { Lyric = "[00:01.03]gam jat tin hei hou" },
            Yromalrc = new Lyrics { Lyric = "[00:01.00]gam1 jat6 tin1 hei3 hou2" }
        };
        var result = NetEaseLyricMerge.Resolve("Netease", 100, null, payload, Request());
        Assert.AreEqual("gam jat tin hei hou", result?.Document.Lines.Single().Romanization);
    }

    [TestMethod]
    public void TranslationFallsBackToTheLegacyPayload()
    {
        var result = NetEaseLyricMerge.Resolve(
            "Netease",
            100,
            Payload(lrc: LegacyLrc, tlyric: "[00:00.12]行级译文"),
            Payload(yrc: WordLevelYrc),
            Request());

        Assert.IsNotNull(result);
        Assert.AreEqual("行级译文", result!.Document.Lines[0].Translation);
    }

    [TestMethod]
    public void PartialWordLevelTranslationKeepsOtherLinesFromLegacy()
    {
        var result = NetEaseLyricMerge.Resolve("Netease", 100,
            Payload(lrc: LegacyLrc, tlyric: "[00:00.12]旧译文\n[00:03.45]第二行译文"),
            Payload(yrc: WordLevelYrc, ytlrc: "[00:00.120]新译文"), Request());

        Assert.AreEqual("新译文", result!.Document.Lines[0].Translation);
        Assert.AreEqual("第二行译文", result.Document.Lines[1].Translation);
    }

    [TestMethod]
    public async Task SlowCompanionEndpointKeepsTheAvailableSynchronizedDocument()
    {
        var stalled = new TaskCompletionSource<LyricResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = await NetEaseLyricFetcher.MergeAvailableAsync(Task.FromResult<LyricResult?>(Payload(lrc: LegacyLrc)),
            stalled.Task, "Netease", 100, Request(), TimeSpan.Zero, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(2, result?.Document.Lines.Count);
        stalled.SetResult(null);
    }

    [TestMethod]
    public async Task EmptyFirstEndpointStillWaitsForTheUsablePayload()
    {
        var wordLevel = new TaskCompletionSource<LyricResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = NetEaseLyricFetcher.MergeAvailableAsync(Task.FromResult<LyricResult?>(null),
            wordLevel.Task, "Netease", 100, Request(), TimeSpan.Zero, CancellationToken.None);
        Assert.IsFalse(pending.IsCompleted);
        wordLevel.SetResult(Payload(yrc: WordLevelYrc));
        var result = await pending;
        Assert.AreEqual(3, result?.Document.Lines[0].Words.Count);
    }

    [TestMethod]
    public void NoLyricPayloadsResolveToNull()
    {
        Assert.IsNull(NetEaseLyricMerge.Resolve("Netease", 100, null, null, Request()));
        Assert.IsNull(NetEaseLyricMerge.Resolve("Netease", 100, Payload(lrc: "   "), Payload(yrc: "   "), Request()));
        Assert.IsNull(NetEaseLyricMerge.Resolve("Netease", 100, Payload(lrc: LegacyLrc, nolyric: true), null, Request()));
    }

    [TestMethod]
    public void RomanizationIsKeptFromEitherEndpoint()
    {
        var legacy = NetEaseLyricMerge.Resolve(
            "Netease",
            100,
            Payload(lrc: LegacyLrc, romalrc: "[00:00.12]ay promis dhat"),
            Payload(yrc: WordLevelYrc),
            Request());

        Assert.IsNotNull(legacy);
        Assert.AreEqual("ay promis dhat", legacy!.Document.Lines[0].Romanization);
    }
}
