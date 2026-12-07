using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// QQ 音乐红心新版多阶段曲目匹配引擎（查询瀑布、四维评分、版本守卫、中英歌手拆分、Stage 0 已喜欢直达与多通道回退）的单元测试。
/// Unit tests for the redesigned multi-stage QQ Music heart track matcher: query waterfall, four-dimension scoring,
/// edition guards, CJK/Latin artist tokenization, Stage 0 liked-cache direct hits, and multi-channel waterfall fallback.
/// </summary>
[TestClass]
public sealed class QQMusicFavoriteMatchTests
{
    [TestMethod]
    public void BuildSearchQueries_HeroExplicit_GeneratesRawAndCleanedQueries()
    {
        var queries = QQMusicTrackMatchScorer.BuildSearchQueries("Hero (Explicit)", "Charlie Puth");

        Assert.IsTrue(queries.Count >= 2);
        Assert.AreEqual("Hero (Explicit) Charlie Puth", queries[0]);
        CollectionAssert.Contains(queries.ToList(), "Hero Charlie Puth");
        CollectionAssert.Contains(queries.ToList(), "Hero");
    }

    [TestMethod]
    public void BuildSearchQueries_ShhMultiArtist_SplitsPrimarySecondaryAndPunctuation()
    {
        var queries = QQMusicTrackMatchScorer.BuildSearchQueries("Shh!", "Kian / Kristian Kostov");

        CollectionAssert.Contains(queries.ToList(), "Shh! Kian Kristian Kostov");
        CollectionAssert.Contains(queries.ToList(), "Shh! Kian");
        CollectionAssert.Contains(queries.ToList(), "Shh! Kristian Kostov");
        CollectionAssert.Contains(queries.ToList(), "Shh Kristian Kostov");
        CollectionAssert.Contains(queries.ToList(), "Shh Kian");
    }

    [TestMethod]
    public void BuildSearchQueries_LavenderHazePipeTags_PreservesAcousticAndAddsCleanCore()
    {
        var queries = QQMusicTrackMatchScorer.BuildSearchQueries(
            "Lavender Haze (Acoustic Version|Explicit)",
            "Taylor Swift");

        Assert.AreEqual("Lavender Haze (Acoustic Version|Explicit) Taylor Swift", queries[0]);
        CollectionAssert.Contains(queries.ToList(), "Lavender Haze Acoustic Taylor Swift");
        CollectionAssert.Contains(queries.ToList(), "Lavender Haze Taylor Swift");
    }

    [TestMethod]
    public void BuildSearchQueries_MixedCjkLatinArtist_DecomposesScriptBoundaryAndSecondary()
    {
        var queries = QQMusicTrackMatchScorer.BuildSearchQueries("日落供应商", "桃德李Todd Li/柳戈");

        CollectionAssert.Contains(queries.ToList(), "日落供应商 桃德李Todd Li 柳戈");
        CollectionAssert.Contains(queries.ToList(), "日落供应商 桃德李Todd Li");
        CollectionAssert.Contains(queries.ToList(), "日落供应商 桃德李");
        CollectionAssert.Contains(queries.ToList(), "日落供应商 Todd Li");
        CollectionAssert.Contains(queries.ToList(), "日落供应商 柳戈");
    }

    [TestMethod]
    public void SelectBest_HeroExplicit_PicksExplicitOverCleanAndRejectsLiveDjOtherArtists()
    {
        var candidates = new[]
        {
            new QQMusicTrackCandidate("mid-clean", 491665642, "Hero", ["Charlie Puth"], "Hero", 196_000, "Hero", SearchRank: 0),
            new QQMusicTrackCandidate("mid-explicit", 490832542, "Hero (Explicit)", ["Charlie Puth"], "Hero (Explicit)", 196_000, "Hero", SearchRank: 1),
            new QQMusicTrackCandidate("mid-live", 900001, "Hero (Live)", ["Charlie Puth"], "Live Session", 200_000, SearchRank: 2),
            new QQMusicTrackCandidate("mid-dj", 900002, "Hero (DJ版)", ["Charlie Puth"], "DJ Mix", 196_000, SearchRank: 3),
            new QQMusicTrackCandidate("mid-other", 107358579, "Hero", ["Cash Cash", "Christina Perri"], "Blood, Sweat & 3 Years", 197_000, SearchRank: 4),
        };

        var selection = QQMusicTrackMatchScorer.SelectBest(
            "Hero (Explicit)",
            "Charlie Puth",
            196.8,
            candidates,
            LyricsMatchStrictness.Balanced,
            playingFromQqMusic: true);

        Assert.IsFalse(selection.IsAmbiguous);
        Assert.IsNotNull(selection.Best);
        Assert.AreEqual("mid-explicit", selection.Best.Mid);
        Assert.AreEqual(QQMusicTrackMatchConfidence.Exact, selection.BestScore!.Confidence);
    }

