using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using AFMediaBar.Classes.Services;
using QQ = Lyricify.Lyrics.Providers.Web.QQMusic;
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

    private sealed class Suggestions(params string[] mids) : HttpMessageHandler
    {
        internal List<string> Keys { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.AreEqual("c.y.qq.com", request.RequestUri!.Host);
            Keys.Add(Uri.UnescapeDataString(request.RequestUri.Query.Split("key=")[1]));
            var items = mids.Select(mid => new { mid, name = "Song", singer = "Singer" });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { code = 0, data = new { song = new { itemlist = items } } })
            });
        }
    }

    private static QQ.Song Detail(string mid, string title = "Song", string singer = "Singer",
        string release = "Studio", string albumMid = "cover123") => new()
    {
        Mid = mid, Id = "12345", Name = title, Title = title, Interval = 200,
        Singer = [new QQ.Singer { Name = singer, Title = singer }],
        Album = new QQ.Album { Name = release, Title = release, Mid = albumMid }
    };

    [TestMethod]
    public async Task Bug1374_SuggestionVerifiesTheReleaseOnceAndReusesItsAlbumMid()
    {
        using var suggestions = new Suggestions("track1", "track1");
        using var client = new HttpClient(suggestions);
        int loads = 0;
        var url = await OnlineArtworkService.FindSuggestedArtworkAsync(Request("Studio - EP"), client,
            (mid, _) => { loads++; return Task.FromResult<QQ.Song?>(Detail(mid)); }, default);
        CollectionAssert.AreEqual(new[] { "Song Singer" }, suggestions.Keys);
        Assert.AreEqual(1, loads);
        Assert.AreEqual("https://y.gtimg.cn/music/photo_new/T002R800x800M000cover123.jpg", url);
    }

    [TestMethod]
    [DataRow("Song (Live)", "Singer", "Studio", "track1", "cover")]
    [DataRow("Song", "Someone else", "Studio", "track1", "cover")]
    [DataRow("Song", "Singer", "Live", "track1", "cover")]
    [DataRow("Song", "Singer", "", "track1", "cover")]
    [DataRow("Song", "Singer", "Studio", "other", "cover")]
    [DataRow("Song", "Singer", "Studio", "track1", "bad/mid")]
    public async Task Bug1374_SuggestionAloneNeverSuppliesUnverifiedArtwork(
        string title, string singer, string album, string mid, string albumMid)
    {
        using var client = new HttpClient(new Suggestions("track1"));
        var url = await OnlineArtworkService.FindSuggestedArtworkAsync(Request("Studio"), client,
            (_, _) => Task.FromResult<QQ.Song?>(Detail(mid, title, singer, album, albumMid)), default);
        Assert.IsNull(url);
    }

    [TestMethod]
    public async Task Bug1374_NoArtistOrAmbiguousSuggestionsNeverChooseAnArbitraryCover()
    {
        using var suggestions = new Suggestions("a", "b", "../skip");
        using var client = new HttpClient(suggestions);
        var loads = new List<string>();
        Task<QQ.Song?> Load(string mid, CancellationToken token)
        {
            loads.Add(mid);
            return Task.FromResult<QQ.Song?>(Detail(mid, albumMid: "album" + mid));
        }
        var unknown = new TrackMetadata { Title = "Song", Artist = "" };
        Assert.IsNull(await OnlineArtworkService.FindSuggestedArtworkAsync(unknown, client, Load, default));
        Assert.AreEqual(0, suggestions.Keys.Count);
        Assert.IsNull(await OnlineArtworkService.FindSuggestedArtworkAsync(Request(null), client, Load, default));
        CollectionAssert.AreEqual(new[] { "a", "b" }, loads);
    }

    [TestMethod]
    public async Task Bug1374_ChangingTrackDuringDetailReadCancelsTheSuggestion()
    {
        using var client = new HttpClient(new Suggestions("a", "b"));
        using var source = new CancellationTokenSource();
        int loads = 0;
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
            OnlineArtworkService.FindSuggestedArtworkAsync(Request(null), client, (mid, _) =>
            {
                loads++;
                source.Cancel();
                return Task.FromResult<QQ.Song?>(Detail(mid));
            }, source.Token));
        Assert.AreEqual(1, loads);
    }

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
