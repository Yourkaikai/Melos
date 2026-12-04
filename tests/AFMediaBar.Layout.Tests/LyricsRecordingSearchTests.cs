using AFMediaBar.Classes.Services.Lyrics;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MatchType = Lyricify.Lyrics.Searchers.Helpers.CompareHelper.MatchType;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class LyricsRecordingSearchTests
{
    private static QQMusicSearchResult Song(string title, string[] artists, string album = "Album", int ms = 200000) =>
        new(title, artists, album, null, ms, "1", "mid");

    [TestMethod]
    [DataRow("春雪", "春雪 (Live)")]
    [DataRow("春雪 (Live)", "春雪")]
    [DataRow("春雪（伴奏）", "春雪")]
    [DataRow("春雪", "春雪 (Acoustic)")]
    [DataRow("Song (Live at Wembley)", "Song (Live at Glastonbury)")]
    [DataRow("Song (Radio Edit)", "Song (Extended Mix)")]
    [DataRow("电灯胆 (Live at Unreleased Studio 999)", "电灯胆")]
    [DataRow("ふ･れ･ん･ど･し･た･い", "ふれんどしたい")]
    public void EditionAndDistinctiveTitleCharactersSurviveEveryQuery(string expected, string found)
    {
        var track = new TrackMetadata { Title = expected, Artist = "A", Album = "Album", DurationMs = 200000 };
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, Song(found, ["A"])));
    }

    [TestMethod]
    public async Task SelectsTheRecordingEvenWhenTheFirstHitIsAnotherVersion()
    {
        var track = new TrackMetadata { Title = "Yellow (Live)", Artist = "Coldplay", Album = "Live 2012", DurationMs = 412000 };
        var studio = Song("Yellow", ["Coldplay"], "Parachutes", 266000);
        var concert = Song("Yellow - Live", ["Coldplay"], "Live 2012", 412000);
        var match = await LyricsSearch.FindAsync(track,
            _ => Task.FromResult<List<ISearchResult>?>([studio, concert]), MatchType.Perfect, default);
        Assert.AreSame(concert, match);
        Assert.AreEqual(MatchType.Perfect, match!.MatchType);
    }

    [TestMethod]
    [DataRow("Yellow", "Parachutes", "Yellow", "Live 2003", false)]
    [DataRow("Yellow", "", "Yellow", "Live 2003", false)]
    [DataRow("Yellow", "Live 2012", "Yellow", "Live 2003", false)]
    [DataRow("Yellow", "Parachutes", "Yellow", "Instrumentals", false)]
    [DataRow("Yellow (Live)", "Live 2012", "Yellow", "Live 2012", true)]
    [DataRow("Yellow (Live at an invented venue)", "Live 2012", "Yellow", "Live 2012", false)]
    [DataRow("春雪（伴奏）", "原声伴奏", "春雪", "原声伴奏", true)]
    [DataRow("Yellow", "Parachutes", "Yellow (Live)", "Parachutes", false)]
    public void AlbumCanIdentifyTheEditionWhenCatalogTitlesAreIdentical(
        string title, string album, string foundTitle, string foundAlbum, bool accepted)
    {
        var track = new TrackMetadata { Title = title, Artist = "A", Album = album, DurationMs = 266000 };
        Assert.AreEqual(accepted, LyricsMatchPolicy.Evaluate(track, Song(foundTitle, ["A"], foundAlbum, 266000)) >= MatchType.High);
    }

    [TestMethod]
    [DataRow("Yellow (Live 2012)", "Live 2012", "Yellow (Live)", "Live 2012", true)]
    [DataRow("Yellow - Live 2012", "Coldplay - Live 2012", "Yellow (Live)", "Coldplay - Live 2012", true)]
    [DataRow("Yellow (Live 2003)", "Live 2012", "Yellow (Live)", "Live 2012", false)]
    [DataRow("Yellow (Live at Wembley)", "Live 2012", "Yellow (Live)", "Live 2012", false)]
    [DataRow("Yellow (Live 2012)", "Live 2012", "Yellow (Live 2003)", "Live 2012", false)]
    [DataRow("Yellow (Live 2012)", "Live 2012", "Yellow (Live)", "Live 2003", false)]
    [DataRow("Yellow (Live 2012)", "Live 2012", "Yellow", "Live 2012", false)]
    [DataRow("Yellow (Live 2012)", "", "Yellow (Live)", "Live 2012", false)]
    public void NamedConcertTitleAndGenericLiveTitleNeedTheSameReleaseWithoutPlayerTiming(
        string title, string album, string foundTitle, string foundAlbum, bool accepted)
    {
        var track = new TrackMetadata { Title = title, Artist = "Coldplay", Album = album };
        var catalog = new NeteaseSearchResult(foundTitle, ["Coldplay"], foundAlbum, null, 411973, "26830942");
        Assert.AreEqual(accepted ? MatchType.Perfect : MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, catalog));
    }

    [TestMethod]
    [DataRow("Live 2012", "Live 2012 (Explicit)", 412000, MatchType.High)]
    [DataRow("Live 2012 [Explicit]", "Live 2012", 412000, MatchType.High)]
    [DataRow("Live 2012", "Live 2012 [Explicit]", 0, MatchType.NoMatch)]
    [DataRow("Live 2012", "Live 2012 (Explicit)", 414000, MatchType.NoMatch)]
    [DataRow("Live 2012", "Live 2003 (Explicit)", 412000, MatchType.NoMatch)]
    [DataRow("Live 2012 (Clean)", "Live 2012 (Explicit)", 412000, MatchType.NoMatch)]
    [DataRow("Album (Explicit)", "Album [Clean]", 412000, MatchType.NoMatch)]
    public void UnspecifiedExplicitRatingNeedsTheSameReleaseAndTimingAndIsCappedAtBalanced(
        string album, string catalogAlbum, int playerMs, MatchType expected)
    {
        var track = new TrackMetadata { Title = "Yellow (Live)", Artist = "Coldplay", Album = album, DurationMs = playerMs };
        var catalog = new KugouSearchResult("Yellow (Live)", ["Coldplay"], catalogAlbum, null,
            411000, "747cb017eec8c9d391dcc1bde02af2e2");
        Assert.AreEqual(expected, LyricsMatchPolicy.Evaluate(track, catalog));
        Assert.IsNull(LyricsSearch.SelectRecording(track, [catalog], MatchType.VeryHigh, out _));
    }

    [TestMethod]
    public async Task IdenticalKeywordsAreNotSentAgainForAnIncorrectDuration()
    {
        var track = new TrackMetadata { Title = "Song", Artist = "Singer", DurationMs = 74000 };
        var calls = new List<string>();
        var match = await LyricsSearch.FindAsync(track, query =>
        {
            calls.Add(query);
            return Task.FromResult<List<ISearchResult>?>([Song("Song", ["Singer"])]);
        }, MatchType.High, default);
        Assert.IsNull(match);
        CollectionAssert.AreEqual(new[] { "Song Singer" }, calls);
    }

    [TestMethod]
    public async Task UnlabelledRecordingsWithDifferentTimelinesNeedPlayerEvidence()
    {
        var track = new TrackMetadata { Title = "Song", Artist = "A", Album = "Album" };
        var shorter = Song("Song", ["A"], "Album", 210000);
        var longer = Song("Song", ["A"], "Album", 270000);
        var calls = 0;
        Task<List<ISearchResult>?> Search(string _) =>
            Task.FromResult<List<ISearchResult>?>(++calls == 1 ? [longer, shorter] : [longer]);
        Assert.IsNull(await LyricsSearch.FindAsync(track, Search, MatchType.High, default));
        Assert.AreEqual(1, calls);
        track.DurationMs = 210100;
        Assert.AreSame(shorter, LyricsSearch.SelectRecording(track, [longer, shorter], MatchType.High, out var ambiguous));
        Assert.IsFalse(ambiguous);
    }

    [TestMethod]
    public async Task StrictAndExactDoNotAcceptABalancedReleaseOnBroaderQueries()
    {
        var track = new TrackMetadata { Title = "Song", Artist = "일레인(Elaine Kim)", Album = "Album", DurationMs = 200000 };
        var otherRelease = Song("Song", ["Elaine Kim"], "Compilation");
        foreach (var minimum in new[] { MatchType.VeryHigh, MatchType.Perfect, MatchType.High })
        {
            var match = await LyricsSearch.FindAsync(track,
                query => Task.FromResult<List<ISearchResult>?>(query == "Song Elaine Kim" ? [otherRelease] : []),
                minimum, default);
            if (minimum == MatchType.High)
                Assert.AreEqual(MatchType.High, match?.MatchType);
            else
                Assert.IsNull(match);
        }
    }

    [TestMethod]
    public void PerformanceCreditsCanMoveBetweenTitleAndArtistWithoutLosingAnyone()
    {
        var track = new TrackMetadata { Title = "Song (feat. Guest)", Artist = "일레인 (Elaine Kim) + A", DurationMs = 200000 };
        string[] separators = [" + "];
        Assert.AreEqual(MatchType.Perfect,
            LyricsMatchPolicy.Evaluate(track, Song("Song", ["A", "Guest", "Elaine Kim"]), separators));
        Assert.AreEqual(MatchType.NoMatch,
            LyricsMatchPolicy.Evaluate(track, Song("Song", ["Guest", "A", "Another Singer"]), separators));
        Assert.AreEqual(MatchType.NoMatch,
            LyricsMatchPolicy.Evaluate(track, Song("Song (feat. A)", ["Elaine Kim"]), separators));
        Assert.AreEqual(MatchType.NoMatch,
            LyricsMatchPolicy.Evaluate(track, Song("Song (feat. Other)", ["A", "Elaine Kim"]), separators));
    }

    [TestMethod]
    public void TranslationUsesAlbumAndDurationAndFullWidthSearchesRetainMiddleDots()
    {
        var track = new TrackMetadata { Title = "假贵族（The Guilt）", Artist = "门尼", Album = "门尼Ⅲ：贵族", DurationMs = 220250 };
        var catalog = Song("假贵族", ["門尼"], "门尼Ⅲ：贵族", 220000);
        Assert.AreEqual(MatchType.Perfect, LyricsMatchPolicy.Evaluate(track, catalog));
        track.Album = null;
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, catalog));
        track.Title = "ふ･れ･ん･ど･し･た･い";
        Assert.AreEqual(MatchType.Perfect, LyricsMatchPolicy.Evaluate(track,
            Song("ふ・れ・ん・ど・し・た・い", ["门尼"], "", 220000)));
    }

    [TestMethod]
    public async Task CancelDuringSearchReturnsWithoutStartingAnotherQuery()
    {
        using var cancellation = new CancellationTokenSource();
        var pending = new TaskCompletionSource<List<ISearchResult>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var task = LyricsSearch.FindAsync(new TrackMetadata { Title = "Song", Artist = "A", Album = "Album" },
            _ => { calls++; return pending.Task; }, MatchType.High, cancellation.Token);
        cancellation.Cancel();
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.Fail("Expected cancellation.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally { pending.SetResult([]); }
        Assert.AreEqual(1, calls);
    }
}
