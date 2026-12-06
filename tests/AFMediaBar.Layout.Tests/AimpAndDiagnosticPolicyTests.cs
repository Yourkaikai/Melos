using System.Text;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class AimpAndDiagnosticPolicyTests
{
    [TestMethod]
    public void AimpRemoteInfoParsesOfficialAimp540HeaderLayoutAtOffset40()
    {
        var buffer = new byte[AimpMediaProvider.RemoteMapSize];
        BitConverter.GetBytes(1).CopyTo(buffer, 4); // Active = true
        BitConverter.GetBytes(320u).CopyTo(buffer, 8); // BitRate
        BitConverter.GetBytes(2u).CopyTo(buffer, 12); // Channels
        BitConverter.GetBytes(266_500u).CopyTo(buffer, 16); // Duration ms
        BitConverter.GetBytes(42_000_000L).CopyTo(buffer, 20); // FileSize (INT64)
        BitConverter.GetBytes(5u).CopyTo(buffer, 28); // FileMark
        BitConverter.GetBytes(44_100u).CopyTo(buffer, 32); // SampleRate
        BitConverter.GetBytes(3u).CopyTo(buffer, 36); // TrackNumber

        const string album = "叶惠美";
        const string artist = "周杰伦";
        const string date = "2003";
        const string fileName = @"D:\Music\晴天.flac";
        const string genre = "Pop";
        const string title = "晴天";

        // Official AIMP 5.40 apiRemote.h: 6 length DWORDs at offsets 40..60, followed by 24 reserved bytes (64..87), strings at 88.
        BitConverter.GetBytes((uint)album.Length).CopyTo(buffer, 40);
        BitConverter.GetBytes((uint)artist.Length).CopyTo(buffer, 44);
        BitConverter.GetBytes((uint)date.Length).CopyTo(buffer, 48);
        BitConverter.GetBytes((uint)fileName.Length).CopyTo(buffer, 52);
        BitConverter.GetBytes((uint)genre.Length).CopyTo(buffer, 56);
        BitConverter.GetBytes((uint)title.Length).CopyTo(buffer, 60);

        var payload = Encoding.Unicode.GetBytes(album + artist + date + fileName + genre + title);
        payload.CopyTo(buffer, 88);

        Assert.IsTrue(AimpMediaProvider.TryParseRemoteFileInfo(buffer, out var info));
        Assert.IsTrue(info.Active);
        Assert.AreEqual(266_500u, info.DurationMilliseconds);
        Assert.AreEqual(album, info.Album);
        Assert.AreEqual(artist, info.Artist);
        Assert.AreEqual(fileName, info.FileName);
        Assert.AreEqual(title, info.Title);
    }

    [TestMethod]
    public void AimpRemoteInfoRejectsOverflowingOrReservedOffsetBuffers()
    {
        var buffer = new byte[AimpMediaProvider.RemoteMapSize];
        Assert.IsFalse(AimpMediaProvider.TryParseRemoteFileInfo(buffer, out _));

        // Data written only to the deprecated reserved region (offset 64) must not be misread as string lengths.
        BitConverter.GetBytes(2u).CopyTo(buffer, 64);
        Encoding.Unicode.GetBytes("晴天").CopyTo(buffer, 88);
        Assert.IsFalse(AimpMediaProvider.TryParseRemoteFileInfo(buffer, out _));

        // Out-of-bounds AlbumLength at official offset 40 must be rejected.
        BitConverter.GetBytes(9999u).CopyTo(buffer, 40);
        Assert.IsFalse(AimpMediaProvider.TryParseRemoteFileInfo(buffer, out _));
    }

    [TestMethod]
    public void LxMusicStatusJsonParsesPlayingPausedAndStoppedStates()
    {
        const string playingJson = """
            {
              "status": "playing",
              "name": "晴天",
              "singer": "周杰伦",
              "albumName": "叶惠美",
              "duration": 269.5,
              "progress": 42.25,
              "playbackRate": 1.0,
              "picUrl": "https://example.com/cover.jpg",
              "lyricLineText": "故事的小黄花",
              "lyricLineAllText": "故事的小黄花\nThe little yellow flower in the story"
            }
            """;

        Assert.IsTrue(LxMusicMediaProvider.TryParseStatusJson(playingJson, out var playing));
        Assert.IsTrue(playing.IsPlaying);
        Assert.IsFalse(playing.IsStopped);
        Assert.AreEqual("晴天", playing.Name);
        Assert.AreEqual("周杰伦", playing.Singer);
        Assert.AreEqual("叶惠美", playing.AlbumName);
        Assert.AreEqual(269.5, playing.DurationSeconds, 0.001);
        Assert.AreEqual(42.25, playing.ProgressSeconds, 0.001);
        Assert.AreEqual("故事的小黄花", playing.LyricLineText);
        Assert.AreEqual("故事的小黄花\nThe little yellow flower in the story", playing.LyricLineAllText);

        const string stoppedJson = """{"status":"stoped","name":"晴天","singer":"周杰伦"}""";
        Assert.IsTrue(LxMusicMediaProvider.TryParseStatusJson(stoppedJson, out var stopped));
        Assert.IsFalse(stopped.IsPlaying);
        Assert.IsTrue(stopped.IsStopped);

        Assert.IsFalse(LxMusicMediaProvider.TryParseStatusJson("not-json", out _));
    }

    [TestMethod]
    public void NetEaseWindowCaptionFallbackParsesTrackAndRejectsStaticTitles()
    {
        Assert.IsTrue(NetEaseMediaProvider.TryParseWindowCaption("晴天 - 周杰伦", out var title, out var artist));
        Assert.AreEqual("晴天", title);
        Assert.AreEqual("周杰伦", artist);

        Assert.IsTrue(NetEaseMediaProvider.TryParseWindowCaption("Yellow - Live - Coldplay", out var liveTitle, out var liveArtist));
        Assert.AreEqual("Yellow - Live", liveTitle);
        Assert.AreEqual("Coldplay", liveArtist);

        Assert.IsFalse(NetEaseMediaProvider.TryParseWindowCaption("网易云音乐", out _, out _));
        Assert.IsFalse(NetEaseMediaProvider.TryParseWindowCaption("NetEase Cloud Music", out _, out _));
        Assert.IsFalse(NetEaseMediaProvider.TryParseWindowCaption("", out _, out _));
    }

    [TestMethod]
    public void RunningPlayerDiagnosticDistinguishesAllFourStatesAndPopulatesSourceId()
    {
        var unconnected = RunningPlayerDiagnosticPolicy.Evaluate(
            runningProcessNames: ["cloudmusic", "foobar2000", "Spotify", "KuGou"],
            audioSessionProcessNames: ["cloudmusic"],
            activeSessionSourceIds: ["Spotify.exe"],
            discoveredSourceIds: ["Spotify.exe", "KuGou.exe"],
            filterSettings: SmtcSourceFilterSettings.Default,
            emptyTitleSessionSourceIds: ["KuGou.exe"]);

        Assert.AreEqual(3, unconnected.Count);
        // Active WASAPI audio session is prioritized first as PlayingWithoutSmtc.
        Assert.AreEqual("netease", unconnected[0].PlayerId);
        Assert.IsTrue(unconnected[0].HasAudioSession);
        Assert.IsFalse(unconnected[0].IsFilteredByAllowList);
        Assert.AreEqual(PlayerDiagnosticState.PlayingWithoutSmtc, unconnected[0].State);
        Assert.AreEqual("cloudmusic", unconnected[0].SourceId);
        Assert.AreEqual("Media.Diagnostic.Guide.NetEase", unconnected[0].GuideKey);

        // Connected session with empty title is NOT dropped and reports ConnectedEmptyTitle.
        Assert.AreEqual("kugou", unconnected[1].PlayerId);
        Assert.AreEqual(PlayerDiagnosticState.ConnectedEmptyTitle, unconnected[1].State);
        Assert.AreEqual("KuGou.exe", unconnected[1].SourceId);

        // Idle process with no active audio reports RunningWithoutSmtc.
        Assert.AreEqual("foobar2000", unconnected[2].PlayerId);
        Assert.IsFalse(unconnected[2].HasAudioSession);
        Assert.AreEqual(PlayerDiagnosticState.RunningWithoutSmtc, unconnected[2].State);
        Assert.AreEqual("Media.Diagnostic.Guide.Foobar2000", unconnected[2].GuideKey);

        // Filtered-out discovered player gets FilteredByAllowList + exact SourceId + allow-list guide.
        var filtered = RunningPlayerDiagnosticPolicy.Evaluate(
            runningProcessNames: ["QQMusic"],
            audioSessionProcessNames: ["QQMusic"],
            activeSessionSourceIds: [],
            discoveredSourceIds: ["Tencent.QQMusic"],
            filterSettings: new SmtcSourceFilterSettings(true, ["Spotify.exe"]));

        Assert.AreEqual(1, filtered.Count);
        Assert.IsTrue(filtered[0].IsFilteredByAllowList);
        Assert.AreEqual(PlayerDiagnosticState.FilteredByAllowList, filtered[0].State);
        Assert.AreEqual("Tencent.QQMusic", filtered[0].SourceId);
        Assert.AreEqual(RunningPlayerDiagnosticPolicy.FilteredByAllowListGuideKey, filtered[0].GuideKey);
    }
}
