using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Media;
using Evidence = AFMediaBar.Classes.Services.MyPlayerGoAudio.Evidence;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class MyPlayerGoAudioTests
{
    [TestMethod]
    public void Process32FirstWPreservesTheWholeExecutableName()
    {
        // Without Unicode marshaling the name read from PROCESSENTRY32W was just the first letter.
        var entry = typeof(MyPlayerGoAudio).GetNestedType("ProcessEntry", System.Reflection.BindingFlags.NonPublic);
        Assert.IsNotNull(entry);
        Assert.AreEqual(System.Runtime.InteropServices.CharSet.Unicode, entry.StructLayoutAttribute?.CharSet);
        Assert.AreEqual(IntPtr.Size == 8 ? 568 : 556, System.Runtime.InteropServices.Marshal.SizeOf(entry));
    }

    [TestMethod]
    public void OnlyExactDesktopIdentitiesAndMainPipesAreAllowed()
    {
        foreach (var id in new[] { "WhiteBr1ck.MyPlayerGO", "myplayergo.EXE", @"C:\Player\MyPlayerGO.exe" })
            Assert.IsTrue(MyPlayerGoAudio.IsSource(id));
        foreach (var id in new[] { null, "mpv.exe", "WhiteBr1ck.MyPlayerGO.Web", "notMyPlayerGO.exe", "https://example/myplayergo.exe" })
            Assert.IsFalse(MyPlayerGoAudio.IsSource(id));
        foreach (var name in new[] { "myplayergo-mpv-34", "myplayergo-mpv-34-1", "myplayergo-mpv-34-204" })
            Assert.IsTrue(MyPlayerGoAudio.IsPlaybackPipe(name, 34));
        foreach (var name in new[] { "myplayergo-mpv-345-1", "myplayergo-thumbs-34-1", "myplayergo-mpv-34-0",
                     "myplayergo-mpv-34--1", "myplayergo-mpv-34-9.exe", "mpv" })
            Assert.IsFalse(MyPlayerGoAudio.IsPlaybackPipe(name, 34));
    }

    [TestMethod]
    public void MusicTypeAloneCannotBeTrustedAndIpcOverridesTags()
    {
        Assert.IsFalse(MyPlayerGoAudio.Accept(Evidence.Unavailable, MediaPlaybackType.Music, null, "  "));
        Assert.IsTrue(MyPlayerGoAudio.Accept(Evidence.Unavailable, MediaPlaybackType.Music, "Singer", null));
        Assert.IsTrue(MyPlayerGoAudio.Accept(Evidence.Unavailable, MediaPlaybackType.Music, null, "Album"));
        Assert.IsFalse(MyPlayerGoAudio.Accept(Evidence.Unavailable, null, "Singer", "Album"));
        Assert.IsTrue(MyPlayerGoAudio.Accept(Evidence.Audio, null, null, null));
        Assert.IsFalse(MyPlayerGoAudio.Accept(Evidence.Rejected, MediaPlaybackType.Music, "Singer", "Album"));
        Assert.IsFalse(MyPlayerGoAudio.Accept(Evidence.Unknown, MediaPlaybackType.Music, "Singer", "Album"));
        Assert.IsFalse(MyPlayerGoAudio.Accept(Evidence.Audio, MediaPlaybackType.Video, "Singer", "Album"));
        Assert.IsFalse(MyPlayerGoAudio.Accept(Evidence.Audio, MediaPlaybackType.Image, "Singer", "Album"));
    }

    [TestMethod]
    [DataRow("""[{"type":"audio"}]""", true)]
    [DataRow("""[{"type":"audio"},{"type":"video","albumart":true}]""", true)]
    [DataRow("""[{"type":"video","image":true},{"type":"sub"},{"type":"audio"}]""", true)]
    [DataRow("""[{"type":"audio"},{"type":"video","selected":false}]""", false)]
    [DataRow("""[{"type":"audio"},{"type":"video","image":false}]""", false)]
    [DataRow("""[{"type":"audio"},{"type":"video","albumart":"true"}]""", false)]
    [DataRow("""[{"type":"video","albumart":true}]""", false)]
    [DataRow("""[{"type":"audio"},{}]""", false)]
    [DataRow("[]", false)]
    [DataRow("null", false)]
    public void OnlyAudioWithOptionalStaticCoverIsAccepted(string tracks, bool expected)
    {
        using var doc = JsonDocument.Parse(tracks);
        Assert.AreEqual(expected, MyPlayerGoAudio.AudioTracks(doc.RootElement));
    }

    [TestMethod]
    [DataRow("没有歌手", "没有歌手", true)]
    [DataRow("没有歌手", "其他内容", false)]
    [DataRow("不相关", "不相关", false)]
    [DataRow("单曲_名.flac", "单曲_名.flac", true)]
    [DataRow("单曲_名.tak", "单曲_名.tak", true)]
    public async Task ReadOnlyRequestsRejectUnrelatedOrChangingSongs(string first, string last, bool expected)
    {
        string pipe = $"melos-test-{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        var connected = server.WaitForConnectionAsync(token);
        await client.ConnectAsync(token);
        await connected;
        var result = MyPlayerGoAudio.ReadAsync(client, "单曲 名", token);
        using var reader = new StreamReader(server, leaveOpen: true);
        int request = 0;
        foreach (string key in new[] { "media-title", "metadata/by-key/title", "track-list", "media-title" })
        {
            using var json = JsonDocument.Parse((await reader.ReadLineAsync(token))!);
            var root = json.RootElement;
            var command = root.GetProperty("command");
            Assert.AreEqual(++request, root.GetProperty("request_id").GetInt32());
            Assert.AreEqual(2, command.GetArrayLength());
            Assert.AreEqual("get_property", command[0].GetString());
            Assert.AreEqual(key, command[1].GetString());
        }
        string tag = first == "没有歌手" ? "单曲 名" : "";
        string reply = $$"""
            {"event":"client-message"}
            {"request_id":1,"error":"success","data":"{{first}}"}
            {"request_id":2,"error":"success","data":"{{tag}}"}
            {"request_id":3,"error":"success","data":[{"type":"audio"}]}
            {"request_id":4,"error":"success","data":"{{last}}"}

            """;
        if (first.EndsWith(".tak", StringComparison.Ordinal))
            reply = string.Concat(Enumerable.Repeat("{\"event\":\"client-message\"}\n", 3000)) + reply;
        var data = Encoding.UTF8.GetBytes(reply);
        await server.WriteAsync(data.AsMemory(0, 43), token);
        await server.WriteAsync(data.AsMemory(43), token);
        Assert.AreEqual(expected, await result);
    }

    [TestMethod]
    public async Task CancellationAndExplicitVideoNeverProbe()
    {
        Assert.IsFalse(await MyPlayerGoAudio.IsMusicAsync("WhiteBr1ck.MyPlayerGO", MediaPlaybackType.Video, "Movie", "Artist", null));
        Assert.IsFalse(await MyPlayerGoAudio.IsMusicAsync("WhiteBr1ck.MyPlayerGO", MediaPlaybackType.Music, "Song", "Singer", null, new CancellationToken(true)));
        Assert.IsFalse(await MyPlayerGoAudio.IsMusicAsync("mpv.exe", MediaPlaybackType.Music, "Song", "Singer", null));
    }

    private sealed class Responses(string lines) : MemoryStream(Encoding.UTF8.GetBytes(lines))
    {
        internal string Commands = "";
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            Commands = Encoding.UTF8.GetString(buffer.Span);
            return ValueTask.CompletedTask;
        }
    }

    [TestMethod]
    [DataRow("Song", "audio", "Singer", "Album", "", true)]
    [DataRow("Next", "audio", "Singer", "Album", "", false)]
    [DataRow("Song", "video", "Singer", "Album", "", false)]
    [DataRow("Song", "audio", "Another singer", "Album", "", false)]
    [DataRow("Song", "audio", "Singer", "Other album", "", false)]
    [DataRow("Song", "audio", "Singer", "Album", "start-file", false)]
    public async Task EmbeddedTagsOnlyReachVerifiedCurrentAudio(string last, string type, string artist, string album,
        string transition, bool expectLyrics)
    {
        using var stream = new Responses($$"""
            {"request_id":1,"error":"success","data":"Song"}
            {"request_id":2,"error":"success","data":{"TITLE":"Song","artist":"{{artist}}","album":"{{album}}","unsyncedlyrics":"untimed","lyrics-eng":"[00:01.00]甲\n[00:02.25]乙"} }
            {"event":"{{transition}}"}
            {"request_id":3,"error":"success","data":[{"type":"{{type}}"}]}
            {"request_id":4,"error":"success","data":"{{last}}"}

            """);
        LyricsResult? result = null;
        var request = new LyricsRequest("Song", "Singer", "Album", 120, null, SourceAppId: "MyPlayerGO.exe");
        await MyPlayerGoAudio.ReadAsync(stream, request.Title, default, tags => result = MyPlayerGoAudio.ReadLyrics(tags, request));
        string[] keys = stream.Commands.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            using var json = JsonDocument.Parse(line);
            var command = json.RootElement.GetProperty("command");
            Assert.AreEqual(2, command.GetArrayLength());
            Assert.AreEqual("get_property", command[0].GetString());
            return command[1].GetString()!;
        }).ToArray();
        CollectionAssert.AreEqual(new[] { "media-title", "metadata", "track-list", "media-title" }, keys);
        Assert.AreEqual(expectLyrics, result is not null);
        if (!expectLyrics) return;
        Assert.AreEqual("LocalEmbedded", result!.Source);
        Assert.AreEqual(2, result.Document.Lines.Count);
        Assert.AreEqual("乙", result.Document.Lines[1].Text);
        Assert.AreEqual(2.25, result.Document.Lines[1].Start);
        Assert.IsFalse(result.TimingKey!.Contains(request.Title));
    }

    [TestMethod]
    public void PlainTagsKeepNewlinesAndDoNotBecomeTimedLyrics()
    {
        using var json = JsonDocument.Parse("""{"UNSYNCEDLYRICS":"第一行\n第二行","comment":"unrelated"}""");
        var result = MyPlayerGoAudio.ReadLyrics(json.RootElement, new("Song", "Singer", "", 100, null));
        Assert.AreEqual("LocalText", result?.Source);
        Assert.AreEqual(LyricsSyncType.Unsynced, result!.Document.SyncType);
        Assert.IsNull(result.TimingKey);
        CollectionAssert.AreEqual(new[] { "第一行", "第二行" }, result.Document.Lines.Select(x => x.Text).ToArray());
    }
}
