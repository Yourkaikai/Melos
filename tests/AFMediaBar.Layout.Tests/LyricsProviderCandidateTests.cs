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
    public void Bug648_KugouHashAllowsCommaSpacingButKeepsReleaseAndSingerChecks()
    {
        var song = new KugouSearchResult("My Soul, Your Beats!", ["Lia"], "My Soul, Your Beats!/Brave Song", null, 275000, "hash");
        var wrong = new[] {
            Krc("other", "My Soul,Your Beats!", "Other", 275000),
            Krc("tv", "My Soul,Your Beats! (TV Size)", "Lia", 94000),
            Krc("instrumental", "My Soul,Your Beats! (Instrumental)", "Lia", 275000)
        };
        Assert.IsNull(KugouLyricsProvider.SelectCandidate(song, wrong));
        Assert.AreEqual("original", KugouLyricsProvider.SelectCandidate(song, [.. wrong,
            Krc("short", "My Soul,Your Beats!", "Lia", 273000),
            Krc("original", "My Soul,Your Beats! (我的灵魂，你的节拍)", "Lia", 275000)])?.Id);
    }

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
    public void KugouHashLiveVarietyShowAllowsOmittedLiveSuffixWhileBlockingConflictsAndInstrumentals()
    {
        var varietyLive = new KugouSearchResult(
            "午夜前的十分钟 (Live)", ["苏运莹", "孟子坤"], "明日之子 第十三期", null, 243000, "B857744F791004D55D6967505DC7A502");

        var validKrc = Krc("89266636", "午夜前的十分钟", "苏运莹、孟子坤", 243000);
        var wrongDuration = Krc("wrong-dur", "午夜前的十分钟", "苏运莹、孟子坤", 309000);
        var singleArtist = Krc("wrong-singer", "午夜前的十分钟", "苏运莹", 243000);
        var conflictingEdition = Krc("dj-mix", "午夜前的十分钟 (DJ版)", "苏运莹、孟子坤", 243000);
        var conflictingTour = Krc("other-tour", "午夜前的十分钟 (Live in Beijing)", "苏运莹、孟子坤", 243000);
        var instrumentalKrc = Krc("inst-krc", "午夜前的十分钟 (伴奏)", "苏运莹、孟子坤", 243000);

        Assert.AreEqual("89266636", KugouLyricsProvider.SelectCandidate(varietyLive,
            [wrongDuration, singleArtist, conflictingEdition, conflictingTour, instrumentalKrc, validKrc])?.Id);
        Assert.IsNull(KugouLyricsProvider.SelectCandidate(varietyLive,
            [wrongDuration, singleArtist, conflictingEdition, conflictingTour, instrumentalKrc]));

        // Instrumental recording on a non-instrumental album must NEVER strip "(伴奏)" to accept vocal lyrics.
        var instrumentalTrack = new KugouSearchResult("春雪（伴奏）", ["张杰"], "单曲专辑", null, 200000, "hash-inst");
        Assert.IsNull(KugouLyricsProvider.SelectCandidate(instrumentalTrack, [Krc("vocal", "春雪", "张杰", 200000)]));

        // Studio recording without "(Live)" must NEVER accept a "(Live)" KRC candidate.
        var studioTrack = new KugouSearchResult("午夜前的十分钟", ["苏运莹", "孟子坤"], "专辑", null, 243000, "hash-studio");
        Assert.IsNull(KugouLyricsProvider.SelectCandidate(studioTrack, [Krc("live-krc", "午夜前的十分钟 (Live)", "苏运莹、孟子坤", 243000)]));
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

    [TestMethod]
    public void Bug1250_TryNextTimelineForTheSameRecording()
    {
        var request = new LyricsRequest("Song", "Artist", "Album", 216, null);
        var plain = Lrc("Song", "Artist", "Album", 216, "plain");
        plain.SyncedLyrics = null;
        foreach (var first in new[] { plain, Lrc("Song", "Artist", "Album", 216, "暂无歌词") })
        {
            var (result, _) = LrclibLyricsProvider.Select(request, [first, Lrc("Song", "Artist", "Album", 216.2, "expected")]);
            Assert.AreEqual("expected", result?.Document.Lines.First().Text);
        }
    }
}
