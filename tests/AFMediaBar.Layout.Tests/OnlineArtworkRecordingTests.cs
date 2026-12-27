using AFMediaBar.Classes.Services;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Searchers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>离线验证在线补图的专辑匹配。 / Verifies fallback artwork album matching with synthetic catalogs.</summary>
[TestClass]
public sealed class OnlineArtworkRecordingTests
{
    private static TrackMetadata Request(string? album) => new() { Title = "Song", Artist = "Singer", Album = album };

    private static ISearchResult Candidate(string? album, bool netEase = false) =>
        netEase ? new NeteaseSearchResult("Song", ["Singer"], album ?? string.Empty, null, 200000, "101")
                : new QQMusicSearchResult("Song", ["Singer"], album ?? string.Empty, null, 200000, "101", "mid");

    private static Task<ISearchResult?> Search(TrackMetadata request, Func<string, Task<List<ISearchResult>?>> lookup,
        CancellationToken token = default) => OnlineArtworkService.FindArtworkAsync(request, lookup, token);

    [TestMethod]
    public async Task Bug1085_RejectsOtherPerformersAndLiveVariantsEvenWithoutAlbum()
    {
        var wrongArtist = new QQMusicSearchResult("Song", ["Other"], "", null, 200000, "102", "other");
        var wrongEdition = new QQMusicSearchResult("Song (Live)", ["Singer"], "", null, 200000, "103", "live");
        Assert.IsNull(await Search(Request(null), _ => Task.FromResult<List<ISearchResult>?>([wrongArtist, wrongEdition])));
    }

    [TestMethod]
    [DataRow("Live", "Studio", false)]
    [DataRow("Live", "Studio", true)]
    [DataRow("Studio", "Live", true)]
    [DataRow("Parachutes", "Live 2003", false)]
    [DataRow("Live 2003", "Live 2012", true)]
    [DataRow("Album", "Album (Live)", true)]
    [DataRow("Album (Clean)", "Album [Explicit]", false)]
    [DataRow("Album", "Album (Deluxe)", true)]
    [DataRow("Views", "Compilation", false)]
    public async Task Bug182_KnownConflictCannotSupplyACover(string album, string other, bool netEase)
    {
        var conflicting = Candidate(other, netEase);
        Assert.IsNull(await Search(Request(album), _ => Task.FromResult<List<ISearchResult>?>([conflicting])));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Bug182_ConflictingFirstPageStillChecksLaterQueries(bool netEase)
    {
        var calls = new List<string>();
        var expected = Candidate("Live", netEase);
        var actual = await Search(Request("Live"), query =>
        {
            calls.Add(query);
            return Task.FromResult<List<ISearchResult>?>(calls.Count == 1 ? [Candidate("Studio", netEase)] : [expected]);
        });
        Assert.AreSame(expected, actual);
        CollectionAssert.AreEqual(new[] { "Song Singer Live", "Song Singer" }, calls);
    }

    [TestMethod]
    [DataRow("门尼Ⅲ：贵族", "门尼 III : 贵族")]
    [DataRow("  《Ｌｉｖｅ  ２０１２》  ", "Live 2012")]
    [DataRow("Live 2012", "Live 2012 [Explicit]")]
    [DataRow("Album - Single", "Album")]
    [DataRow("星光", "星光 - EP")]
    [DataRow("별, 불, 밤 이런 것들 (星,火,夜这些东西)", "별, 불, 밤 이런 것들")]
    [DataRow("Unknown Album", "Album")]
    [DataRow("未知专辑", "Album")]
    [DataRow("?", "Album")]
    [DataRow("QQ音乐", "Album")]
    [DataRow("赛尔号 原声带 [FLAC] Disc 1", "赛尔号之寻找凤凰神兽 动画电影原声带")]
    [DataRow(null, "Album")]
    [DataRow("Album", null)]
    [DataRow("", "")]
    public async Task Bug182_FormattingAndMissingMetadataDoNotBlockOrdinarySearch(string? request, string? album)
    {
        var expected = Candidate(album);
        int calls = 0;
        var actual = await Search(Request(request), _ =>
        {
            calls++;
            return Task.FromResult<List<ISearchResult>?>([expected]);
        });
        Assert.AreSame(expected, actual);
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    [DataRow("Live", "Live")]
    [DataRow("《Live 2012》", "Live 2012")]
    [DataRow("门尼Ⅲ：贵族", "门尼 III : 贵族")]
    public async Task Bug182_PreferKnownReleaseWhenThePageAlsoHasAnUnlabelledCopy(string request, string album)
    {
        var target = Candidate(album);
        var match = await Search(Request(request), _ => Task.FromResult<List<ISearchResult>?>(
            [Candidate("Studio"), Candidate(null), target]));
        Assert.AreSame(target, match);
    }

    [TestMethod]
    [DataRow("Live", "Studio", null, false)]
    [DataRow("Live", "Studio", "", false)]
    [DataRow("Live", "", "Studio", false)]
    [DataRow("Live", "Studio", "Live", true)]
    [DataRow("Live", "Live", "Studio", true)]
    [DataRow("Live", null, null, true)]
    [DataRow(null, "Studio", "Live", true)]
    [DataRow("Album [Clean]", "Album (Explicit)", null, false)]
    public void Bug182_CheckReleaseAgainWhenReadingCatalogDetails(string? request, string? name, string? title, bool expected)
    {
        Assert.AreEqual(expected, RecordingAlbum.From(request).Accepts(name, title));
    }

    [TestMethod]
    public async Task Bug182_TitleOnlyLookupAndCancellationKeepExistingBehavior()
    {
        var titleOnly = new TrackMetadata { Title = "Song" };
        var expected = Candidate("Studio");
        Assert.AreSame(expected, await Search(titleOnly, _ => Task.FromResult<List<ISearchResult>?>([expected])));

        using var cts = new CancellationTokenSource();
        int calls = 0;
        try
        {
            await Search(Request("Live"), _ =>
            {
                calls++;
                cts.Cancel();
                return Task.FromResult<List<ISearchResult>?>([Candidate("Studio")]);
            }, cts.Token);
            Assert.Fail("Cancelled artwork lookup must not return another recording.");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Assert.AreEqual(1, calls);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Bug182_WhenACopyHasNoAlbumUseItOnlyIfNothingBetterResolvesTheConflict(bool secondPageMatches)
    {
        var fallback = Candidate(null);
        var exact = Candidate("Live");
        int calls = 0;
        var match = await Search(Request("Live"), _ =>
        {
            calls++;
            return Task.FromResult<List<ISearchResult>?>(calls == 1 ? [Candidate("Studio"), fallback] :
                secondPageMatches ? [exact] : []);
        });
        Assert.AreSame(secondPageMatches ? exact : fallback, match);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task Bug182_SameAlbumAloneCannotOverrideADifferentPerformer()
    {
        var expected = Candidate(null);
        var other = new QQMusicSearchResult("Song", ["Other"], "Live", null, 200000, "102", "other");
        var actual = await Search(Request("Live"), _ => Task.FromResult<List<ISearchResult>?>([other, expected]));
        Assert.AreSame(expected, actual);
    }
}
