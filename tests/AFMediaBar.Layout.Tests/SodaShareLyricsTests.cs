using System.Text;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class SodaShareLyricsTests
{
    private const string Id = "7531954496243927057";
    private const string Link = "https://music.douyin.com/qishui/share/track?track_id=" + Id;
    private const string Page = """
        <script>window.a={"audioWithLyricsOption":{"trackName":"Test (Studio)","artistName":"A / B","duration":100,"lyrics":{"sentences":[{"startMs":1000,"endMs":2000,"text":"one","words":[{"startMs":1000,"endMs":1500,"text":"one"}]},{"startMs":90000,"endMs":9007199254740991,"text":"two","words":[{"startMs":90000,"endMs":93000,"text":"two"}]}]}}};</script>
        """;

    [DataTestMethod]
    [DataRow(Link,true)]
    [DataRow("https://qishui.douyin.com/s/iX21ep91/",true)]
    [DataRow("http://music.douyin.com/qishui/share/track?track_id="+Id,false)]
    [DataRow("https://music.douyin.com.evil.test/qishui/share/track?track_id="+Id,false)]
    [DataRow("https://evil.test@music.douyin.com/qishui/share/track?track_id="+Id,false)]
    [DataRow("https://music.douyin.com:444/qishui/share/track?track_id="+Id,false)]
    [DataRow(Link+"&track_id="+Id,false)]
    [DataRow("https://qishui.douyin.com/s/not/path",false)]
    public void RestrictsShareUrls(string input,bool allowed) =>
        Assert.AreEqual(allowed,SodaShareLyrics.TryUrl(input,out _,out _));

    [TestMethod]
    public void PreservesWordTimingAndClampsSentinel()
    {
        var track=SodaShareLyrics.Parse(Encoding.UTF8.GetBytes(Page),Id);
        Assert.IsNotNull(track);
        Assert.AreEqual(LyricsSyncType.SyllableSynced,track.Lyrics.Document.SyncType);
        Assert.AreEqual(100d,track.Lyrics.Document.Lines[1].End);
        Assert.AreEqual(93d,track.Lyrics.Document.Lines[1].Words[0].End);
    }

    [TestMethod]
    public void RejectsUnknownRecordingAndExcerpt()
    {
        var raw=Page.Replace("\"duration\":100","\"duration\":100,\"offsetDuration\":12");
        Assert.IsNull(SodaShareLyrics.Parse(Encoding.UTF8.GetBytes(raw),Id));
        var track=SodaShareLyrics.Parse(Encoding.UTF8.GetBytes(Page),Id)!;
        var snap=MediaSnapshot.Disconnected with { IsConnected=true, SourceId="SodaMusic.exe", Title="Test（Studio）", Artist="B、A", Duration=100 };
        Assert.IsTrue(SodaShareLyrics.SameSong(snap,track));
        Assert.IsFalse(SodaShareLyrics.SameSong(snap with {Title="Test (Live)"},track));
        Assert.IsFalse(SodaShareLyrics.SameSong(snap with {Duration=30},track));
        Assert.IsFalse(SodaShareLyrics.SameSong(snap with {SourceId="QQMusic.exe"},track));
        Assert.IsFalse(SodaShareLyrics.SameSong(snap with {Title="Next song"}, track));
    }

    // BUG-109: a client row combines the artist links with commas, while the share page uses
    // slashes, ampersands and ideographic commas. All names must still match, including multiplicity.
    [DataTestMethod]
    [DataRow("A / B", true)]
    [DataRow("B / A", true)]
    [DataRow("A & B", true)]
    [DataRow("B/A", true)]
    [DataRow("A＆B", true)]
    [DataRow("B，A", true)]
    [DataRow("A、B", true)]
    [DataRow("B, A", true)]
    [DataRow("A", false)]
    [DataRow("A, C", false)]
    [DataRow("A / B / B", false)]
    [DataRow("A / B (Live)", false)]
    public void ClientAndShareMustCreditSamePerformers(string credits, bool expected)
    {
        var track = SodaShareLyrics.Parse(Encoding.UTF8.GetBytes(Page), Id)! with { Artist = credits };
        var playing = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "SodaMusic.exe", Title = track.Title, Artist = "A, B", Duration = track.Duration
        };
        Assert.AreEqual(expected, SodaShareLyrics.SameSong(playing, track));
        Assert.AreEqual(expected, SodaShareLyrics.SameSong(playing with { ArtistCredits = ["A", "B"] }, track));
    }

    [DataTestMethod]
    [DataRow("AC/DC", "AC & DC")]
    [DataRow("R&B", "R / B")]
    [DataRow("Smith, John", "John / Smith")]
    [DataRow("A, B", "A / B")]
    public void AClientLinkIsOneArtistEvenWhenTheNameContainsPunctuation(string name, string different)
    {
        var track = SodaShareLyrics.Parse(Encoding.UTF8.GetBytes(Page), Id)!;
        var playing = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "SodaMusic.exe", Title = track.Title, Duration = track.Duration,
            Artist = name, ArtistCredits = [name]
        };
        Assert.IsTrue(SodaShareLyrics.SameSong(playing, track with { Artist = name }));
        Assert.IsFalse(SodaShareLyrics.SameSong(playing, track with { Artist = different }));
    }

    [TestMethod]
    public void RepeatedClientPollKeepsTheOriginalArtistLinksWithoutExtraPublications()
    {
        using var provider = new SodaMusicMediaProvider();
        var published = new List<MediaSnapshot?>();
        provider.SnapshotChanged += (_, snapshot) => published.Add(snapshot);
        var row = new SodaClientReading("Test (Studio)", "A, B", 20, 100, false, ArtistCredits: ["A", "B"]);
        var now = DateTimeOffset.UnixEpoch;
        provider.Observe(row, now);
        provider.Observe(row with { ArtistCredits = ["A", "B"] }, now.AddSeconds(1));
        Assert.AreEqual(1, published.Count);
        var track = SodaShareLyrics.Parse(Encoding.UTF8.GetBytes(Page), Id)!;
        Assert.IsTrue(SodaShareLyrics.SameSong(published[0]!, track));
        provider.Observe(row with { ArtistCredits = ["A, B"] }, now.AddSeconds(2));
        Assert.AreEqual(2, published.Count);
        Assert.IsFalse(SodaShareLyrics.SameSong(published[1]!, track));
    }

    [TestMethod]
    public void SplitOnlyTheSeparatorBetweenDistinctPerformers()
    {
        var track = SodaShareLyrics.Parse(Encoding.UTF8.GetBytes(Page), Id)!;
        var playing = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "SodaMusic.exe", Title = track.Title, Duration = track.Duration,
            Artist = "AC/DC, Guest", ArtistCredits = ["AC/DC", "Guest"]
        };
        Assert.IsTrue(SodaShareLyrics.SameSong(playing, track with { Artist = "Guest / AC/DC" }));
        Assert.IsFalse(SodaShareLyrics.SameSong(playing, track with { Artist = "AC / DC / Guest" }));
        Assert.IsTrue(SodaShareLyrics.SameSong(
            playing with { Artist = "A, B", ArtistCredits = ["A", "B"] }, track with { Artist = "B/A" }));
    }

    [DataTestMethod]
    [DataRow("分享张杰的单曲《这里是神奇的赛尔号》https://qishui.douyin.com/s/iX21ep91/（@汽水音乐）", true, "https://qishui.douyin.com/s/iX21ep91/")]
    [DataRow("我在汽水音乐听《好歌》：" + Link + "。快来一起听！", true, Link)]
    [DataRow("先看介绍\n链接: https://qishui.douyin.com/s/iX21ep91/,\n复制打开汽水音乐", true, "https://qishui.douyin.com/s/iX21ep91/")]
    [DataRow("https://evil.test/?next=" + Link, false, "")]
    [DataRow("http://evil.test/?next=https://qishui.douyin.com/s/iX21ep91/", false, "")]
    public void ExtractsShareUrlFromChinesePromotionalCopyAndRejectsEmbeddedSpoof(string input, bool expected, string expectedUrl)
    {
        var ok = SodaShareLyrics.TryUrl(input, out var actual, out _);
        Assert.AreEqual(expected, ok);
        if (expected)
            Assert.AreEqual(expectedUrl, actual.AbsoluteUri);
    }

    [TestMethod]
    public void Bug1252_LongRecordingAndOneMillisecondDriftKeepWordCues()
    {
        var page = Page.Replace("\"duration\":100", "\"duration\":4200")
            .Replace("\"startMs\":1000,\"endMs\":1500", "\"startMs\":999,\"endMs\":2001");
        var result = SodaShareLyrics.Parse(Encoding.UTF8.GetBytes(page), Id);
        Assert.IsNotNull(result);
        var word = result.Lyrics.Document.Lines[0].Words.Single();
        Assert.AreEqual(1d, word.Start);
        Assert.AreEqual(2d, word.End);
        Assert.AreEqual("SodaShare:" + Id, result.Lyrics.TimingKey);
    }

    [TestMethod]
    public void Bug1253_PreserveUnicodeQueryAndSplitInvisibleDelimiters()
    {
        Assert.AreEqual(0, ShareLinkExtractor.ExtractHttpsCandidates("https://").Count);
        var raw = Link + "&from=测试";
        Assert.AreEqual(raw, ShareLinkExtractor.ExtractHttpsCandidates(raw).Single());
        Assert.AreEqual(Link, ShareLinkExtractor.ExtractHttpsCandidates("\u200B" + Link + "\uFEFF").Single());
    }
}
