using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>验证可选的 MusicBee IPC 和真实 FLAC 注释字节。 / Covers MusicBee IPC and native FLAC comments.</summary>
[TestClass]
public sealed class MusicBeeLocalLyricsTests
{
    private static readonly LyricsRequest Song = new("Song", "Artist", "Album", 120, null, SourceAppId: "MusicBee.exe");

    private static LyricsService Local(Func<string?> current) =>
        new() { LocalLyrics = new() { MusicBeePath = current } };

    internal static void WriteFlac(string path, string field)
    {
        using var comments = new MemoryStream();
        using var writer = new BinaryWriter(comments);
        void StringField(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
        StringField("test");
        writer.Write(4);
        StringField("TITLE=Song");
        StringField("ARTIST=Artist");
        StringField("ALBUM=Album");
        StringField(field + "=[00:01.25]第一句\n[00:03.50]第二句");

        using var audio = File.Create(path);
        audio.Write("fLaC"u8);
        audio.Write([0, 0, 0, 34]);
        var streamInfo = new byte[34];
        streamInfo[0] = streamInfo[2] = 16;
        streamInfo[10] = 0x0a;
        streamInfo[11] = 0xc4;
        streamInfo[12] = 0x42;
        streamInfo[13] = 0xf0;
        audio.Write(streamInfo);
        audio.Write([0x84, 0, 0, checked((byte)comments.Length)]);
        audio.Write(comments.ToArray());
        audio.Write([0xff, 0xf8, 0x80, 0x18, 0, 0, 0, 0]);
    }

    [TestMethod]
    [DataRow("LYRICS")]
    [DataRow("SYNCEDLYRICS")]
    [DataRow("UNSYNCEDLYRICS")]
    public async Task Bug537_CurrentFlacWithMatchingTagsLoadsBeforeNetwork(string field)
    {
        var temp = Directory.CreateTempSubdirectory("Melos537-");
        try
        {
            string file = Path.Combine(temp.FullName, "录音.flac");
            WriteFlac(file, field);
            var service = Local(() => file);
            var lyrics = await service.GetLyricsAsync(Song, default);
            Assert.IsNotNull(lyrics);
            Assert.AreEqual("LocalEmbedded", lyrics.Source);
            Assert.AreEqual("第一句", lyrics.Document.Lines[0].Text);
            Assert.AreEqual(3.5, lyrics.Document.Lines[1].Start);
            Assert.IsNull(await service.GetLyricsAsync(Song with { Artist = "Other" }, default));
            Assert.IsNull(await service.GetLyricsAsync(Song with { Album = "Live" }, default));
            int reads = 0;
            var switched = Local(() => ++reads == 1 ? file : null);
            Assert.IsNull(await switched.GetLyricsAsync(Song, default));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task Bug618_VerifiedFlacOffersCalibrationWithoutSavingItsFilename()
    {
        var temp = Directory.CreateTempSubdirectory("Melos618-");
        try
        {
            var path = Path.Combine(temp.FullName, "私有文件名.flac");
            WriteFlac(path, "LYRICS");
            var lyrics = await Local(() => path).GetLyricsAsync(Song, default);
            var track = MediaSnapshot.Disconnected with
            {
                IsConnected = true, SourceId = "MusicBee.exe", Title = Song.Title, Artist = Song.Artist, Lyrics = lyrics
            };
            var target = PanelLyricTimingTarget.FromSnapshot(track);
            Assert.IsNotNull(target);
            Assert.AreEqual("musicbee", target.Value.PlayerKey);
            Assert.IsFalse(target.Value.Key.Contains("私有文件名", StringComparison.Ordinal));
            Assert.IsNull(PanelLyricTimingTarget.FromSnapshot(track with { IsConnected = false }));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task Bug537_NoPluginOrWrongSourceReturnsToNormalLookup()
    {
        int reads = 0;
        var service = Local(() => { reads++; return null; });
        Assert.IsNull(await service.GetLyricsAsync(Song with { SourceAppId = "Spotify.exe" }, default));
        Assert.AreEqual(0, reads);
        Assert.IsNull(await service.GetLyricsAsync(Song, default));
        Assert.AreEqual(1, reads);
    }

    [TestMethod]
    [DataRow(@"\\server\music\track.flac")]
    [DataRow(@"\\?\C:\track.flac")]
    [DataRow(@"C:\track.flac:stream.flac")]
    [DataRow(@"C:\..\track.flac")]
    [DataRow(@"C:\nul.flac")]
    [DataRow(@"https://example.com/test.flac")]
    [DataRow(@"C:\file.txt")]
    public void Bug537_NonLocalOrAmbiguousPathsAreRejected(string value) =>
        Assert.IsFalse(MusicBeeCurrentFile.IsLocalRecording(value));

    [TestMethod]
    public void Bug537_IpcRequiresBoundedUtf16AtDeclaredOffset()
    {
        using var map = MemoryMappedFile.CreateNew(null, 512);
        using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
        const string file = @"C:\音乐\Song.flac";
        byte[] bytes = Encoding.Unicode.GetBytes(file);
        view.Write(16, 120L);
        view.Write(24, bytes.Length);
        view.WriteArray(28, bytes, 0, bytes.Length);
        Assert.AreEqual(file, MusicBeeCurrentFile.DecodePath(view, 16));
        view.Write(24, 11);
        Assert.IsNull(MusicBeeCurrentFile.DecodePath(view, 16));
        view.Write(24, 144);
        Assert.IsNull(MusicBeeCurrentFile.DecodePath(view, 16));
        Assert.IsNull(MusicBeeCurrentFile.DecodePath(view, 510));
    }
}
