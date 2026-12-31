using System.IO;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using System.Windows.Threading;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class LocalLyricsFolderTests
{
    private DirectoryInfo _folder = null!;
    private AppSettings _previous = null!;
    private static readonly LyricsRequest Track = new("测试样本", "测试员", "Album", 120, null, SourceAppId: "Spotify.exe");
    private const string Text = "[00:01.00]本地样本一\n[00:08.20]本地样本二";

    [TestInitialize]
    public void Init()
    {
        _folder = Directory.CreateTempSubdirectory("Melos-LRC-");
        _previous = SettingsManager.Current;
        SettingsManager.Current = new AppSettings { LyricsFolder = _folder.FullName };
    }

    [TestCleanup]
    public void Finish()
    {
        SettingsManager.Current = _previous;
        _folder.Delete(true);
    }

    private string Add(string name, string content = Text, Encoding? encoding = null)
    {
        var path = Path.Combine(_folder.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, encoding ?? Encoding.UTF8);
        return path;
    }

    [TestMethod]
    public void MultipleFoldersRoundTripWithoutGrantingNewAudioAccessOrLosingLegacyFiles()
    {
        var old = JsonSerializer.Deserialize<AppSettings>("""{"LyricsFolder":"C:\\Old","PreferEmbeddedLyrics":true}""")!;
        CollectionAssert.AreEqual(new[] { @"C:\Old" }, old.LyricsFolders.ToArray());
        Assert.IsTrue(old.PreferEmbeddedLyrics);
        old.LyricsFolders = [@"C:\Old", @"D:\Second", @"d:\SECOND\", "", "   "];
        Assert.IsFalse(old.PreferEmbeddedLyrics);
        old.PreferEmbeddedLyrics = true;
        var settings = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(old.Normalize()))!;
        Assert.AreEqual(@"C:\Old", settings.LyricsFolder);
        Assert.IsTrue(settings.PreferEmbeddedLyrics);
        CollectionAssert.AreEqual(new[] { @"C:\Old", @"D:\Second" }, settings.LyricsFolders.ToArray());
        var defaults = SettingsResetPolicy.WithPersonalDataFrom(settings, new AppSettings());
        Assert.AreEqual(0, defaults.LyricsFolders.Count);
        var restored = SettingsResetPolicy.WithPersonalDataFrom(defaults, settings);
        Assert.AreEqual(2, restored.LyricsFolders.Count);
        Assert.IsTrue(restored.PreferEmbeddedLyrics);
        restored.LyricsFolders = [@"D:\Second"];
        Assert.IsTrue(restored.PreferEmbeddedLyrics);
        Assert.AreEqual(@"D:\Second", restored.LyricsFolder);
        restored.LyricsFolder = null;
        Assert.AreEqual(0, restored.LyricsFolders.Count);
        Assert.IsFalse(restored.PreferEmbeddedLyrics);
    }

    [TestMethod]
    public async Task MultipleFoldersSkipMissingAndDuplicateFilesButKeepSeparateEditionsSelectable()
    {
        string a = Directory.CreateDirectory(Path.Combine(_folder.FullName, "Main")).FullName;
        string b = Directory.CreateDirectory(Path.Combine(_folder.FullName, "More")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(b, "Nested")).FullName;
        var settings = SettingsManager.Current;
        settings.LyricsFolders = [Path.Combine(a, "missing"), a, b, nested];
        settings.LyricsSource = new([]);
        Add(@"Main\测试样本.lrc", "[ar:不同歌手]\n" + Text);
        Add(@"More\Nested\测试员 - 测试样本.lrc", Text);
        var service = new LyricsService();
        Assert.AreEqual("本地样本一", (await service.GetLyricsAsync(Track, default))?.Document.Lines[0].Text);
        Assert.AreEqual(1, (await service.FindAlternativesAsync(Track, default)).Count);
        Add(@"Main\测试员 - 测试样本.lrc", "[00:01.00]另一版本");
        var options = await service.FindAlternativesAsync(Track, default);
        Assert.AreEqual(2, options.Count);
        Assert.IsNull(await service.GetLyricsAsync(Track, default));
        var selected = options.Single(o => o.LocalName!.StartsWith("More", StringComparison.Ordinal));
        Assert.IsTrue(SongLyricsChoice.Remember(settings, Track, selected));
        Assert.AreEqual("本地样本一", (await service.GetLyricsAsync(Track, default))?.Document.Lines[0].Text);
        settings.LyricsFolders = [a];
        Assert.AreEqual("另一版本", (await service.GetLyricsAsync(Track, default))?.Document.Lines[0].Text);
        Assert.IsTrue(File.Exists(Path.Combine(nested, "测试员 - 测试样本.lrc")));
    }

    [TestMethod]
    public async Task MultipleFoldersRequireRenewedConsentToReadEmbeddedTags()
    {
        string a = Directory.CreateDirectory(Path.Combine(_folder.FullName, "First")).FullName;
        string b = Directory.CreateDirectory(Path.Combine(_folder.FullName, "Second")).FullName;
        AddRecording(@"Second\测试员 - 测试样本.mp3");
        var settings = SettingsManager.Current;
        settings.LyricsSource = new([]);
        settings.LyricsFolders = [a];
        settings.PreferEmbeddedLyrics = true;
        settings.LyricsFolders = [a, b];
        var service = new LyricsService();
        Assert.IsNull(await service.GetLyricsAsync(Track, default));
        settings.PreferEmbeddedLyrics = true;
        Assert.AreEqual("LocalEmbedded", (await service.GetLyricsAsync(Track, default))?.Source);
    }

    [TestMethod]
    [DataRow("cloudmusic.exe", "测试员 - 测试样本.lrc")]
    [DataRow("Spotify.exe", "测试样本 - 测试员.LRC")]
    [DataRow("QQMusic.exe", "测试样本.lrc")]
    [DataRow("AppleMusic.exe", "测试员—测试样本.lrc")]
    [DataRow("iTunes.exe", "测试员-测试样本.lrc")]
    [DataRow("chrome.exe", "测试员 - 测试样本.lrc")]
    [DataRow("Kugou.exe", "测试员 - 测试样本.lrc")]
    [DataRow("SodaMusic.exe", "测试员 - 测试样本.lrc")]
    [DataRow("MusicBee.exe", "测试员 - 测试样本.lrc")]
    [DataRow("MyPlayerGO.exe", "测试员 - 测试样本.lrc")]
    [DataRow("MusicPlayer2.exe", "测试员 - 测试样本.lrc")]
    [DataRow("AIMP.exe", "测试员 - 测试样本.lrc")]
    [DataRow("lx-music-desktop.exe", "测试员 - 测试样本.lrc")]
    public async Task FolderLookupPrecedesOnlineSearchAcrossPlayers(string app, string name)
    {
        Add(Path.Combine("合集", name), "[ar:测试员]\n[ti:测试样本]\n" + Text);
        var provider = new SongLyricsChoiceTests.Provider(LyricsSourceCatalog.QQMusic, _ => Task.FromResult<LyricsResult?>(null));
        var result = await new LyricsService(provider).GetLyricsAsync(Track with { SourceAppId = app }, default);
        Assert.IsNotNull(result);
        Assert.AreEqual("本地样本一", result.Document.Lines[0].Text);
        Assert.AreEqual(0, provider.Calls);
        Assert.IsFalse(result.TimingKey!.Contains(_folder.Name));
    }

    [TestMethod]
    public async Task ConflictInvalidFilesAndDeletedDirectoriesContinueToOnlineLookup()
    {
        Add("测试员 - 测试样本.lrc", "[ar:别的歌手]\n" + Text);
        Add("测试样本.lrc", "[ti:同名现场版]\n" + Text);
        Add("测试样本 - 测试员.lrc", "broken");
        var provider = new SongLyricsChoiceTests.Provider(LyricsSourceCatalog.QQMusic, _ => Task.FromResult<LyricsResult?>(null));
        SettingsManager.Current.LyricsSource = new([LyricsSourceCatalog.QQMusic]);
        var service = new LyricsService(provider);
        Assert.IsNull(await service.GetLyricsAsync(Track, default));
        Assert.AreEqual(1, provider.Calls);
        SettingsManager.Current.LyricsFolder = Path.Combine(_folder.FullName, "missing");
        Assert.IsNull(await service.GetLyricsAsync(Track, default));
        Assert.AreEqual(2, provider.Calls);
        Assert.IsFalse(LocalLyricsFolder.CanRead(@"\\server\music"));
        Assert.IsFalse(LocalLyricsFolder.CanRead(@"C:\"));
        Assert.IsFalse(LocalLyricsFolder.CanRead(@"..\music"));
    }

    [TestMethod]
    public async Task DistinctRecordingsRequireChoiceAndRestoreWithoutDisclosingNames()
    {
        Add(@"甲\测试员 - 测试样本.lrc");
        var later = Add(@"乙\测试样本.lrc", "[ar:测试员]\n" + Text.Replace("一", "三"), Encoding.Unicode);
        var service = new LyricsService();
        Assert.IsNull(await service.GetLyricsAsync(Track, default));
        var choices = await service.FindAlternativesAsync(Track, default);
        Assert.AreEqual(2, choices.Count);
        var settings = SettingsManager.Current;
        Assert.IsTrue(SongLyricsChoice.Remember(settings, Track, choices.Single(x => x.LocalName!.StartsWith("乙"))));
        var serialized = JsonSerializer.Serialize(settings.SongLyricsChoices);
        Assert.IsFalse(serialized.Contains(_folder.FullName));
        SettingsManager.Current = settings.Clone();
        var restored = await new LyricsService().GetLyricsAsync(Track, default);
        Assert.AreEqual("本地样本三", restored?.Document.Lines[0].Text);
        File.Delete(later);
        Assert.AreEqual("本地样本一", (await service.GetLyricsAsync(Track, default))?.Document.Lines[0].Text);
        SettingsManager.Current.LyricsFolder = null;
        Assert.IsNull(await service.GetLyricsAsync(Track, default));
    }

    [TestMethod]
    public async Task ArtistMatchBeatsTitleOnlyAndFolderChangeInvalidatesTheIndex()
    {
        Add("测试样本.lrc");
        var file = Add(@"新版\测试员-测试样本.lrc", Text.Replace("一", "四"), CodePagesEncodingProvider.Instance.GetEncoding(936)!);
        var service = new LyricsService();
        Assert.AreEqual("本地样本四", (await service.GetLyricsAsync(Track, default))?.Document.Lines[0].Text);
        SettingsManager.Current.LyricsFolder = Path.GetDirectoryName(file);
        Assert.AreEqual(1, (await service.FindAlternativesAsync(Track, default)).Count);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => service.GetLyricsAsync(Track, cts.Token));
    }

    [TestMethod]
    [DataRow(12000)]
    [DataRow(12001)]
    [DataRow(54936)]
    public async Task Bug1027_UnicodeLocalFilesPreserveSupplementaryCharacters(int encoding)
    {
        var codec = encoding == 54936 ? CodePagesEncodingProvider.Instance.GetEncoding(encoding)! : Encoding.GetEncoding(encoding);
        Add("测试样本.lrc", "[00:01]本地𠀀样本\n[00:03]下一行", codec);
        var result = await new LyricsService().GetLyricsAsync(Track, default);
        Assert.AreEqual("本地𠀀样本", result?.Document.Lines[0].Text);
    }

    [TestMethod]
    public async Task Bug1028_SameTimestampKeepsTheOriginalAndRomanization()
    {
        Add("测试样本.lrc", "[00:01]样本甲\n[00:01]sample A\n[00:03]テスト\n[00:03]tesuto\n[00:03]测试");
        var lines = (await new LyricsService().GetLyricsAsync(Track, default))!.Document.Lines;
        Assert.AreEqual(2, lines.Count);
        Assert.AreEqual("样本甲", lines[0].Text);
        Assert.AreEqual("sample A", lines[0].Translation);
        Assert.AreEqual("テスト", lines[1].Text);
        Assert.AreEqual("测试", lines[1].Translation);
        Assert.AreEqual("tesuto", lines[1].Romanization);
    }

    [STATestMethod]
    public void Bug1037_SodaFooterOnlyPlaybackReachesTheFolderAndDropsOldLyrics()
    {
        Add("测试员 - 测试样本.lrc");
        using var source = new SodaMusicMediaProvider(new LyricsService());
        MediaSnapshot? raw = null;
        source.SnapshotChanged += (_, track) => raw = track;
        source.Observe(new SodaClientReading("测试样本", "测试员", 12, 120, true), DateTimeOffset.UtcNow);
        Assert.IsNotNull(raw);
        var result = source.EnrichSelected(raw);
        var until = Environment.TickCount64 + 3000;
        while (result.Lyrics is null && Environment.TickCount64 < until)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
            result = source.EnrichSelected(raw!);
        }
        Assert.AreEqual("本地样本一", result.Lyrics?.Document.Lines[0].Text);
        source.Observe(new SodaClientReading("切换后的样本", "测试员", 13, 120, true), DateTimeOffset.UtcNow);
        Assert.IsNull(source.EnrichSelected(raw!).Lyrics);
    }

    [TestMethod]
    public async Task Bug1038_ReplacingLyricsCanRefreshAndKeepTheOriginalTimingKey()
    {
        string path = Add("测试样本.lrc");
        var service = new LyricsService();
        var first = await service.GetLyricsAsync(Track, default);
        File.WriteAllText(path, Text.Replace("一", "六"));
        service.RefreshLocalFolder();
        var changed = await service.GetLyricsAsync(Track, default);
        Assert.AreEqual("本地样本六", changed?.Document.Lines[0].Text);
        Assert.AreEqual(first?.TimingKey, changed?.TimingKey);
    }

    [STATestMethod]
    public void Bug1240_FolderMissPublishesNativePreviewOnTheCallerDispatcher()
    {
        var prior = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        int thread = Environment.CurrentManagedThreadId, observed = -1;
        var provider = new SongLyricsChoiceTests.Provider(LyricsSourceCatalog.QQMusic,
            _ => Task.FromResult<LyricsResult?>(new(LyricsSourceCatalog.QQMusic, LyricsTextParser.Parse(Text))));
        var second = new SongLyricsChoiceTests.Provider(LyricsSourceCatalog.Kugou, _ => Task.FromResult<LyricsResult?>(null));
        SettingsManager.Current.LyricsSource = new([LyricsSourceCatalog.QQMusic, LyricsSourceCatalog.Kugou]);
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var task = new LyricsService(provider, second).GetLyricsAsync(Track with { SourceAppId = "QQMusic.exe" },
                default, _ => observed = Environment.CurrentManagedThreadId);
            long deadline = Environment.TickCount64 + 5000;
            while (!task.IsCompleted && Environment.TickCount64 < deadline)
            {
                var frame = new DispatcherFrame();
                dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(1);
            }
            Assert.IsTrue(task.IsCompletedSuccessfully);
            Assert.AreEqual(thread, observed);
        }
        finally { SynchronizationContext.SetSynchronizationContext(prior); }
    }

    [TestMethod]
    public async Task Bug1241_LocalChoiceTracksDuetsAndDistinguishesEditedFiles()
    {
        var request = Track with { Artist = "A-Lin / Bee", ArtistSeparators = ["/", "&"] };
        var file = Add("Bee & A-Lin — 测试样本.lrc", "[ar:A-Lin & Bee]\n" + Text);
        var folder = new LocalLyricsFolder();
        var first = (await folder.FindAsync(_folder.FullName, request, default, true)).Single();
        var same = (await folder.FindAsync(_folder.FullName, request, default, true)).Single();
        Assert.IsTrue(same.IsPlaying(first.Lyrics));
        File.WriteAllText(file, Text.Replace("一", "替换"));
        var revised = (await folder.FindAsync(_folder.FullName, request, default, true)).Single();
        Assert.IsFalse(revised.IsPlaying(first.Lyrics));
    }

    [TestMethod]
    public async Task Bug1244_ThreeRowsUsePinyinAsRomanization()
    {
        Add("测试样本.lrc", "[00:01]样本甲\n[00:01]yàng běn jiǎ\n[00:01]sample A");
        var line = (await new LyricsService().GetLyricsAsync(Track, default))!.Document.Lines.Single();
        Assert.AreEqual("sample A", line.Translation);
        Assert.AreEqual("yàng běn jiǎ", line.Romanization);
    }

    [DataTestMethod]
    [DataRow("周杰倫", "晴天", "周杰伦 - 晴天.lrc", "[ar:周杰伦]\n[ti:晴天]\n")]
    [DataRow("测试员", "İstanbul", "istanbul.lrc", "[ti:İstanbul]\n")]
    [DataRow("测试员", "ışık", "IŞIK.lrc", "[ti:ışık]\n")]
    [DataRow("测试员", "Straße", "STRASSE.lrc", "[ti:STRAẞE]\n")]
    [DataRow("AC/DC", "What's Going On?", "AC_DC - What's Going On.lrc", "[ar:AC/DC]\n")]
    [DataRow("测试员", "Re:Zero", "Re_Zero.lrc", "[ti:Re:Zero]\n")]
    [DataRow("测试员", "Re:Zero", "Re Zero.lrc", "[ti:Re:Zero]\n")]
    public async Task Bug1270_MatchesWindowsFilenamesAcrossOrthographies(string artist, string title, string filename, string tags)
    {
        Add(filename, tags + Text);
        var hits = await new LocalLyricsFolder().FindAsync(_folder.FullName,
            Track with { Artist = artist, Title = title }, default, true);
        Assert.AreEqual(filename, hits.Single().LocalName);
    }

    [TestMethod]
    public async Task Bug1270_StillRejectsUnrelatedNamesAndConflictingLabels()
    {
        Add("A_B.lrc");
        Add("AB.lrc", "[ar:其他歌手]\n" + Text);
        var hits = await new LocalLyricsFolder().FindAsync(_folder.FullName, Track with { Title = "AB" }, default, true);
        Assert.AreEqual(0, hits.Count);
    }

    private string AddRecording(string name, string artist = "测试员", string album = "Album",
        string title = "测试样本", string text = "[00:01]内嵌甲\n[00:03]内嵌乙")
    {
        var path = Path.Combine(_folder.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var audio = File.Create(path)) MusicPlayer2LocalLyricsTests.WriteAudio(audio);
        using var file = TagLib.File.Create(path);
        file.Tag.Title = title;
        file.Tag.Performers = [artist];
        file.Tag.Album = album;
        file.Tag.Lyrics = text;
        file.Save();
        return path;
    }

    [TestMethod]
    public async Task MatchingAudioFilesRequireConsentAndKeepManualLrcSelection()
    {
        var path = AddRecording(@"音乐\01 - 测试员 - 测试样本.mp3");
        var bytes = File.ReadAllBytes(path);
        Add("测试样本.lrc");
        var settings = SettingsManager.Current;
        var service = new LyricsService();
        Assert.IsFalse(settings.PreferEmbeddedLyrics);
        Assert.AreEqual("LocalSidecar", (await service.GetLyricsAsync(Track, default))?.Source);
        Assert.AreEqual(1, (await service.FindAlternativesAsync(Track, default)).Count);
        settings.PreferEmbeddedLyrics = true;
        using var player = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var result = await service.GetLyricsAsync(Track, default);
        Assert.AreEqual("LocalEmbedded", result?.Source);
        Assert.AreEqual("内嵌乙", result!.Document.Lines[1].Text);
        Assert.AreEqual(3, result.Document.Lines[1].Start);
        var choices = await service.FindAlternativesAsync(Track, default);
        Assert.AreEqual(2, choices.Count);
        Assert.IsTrue(SongLyricsChoice.Remember(settings, Track, choices.Single(x => x.Provider == "LocalSidecar")));
        Assert.AreEqual("LocalSidecar", (await service.GetLyricsAsync(Track, default))?.Source);
        Assert.IsTrue(SongLyricsChoice.Remember(settings, Track, choices.Single(x => x.Provider == "LocalEmbedded")));
        Assert.IsFalse(JsonSerializer.Serialize(settings.SongLyricsChoices).Contains(_folder.FullName));
        SettingsManager.Current = settings.Clone();
        Assert.IsTrue(SettingsManager.Current.PreferEmbeddedLyrics);
        Assert.AreEqual("LocalEmbedded", (await service.GetLyricsAsync(Track, default))?.Source);
        SettingsManager.Current.PreferEmbeddedLyrics = false;
        Assert.AreEqual("LocalSidecar", (await service.GetLyricsAsync(Track, default))?.Source);
        player.Dispose();
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task RealFlacTagsAndAmbiguousVersionsRespectExactManualChoices()
    {
        var song = new LyricsRequest("Song", "Artist", "Album", 120, null, SourceAppId: "AIMP.exe");
        var settings = SettingsManager.Current;
        settings.PreferEmbeddedLyrics = true;
        var service = new LyricsService();
        MusicBeeLocalLyricsTests.WriteFlac(Path.Combine(_folder.FullName, "Song.flac"), "SYNCEDLYRICS");
        Assert.AreEqual(3.5, (await service.GetLyricsAsync(song, default))?.Document.Lines[1].Start);
        AddRecording(@"其他版本\Song - Artist.mp3", "Artist", "Album", "Song");
        var choices = await service.FindAlternativesAsync(song, default);
        Assert.AreEqual(2, choices.Count);
        Assert.IsNull(await service.GetLyricsAsync(song, default));
        var chosen = choices.Single(x => x.LocalName!.EndsWith(".mp3", StringComparison.Ordinal));
        Assert.IsTrue(SongLyricsChoice.Remember(settings, song, chosen));
        Assert.AreEqual("内嵌乙", (await service.GetLyricsAsync(song, default))?.Document.Lines[1].Text);
        Assert.IsFalse(JsonSerializer.Serialize(settings.SongLyricsChoices).Contains("mp3"));
        settings.LyricsFolder = null;
        Assert.IsFalse(settings.PreferEmbeddedLyrics);
        Assert.IsNull(await service.GetLyricsAsync(song, default));
    }

    [TestMethod]
    public async Task ConflictingOrMissingAudioTagsDoNotPreventTheOnlineFallback()
    {
        var settings = SettingsManager.Current;
        settings.PreferEmbeddedLyrics = true;
        settings.LyricsSource = new([LyricsSourceCatalog.QQMusic]);
        AddRecording("测试员 - 测试样本.mp3", "另一个人");
        AddRecording(@"其他\测试样本.mp3", album: "Live");
        AddRecording(@"现场\测试样本.mp3", title: "测试样本 (Live)");
        AddRecording(@"空\测试样本.mp3", artist: "");
        AddRecording("未匹配.mp3");
        Add("测试样本.mp3", "broken");
        var provider = new SongLyricsChoiceTests.Provider(LyricsSourceCatalog.QQMusic, _ => Task.FromResult<LyricsResult?>(null));
        var service = new LyricsService(provider);
        Assert.IsNull(await service.GetLyricsAsync(Track, default));
        Assert.AreEqual(1, provider.Calls);
        settings.LyricsFolder = Path.Combine(_folder.FullName, "其他");
        Assert.IsFalse(settings.PreferEmbeddedLyrics);
        Assert.IsTrue(LyricsCacheInvalidationPolicy.ShouldClearCache(nameof(AppSettings.PreferEmbeddedLyrics), null));
    }

    [TestMethod]
    public async Task NumericArtistNameIsNotLostAndExplicitOnlineChoiceWins()
    {
        var song = Track with { Artist = "50 Cent" };
        var settings = SettingsManager.Current;
        settings.PreferEmbeddedLyrics = true;
        settings.LyricsSource = new([LyricsSourceCatalog.QQMusic]);
        AddRecording("50 Cent - 测试样本.mp3", artist: song.Artist);
        var online = new LyricsResult(LyricsSourceCatalog.QQMusic, LyricsTextParser.Parse(Text)) { TimingKey = "QQ:1234" };
        var provider = new SongLyricsChoiceTests.Provider(online.Source, _ => Task.FromResult<LyricsResult?>(online));
        var service = new LyricsService(provider);
        Assert.AreEqual("LocalEmbedded", (await service.GetLyricsAsync(song, default))?.Source);
        Assert.AreEqual(0, provider.Calls);
        Assert.IsTrue(SongLyricsChoice.Remember(settings, song, new(online.Source, online)));
        Assert.AreSame(online, await service.GetLyricsAsync(song, default));
        Assert.AreEqual(1, provider.Calls);
    }

    [TestMethod]
    public void PermissionSurvivesSettingsSerializationButDoesNotTransferToAnotherDirectory()
    {
        var settings = SettingsManager.Current;
        settings.PreferEmbeddedLyrics = true;
        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        Assert.IsTrue(restored.PreferEmbeddedLyrics);
        Assert.AreEqual(settings.LyricsFolder, restored.LyricsFolder);
        restored.LyricsFolder = Path.Combine(_folder.FullName, "新目录");
        Assert.IsFalse(restored.PreferEmbeddedLyrics);
        var legacy = JsonSerializer.Deserialize<AppSettings>("""{"LyricsFolder":"C:\\Test"}""")!;
        Assert.IsFalse(legacy.PreferEmbeddedLyrics);
        Assert.IsFalse(SettingsResetPolicy.WithPersonalDataFrom(settings, legacy).PreferEmbeddedLyrics);
    }

    [TestMethod]
    public async Task MyPlayerGoPrefersVerifiedPlayerTagsBeforeNetworkAndDoesNotProbeEveryTick()
    {
        var settings = SettingsManager.Current;
        settings.LyricsFolder = null;
        settings.LyricsSource = new([LyricsSourceCatalog.QQMusic]);
        var provider = new SongLyricsChoiceTests.Provider(LyricsSourceCatalog.QQMusic, _ => Task.FromResult<LyricsResult?>(null));
        int probes = 0;
        var service = new LyricsService(provider)
        {
            MyPlayerGoLyrics = (request, _) =>
            {
                probes++;
                return Task.FromResult(MusicPlayer2LocalLyrics.ReadPlayerTags([Text], request));
            }
        };
        var builder = new MediaSnapshotBuilder(service);
        try
        {
            LyricsResult? Read() => builder.GetLyrics("test", "WhiteBr1ck.MyPlayerGO", Track.Title, Track.Artist,
                Track.Album, 31, 120, false);
            for (int i = 0; i < 32; i++) Assert.AreEqual("LocalEmbedded", Read()?.Source);
            Assert.AreEqual(1, probes);
            builder.ResetSelectedLyrics();
            Assert.AreEqual("LocalEmbedded", Read()?.Source);
            Assert.AreEqual(2, probes);
            Assert.AreEqual(0, provider.Calls);
            Assert.IsNull(await service.GetLyricsAsync(Track, default));
            Assert.AreEqual(1, provider.Calls);
            Assert.AreEqual(2, probes);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }
}
