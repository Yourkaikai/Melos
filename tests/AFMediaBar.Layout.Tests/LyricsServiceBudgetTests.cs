using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 并发取词的时间上限与采纳测试。
/// Tests for the concurrent retrieval's time limits and adoption.
///
/// </summary>
[TestClass]
public sealed class LyricsServiceBudgetTests
{
    private static readonly TimeSpan PerSource = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan Total = TimeSpan.FromMilliseconds(400);

    private static LyricsRequest Request(string? sourceAppId = null) =>
        new("Song", "Artist", "Album", 200, NetEaseSongId: null, SourceAppId: sourceAppId);

    private static LyricsResult Hit(string source, int score = 100) =>
        new(source, LyricDocument.Empty, score);

    [TestMethod]
    [DataRow(2, 100, "Kugou")]
    [DataRow(280, 100, "QQMusic")]
    [DataRow(2, 70, "QQMusic")]
    public async Task NativeQqLineLyricsOnlyYieldToMatchingWordTimeline(int differenceMs, int score, string expected)
    {
        var native = LyricsTextParser.Parse("[00:01.00]你好\n[00:03.00]再见");
        var words = LyricsTextParser.Parse(
            $"[1000,800]你(1000,400)好(1400,400)\n[{3000 + differenceMs},800]再({3000 + differenceMs},400)见({3400 + differenceMs},400)");
        var service = new LyricsService(PerSource, Total,
            new StubProvider("QQMusic", _ => Task.FromResult<LyricsResult?>(new("QQMusic", native, 100))),
            new StubProvider("Kugou", _ => Task.FromResult<LyricsResult?>(new("Kugou", words, score))));

        var result = await service.GetLyricsAsync(Request("Tencent.QQMusic"), CancellationToken.None);
        Assert.AreEqual(expected, result?.Source);
    }

    [TestMethod]
    [DataRow("Netease", "42", 100, 0, "再", "QQMusic")]
    [DataRow("NeteaseSearch", null, 100, 0, "再", "QQMusic")]
    [DataRow("Netease", "42", 85, 0, "再", "Netease")]
    [DataRow("Netease", "42", 100, 1600, "再", "Netease")]
    [DataRow("Netease", "42", 100, 0, "相", "Netease")]
    public async Task NetEasePublishesLinesThenChecksSplitPhrasesAndEveryVocalAnchor(
        string source, string? id, int score, int shift, string nextWord, string expected)
    {
        var native = new LyricsResult(source, LyricsTextParser.Parse("[00:01.00]你好吗？\n[00:05.00]再见"));
        var words = LyricsTextParser.Parse(
            $"[1350,500]你(1350,200)好(1550,300)\n[2300,220]吗(2300,220)\n" +
            $"[{5000 + shift},600]{nextWord}({5000 + shift},250)见({5250 + shift},350)");
        var other = new TaskCompletionSource<LyricsResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new LyricsService(new StubProvider(source, _ => Task.FromResult<LyricsResult?>(native)),
            new StubProvider("QQMusic", _ => other.Task));
        LyricsResult? preview = null;
        var lookup = service.GetLyricsAsync(Request("cloudmusic") with { NetEaseSongId = id },
            CancellationToken.None, result => preview = result);
        Assert.AreSame(native, preview);
        Assert.IsFalse(lookup.IsCompleted);
        other.SetResult(new("QQMusic", words, score));
        Assert.AreEqual(expected, (await lookup)?.Source);
    }

    [TestMethod]
    public void SplitPhraseUpgradePreservesNativeSecondaryLinesAndNeedsKnownDuration()
    {
        var native = new LyricsResult("Netease", LyricsTextParser.Parse("[00:01.00]你好\n[00:05.00]再见"));
        var translated = native with
        {
            Document = LyricsTextParser.Parse("[00:01.00]你好\n[00:05.00]再见", "[00:01.00]Hello")
        };
        var words = new LyricsResult("QQMusic", LyricsTextParser.Parse(
            "[1350,500]你(1350,200)好(1550,300)\n[5000,600]再(5000,250)见(5250,350)"));
        Assert.IsFalse(LyricsAdoptionPolicy.CanUpgradeNativeLines(translated, words, 12));
        Assert.IsFalse(LyricsAdoptionPolicy.CanUpgradeNativeLines(native, words, null));
    }