    [TestMethod]
    public void SelectBest_HeroExplicit_FallsBackToUntaggedStudioHeroWhenOnlyCleanExists()
    {
        var candidates = new[]
        {
            new QQMusicTrackCandidate("mid-clean", 491665642, "Hero", ["Charlie Puth"], "Hero", 196_000, "Hero"),
            new QQMusicTrackCandidate("mid-dj", 900002, "Hero (DJ默涵版)", ["Charlie Puth"], "DJ", 196_000),
            new QQMusicTrackCandidate("mid-live", 900001, "Hero (Live)", ["Charlie Puth"], "Live", 196_000),
        };

        var selection = QQMusicTrackMatchScorer.SelectBest(
            "Hero (Explicit)",
            "Charlie Puth",
            196.8,
            candidates,
            LyricsMatchStrictness.Balanced,
            playingFromQqMusic: true);

        Assert.IsNotNull(selection.Best);
        Assert.AreEqual("mid-clean", selection.Best.Mid);
        Assert.IsTrue(selection.BestScore!.Confidence >= QQMusicTrackMatchConfidence.High);
    }

    [TestMethod]
    [DataRow("Kian / Kristian Kostov")]
    [DataRow("Kian/Kristian Kostov")]
    public void SelectBest_ShhMultiArtist_MatchesExactReversedAndSubsetWhileRejectingImpostors(string smtcArtist)
    {
        var impostors = new[]
        {
            new QQMusicTrackCandidate("mid-wrong-artist", 706818949, "Shh!", ["眸若星辰"], "Shh", 150_000),
            new QQMusicTrackCandidate("mid-kianskii", 370291221, "Shh (Explicit)", ["Iris Baby", "Kianskii"], "Shh (Explicit)", 219_000),
            new QQMusicTrackCandidate("mid-iu", 471398876, "Shh.. (Feat. 혜인(HYEIN))", ["IU", "HYEIN"], "The Winning", 226_000),
            new QQMusicTrackCandidate("mid-selin", 663010001, "SHH (嘘)", ["Selin（西琳）"], "SHH (嘘）", 181_000),
        };

        // 1) Exact match with both artists.
        var exactHit = new QQMusicTrackCandidate("mid-shh", 688493087, "Shh!", ["Kian", "Kristian Kostov"], "Shh!", 147_000);
        var exactSelection = QQMusicTrackMatchScorer.SelectBest(
            "Shh!", smtcArtist, 147.6, [.. impostors, exactHit], LyricsMatchStrictness.Balanced, playingFromQqMusic: true);
        Assert.IsNotNull(exactSelection.Best);
        Assert.AreEqual("mid-shh", exactSelection.Best.Mid);
        Assert.AreEqual(QQMusicTrackMatchConfidence.Exact, exactSelection.BestScore!.Confidence);

        // 2) Punctuation omitted + reversed artist order.
        var reversedHit = new QQMusicTrackCandidate("mid-shh-rev", 688493088, "Shh", ["Kristian Kostov", "Kian"], "Shh!", 147_000);
        var reversedSelection = QQMusicTrackMatchScorer.SelectBest(
            "Shh!", smtcArtist, 147.6, [.. impostors, reversedHit], LyricsMatchStrictness.Balanced, playingFromQqMusic: true);
        Assert.IsNotNull(reversedSelection.Best);
        Assert.AreEqual("mid-shh-rev", reversedSelection.Best.Mid);
        Assert.AreEqual(QQMusicTrackMatchConfidence.Exact, reversedSelection.BestScore!.Confidence);

        // 3) Single-artist catalog listing with exact title + close duration (<= 2.5s).
        var subsetHit = new QQMusicTrackCandidate("mid-shh-sub", 688493089, "Shh!", ["Kristian Kostov"], "Shh!", 147_000);
        var subsetSelection = QQMusicTrackMatchScorer.SelectBest(
            "Shh!", smtcArtist, 147.6, [.. impostors, subsetHit], LyricsMatchStrictness.Balanced, playingFromQqMusic: true);
        Assert.IsNotNull(subsetSelection.Best);
        Assert.AreEqual("mid-shh-sub", subsetSelection.Best.Mid);
        Assert.IsTrue(subsetSelection.BestScore!.Confidence >= QQMusicTrackMatchConfidence.High);

        // 4) Impostors alone MUST all be rejected!
        var impostorsOnly = QQMusicTrackMatchScorer.SelectBest(
            "Shh!", smtcArtist, 147.6, impostors, LyricsMatchStrictness.Balanced, playingFromQqMusic: true);
        Assert.IsNull(impostorsOnly.Best, "Different artists (including Kianskii substring trap) must never match Shh!");
    }

