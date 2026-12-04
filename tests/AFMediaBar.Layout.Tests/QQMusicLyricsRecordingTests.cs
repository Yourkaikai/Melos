using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Lyricify.Lyrics.Searchers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QQMusicLyricsRecordingTests
{
    private static readonly LyricsRequest Request =
        new("假贵族（The Guilt）", "门尼", "门尼Ⅲ：贵族", 220.25, null);

    [TestMethod]
    [DataRow("假贵族(The Guilt)", "门尼", "门尼Ⅲ：贵族", 220, true)]
    [DataRow("假贵族（The Guilt） (Live)", "门尼", "门尼Ⅲ：贵族", 220, false)]
    [DataRow("假贵族（The Guilt）", "半凡", "门尼Ⅲ：贵族", 220, false)]
    [DataRow("假贵族（The Guilt）", "门尼", "现场版", 220, false)]
    [DataRow("假贵族（The Guilt）", "门尼", "门尼Ⅲ：贵族", 193, false)]
    public void NativeMatchKeepsRecordingIdentity(
        string title, string artist, string album, int seconds, bool expected)
    {
        var candidate = new QQMusicSearchResult(title, [artist], album, null, seconds * 1000, "1", "mid");
        Assert.AreEqual(expected, QQMusicCatalogLookup.MatchesRecording(Request, candidate));
    }

    [TestMethod]
    public void NativeMatchHandlesMissingTimelineAndAllCreditedSingers()
    {
        var candidate = new QQMusicSearchResult("Song", ["A", "B"], "Album", null, 220000, "1", "mid");
        var request = new LyricsRequest("Song", "A、B", "", null, null);
        Assert.IsTrue(QQMusicCatalogLookup.MatchesRecording(request, candidate));
        Assert.IsFalse(QQMusicCatalogLookup.MatchesRecording(request with { Artist = "A" }, candidate));
        Assert.IsFalse(QQMusicCatalogLookup.MatchesRecording(request with { DurationSeconds = 200.6 }, candidate));
    }
}
