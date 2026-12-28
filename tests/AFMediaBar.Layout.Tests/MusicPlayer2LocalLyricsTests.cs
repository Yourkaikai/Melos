using System.IO;
using System.Text;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>验证本地音轨、同名歌词与联网匹配的优先级。 / Exercises MusicPlayer2 local lyric precedence and recording boundaries.</summary>
[TestClass]
public sealed class MusicPlayer2LocalLyricsTests
{
    private static readonly LyricsRequest Track = new("Song", "Artist", "Album", 120, null, SourceAppId: "MusicPlayer2.exe");
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("Melos461-");
    private string Recent => Path.Combine(_folder.FullName, "recent_list.dat");
    private string Audio => Path.Combine(_folder.FullName, "本地录音.mp3");
    private string Sidecar => Path.ChangeExtension(Audio, ".lrc");
    private readonly Online _online = new();
    private int _reads;
    private LyricsService Service => new(_online) { LocalLyrics = new(_ => { Interlocked.Increment(ref _reads); return Recent; }) };

    private sealed class Online : ILyricsProvider
    {
        public string SourceName => LyricsSourceCatalog.QQMusic;
        internal int Calls;
        public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken token)
        {
            Calls++;
            return Task.FromResult<LyricsResult?>(new(SourceName, LyricsTextParser.Parse("[00:01.00]Online")));
        }
    }

    [TestCleanup]
    public void Cleanup() => _folder.Delete(true);

    internal static void WriteAudio(Stream audio)
    {
        // Silent MPEG-1 Layer III frames, 128 kbps at 44100 Hz. Exercise real tags with no external encoder.
        var frame = new byte[417];
        frame[0] = 0xff; frame[1] = 0xfb; frame[2] = 0x90; frame[3] = 0x64;
        for (int i = 0; i < 40; i++) audio.Write(frame);
    }

    private void MakeRecording(string? lyrics = null)
    {
        using (var audio = File.Create(Audio)) WriteAudio(audio);
        using var file = TagLib.File.Create(Audio);
        file.Tag.Title = Track.Title;
        file.Tag.Performers = [Track.Artist];
        file.Tag.Album = Track.Album;
        file.Tag.Lyrics = lyrics;
        file.Save();
        WriteCurrent(Audio);
    }

    // Write the exact v2.3 bytes a tag editor might use, independently of TagLib#'s
    // normalisation of slash-separated TPE1, frame encodings and USLT descriptions.
    private void MakeId3Recording(string artist, string frame, byte[] lyrics)
    {
        using var tag = new MemoryStream();
        void Add(string id, byte[] data)
        {
            tag.Write(Encoding.ASCII.GetBytes(id));
            Span<byte> size = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
            tag.Write(size);
            tag.Write([0, 0]);
            tag.Write(data);
        }
        Add("TIT2", [0, .. "Song"u8]);
        Add("TPE1", [1, 0xff, 0xfe, .. Encoding.Unicode.GetBytes(artist)]);
        Add("TALB", [0, .. "Album"u8]);
        Add(frame, lyrics);
        using var audio = File.Create(Audio);
        Assert.IsTrue(tag.Length < 16384);
        audio.Write([.. "ID3"u8, 3, 0, 0, 0, 0, (byte)(tag.Length >> 7), (byte)(tag.Length & 127)]);
        tag.Position = 0;
        tag.CopyTo(audio);
        WriteAudio(audio);
        WriteCurrent(Audio);
    }

    [TestMethod]
    [DataRow("甲/乙", "甲/乙")]
    [DataRow("甲/乙", "甲 & 乙")]
    [DataRow("甲 / 乙", "甲 / 乙")]
    [DataRow("甲/乙/丙", "甲、乙、丙")]
    [DataRow("甲/乙", "甲, 乙")]
    public async Task Bug473_DuetArtistMatchesOrderedTagAndAppliesOffsetOnce(string tagged, string published)
    {
        MakeId3Recording(tagged, "USLT", [1, .. "chi"u8, 0xff, 0xfe, 0, 0, 0xff, 0xfe,
            .. Encoding.Unicode.GetBytes("[offset:150]\n[00:01.00]本地\n[00:02.00]第二句")]);
        File.WriteAllText(Sidecar, "[00:01]Wrong");
        var result = await Service.GetLyricsAsync(Track with { Artist = published }, default);
        Assert.AreEqual("LocalEmbedded", result?.Source);
        Assert.AreEqual(0.85d, result!.Document.Lines[0].Start, 0.00001);
        Assert.AreEqual("本地", result.Document.Lines[0].Text);
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    public async Task Bug473_AnotherDuetAndNonLyricFieldsCannotWin()
    {
        MakeId3Recording("甲/乙", "USLT", [0, .. "eng\0[00:01]Wrong"u8]);
        Assert.AreEqual(_online.SourceName, (await Service.GetLyricsAsync(Track with { Artist = "甲/丙" }, default))?.Source);
        MakeId3Recording("Artist", "TXXX", [0, .. "LYRICS_URL\0[00:01]Wrong"u8]);
        Assert.AreEqual(_online.SourceName, (await Service.GetLyricsAsync(Track, default))?.Source);
        Assert.AreEqual(2, _online.Calls);
    }

    [TestMethod]
    [DataRow("SYNCEDLYRICS")]
    [DataRow("UnsyncedLyrics")]
    [DataRow("lyrics-eng")]
    [DataRow("Lyrics")]
    public async Task Bug473_LocalLyricsInUserTextTagsTakePrecedence(string name)
    {
        MakeId3Recording("Artist", "TXXX", [0, .. Encoding.ASCII.GetBytes(name + "\0[00:01]Local\n[00:04]Again")]);
        var result = await Service.GetLyricsAsync(Track, default);
        Assert.AreEqual("LocalEmbedded", result?.Source);
        Assert.AreEqual("Again", result!.Document.Lines[1].Text);
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    [DataRow(936, "天边星星")]
    [DataRow(65001, "天边星星")]
    [DataRow(28591, "Café déjà vu")]
    public async Task Bug473_RecoversChineseBytesInLegacyLatin1FrameButPreservesLatin(int page, string words)
    {
        Encoding encoding = page == 936 ? CodePagesEncodingProvider.Instance.GetEncoding(page)! : Encoding.GetEncoding(page);
        MakeId3Recording("Artist", "USLT", [0, .. "chi\0[00:01]"u8, .. encoding.GetBytes(words)]);
        var result = await Service.GetLyricsAsync(Track, default);
        Assert.AreEqual("LocalEmbedded", result?.Source);
        Assert.AreEqual(words, result!.Document.Lines[0].Text);
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    public async Task Bug473_JoinedUsltLinesKeepSeparateTimesAndRepeatedLeadingStamps()
    {
        MakeRecording("[00:00.30]天边星星[00:04.20]银河月亮");
        var result = await Service.GetLyricsAsync(Track, default);
        Assert.AreEqual("LocalEmbedded", result?.Source);
        Assert.AreEqual(2, result!.Document.Lines.Count);
        Assert.AreEqual("天边星星", result.Document.Lines[0].Text);
        Assert.AreEqual(4.2, result.Document.Lines[1].Start, 0.00001);
        MakeRecording("[00:01.00][00:04.00]重复副歌");
        var repeated = await Service.GetLyricsAsync(Track, default);
        Assert.AreEqual(2, repeated!.Document.Lines.Count);
        Assert.IsTrue(repeated.Document.Lines.All(l => l.Text == "重复副歌"));
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    public async Task Bug473_LegacyPlaceholderCannotMaskTheAvailableSidecar()
    {
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetBytes("[ti:Song]\n[00:01]暂无歌词");
        MakeId3Recording("Artist", "USLT", [0, .. "chi\0"u8, .. bytes]);
        File.WriteAllText(Sidecar, "[00:02]可用歌词");
        var result = await Service.GetLyricsAsync(Track, default);
        Assert.AreEqual("LocalSidecar", result?.Source);
        Assert.AreEqual("可用歌词", result!.Document.Lines[0].Text);
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    public async Task Bug473_SynchronisedMpegFramesUseTheRecordingClock()
    {
        MakeId3Recording("Artist", "SYLT", [0, .. "eng"u8, 1, 1, 0,
            .. "First"u8, 0, 0, 0, 0, 12, .. "Second"u8, 0, 0, 0, 0, 32]);
        var result = await Service.GetLyricsAsync(Track, default);
        Assert.AreEqual("LocalEmbedded", result?.Source);
        Assert.AreEqual(12 * 1152 / 44100d, result!.Document.Lines[0].Start, 0.00001);
        Assert.AreEqual(32 * 1152 / 44100d, result.Document.Lines[1].Start, 0.00001);
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    public async Task Bug473_UnsyncedLyricsCanHaveMetadataAndStillRemainUnsynced()
    {
        MakeRecording("[ti:Song]\r\n[ar:Artist]\r\n第一行\n第二行");
        var result = await Service.GetLyricsAsync(Track, default);
        Assert.AreEqual("LocalText", result?.Source);
        Assert.AreEqual(LyricsSyncType.Unsynced, result!.Document.SyncType);
        Assert.AreEqual("第一行", result.Document.Lines[0].Text);
        Assert.AreEqual(2, result.Document.Lines.Count);
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    public async Task Bug473_RecentListRewrittenAfterSmtcDoesNotCacheAnOnlineMiss()
    {
        MakeRecording("[00:01]New track");
        File.WriteAllBytes(Recent, new byte[] { 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0 });
        var located = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new LyricsService(_online)
        {
            LocalLyrics = new(_ => { located.TrySetResult(); return Recent; })
        };
        var lookup = service.GetLyricsAsync(Track, default);
        await located.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(350);
        WriteCurrent(Audio);
        Assert.AreEqual("LocalEmbedded", (await lookup)?.Source);
        Assert.AreEqual(0, _online.Calls);
    }

    private void WriteCurrent(string path, int version = 0, int cue = 0)
    {
        using var writer = new BinaryWriter(File.Create(Recent));
        void CString(string value)
        {
            writer.Write((byte)0xff);
            writer.Write((ushort)0xfffe);
            if (value.Length >= 255) { writer.Write((byte)0xff); writer.Write((ushort)value.Length); }
            else writer.Write((byte)value.Length);
            writer.Write(Encoding.Unicode.GetBytes(value));
        }

        writer.Write(version);
        writer.Write(1);
        writer.Write(1);
        CString(new string('列', 260));
        writer.Write(0);
        CString(path);
        writer.Write(cue);
        writer.Write(new byte[36]);
    }

    [TestMethod]
    public async Task Bug461_EmbeddedTimedWordsWinWithOriginalAndTranslationIntact()
    {
        MakeRecording("[00:01.00]A voice\n[00:01.00]声音\n[00:05.00]The sky");
        File.WriteAllText(Sidecar, "[00:02.00]Other recording");
        var result = await Service.GetLyricsAsync(Track, default);
        Assert.AreEqual("LocalEmbedded", result?.Source);
        var lines = result!.Document.Lines;
        Assert.AreEqual(2, lines.Count);
        Assert.AreEqual("A voice", lines[0].Text);
        Assert.AreEqual("声音", lines[0].Translation);
        Assert.AreEqual(5d, lines[0].End);
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task Bug618_LocalTimingSurvivesReopenAndDoesNotCrossFilesOrLyricSources()
    {
        MakeRecording("[00:01.00]One\n[00:04.00]Two");
        var embedded = await Service.GetLyricsAsync(Track, default);
        var again = await Service.GetLyricsAsync(Track with { DurationSeconds = null }, default);
        var copy = Path.Combine(_folder.FullName, "other.mp3");
        File.Copy(Audio, copy);
        WriteCurrent(copy);
        var other = await Service.GetLyricsAsync(Track, default);
        MakeRecording();
        File.WriteAllText(Sidecar, "[00:01.00]One\n[00:04.00]Two");
        var sidecar = await Service.GetLyricsAsync(Track, default);
        var snapshot = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "MusicPlayer2.exe", Title = Track.Title, Artist = Track.Artist,
            Lyrics = embedded
        };
        var target = PanelLyricTimingTarget.FromSnapshot(snapshot);
        Assert.IsNotNull(target);
        var (key, _, player, _) = target.Value;
        Assert.IsNotNull(player);
        Assert.IsFalse(key.Contains("本地录音", StringComparison.Ordinal) || key.Contains('\\'));
        Assert.AreEqual(key, again?.TimingKey);
        Assert.IsNotNull(other?.TimingKey);
        Assert.IsNotNull(sidecar?.TimingKey);
        Assert.AreNotEqual(key, other.TimingKey);
        Assert.AreNotEqual(key, sidecar.TimingKey);
        var previous = SettingsManager.Current;
        try
        {
            SettingsManager.Replace(new AppSettings());
            LyricTimingPolicy.SaveAsPlayerDefault(key, player, 3);
            LyricTimingPolicy.ApplyTrackEffectiveOffset(key, player, -4);
            Assert.AreEqual(-4, LyricTimingPolicy.ResolveEffectiveOffsetTenths(again!.TimingKey, snapshot.SourceId));
            Assert.AreEqual(3, LyricTimingPolicy.ResolveEffectiveOffsetTenths(other.TimingKey, snapshot.SourceId));
        }
        finally { SettingsManager.Replace(previous); }
    }

    [TestMethod]
    public async Task Bug461_SynchronisedId3MillisecondsTakePriorityOverUntimedLyrics()
    {
        MakeRecording("Plain words");
        using (var file = TagLib.File.Create(Audio))
        {
            var tag = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2, true);
            tag.AddFrame(new TagLib.Id3v2.SynchronisedLyricsFrame("fixture", "eng", TagLib.Id3v2.SynchedTextType.Lyrics)
            {
                Format = TagLib.Id3v2.TimestampFormat.AbsoluteMilliseconds,
                Text = [new(1150, "First phrase"), new(3250, "Second phrase")]
            });
            file.Save();
        }
        var result = await Service.GetLyricsAsync(Track, default);
        Assert.AreEqual("LocalEmbedded", result?.Source);
        Assert.AreEqual(1.15d, result!.Document.Lines[0].Start);
        Assert.IsNotNull(result.TimingKey);
        Assert.AreEqual("Second phrase", result.Document.Lines[1].Text);
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    public async Task Bug1029_PlayerCanHoldAWriteHandleWhileEmbeddedLyricsAreRead()
    {
        MakeRecording("[00:01.00]One\n[00:04.00]Two");
        using var held = File.Open(Audio, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        Assert.AreEqual("LocalEmbedded", (await Service.GetLyricsAsync(Track, default))?.Source);
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    [DataRow(936)]
    [DataRow(1200)]
    [DataRow(65001)]
    public async Task Bug461_TimedSidecarBeatsUntimedTextAndOnline(int page)
    {
        MakeRecording("Unrelated plain text");
        var encoding = page == 936 ? CodePagesEncodingProvider.Instance.GetEncoding(page)! : Encoding.GetEncoding(page);
        File.WriteAllText(Sidecar, "[00:04.10]月光\n[00:08.00]星空", encoding);
        var result = await Service.GetLyricsAsync(Track, default);
        Assert.AreEqual("LocalSidecar", result?.Source);
        Assert.AreEqual("月光", result!.Document.Lines[0].Text);
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    public async Task Bug461_UntimedLocalTextIsReadableButNotAConfirmedVocalTimeline()
    {
        MakeRecording("第一行\n第二行");
        var result = await new LyricsService { LocalLyrics = new(_ => Recent) }.GetLyricsAsync(Track, default);
        Assert.AreEqual("LocalText", result?.Source);
        Assert.AreEqual(LyricsSyncType.Unsynced, result!.Document.SyncType);
        Assert.IsNull(result.TimingKey);
        Assert.AreEqual(60d, result.Document.Lines[1].Start);
        Assert.IsFalse(result.Document.Lines[1].HasExplicitEnd);
        Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, result.Document, null, 90, 120));
    }

    [TestMethod]
    public async Task Bug461_DifferentRecordingOtherPlayerAndPlaceholderDoNotHijackTheLookup()
    {
        MakeRecording("[00:00.00]暂无歌词");
        File.WriteAllText(Path.Combine(_folder.FullName, "Song.lrc"), "[00:01.00]Not the same basename");
        Assert.AreEqual(_online.SourceName, (await Service.GetLyricsAsync(Track, default))?.Source);
        File.WriteAllText(Sidecar, "[00:01.00]Private recording");
        foreach (var request in new[] { Track with { Artist = "Other" }, Track with { Album = "Other" },
                     Track with { Title = "Other" }, Track with { SourceAppId = "Spotify.exe" } })
            Assert.AreEqual(_online.SourceName, (await Service.GetLyricsAsync(request, default))?.Source);
        Assert.AreEqual(4, _reads);
        Assert.AreEqual(5, _online.Calls);
    }

    [TestMethod]
    public void Bug461_RejectsUnknownListVersionCueStreamsNetworkAndPartialEntries()
    {
        WriteCurrent(Audio, version: 1);
        Assert.IsNull(MusicPlayer2LocalLyrics.ReadCurrentPath(Recent));
        WriteCurrent(Audio, cue: 3);
        Assert.IsNull(MusicPlayer2LocalLyrics.ReadCurrentPath(Recent));
        foreach (string path in new[] { @"\\host\share\song.mp3", @"C:\song.dat:other.mp3", "https://example.test/song.mp3", @"C:\song.txt" })
        {
            WriteCurrent(path);
            Assert.IsNull(MusicPlayer2LocalLyrics.ReadCurrentPath(Recent));
        }
        WriteCurrent(Audio);
        using (var file = File.OpenWrite(Recent)) file.SetLength(file.Length - 1);
        Assert.IsNull(MusicPlayer2LocalLyrics.ReadCurrentPath(Recent));
    }

    [TestMethod]
    public async Task Bug461_UnsupportedTagFormatCanStillUseTheMatchingFilename()
    {
        string path = Path.Combine(_folder.FullName, "Artist - Song.tak");
        File.WriteAllBytes(path, [1, 2, 3]);
        File.WriteAllText(Path.ChangeExtension(path, ".lrc"), "[00:01.00]The road");
        WriteCurrent(path);
        Assert.AreEqual("LocalSidecar", (await Service.GetLyricsAsync(Track, default))?.Source);
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    public async Task Bug461_CancelledTrackCannotFallThroughToOnlineSearch()
    {
        using var cancellation = new CancellationTokenSource();
        var service = new LyricsService(_online)
        {
            LocalLyrics = new(_ => { cancellation.Cancel(); return Recent; })
        };
        try
        {
            await service.GetLyricsAsync(Track, cancellation.Token);
            Assert.Fail("A retired local request returned a result.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        Assert.AreEqual(0, _online.Calls);
    }

    [TestMethod]
    public async Task Bug461_ReopeningChecksNewLocalLyricsWithoutReadingDiskOnEachClockTick()
    {
        MakeRecording();
        var builder = new MediaSnapshotBuilder(Service);
        try
        {
            LyricsResult? Read() => builder.GetLyrics("test", "MusicPlayer2.exe", "Song", "Artist", "Album", 31, 120, false);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            builder.EnrichmentCompleted += () => ready.TrySetResult();
            Read();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(_online.SourceName, Read()?.Source);
            builder.ResetSelectedLyrics();
            File.WriteAllText(Sidecar, "[00:04.00]My own text");
            ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Read();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 25; i++) Assert.AreEqual("LocalSidecar", Read()?.Source);
            Assert.AreEqual(2, _reads);
            Assert.AreEqual(1, _online.Calls);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }
}