    [DataTestMethod]
    [DataRow(48, 21, 2.419, false, true)]
    [DataRow(48, 21, 2.419, true, false)]
    [DataRow(48, 21, 2.501, false, false)]
    [DataRow(48, 21, -2.419, false, false)]
    [DataRow(48, 0, 2.419, false, false)]
    [DataRow(48, 47, 2.419, false, false)]
    [DataRow(8, 4, 2.419, false, false)]
    public void OneLateNetEaseStampCanFallInsideAnOtherwiseVerifiedPhrase(
        int count, int lateIndex, double delay, bool twoLate, bool expected)
    {
        var native = new List<LyricLine>();
        var words = new List<LyricLine>();
        for (int i = 0; i < count; i++)
        {
            var start = 5.0 * (i + 1);
            var first = char.ConvertFromUtf32(0x4E00 + i);
            var lineDelay = i == lateIndex || twoLate && i == lateIndex + 1 ? delay : 0.2;
            native.Add(new(start + lineDelay, start + 5, first + "好"));
            words.Add(new(start, start + 3, first + "好")
            {
                Words = [new(start, start + 1, first), new(start + 1, start + 3, "好")]
            });
        }
        var result = LyricsAdoptionPolicy.CanUpgradeNativeLines(
            new("Netease", new(native, LyricsSyncType.LineSynced, "Lrc")),
            new("QQMusic", new(words, LyricsSyncType.SyllableSynced, "Qrc")), count * 5 + 10);
        Assert.AreEqual(expected, result);
    }