    [TestMethod]
    public void SelectBest_LavenderHazeAcousticExplicit_LocksOnAcousticAndRejectsStandardAndRemix()
    {
        var candidates = new[]
        {
            new QQMusicTrackCandidate("mid-std", 378883308, "Lavender Haze (Explicit)", ["Taylor Swift"], "Midnights", 202_000),
            new QQMusicTrackCandidate("mid-remix", 395598652, "Lavender Haze (Felix Jaehn Remix)", ["Taylor Swift", "Felix Jaehn"], "Remixes", 172_000),
            new QQMusicTrackCandidate("mid-acoustic", 403372668, "Lavender Haze (Acoustic)", ["Taylor Swift"], "Acoustic", 174_000),
            new QQMusicTrackCandidate("mid-acoustic-exp", 403372657, "Lavender Haze (Acoustic Version|Explicit)", ["Taylor Swift"], "Lavender Haze (Acoustic Version) [Explicit]", 174_000),
        };

        var selection = QQMusicTrackMatchScorer.SelectBest(
            "Lavender Haze (Acoustic Version|Explicit)",
            "Taylor Swift",
            174.4,
            candidates,
            LyricsMatchStrictness.Balanced,
            playingFromQqMusic: true);

        Assert.IsNotNull(selection.Best);
        Assert.AreEqual("mid-acoustic-exp", selection.Best.Mid);
        Assert.AreEqual(QQMusicTrackMatchConfidence.Exact, selection.BestScore!.Confidence);

        // Without the Acoustic|Explicit entry, plain Acoustic still matches while Standard & Remix remain rejected.
        var fallbackSelection = QQMusicTrackMatchScorer.SelectBest(
            "Lavender Haze (Acoustic Version|Explicit)",
            "Taylor Swift",
            174.4,
            candidates.Where(c => c.Mid != "mid-acoustic-exp"),
            LyricsMatchStrictness.Balanced,
            playingFromQqMusic: true);
        Assert.IsNotNull(fallbackSelection.Best);
        Assert.AreEqual("mid-acoustic", fallbackSelection.Best.Mid);

        // Without ANY acoustic candidate, Standard (202s) and Remix MUST be rejected.
        var noAcoustic = QQMusicTrackMatchScorer.SelectBest(
            "Lavender Haze (Acoustic Version|Explicit)",
            "Taylor Swift",
            174.4,
            [candidates[0], candidates[1]],
            LyricsMatchStrictness.Balanced,
            playingFromQqMusic: true);
        Assert.IsNull(noAcoustic.Best);
    }

    [TestMethod]
    public void SelectBest_SunsetSupplier_MatchesCjkLatinScriptSplitAndRejectsOtherSinger()
    {
        var wrongSinger = new QQMusicTrackCandidate("mid-wrong", 445553149, "日落供应商", ["李修同"], "日落供应商", 201_000);
        var cjkOnlyCredit = new QQMusicTrackCandidate("mid-cjk", 392219441, "日落供应商", ["桃德李", "柳戈"], "日落供应商", 202_000);
        var latinOnlyCredit = new QQMusicTrackCandidate("mid-latin", 392219442, "日落供应商", ["Todd Li", "柳戈"], "日落供应商", 202_000);
        var fullCredit = new QQMusicTrackCandidate("mid-full", 362760651, "日落供应商", ["桃德李Todd Li", "柳戈"], "日落供应商", 202_000);

        Assert.AreEqual("mid-full",
            QQMusicTrackMatchScorer.SelectBest("日落供应商", "桃德李Todd Li/柳戈", 202.7, [wrongSinger, fullCredit], playingFromQqMusic: true).Best?.Mid);
        Assert.AreEqual("mid-cjk",
            QQMusicTrackMatchScorer.SelectBest("日落供应商", "桃德李Todd Li/柳戈", 202.7, [wrongSinger, cjkOnlyCredit], playingFromQqMusic: true).Best?.Mid);
        Assert.AreEqual("mid-latin",
            QQMusicTrackMatchScorer.SelectBest("日落供应商", "桃德李Todd Li/柳戈", 202.7, [wrongSinger, latinOnlyCredit], playingFromQqMusic: true).Best?.Mid);
        Assert.IsNull(
            QQMusicTrackMatchScorer.SelectBest("日落供应商", "桃德李Todd Li/柳戈", 202.7, [wrongSinger], playingFromQqMusic: true).Best);
    }

