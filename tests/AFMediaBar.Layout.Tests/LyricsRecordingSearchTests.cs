using System.Net.Http;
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
    [TestMethod]
    [DataRow("冬日 (Live)", "冬日", "冬日 (Live)", "冬日 (Live)", "A", 200000, MatchType.High)]
    [DataRow("冬日 (Live)", "冬日（现场）", "冬日 (Live)", "冬日", "A", 200500, MatchType.High)]
    [DataRow("冬日", "冬日", "冬日", "冬日 (Live)", "A", 200000, MatchType.NoMatch)]
    [DataRow("冬日 (Live)", "冬日", "冬日", "冬日 (Live)", "A", 200000, MatchType.NoMatch)]
    [DataRow("冬日 (Live)", "冬日", "冬日 (Live)", "冬日 (Live)", "B", 200000, MatchType.NoMatch)]
    [DataRow("冬日 (Live)", "冬日", "冬日 (Live)", "冬日 (Live)", "A", 201500, MatchType.NoMatch)]
    [DataRow("冬日 (Live)", "冬日", "冬日 (Live)", "冬日 (Live 2024)", "A", 200000, MatchType.NoMatch)]
    [DataRow("冬日 (Live)", "冬日", "冬日 (Live)", "夏日 (Live)", "A", 200000, MatchType.NoMatch)]
    [DataRow("冬日 (Live)", "冬日", "冬日 (Live)", "冬日 (Live) (Explicit)", "A", 200000, MatchType.NoMatch)]
    [DataRow("冬日 (Live)", "冬日", "冬日 (Live)", "冬日 (伴奏)", "A", 200000, MatchType.NoMatch)]
    public void Bug939_GenericLiveAlbumSuffixNeedsTwoLiveTitlesAndTheSameRecording(
        string title, string album, string otherTitle, string otherAlbum, string artist, int duration, MatchType expected)
    {
        var track = new TrackMetadata { Title = title, Artist = "A", Album = album, DurationMs = 200000 };
        var hit = new KugouSearchResult(otherTitle, [artist], otherAlbum, null, duration, "hash");
        Assert.AreEqual(expected, LyricsMatchPolicy.Evaluate(track, hit));
        track.DurationMs = null;
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, hit));
    }

    [TestMethod]
    public async Task Bug648_KugouPrioritizesSingerWithAlbumAndStopsAtTranslatedRelease()
    {
        const string album = "Charlotte Original Soundtrack";
        var track = new TrackMetadata { Title = "君の文字 (你的字)",
            Artist = "VISUAL ARTS/Key Sounds Label (キー・サウンズ・レーベル)/熊木杏里 (くまき あんり)",
            Album = album + " (夏洛特 原声带)", DurationMs = 355000 };
        var hit = new KugouSearchResult("君の文字", ["熊木杏里"], album, null, 355000, "hash");
        var queries = new List<string>();
        var result = await LyricsSearch.FindAsync(track, query =>
        {
            queries.Add(query);
            return Task.FromResult<List<ISearchResult>?>(queries.Count == 2 ? [hit] : []);
        }, MatchType.High, default);
        Assert.AreSame(hit, result);
        CollectionAssert.AreEqual(new[] { "君の文字 熊木杏里", "君の文字 熊木杏里 " + track.Album }, queries);
    }

    [TestMethod]
    public async Task Bug647_SoleSoundtrackVocalistRequiresBothLabelsSameReleaseAndCloseClock()
    {
        const string album = "Charlotte Original Soundtrack";
        const string labels = "VISUAL ARTS/Key Sounds Label (キー・サウンズ・レーベル)/";
        var track = new TrackMetadata { Title = "君の文字 (你的字)", Artist = labels + "熊木杏里 (くまき あんり)",
            Album = album + " (夏洛特 原声带)", DurationMs = 355000 };
        static NeteaseSearchResult Row(string title = "君の文字", string singer = "熊木杏里",
            string release = album, int ms = 355546) => new(title, [singer], release, null, ms, "1");
        var match = Row();
        var karaoke = Row("君の文字 (カラオケ)");
        var queries = new List<string>();
        var result = await LyricsSearch.FindAsync(track, q =>
        {
            queries.Add(q);
            return Task.FromResult<List<ISearchResult>?>(q == "君の文字 熊木杏里" ? [karaoke, match] : []);
        }, MatchType.High, default);
        Assert.AreEqual("君の文字 熊木杏里", queries.First());
        Assert.AreSame(match, result);
        Assert.AreEqual(MatchType.High, result?.MatchType);
        Assert.IsNull(LyricsSearch.SelectRecording(track, [match], MatchType.VeryHigh, out _));
        Assert.AreEqual(MatchType.High, LyricsMatchPolicy.Evaluate(track,
            new KugouSearchResult("君の文字", ["熊木杏里"], album, null, 355000, "hash")));
        foreach (var bad in new[] { karaoke, Row("君の文字 (Live)"), Row(release: ""), Row(release: "Compilation"),
            Row(ms: 356000), Row(singer: "Other") })
            Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, bad));
        track.Artist = "Artist A/Artist B/熊木杏里";
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, match));
        track.Artist = labels + "熊木杏里/Other";
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, match));
    }

    [TestMethod]
    public async Task Bug584_SharedSearchSendsCompactQueriesAndScoresTheOriginalRelease()
    {
        const string title = "合唱 (周年纪念版)";
        var singers = Enumerable.Range(1, 9).Select(i => $"歌手{i}").ToArray();
        var track = new TrackMetadata { Title = title, Artist = string.Join(" feat. ", singers), Album = title, DurationMs = 270000 };
        string[] separators = [" feat. "];
        ISearchResult[] correct =
        [
            new NeteaseSearchResult(title, singers, title, null, 270000, "100"),
            new KugouSearchResult(title, singers, title, null, 270000, "hash"),
            new QQMusicSearchResult(title, singers, title, null, 270000, "200", "mid")
        ];
        var wrong = new NeteaseSearchResult(title, [.. singers.Take(8), "替唱"], title, null, 270000, "999");
        foreach (var candidate in correct)
        {
            var queries = new List<string>();
            var hit = await LyricsSearch.FindAsync(track, q =>
            {
                queries.Add(q);
                return Task.FromResult<List<ISearchResult>?>([wrong, candidate]);
            }, MatchType.High, default, separators);
            Assert.AreSame(candidate, hit);
            Assert.AreEqual("合唱 歌手1", queries.Single());
        }
        Assert.AreEqual(title, track.Title);
        Assert.AreEqual(string.Join(" feat. ", singers), track.Artist);
    }

    [TestMethod]
    public async Task Bug535_QuotedChorusRequiresAllCreditsAndClockWithoutAlbum()
    {
        const string full = "隐喻 (我在等你读懂我的隐喻)";
        var track = new TrackMetadata { Title = full, Artist = "廖泽蓝、蘑菇鼠牙", DurationMs = 200000 };
        var correct = Song("隐喻", ["廖泽蓝", "蘑菇鼠牙"], "", 200985);
        var hit = await LyricsSearch.FindAsync(track, q => Task.FromResult<List<ISearchResult>?>(
            q == "隐喻 廖泽蓝" ? [correct] : []), MatchType.High, default);
        Assert.AreSame(correct, hit);
        Assert.AreEqual(MatchType.High, LyricsMatchPolicy.Evaluate(track, correct));
        Assert.AreEqual(full, track.Title);
        foreach (var other in new[] { Song("隐喻", ["廖泽蓝"]), Song("隐喻", ["廖泽蓝", "其他歌手"]),
            Song("隐喻", ["廖泽蓝", "蘑菇鼠牙"], "", 201500), Song("隐喻 (Live)", ["廖泽蓝", "蘑菇鼠牙"]) })
            Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, other));
        foreach (var title in new[] { "隐喻（唱出我的故事）", "隐喻 (隐喻演唱会现场)", "隐喻（我的隐喻伴奏）" })
        {
            track.Title = title;
            Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, correct));
        }
        track.Title = full;
        track.Artist = "廖泽蓝";
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, Song("隐喻", ["廖泽蓝"])));
    }

    private static QQMusicSearchResult Song(string title, string[] artists, string album = "Album", int ms = 200000) =>
        new(title, artists, album, null, ms, "1", "mid");

    [TestMethod]
    [DataRow("冬の花（冬之花）", "冬の花")]
    [DataRow("冬の花 (冬之花)", "冬の花")]
    [DataRow("冬の花【冬之花】", "冬の花")]
    [DataRow("티라미수 케익（提拉米苏蛋糕）", "티라미수 케익")]
    [DataRow("봄날 春日（春天）", "봄날 春日")]
    [DataRow("Группа крови（血型）", "Группа крови")]
    [DataRow("Катюша [喀秋莎]", "Катюша")]
    [DataRow("Катюша［喀秋莎］", "Катюша")]
    [DataRow("さよなら（再见，第2次！）", "さよなら")]
    [DataRow("비의 노래（雨之歌）", "비의 노래")]
    [DataRow("キセキ〔奇迹〕", "キセキ")]
    [DataRow("夜に駆ける「向夜晚奔去」", "夜に駆ける")]
    [DataRow("봄날　（ 春日 ）", "봄날")]
    [DataRow("Dernière danse（最后一支舞）", "Dernière danse")]
    [DataRow("Lemon（柠檬）", "Lemon")]
    public async Task Bug499_UsesTheOriginalTitleForSearchAndScoring(string display, string original)
    {
        var track = new TrackMetadata { Title = display, Artist = "A", Album = display, DurationMs = 240599 };
        var correct = Song(original, ["A"], original, 240599);
        var other = Song(original, ["A"], original, 244531);
        Assert.AreEqual(original, LyricsMatchPolicy.WithoutTitleTranslation(display));
        Assert.IsTrue(QQMusicDesktopCatalog.SameLabel(display, original, allowAlias: true));
        Assert.IsFalse(QQMusicDesktopCatalog.SameLabel(display, original, allowAlias: false));
        var hit = await LyricsSearch.FindAsync(track, query => Task.FromResult<List<ISearchResult>?>(
            query == $"{original} A" ? [other, correct] : []), MatchType.High, default);
        Assert.AreSame(correct, hit);
        Assert.AreEqual(display, track.Title);
    }

    [TestMethod]
    public void Bug499_MissingAlbumStillRequiresOriginalTitleAllCreditsAndCloseTiming()
    {
        var track = new TrackMetadata { Title = "冬の花（冬之花）", Artist = "宮本浩次", DurationMs = 240599 };
        var hit = Song("冬の花", ["宮本浩次"], "冬の花", 240599);
        Assert.AreEqual(MatchType.High, LyricsMatchPolicy.Evaluate(track, hit));
        Assert.IsNull(LyricsSearch.SelectRecording(track, [hit], MatchType.VeryHigh, out _));
        foreach (var rejected in new[] { Song("冬之花", ["宮本浩次"], "", 240599),
            Song("冬の花", ["Other"], "", 240599), Song("冬の花", ["宮本浩次"], "", 242099),
            Song("冬の花 (Live)", ["宮本浩次"], "", 240599), Song("冬の花（伴奏）", ["宮本浩次"], "", 240599) })
            Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, rejected));
        track.DurationMs = null;
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, hit));
    }

    [TestMethod]
    public void Bug499_PreserveExistingEnglishAliasAndRejectConflictingDisplayTitles()
    {
        Assert.AreEqual("冬の花", LyricsMatchPolicy.WithoutTitleTranslation("冬の花（Winter Flower）"));
        Assert.AreEqual("冬の花", LyricsMatchPolicy.WithoutTitleTranslation("冬の花（Зимний цветок）"));
        Assert.AreEqual("冬の花", LyricsMatchPolicy.WithoutTitleTranslation("冬の花（겨울 꽃）"));
        Assert.IsFalse(QQMusicDesktopCatalog.SameLabel("冬の花【冬之花】", "冬の花（春之花）", true));
        var track = new TrackMetadata { Title = "冬の花（冬之花）", Artist = "A", Album = "Album", DurationMs = 200000 };
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, Song("冬の花（春之花）", ["A"])));
        track.Title = "冬の花（副标题）（冬之花）";
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, Song("冬の花", ["A"])));
    }

    [TestMethod]
    [DataRow("冬の花（冬之花）（Live）")]
    [DataRow("冬の花 (Live)（冬之花）")]
    public void Bug499_TranslationCanMoveAroundAnEditionButCannotEraseIt(string display)
    {
        var track = new TrackMetadata { Title = display, Artist = "A", Album = "Album", DurationMs = 200000 };
        Assert.AreEqual(MatchType.Perfect, LyricsMatchPolicy.Evaluate(track, Song("冬の花 (Live)", ["A"])));
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, Song("冬の花", ["A"])));
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, Song("冬の花 (Remix)", ["A"])));
    }

    [TestMethod]
    public async Task Bug499_KanjiOnlySearchRequiresAdditionalAlbumEvidence()
    {
        var track = new TrackMetadata { Title = "打上花火（烟花）", Artist = "A", Album = "Single", DurationMs = 200000 };
        var song = Song("打上花火", ["A"], "Single");
        var hit = await LyricsSearch.FindAsync(track, query => Task.FromResult<List<ISearchResult>?>(
            query == "打上花火 A" ? [song] : []), MatchType.High, default);
        Assert.AreSame(song, hit);
        track.Album = "";
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, song));
    }

    [TestMethod]
    [DataRow("冬の花（现场）")]
    [DataRow("冬の花（钢琴伴奏）")]
    [DataRow("冬の花（Live）")]
    [DataRow("冬の花（Remix）")]
    [DataRow("Катюша（翻唱版）")]
    [DataRow("Катюша（钢琴伴奏）")]
    [DataRow("Катюша（Танец）")]
    [DataRow("Катюша（喀秋莎]")]
    [DataRow("оригинал（кавер）")]
    [DataRow("봄날（翻唱）")]
    [DataRow("冬の花（ライブ）")]
    [DataRow("冬の花（라이브）")]
    [DataRow("冬の花（ремикс）")]
    [DataRow("冬の花（合唱）")]
    [DataRow("봄날（加速）")]
    [DataRow("春日（冬之花）")]
    [DataRow("冬の花（2024）")]
    public void Bug499_KeepVersionNumbersEditionsAndSameScriptSubtitles(string display) =>
        Assert.AreEqual(display, LyricsMatchPolicy.WithoutTitleTranslation(display));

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
    public void BilingualKoreanChineseAlbumAndTitleMatchWithTightDurationWhileBlockingVersionMismatch()
    {
        // BUG-097: Bilingual Korean/Chinese title + album display suffixes must match primary catalog entries
        // when duration corroborates within 1500ms, while rejecting translation-only titles, live versions, and drift.
        var track = new TrackMetadata
        {
            Title = "티라미수 케익 (提拉米苏蛋糕)",
            Artist = "We Are The Night (위 아 더 나잇)",
            Album = "별, 불, 밤 이런 것들 (星,火,夜这些东西)",
            DurationMs = 190_000
        };
        var primary = Song("티라미수 케익", ["We Are The Night"], "별, 불, 밤 이런 것들", 190_000);
        Assert.IsTrue(LyricsMatchPolicy.Evaluate(track, primary) >= MatchType.High);

        // Must reject translation-only title, edition mismatch, and timing mismatch.
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track,
            Song("提拉米苏蛋糕", ["We Are The Night"], "별, 불, 밤 이런 것들", 190_000)));
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track,
            Song("티라미수 케익 (Live)", ["We Are The Night"], "별, 불, 밤 이런 것들", 190_000)));
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track,
            Song("티라미수 케익", ["We Are The Night"], "별, 불, 밤 이런 것들", 194_000)));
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

    [TestMethod]
    public async Task AStalledAlbumQueryCannotBlockTheNextRecordingSearch()
    {
        var track = new TrackMetadata { Title = "Song", Artist = "A", Album = "Album", DurationMs = 200000 };
        var expected = Song("Song", ["A"]);
        var stalled = new TaskCompletionSource<List<ISearchResult>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        try
        {
            var result = await LyricsSearch.FindAsync(track, query =>
            {
                calls.Add(query);
                return query == "Song A Album" ? stalled.Task : Task.FromResult<List<ISearchResult>?>([expected]);
            }, MatchType.High, default, hedgeDelay: TimeSpan.FromMilliseconds(40)).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.AreSame(expected, result);
            CollectionAssert.AreEqual(new[] { "Song A Album", "Song A" }, calls);
        }
        finally
        {
            stalled.TrySetException(new HttpRequestException("Late fault from the abandoned lookup"));
        }
    }

    [TestMethod]
    public async Task AThirdAliasCannotStartWhileBothSearchLanesArePending()
    {
        var track = new TrackMetadata
        {
            Title = "Song", Artist = "가수 (Elaine Kim)", Album = "Album", DurationMs = 200000
        };
        var expected = Song("Song", ["Elaine Kim"], "Album", 200000);
        var first = new TaskCompletionSource<List<ISearchResult>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<List<ISearchResult>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var running = LyricsSearch.FindAsync(track, _ =>
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
                return first.Task;
            if (call == 2)
            {
                secondStarted.TrySetResult();
                return second.Task;
            }
            return Task.FromResult<List<ISearchResult>?>([expected]);
        }, MatchType.High, default, hedgeDelay: TimeSpan.FromMilliseconds(30));

        try
        {
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
            await Task.Delay(150);
            Assert.AreEqual(2, Volatile.Read(ref calls));
            second.TrySetResult([]);
            Assert.AreSame(expected, await running.WaitAsync(TimeSpan.FromSeconds(1)));
            Assert.AreEqual(3, Volatile.Read(ref calls));
        }
        finally
        {
            first.TrySetResult([]);
            second.TrySetResult([]);
        }
    }

    [TestMethod]
    public async Task SlowExactReleaseCanStillWinAfterHedgeStarts()
    {
        var track = new TrackMetadata { Title = "Song", Artist = "A", Album = "Album", DurationMs = 200000 };
        var album = Song("Song", ["A"], "Album", 200000);
        var compilation = Song("Song", ["A"], "Compilation", 200000);
        var initial = new TaskCompletionSource<List<ISearchResult>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();

        var result = await LyricsSearch.FindAsync(track, query =>
        {
            calls.Add(query);
            if (query == "Song A Album")
                return initial.Task;
            initial.TrySetResult([album]); // Exact result arrives only after the hedge starts.
            return Task.FromResult<List<ISearchResult>?>([compilation]);
        }, MatchType.High, default, hedgeDelay: TimeSpan.FromMilliseconds(40)).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.AreSame(album, result);
        CollectionAssert.AreEqual(new[] { "Song A Album", "Song A" }, calls);
    }


    [TestMethod]
    public async Task AlbumMismatchDoesNotHideAnExactReleaseFromTheNextQuery()
    {
        var track = new TrackMetadata { Title = "Song", Artist = "A", Album = "Album", DurationMs = 200000 };
        var compilation = Song("Song", ["A"], "Compilation", 200000);
        var album = Song("Song", ["A"], "Album", 200200);
        Assert.AreEqual(MatchType.High, LyricsMatchPolicy.Evaluate(track, compilation));
        var match = await LyricsSearch.FindAsync(track,
            query => Task.FromResult<List<ISearchResult>?>(query == "Song A Album" ? [compilation] : [album]),
            MatchType.High, default);
        Assert.AreSame(album, match);
        var fallback = await LyricsSearch.FindAsync(track,
            query => Task.FromResult<List<ISearchResult>?>(query == "Song A Album" ? [compilation] : []),
            MatchType.High, default);
        Assert.AreSame(compilation, fallback);
    }


    [TestMethod]
    public async Task CatalogCanIndexTheReleaseOnlyUnderTheAlternateArtistSpelling()
    {
        var track = new TrackMetadata
        {
            Title = "Song", Artist = "김 (Elaine Kim)", Album = "Full Album", DurationMs = 200000
        };
        var expected = Song("Song", ["Elaine Kim"], "Full Album");
        var result = await LyricsSearch.FindAsync(track,
            query => Task.FromResult<List<ISearchResult>?>(query == "Song Elaine Kim Full Album" ? [expected] : []),
            MatchType.High, default);
        Assert.AreSame(expected, result);
    }

    [TestMethod]
    public void AnimeAndSoundtrackSuffixesMatchOriginalRecordingWithoutLooseningEditions()
    {
        var playerTrack = new TrackMetadata
        {
            Title = "这里是神奇的赛尔号-《赛尔号》动画插曲",
            Artist = "张杰",
            Album = "赛尔号 原声带 [FLAC] Disc 1",
            DurationMs = 202400
        };

        var qqOriginal = Song("这里是神奇的赛尔号", ["张杰"], "赛尔号之寻找凤凰神兽 动画电影原声带", 202000);
        var neteaseBracketed = Song("这里是神奇的赛尔号（《赛尔号》动画插曲）", ["张杰"], "赛尔号之雷伊与迈尔斯", 202395);
        var neteaseEnding = Song("这里是神奇的赛尔号（《赛尔号第12季：焰宇战神》动画片尾曲）", ["张杰"], "经典动漫歌曲合辑1", 202395);
        var liveTake = Song("这里是神奇的赛尔号 (2023我们的客栈现场)", ["张杰"], "", 202000);
        var instrumental = Song("这里是神奇的赛尔号（伴奏）", ["张杰"], "赛尔号之寻找凤凰神兽 动画电影原声带", 202000);
        var otherSinger = Song("这里是神奇的赛尔号", ["锦苏Jux"], "这里是神奇的赛尔号", 202000);

        Assert.AreEqual(MatchType.High, LyricsMatchPolicy.Evaluate(playerTrack, qqOriginal));
        Assert.AreEqual(MatchType.High, LyricsMatchPolicy.Evaluate(playerTrack, neteaseBracketed));
        Assert.AreEqual(MatchType.High, LyricsMatchPolicy.Evaluate(playerTrack, neteaseEnding));
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(playerTrack, liveTake));
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(playerTrack, instrumental));
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(playerTrack, otherSinger));

        // Explicit Live/Instrumental suffix after a soundtrack tag must still be preserved.
        var livePlayerTrack = new TrackMetadata
        {
            Title = "这里是神奇的赛尔号-《赛尔号》动画插曲 (Live)",
            Artist = "张杰",
            DurationMs = 202400
        };
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(livePlayerTrack, qqOriginal));
    }

    [TestMethod]
    public async Task DirtyLocalAlbumAndSlowFirstQueryStillFallBackToCleanAlbumFreeSearch()
    {
        var track = new TrackMetadata
        {
            Title = "这里是神奇的赛尔号-《赛尔号》动画插曲",
            Artist = "张杰",
            Album = "赛尔号 原声带 [FLAC] Disc 1",
            DurationMs = 202400
        };
        var expected = Song("这里是神奇的赛尔号", ["张杰"], "赛尔号之寻找凤凰神兽 动画电影原声带", 202000);
        var stalled = new TaskCompletionSource<List<ISearchResult>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();

        try
        {
            var result = await LyricsSearch.FindAsync(track, query =>
            {
                calls.Add(query);
                if (query.Contains("[FLAC]", StringComparison.Ordinal))
                    return stalled.Task;
                return Task.FromResult<List<ISearchResult>?>(query == "这里是神奇的赛尔号 张杰" ? [expected] : []);
            }, MatchType.High, default,
                hedgeDelay: TimeSpan.FromMilliseconds(35),
                searchBudget: TimeSpan.FromMilliseconds(250),
                fallbackBudget: TimeSpan.FromMilliseconds(250)).WaitAsync(TimeSpan.FromSeconds(2));

            Assert.AreSame(expected, result);
            Assert.IsTrue(calls.Count >= 2);
            Assert.AreEqual("这里是神奇的赛尔号 张杰", calls[1], "Second query must be the clean album-free fallback.");
        }
        finally
        {
            stalled.TrySetResult([]);
        }
    }

    [TestMethod]
    public async Task ExhaustedPrimarySearchBudgetStillRunsGuaranteedAlbumFreeFallbackWindow()
    {
        var track = new TrackMetadata
        {
            Title = "这里是神奇的赛尔号-《赛尔号》动画插曲",
            Artist = "张杰",
            Album = "赛尔号 原声带 [FLAC] Disc 1",
            DurationMs = 202400
        };
        var expected = Song("这里是神奇的赛尔号", ["张杰"], "赛尔号之寻找凤凰神兽 动画电影原声带", 202000);
        var stalled = new TaskCompletionSource<List<ISearchResult>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();

        try
        {
            // Force searchBudget to expire before hedgeDelay triggers so only the dirty-album query ran
            // during the primary window; the guaranteed album-free rescue window must still fire and hit.
            var result = await LyricsSearch.FindAsync(track, query =>
            {
                calls.Add(query);
                return query.Contains("[FLAC]", StringComparison.Ordinal)
                    ? stalled.Task
                    : Task.FromResult<List<ISearchResult>?>(query == "这里是神奇的赛尔号 张杰" ? [expected] : []);
            }, MatchType.High, default,
                hedgeDelay: TimeSpan.FromMilliseconds(400),
                searchBudget: TimeSpan.FromMilliseconds(45),
                fallbackBudget: TimeSpan.FromMilliseconds(500)).WaitAsync(TimeSpan.FromSeconds(2));

            Assert.AreSame(expected, result);
            CollectionAssert.Contains(calls, "这里是神奇的赛尔号 张杰");
        }
        finally
        {
            stalled.TrySetResult([]);
        }
    }


    [TestMethod]
    public async Task Bug1247_RescueUsesItsOwnLiveToken()
    {
        var track = new TrackMetadata { Title = "Song", Artist = "Singer", Album = "Album", DurationMs = 200000 };
        var expected = Song("Song", ["Singer"]);
        var result = await LyricsSearch.FindAsync(track, _ => throw new InvalidOperationException(), MatchType.High, default,
            hedgeDelay: TimeSpan.FromSeconds(1), searchBudget: TimeSpan.FromMilliseconds(65),
            cancelableSearch: async (query, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (query.Contains("Album")) await Task.Delay(Timeout.Infinite, token);
                return [expected];
            });
        Assert.AreSame(expected, result);
    }

    [TestMethod]
    public void Bug1248_LiveSingleAndProgrammeNeedIdenticalTitlesAndTightTiming()
    {
        var track = new TrackMetadata { Title = "冬日 (Live)", Album = "节目 第6期", Artist = "A", DurationMs = 200000 };
        Assert.AreEqual(MatchType.High, LyricsMatchPolicy.Evaluate(track, Song("冬日 (Live)", ["A"], "冬日 (Live)")));
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, Song("冬日", ["A"], "冬日 (Live)")));
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, Song("冬日 (Live)", ["A"], "冬日 (Live)", 202000)));
    }

    [TestMethod]
    public void Bug1249_ExcessiveMetadataIsRejectedAndInvisibleFormattingDoesNotChangeIdentity()
    {
        var track = new TrackMetadata { Title = "Song", Artist = "A", DurationMs = 200000 };
        Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, Song(new string('a', 2049), ["A"])));
        Assert.AreEqual("Song", LyricsMatchPolicy.NormalizeText("S\u200Bo\uFEFFng"));
        Assert.AreEqual("a b", AFMediaBar.Classes.Services.TrackText.Clean("\u2060a\r\nb\u200B"));
        Assert.AreEqual("👩‍💻", AFMediaBar.Classes.Services.TrackText.Clean("👩‍💻"));
    }
}
