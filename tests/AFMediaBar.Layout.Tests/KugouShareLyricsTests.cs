using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class KugouShareLyricsTests
{
    private const string Hash = "02D3436CAF1E96BEE00EF53DC6D14269";

    [DataTestMethod]
    [DataRow("https://www.kugou.com/song/#hash="+Hash+"&album_id=123",true)]
    [DataRow("https://kugou.com/song?hash="+Hash,true)]
    [DataRow("http://www.kugou.com/song/#hash="+Hash,false)]
    [DataRow("https://www.kugou.com.invalid/song/#hash="+Hash,false)]
    [DataRow("https://fake@www.kugou.com/song/#hash="+Hash,false)]
    [DataRow("https://www.kugou.com:444/song/#hash="+Hash,false)]
    [DataRow("https://www.kugou.com/song/#hash="+Hash+"&hash="+Hash,false)]
    [DataRow("https://www.kugou.com/song/?hash="+Hash+"#hash="+Hash,false)]
    [DataRow("https://www.kugou.com/song/#%68ash="+Hash,false)]
    [DataRow("https://www.kugou.com/song/#hash="+Hash+"&next=http://invalid/",false)]
    [DataRow("https://www.kugou.com/songlist/#hash="+Hash,false)]
    [DataRow("https://t1.kugou.com/311Fhf2G1V2",false)]
    public void OfficialSongLinksOnly(string url, bool allowed)
    {
        Assert.AreEqual(allowed, KugouShareLyrics.TryGetHash(url, out var actual));
        Assert.AreEqual(allowed ? Hash : "", actual);
    }

    [TestMethod]
    public void LowercaseHashIsCanonicalized()
    {
        Assert.IsTrue(KugouShareLyrics.TryGetHash("https://www.kugou.com/song/#hash=" + Hash.ToLowerInvariant(),out var actual));
        Assert.AreEqual(Hash, actual);
    }

    [TestMethod]
    public void ImportRejectsNonKugouAndUnverifiedRecordings()
    {
        var playing = new LyricsRequest("Song (Studio)", "Singer", "Album", 186.3, null,
            SourceAppId: "KuGou.exe");
        Assert.IsTrue(KugouShareLyrics.MatchesRecording(playing, "song（Studio）", "Singer", 185300));
        Assert.IsFalse(KugouShareLyrics.MatchesRecording(playing, "Song (Live)", "Singer", 185300));
        Assert.IsFalse(KugouShareLyrics.MatchesRecording(playing, "Song (Studio)", "Another", 185300));
        Assert.IsFalse(KugouShareLyrics.MatchesRecording(playing, "Song (Studio)", "Singer", 183300));
        Assert.IsFalse(KugouShareLyrics.MatchesRecording(playing with { DurationSeconds = null }, "Song (Studio)", "Singer", 185300));
        Assert.IsTrue(KugouShareLyrics.MatchesRecording(playing with { SourceAppId = "kugou" }, "Song (Studio)", "Singer", 185300));
        Assert.IsTrue(KugouShareLyrics.MatchesRecording(playing with { SourceAppId = "kgmusic.exe" }, "Song (Studio)", "Singer", 185300));
        Assert.IsFalse(KugouShareLyrics.MatchesRecording(playing with { SourceAppId = "QQMusic.exe" }, "Song (Studio)", "Singer", 185300));
        Assert.IsFalse(KugouShareLyrics.MatchesRecording(playing with { SourceAppId = "FakeKuGou.exe" }, "Song (Studio)", "Singer", 185300));
    }
}