    [TestMethod]
    public void ScoreCandidate_NaturalTitleWordsLikeLiveOrDjAreNotMisclassifiedAsEditions()
    {
        var liveForeverStudio = new QQMusicTrackCandidate("mid-oasis", 1001, "Live Forever", ["Oasis"], "Definitely Maybe", 276_000);
        var liveForeverConcert = new QQMusicTrackCandidate("mid-oasis-live", 1002, "Live Forever (Live at Maine Road)", ["Oasis"], "Live", 285_000);

        var studioSelection = QQMusicTrackMatchScorer.SelectBest(
            "Live Forever", "Oasis", 276.2, [liveForeverConcert, liveForeverStudio], playingFromQqMusic: true);
        Assert.AreEqual("mid-oasis", studioSelection.Best?.Mid);
        Assert.IsTrue(QQMusicTrackMatchScorer.ScoreCandidate("Live Forever", "Oasis", 276.2, liveForeverConcert).IsRejected);

        var usherStudio = new QQMusicTrackCandidate("mid-usher", 2001, "DJ Got Us Fallin' in Love", ["Usher", "Pitbull"], "Versus", 220_000);
        var usherDj = new QQMusicTrackCandidate("mid-usher-dj", 2002, "DJ Got Us Fallin' in Love (DJ版)", ["Usher", "Pitbull"], "DJ", 220_000);

        Assert.AreEqual("mid-usher",
            QQMusicTrackMatchScorer.SelectBest("DJ Got Us Fallin' in Love", "Usher / Pitbull", 220.4, [usherDj, usherStudio], playingFromQqMusic: true).Best?.Mid);
        Assert.IsTrue(QQMusicTrackMatchScorer.ScoreCandidate("DJ Got Us Fallin' in Love", "Usher / Pitbull", 220.4, usherDj).IsRejected);
    }

    [TestMethod]
    public void ScoreCandidate_NegativeSafety_RejectsWrongEditionsShortNearMissesAndExtremeDuration()
    {
        // Unrequested Cover / DJ / Remix / Instrumental / 伴奏 / Sped Up / Live MUST ALL be rejected.
        var badEditions = new[]
        {
            new QQMusicTrackCandidate("m1", 1, "Hero (Cover)", ["Charlie Puth"], null, 196_000),
            new QQMusicTrackCandidate("m2", 2, "Hero (翻唱)", ["Charlie Puth"], null, 196_000),
            new QQMusicTrackCandidate("m3", 3, "Hero (DJ版)", ["Charlie Puth"], null, 196_000),
            new QQMusicTrackCandidate("m4", 4, "Hero (DJ默涵版)", ["Charlie Puth"], null, 196_000),
            new QQMusicTrackCandidate("m5", 5, "Hero (Remix)", ["Charlie Puth"], null, 196_000),
            new QQMusicTrackCandidate("m6", 6, "Hero (伴奏)", ["Charlie Puth"], null, 196_000),
            new QQMusicTrackCandidate("m7", 7, "Hero (Instrumental)", ["Charlie Puth"], null, 196_000),
            new QQMusicTrackCandidate("m8", 8, "Hero (Sped Up)", ["Charlie Puth"], null, 165_000),
            new QQMusicTrackCandidate("m9", 9, "Hero (Live)", ["Charlie Puth"], null, 196_000),
            new QQMusicTrackCandidate("m10", 10, "Hero - DJ Remix", ["Charlie Puth"], null, 196_000),
        };

        foreach (var bad in badEditions)
        {
            var score = QQMusicTrackMatchScorer.ScoreCandidate("Hero (Explicit)", "Charlie Puth", 196.8, bad);
            Assert.IsTrue(score.IsRejected, $"Expected edition candidate '{bad.Title}' to be rejected, got {score.Reason}");
        }

        // Short title near-miss MUST be rejected ("Shh" != "She", "Hero" != "Zero").
        Assert.IsTrue(QQMusicTrackMatchScorer.ScoreCandidate(
            "Shh!", "Kian / Kristian Kostov", 147.6,
            new QQMusicTrackCandidate("m11", 11, "She", ["Kian", "Kristian Kostov"], null, 147_000)).IsRejected);
        Assert.IsTrue(QQMusicTrackMatchScorer.ScoreCandidate(
            "Hero", "Charlie Puth", 196.8,
            new QQMusicTrackCandidate("m12", 12, "Zero", ["Charlie Puth"], null, 196_000)).IsRejected);

        // Extreme duration mismatch (> 30s) MUST be rejected (e.g., 59s preview clip vs 196.8s full track).
        Assert.IsTrue(QQMusicTrackMatchScorer.ScoreCandidate(
            "Hero (Explicit)", "Charlie Puth", 196.8,
            new QQMusicTrackCandidate("m13", 13, "Hero (Explicit)", ["Charlie Puth"], null, 59_000)).IsRejected);

        // Empty query artist MUST be rejected (no title-only blind hearts).
        Assert.IsTrue(QQMusicTrackMatchScorer.ScoreCandidate(
            "Hero", "", 196.8,
            new QQMusicTrackCandidate("m14", 14, "Hero", ["Charlie Puth"], null, 196_000)).IsRejected);
    }

