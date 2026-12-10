using System.Text;
using AFMediaBar.Classes.Models;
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
        Assert.IsFalse(SodaShareLyrics.SamePlayback(snap,snap with {Title="Next song"}));
    }
}
