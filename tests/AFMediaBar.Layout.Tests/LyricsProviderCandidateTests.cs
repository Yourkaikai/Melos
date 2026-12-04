using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Lyricify.Lyrics.Providers.Web.Kugou;
using Lyricify.Lyrics.Providers.Web.LRCLIB;
using Lyricify.Lyrics.Searchers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class LyricsProviderCandidateTests
{
    [TestMethod]
    public void KugouLyricDurationsAreMillisecondsAndCreditsMustMatchTheSongHash()
    {
        var song = new KugouSearchResult("Song", ["Artist"], "Album", null, 216000, "hash");
        var candidates = new[] {
            Krc("short", "Song", "Artist", 193000),
            Krc("other singer", "Song", "Cover artist", 216000),
            Krc("other recording", "Song (Live)", "Artist", 216000),
            Krc("near", "Song", "Artist", 216135),
            Krc("closest", "Song", "Artist", 216032)
        };
        Assert.AreEqual("closest", KugouLyricsProvider.SelectCandidate(song, candidates)?.Id);
        Assert.IsNull(KugouLyricsProvider.SelectCandidate(song, candidates.Take(3)));
    }

    [TestMethod]
    public void KugouHashCanCarryALyricWithTheLiveSuffixOmitted()
    {
        var concert = new KugouSearchResult("Yellow (Live)", ["Coldplay"], "Live 2012 (Explicit)", null, 411000, "hash");
        var candidates = new[] {
            Krc("studio", "Yellow", "Coldplay", 266000),
            Krc("other tour", "Yellow (Live in Paris)", "Coldplay", 412000),
            Krc("concert", "Yellow", "Coldplay", 412000)
        };
        Assert.AreEqual("concert", KugouLyricsProvider.SelectCandidate(concert, candidates)?.Id);
    }

    [TestMethod]
    public void LrclibRechecksRecordingBeforeReadingSyncedText()
    {
        var request = new LyricsRequest("Song", "Artist", "Album", 216, null);
        var items = new[] {
            Lrc("Song", "Other", "Album", 216, "wrong singer"),
            Lrc("Song", "Artist", "Live 2012", 216, "wrong concert"),
            Lrc("Song", "Artist", "Album", 213, "earlier edition"),
            Lrc("Song", "Artist", "Album", 216.03, "expected")
        };
        items[^1].Id = 12345;
        var found = LrclibLyricsProvider.Select(request, items).Result;
        Assert.AreEqual("expected", found?.Document.Lines[0].Text);
        Assert.AreEqual("LRCLIB:12345", found!.TimingKey);
        Assert.IsTrue(found!.MatchScore < LyricsAdoptionPolicy.QQMusicImmediateThreshold);
        Assert.IsNull(LrclibLyricsProvider.Select(request, items.Take(2)).Result);
    }

    [TestMethod]
    public void LrclibWithUnknownDurationKeepsUntimedCandidatesInTheAmbiguityCheck()
    {
        var request = new LyricsRequest("Song", "Artist", "", null, null);
        var untimed = Lrc("Song", "Artist", "", 310, "plain");
        untimed.SyncedLyrics = null;
        var (result, stopSearch) = LrclibLyricsProvider.Select(request,
            [untimed, Lrc("Song", "Artist", "", 220, "short recording")]);
        Assert.IsNull(result);
        Assert.IsTrue(stopSearch);
    }

    [TestMethod]
    public void LrclibConfirmedInstrumentalDoesNotFallBackToVocalLyrics()
    {
        var request = new LyricsRequest("Song", "Artist", "Instrumentals", 216, null);
        var instrumental = Lrc("Song", "Artist", "Instrumentals", 216, "placeholder");
        instrumental.Instrumental = true;
        var (result, stopSearch) = LrclibLyricsProvider.Select(request,
            [Lrc("Song", "Artist", "Album", 216, "vocal"), instrumental]);
        Assert.IsNull(result);
        Assert.IsTrue(stopSearch);
    }

    private static SearchLyricsResponse.Candidate Krc(string id, string title, string artist, int ms) =>
        new() { Id = id, AccessKey = "key", Song = title, Singer = artist, Duration = ms };

    private static SearchResultItem Lrc(string title, string artist, string album, double seconds, string text) =>
        new() { TrackName = title, ArtistName = artist, AlbumName = album, Duration = seconds,
            SyncedLyrics = $"[00:01.00]{text}" };
}