    [TestMethod]
    public void ScoreCandidate_TraditionalSimplifiedChineseAndLatinDiacriticsMatchCleanly()
    {
        var t2s = new QQMusicTrackCandidate("m1", 582737383, "Hi Fine Shyt", ["张天枢", "ZIK", "费奈尔兰德"], "Single", 180_000);
        var scoreT2S = QQMusicTrackMatchScorer.ScoreCandidate("Hi Fine Shyt", "张天枢/ZIK/費奈爾蘭德", 180.2, t2s);
        Assert.IsFalse(scoreT2S.IsRejected);
        Assert.AreEqual(QQMusicTrackMatchConfidence.Exact, scoreT2S.Confidence);

        var diacritic = new QQMusicTrackCandidate("m2", 306004197, "Not My Neighbour", ["Niko Walters", "Kiana Ledé"], "Single", 233_000);
        var scoreDiacritic = QQMusicTrackMatchScorer.ScoreCandidate("Not My Neighbour", "Niko Walters / Kiana Lede", 233.3, diacritic);
        Assert.IsFalse(scoreDiacritic.IsRejected);
        Assert.AreEqual(QQMusicTrackMatchConfidence.Exact, scoreDiacritic.Confidence);
    }

    [TestMethod]
    public void SelectBest_AmbiguousWhenUnknownDurationHasConflictingTiedRecordings_AndPrefersLikedSiblingWhenEquivalent()
    {
        // Unknown duration + two different-length studio cuts tied in score => ambiguous.
        var conflicting = new[]
        {
            new QQMusicTrackCandidate("mid-short", 1, "Same Song", ["Same Artist"], null, 180_000, SearchRank: 0),
            new QQMusicTrackCandidate("mid-long", 2, "Same Song", ["Same Artist"], null, 240_000, SearchRank: 1),
        };
        var ambiguous = QQMusicTrackMatchScorer.SelectBest("Same Song", "Same Artist", null, conflicting, playingFromQqMusic: true);
        Assert.IsTrue(ambiguous.IsAmbiguous);
        Assert.IsNull(ambiguous.Best);

        // Equivalent sibling releases (same 202s duration, different albums) => NOT ambiguous, and prefers already-liked MID!
        var siblings = new[]
        {
            new QQMusicTrackCandidate("mid-3am", 378883308, "Lavender Haze (Explicit)", ["Taylor Swift"], "Midnights (3am Edition)", 202_000, SearchRank: 0),
            new QQMusicTrackCandidate("mid-dawn", 413370144, "Lavender Haze (Explicit)", ["Taylor Swift"], "Midnights (Til Dawn)", 202_000, SearchRank: 1),
        };
        var preferred = QQMusicTrackMatchScorer.SelectBest(
            "Lavender Haze (Explicit)",
            "Taylor Swift",
            202.2,
            siblings,
            playingFromQqMusic: true,
            preferredLikedMids: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mid-dawn" });
        Assert.IsFalse(preferred.IsAmbiguous);
        Assert.AreEqual("mid-dawn", preferred.Best?.Mid);
    }

    [TestMethod]
    public void Stage0LikedCacheDirectMatch_HitsHeroAndShhDirectlyAndGuardsEditionsAndDuration()
    {
        var liked = new[]
        {
            new QQMusicFavoriteLikedTrack("mid-hero-live", 999, "Hero (Live)", "Charlie Puth", 196),
            new QQMusicFavoriteLikedTrack("mid-hero", 490832542, "Hero", "Charlie Puth", 196),
            new QQMusicFavoriteLikedTrack("mid-shh", 688493087, "Shh!", "Kian/Kristian Kostov", 147),
            new QQMusicFavoriteLikedTrack("mid-far-dur", 555, "Far Song", "Artist X", 300),
        };

        // Hero (Explicit) directly hits cached Hero (196s) while skipping Hero (Live).
        var heroHit = QQMusicFavoriteLikedAliasPolicy.FindDirectMatch(liked, "Hero (Explicit)", "Charlie Puth", 196.8);
        Assert.IsNotNull(heroHit);
        Assert.AreEqual("mid-hero", heroHit.Mid);

        // Shh! with spaced multi-artist directly hits cached Shh! (147s).
        var shhHit = QQMusicFavoriteLikedAliasPolicy.FindDirectMatch(liked, "Shh!", "Kian / Kristian Kostov", 147.6);
        Assert.IsNotNull(shhHit);
        Assert.AreEqual("mid-shh", shhHit.Mid);

        // Duration off by > 6s must NOT direct-hit Stage 0.
        Assert.IsNull(QQMusicFavoriteLikedAliasPolicy.FindDirectMatch(liked, "Far Song", "Artist X", 200.0));

        // Alias remap must also enforce edition guard (playing studio Hero must never remap to Hero (Live)).
        var liveOnly = new[] { new QQMusicFavoriteLikedTrack("mid-hero-live", 999, "Hero (Live)", "Charlie Puth", 196) };
        Assert.IsNull(QQMusicFavoriteLikedAliasPolicy.FindBestAlias(liveOnly, "Hero", "Charlie Puth", 196.8));
    }

    [TestMethod]
    public async Task CatalogSearcherWaterfall_EarlyExitsOnFirstExactAndFallsBackToSmartboxOnPrimaryBlip()
    {
        // 1) Early exit: Query 1 hits Exact on primary => only 1 primary call, 0 smartbox calls.
        var primaryCalls = 0;
        var smartboxCalls = 0;
        var heroReq = new LyricsRequest("Hero (Explicit)", "Charlie Puth", "", 196.8, null);

        var fastReport = await QQMusicCatalogSearcher.ExecuteWaterfallAsync(
            heroReq,
            playingFromQqMusic: true,
            preferredLikedMids: null,
            preferredLikedIds: null,
            primarySearch: (q, _) =>
            {
                primaryCalls++;
                return Task.FromResult<IReadOnlyList<QQMusicTrackCandidate>>(
                [
                    new QQMusicTrackCandidate("004SCahj43Pgug", 490832542, "Hero (Explicit)", ["Charlie Puth"], "Hero (Explicit)", 196_000, "Hero")
                ]);
            },
            secondarySearch: (_, _, _) =>
            {
                smartboxCalls++;
                return Task.FromResult<IReadOnlyList<QQMusicTrackCandidate>>([]);
            },
            fallbackSearch: null,
            CancellationToken.None);

        Assert.AreEqual(1, primaryCalls);
        Assert.AreEqual(0, smartboxCalls);
        Assert.AreEqual("004SCahj43Pgug", fastReport.Selection.Best?.Mid);
        Assert.AreEqual("musicu", fastReport.Channel);

        // 2) Primary blip (returns empty) => Smartbox hydrated fallback rescues "Shh!" via secondary artist query!
        var smartboxQueriesSeen = new List<string>();
        var shhReq = new LyricsRequest("Shh!", "Kian / Kristian Kostov", "", 147.6, null);

        var rescueReport = await QQMusicCatalogSearcher.ExecuteWaterfallAsync(
            shhReq,
            playingFromQqMusic: true,
            preferredLikedMids: null,
            preferredLikedIds: null,
            primarySearch: (_, _) => Task.FromResult<IReadOnlyList<QQMusicTrackCandidate>>([]),
            secondarySearch: (q, _, _) =>
            {
                smartboxQueriesSeen.Add(q);
                if (q.Contains("Kristian Kostov", StringComparison.OrdinalIgnoreCase) && !q.Contains("Kian", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult<IReadOnlyList<QQMusicTrackCandidate>>(
                    [
                        new QQMusicTrackCandidate("003mck7D4DdpSC", 688493087, "Shh!", ["Kian", "Kristian Kostov"], "Shh!", 147_000, "Shh!")
                    ]);
                }

                return Task.FromResult<IReadOnlyList<QQMusicTrackCandidate>>([]);
            },
            fallbackSearch: null,
            CancellationToken.None);

        Assert.IsNotNull(rescueReport.Selection.Best);
        Assert.AreEqual("003mck7D4DdpSC", rescueReport.Selection.Best.Mid);
        Assert.AreEqual("smartbox", rescueReport.Channel);
        Assert.IsTrue(smartboxQueriesSeen.Any(q => q.Equals("Shh! Kristian Kostov", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void CatalogSearcherParsers_FlattenGrpVariantsStripHtmlAndParseSmartboxAndSingleSong()
    {
        const string mobileJson = """
        {
          "code": 0,
          "req": {
            "code": 0,
            "data": {
              "body": {
                "item_song": [
                  {
                    "id": 490832542,
                    "mid": "004SCahj43Pgug",
                    "name": "Hero",
                    "title": "<em>Hero</em> (Explicit)",
                    "subtitle": "",
                    "interval": 196,
                    "singer": [{ "name": "Charlie Puth", "title": "<em>Charlie Puth</em>" }],
                    "album": { "name": "Hero (Explicit)" },
                    "grp": [
                      {
                        "id": 491665642,
                        "mid": "003U8ge43QjYjV",
                        "name": "Hero",
                        "title": "Hero",
                        "interval": 196,
                        "singer": [{ "name": "Charlie Puth" }],
                        "album": { "name": "Hero" }
                      }
                    ]
                  }
                ]
              }
            }
          }
        }
        """;

        using var mobileDoc = JsonDocument.Parse(mobileJson);
        var parsed = QQMusicCatalogSearcher.ParseMobileSearchCandidates(mobileDoc.RootElement);
        Assert.AreEqual(2, parsed.Count);
        Assert.AreEqual("004SCahj43Pgug", parsed[0].Mid);
        Assert.AreEqual("Hero (Explicit)", parsed[0].Title);
        Assert.AreEqual("Charlie Puth", parsed[0].Artists[0]);
        Assert.AreEqual(196_000, parsed[0].DurationMs);
        Assert.AreEqual("003U8ge43QjYjV", parsed[1].Mid);
        Assert.AreEqual("Hero", parsed[1].Title);

        const string smartboxJson = """
        {
          "code": 0,
          "data": {
            "song": {
              "itemlist": [
                { "id": "688493087", "mid": "003mck7D4DdpSC", "name": "Shh!", "singer": "Kristian Kostov" }
              ]
            }
          }
        }
        """;
        using var sbDoc = JsonDocument.Parse(smartboxJson);
        var suggestions = QQMusicCatalogSearcher.ParseSmartboxSuggestions(sbDoc.RootElement);
        Assert.AreEqual(1, suggestions.Count);
        Assert.AreEqual(("003mck7D4DdpSC", "Shh!", "Kristian Kostov"), suggestions[0]);

        const string singleJson = """
        {
          "code": 0,
          "data": [
            {
              "id": 688493087,
              "mid": "003mck7D4DdpSC",
              "name": "Shh!",
              "title": "Shh!",
              "interval": 147,
              "singer": [{ "name": "Kian" }, { "name": "Kristian Kostov" }],
              "album": { "name": "Shh!" }
            }
          ]
        }
        """;
        using var detailDoc = JsonDocument.Parse(singleJson);
        var hydrated = QQMusicCatalogSearcher.ParseSingleSongDetail(detailDoc.RootElement);
        Assert.IsNotNull(hydrated);
        Assert.AreEqual(688493087L, hydrated.Id);
        Assert.AreEqual("003mck7D4DdpSC", hydrated.Mid);
        CollectionAssert.AreEqual(new[] { "Kian", "Kristian Kostov" }, hydrated.Artists.ToList());
        Assert.AreEqual(147_000, hydrated.DurationMs);
    }
}