    [TestMethod]
    public async Task QQGate_PassesImmediatelyAndOthersAreNotAsked()
    {
        var asked = new List<string>();
        var service = new LyricsService(
            PerSource,
            Total,
            new StubProvider("QQMusic", _ =>
            {
                asked.Add("QQMusic");
                return Task.FromResult<LyricsResult?>(Hit("QQMusic", 100));
            }),
            new StubProvider("Kugou", _ =>
            {
                asked.Add("Kugou");
                return Task.FromResult<LyricsResult?>(Hit("Kugou"));
            }));

        var result = await service.GetLyricsAsync(Request(), CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.AreEqual("QQMusic", result!.Source);
        CollectionAssert.AreEqual(new[] { "QQMusic" }, asked);
    }

    [TestMethod]
    public async Task QQBelowGate_JoinsPoolAndHighestScoreAdopted()
    {
        var service = new LyricsService(
            PerSource,
            Total,
            new StubProvider("QQMusic", _ => Task.FromResult<LyricsResult?>(Hit("QQMusic", 70))),
            new StubProvider("Kugou", _ => Task.FromResult<LyricsResult?>(Hit("Kugou", 85))));

        var result = await service.GetLyricsAsync(Request(), CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.AreEqual("Kugou", result!.Source);
        Assert.AreEqual(85, result.MatchScore);
    }

    [TestMethod]
    public async Task PlayerNativeSource_PreferredOverHigherScore()
    {
        // 网易云客户端在播：本命来源（Netease）即使分数低于别家也被采纳——同源元数据天然对齐。
        // The NetEase client is playing: the native source (Netease) wins even with a lower score —
        // same-source metadata lines up naturally.
        var service = new LyricsService(
            PerSource,
            Total,
            new StubProvider("Netease", _ => Task.FromResult<LyricsResult?>(Hit("Netease", 70))),
            new StubProvider("Kugou", _ => Task.FromResult<LyricsResult?>(Hit("Kugou", 100))),
            new StubProvider("QQMusic", _ => Task.FromResult<LyricsResult?>(Hit("QQMusic", 70))));

        var result = await service.GetLyricsAsync(Request("cloudmusic.exe") with { NetEaseSongId = "42" }, CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.AreEqual("Netease", result!.Source);
    }

    [TestMethod]
    public async Task ExactNetEaseIdBeatsAQuickQQHitWithoutSMTCMetadata()
    {
        var native = new TaskCompletionSource<LyricsResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fallbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new LyricsService(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3),
            new StubProvider("QQMusic", _ =>
            {
                fallbackStarted.TrySetResult();
                return Task.FromResult<LyricsResult?>(Hit("QQMusic", 100));
            }),
            new StubProvider("Netease", _ => native.Task));
        var lookup = service.GetLyricsAsync(Request() with { NetEaseSongId = "42" }, CancellationToken.None);
        await fallbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsFalse(lookup.IsCompleted);
        native.SetResult(Hit("Netease"));
        Assert.AreEqual("Netease", (await lookup)?.Source);
    }

    [DataTestMethod]
    [DataRow("cloudmusic.exe", "NeteaseSearch", 100, 100, "NeteaseSearch")]
    [DataRow("163MUSIC.exe", "NeteaseSearch", 70, 85, "QQMusic")]
    [DataRow("163music.exe", "NeteaseSearch", 100, 100, "NeteaseSearch")]
    [DataRow("Kugou.exe", "Kugou", 100, 100, "Kugou")]
    [DataRow("KGMusic.exe", "Kugou", 70, 100, "QQMusic")]
    [DataRow("KGMusic.exe", "Kugou", 70, 85, "QQMusic")]
    public async Task NativeCatalogSearchPrefersVerifiedRecordings(string app, string nativeSource,
        int nativeScore, int otherScore, string expected)
    {
        var service = new LyricsService(
            new StubProvider("QQMusic", _ => Task.FromResult<LyricsResult?>(Hit("QQMusic", otherScore))),
            new StubProvider(nativeSource, _ => Task.FromResult<LyricsResult?>(Hit(nativeSource, nativeScore))));
        Assert.AreEqual(expected, (await service.GetLyricsAsync(Request(app), CancellationToken.None))?.Source);
    }

    [TestMethod]
    public async Task QqCannotJumpAheadOfUserFirstSourceWithEqualScore()
    {
        var service = new LyricsService(
            new StubProvider("Kugou", _ => Task.FromResult<LyricsResult?>(Hit("Kugou", 85))),
            new StubProvider("QQMusic", _ => Task.FromResult<LyricsResult?>(Hit("QQMusic", 85))));
        Assert.AreEqual("Kugou", (await service.GetLyricsAsync(Request(), CancellationToken.None))?.Source);
    }

    [TestMethod]
    public async Task NativeLineLyricsArePublishedWhileWordUpgradeIsStillPending()
    {
        var native = new LyricsResult("QQMusic", LyricsTextParser.Parse("[00:01.00]你好\n[00:03.00]再见"));
        var upgrade = new TaskCompletionSource<LyricsResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new LyricsService(
            new StubProvider("QQMusic", _ => Task.FromResult<LyricsResult?>(native)),
            new StubProvider("Kugou", _ => upgrade.Task));
        LyricsResult? preview = null;
        var lookup = service.GetLyricsAsync(Request("Tencent.QQMusic"), CancellationToken.None, result => preview = result);
        Assert.AreSame(native, preview);
        Assert.IsFalse(lookup.IsCompleted);
        upgrade.SetResult(null);
        Assert.AreSame(native, await lookup);
    }

    [TestMethod]
    public async Task GenericPlayerCanDisplayVerifiedFallbackWhileWaitingForFirstSource()
    {
        var preferred = new TaskCompletionSource<LyricsResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var verified = Hit("Kugou", 100);
        var preview = new TaskCompletionSource<LyricsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new LyricsService(
            new StubProvider("QQMusic", _ => preferred.Task),
            new StubProvider("Kugou", _ => Task.FromResult<LyricsResult?>(verified)));
        var lookup = service.GetLyricsAsync(Request("Spotify"), CancellationToken.None,
            result => preview.TrySetResult(result));
        try
        {
            Assert.AreSame(verified, await preview.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.IsFalse(lookup.IsCompleted);
        }
        finally
        {
            preferred.TrySetResult(Hit("QQMusic", 85));
        }
        Assert.AreSame(verified, await lookup);
    }

    [TestMethod]
    public async Task UnbeatableResultCancelsSlowLowerRankedLookup()
    {
        var best = new TaskCompletionSource<LyricsResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new TaskCompletionSource<LyricsResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken slowToken = default;
        var service = new LyricsService(
            new StubProvider("Kugou", _ => best.Task),
            new StubProvider("SodaMusic", token =>
            {
                slowToken = token;
                return slow.Task;
            }));
        var lookup = service.GetLyricsAsync(Request(), CancellationToken.None);
        best.SetResult(Hit("Kugou"));
        Assert.AreEqual("Kugou", (await lookup.WaitAsync(TimeSpan.FromSeconds(1)))?.Source);
        Assert.IsTrue(slowToken.IsCancellationRequested);
        slow.SetResult(null);
    }

    [TestMethod]
    public async Task ScoreTie_FallsBackToUserOrder()
    {
        // 两个 85 分持平：构造顺序即用户优先序，排在前面的 Kugou 赢。
        // Two 85-score ties: the construction order is the user's priority order, so the earlier Kugou wins.
        var service = new LyricsService(
            PerSource,
            Total,
            new StubProvider("Kugou", _ => Task.FromResult<LyricsResult?>(Hit("Kugou", 85))),
            new StubProvider("SodaMusic", _ => Task.FromResult<LyricsResult?>(Hit("SodaMusic", 85))));

        var result = await service.GetLyricsAsync(Request(), CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.AreEqual("Kugou", result!.Source);
    }

    [TestMethod]
    public async Task ConcurrentSources_AreAllAskedEvenWhenOneHits()
    {
        // 与串行链的本质区别：一次命中不再短路其余来源——采纳要看全部候选的分数。
        // The essential difference from the sequential chain: one hit no longer short-circuits the rest —
        // adoption needs every candidate's score.
        var asked = new List<string>();
        var service = new LyricsService(
            PerSource,
            Total,
            new StubProvider("Kugou", _ =>
            {
                lock (asked) { asked.Add("Kugou"); }
                return Task.FromResult<LyricsResult?>(Hit("Kugou", 70));
            }),
            new StubProvider("SodaMusic", _ =>
            {
                lock (asked) { asked.Add("SodaMusic"); }
                return Task.FromResult<LyricsResult?>(Hit("SodaMusic", 85));
            }));

        var result = await service.GetLyricsAsync(Request(), CancellationToken.None);

        Assert.AreEqual("SodaMusic", result!.Source);
        CollectionAssert.AreEquivalent(new[] { "Kugou", "SodaMusic" }, asked);
    }

    [TestMethod]
    public async Task HangingProviderIsAbandonedWithinItsOwnBudget()
    {
        var hang = new TaskCompletionSource<LyricsResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new LyricsService(
            PerSource,
            Total,
            new StubProvider("hanging", _ => hang.Task),
            new StubProvider("fallback", _ => Task.FromResult<LyricsResult?>(Hit("fallback", 70))));

        var result = await service.GetLyricsAsync(Request(), CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.AreEqual("fallback", result!.Source);
        hang.SetResult(null);
    }

    [TestMethod]
    public async Task AllHangingEndsWithinOneSourceBudgetNotTheSum()
    {
        // 并发的核心收益：全部挂起时墙钟 ≈ 单源预算，而不是串行链的预算累加。
        // The concurrency payoff: with every source hanging, wall time ≈ one source's budget, not the
        // sequential chain's summed budgets.
        var service = new LyricsService(
            PerSource,
            Total,
            new StubProvider("one", _ => new TaskCompletionSource<LyricsResult?>().Task),
            new StubProvider("two", _ => new TaskCompletionSource<LyricsResult?>().Task),
            new StubProvider("three", _ => new TaskCompletionSource<LyricsResult?>().Task));

        var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        var result = await service.GetLyricsAsync(Request(), CancellationToken.None);
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(startedAt);

        Assert.IsNull(result);
        Assert.IsTrue(elapsed < PerSource * 3, $"并发取词耗时 {elapsed.TotalMilliseconds:0} 毫秒，应接近单源预算而不是三倍。");
    }

    [TestMethod]
    public async Task FaultingProviderDoesNotBreakTheBatch()
    {
        var service = new LyricsService(
            PerSource,
            Total,
            new StubProvider("faulting", _ => throw new InvalidOperationException("boom")),
            new StubProvider("fallback", _ => Task.FromResult<LyricsResult?>(Hit("fallback", 70))));

        var result = await service.GetLyricsAsync(Request(), CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.AreEqual("fallback", result!.Source);
    }

    [TestMethod]
    public async Task CallerCancellationIsThrown()
    {
        var service = new LyricsService(
            PerSource,
            Total,
            new StubProvider("hanging", _ => new TaskCompletionSource<LyricsResult?>().Task));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsExceptionAsync<OperationCanceledException>(
            () => service.GetLyricsAsync(Request(), cancellation.Token));
    }

    [TestMethod]
    public void DefaultProviderOrderKeepsExactSourcesBeforeFuzzySearches()
    {
        var names = LyricsProviderFactory.CreateDefault().Select(provider => provider.SourceName).ToArray();

        CollectionAssert.AreEqual(
            LyricsSourceCatalog.DefaultOrder.ToArray(),
            names);
    }

    private sealed class StubProvider(
        string sourceName,
        Func<CancellationToken, Task<LyricsResult?>> handler) : ILyricsProvider
    {
        public string SourceName { get; } = sourceName;

        public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken) =>
            handler(cancellationToken);
    }
}
