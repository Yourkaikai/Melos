using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Converters;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Views.Windows;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Searchers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MatchType = Lyricify.Lyrics.Searchers.Helpers.CompareHelper.MatchType;

namespace AFMediaBar.Layout.Tests;

/// <summary>分享、逐字歌词和专注页回归。 / Regression cases for imports, lyric clocks and Focus resources.</summary>
[TestClass]
[DoNotParallelize]
public sealed class LyricsFocusFollowupTests
{
    private static string AppRoot()
    {
        // Deterministic builds map CallerFilePath to /_/, not the checkout on disk.
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var app = Path.Combine(directory.FullName, "src", "AFMediaBar");
            if (File.Exists(Path.Combine(app, "AFMediaBar.csproj"))) return app;
        }
        throw new DirectoryNotFoundException($"Cannot locate Melos source from {AppContext.BaseDirectory}.");
    }

    [TestMethod]
    public void Bug880_ShareCopyAndSingleRawLinkRespectBoundaries()
    {
        const string direct = "https://kuwo.cn/yinyue/123";
        foreach (var suffix in new[] { "🎶", "한글", "これは", "・", "·", "...", "!" })
            Assert.IsTrue(KuwoShareLyrics.TryTrackId(direct + suffix, out var id) && id == "123");
        Assert.IsFalse(KuwoShareLyrics.TryTrackId("http://else.test/?url=" + direct, out _));
    }

    private sealed class Redirect : HttpMessageHandler
    {
        internal readonly List<Uri> Visited = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Visited.Add(request.RequestUri!);
            return Task.FromResult(Visited.Count == 1
                ? new HttpResponseMessage(HttpStatusCode.Redirect)
                    { Headers = { Location = new Uri("http://music.douyin.com/qishui/share/track/?track_id=123456789012") } }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [TestMethod]
    public async Task Bug881_OnlyKnownPlayersAndUpgradedRedirects()
    {
        const string hash = "0123456789ABCDEF0123456789ABCDEF";
        Assert.IsTrue(KugouShareLyrics.TryGetHash("https://www.kugou.com/song/?from=abc%20de#hash=" + hash, out var actual));
        Assert.AreEqual(hash, actual);
        Assert.IsTrue(KugouShareLyrics.TryGetHash("https://www.kugou.com/song/?hash=" + hash + "#listen", out _));
        Assert.IsTrue(KugouShareLyrics.IsKugouSource("酷狗概念版"));
        Assert.IsTrue(KugouShareLyrics.IsKugouSource("酷狗音乐"));
        Assert.IsFalse(KugouShareLyrics.IsKugouSource("FakeKuGou.exe"));
        using var handler = new Redirect();
        using var client = new HttpClient(handler);
        Assert.IsNull(await SodaShareLyrics.FetchAsync(client, "https://qishui.douyin.com/s/a_-z/"));
        Assert.AreEqual("https://music.douyin.com/qishui/share/track?track_id=123456789012",
            handler.Visited[1].AbsoluteUri);
    }

    [TestMethod]
    public void Bug882_SameStampTranslationAndPlaceholderFiltering()
    {
        var track = MediaSnapshot.Disconnected with
            { IsConnected = true, SourceId = "KwMusic.exe", Title = "Demo", Artist = "Artist", Duration = 60 };
        var data = """{"status":200,"data":{"songinfo":{"id":"123","songName":"Demo","artist":"Artist","duration":60},"lrclist":[{"lineLyric":"hello","time":2},{"lineLyric":"你好","time":2},{"lineLyric":"second","time":5}]}}"""u8;
        var result = KuwoShareLyrics.Parse(data.ToArray(), track, "123");
        Assert.AreEqual("你好", result!.Document.Lines[0].Translation);
        var page = """{"audioWithLyricsOption":{"trackName":"Demo","artistName":"Artist","duration":60,"lyrics":{"sentences":[{"startMs":100,"endMs":500,"text":"暂无歌词"},{"startMs":600,"endMs":1100,"text":"作曲：A"},{"startMs":1500,"endMs":3500,"text":"hello"},{"startMs":5000,"endMs":6500,"text":"second"}]}}}"""u8;
        Assert.AreEqual(3, SodaShareLyrics.Parse(page, "123", false)!.Lyrics.Document.Lines.Count);
        Assert.AreEqual(2, SodaShareLyrics.Parse(page, "123")!.Lyrics.Document.Lines.Count);
    }

    [TestMethod]
    public void Bug883_RecordingLookupsAndCacheAreScopedToTheSelectedTrack()
    {
        var previous = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings();
            var settings = SettingsManager.Current;
            var request = new LyricsRequest("Example", "Solo", "Album", 185.5, null, SourceAppId: "Spotify.exe");
            const string source = LyricsSourceCatalog.QQMusic;
            var automatic = new LyricsResult(source,
                new LyricDocument([new LyricLine(1, 2, "one")], LyricsSyncType.LineSynced, "Lrc")) { TimingKey = "id1" };
            var selected = automatic with { TimingKey = "id2" };
            var merged = MediaSnapshot.Disconnected with
            {
                SourceId = "cn.toside.music", LyricsSourceId = LxMusicMediaProvider.LxMusicSourceId,
                Duration = 202, LyricsSourceDuration = 185.5, Title = "Example", Artist = "Solo", LyricsAlbum = "Album"
            };
            var aliasSettings = new AppSettings();
            Assert.IsTrue(SongLyricsChoice.Remember(aliasSettings, SongLyricsChoice.Request(merged), new(source, selected)));
            Assert.AreEqual("id2", SongLyricsChoice.Match(aliasSettings.SongLyricsChoices,
                request with { SourceAppId = LxMusicMediaProvider.LxMusicSourceId })?.Entry);
            Assert.AreEqual("cn.toside.music", merged.SourceId);
            var cache = new LyricsCache();
            cache.Set("first", automatic, new(request));
            cache.Set("unverified", automatic, new(request with { DurationSeconds = null }));
            cache.Set("other", automatic, new(request with { Artist = "Other" }));
            Assert.IsTrue(SongLyricsChoice.Remember(settings, request, new(source, selected)));
            Assert.IsFalse(LyricsCacheInvalidationPolicy.ShouldClearCache(nameof(AppSettings.SongLyricsChoices), null));
            Assert.IsTrue(cache.TryGetValue("first", out var picked));
            Assert.AreSame(selected, picked);
            Assert.IsFalse(cache.TryGetValue("unverified", out var unverified));
            Assert.IsNull(unverified);
            Assert.IsTrue(cache.TryGetValue("other", out var untouched));
            Assert.AreSame(automatic, untouched);
            var records = JsonSerializer.Deserialize<SongLyricsChoice[]>(JsonSerializer.Serialize(settings.SongLyricsChoices))!;
            var unknown = request with { DurationSeconds = null };
            Assert.AreEqual("id2", SongLyricsChoice.Match(records, unknown)?.Entry);
            Assert.IsNull(SongLyricsChoice.Match(records, unknown with { Album = "Other" }));
            Assert.AreEqual("id2", SongLyricsChoice.Match(records, request with { DurationSeconds = 187.5 })?.Entry);
            Assert.IsNull(SongLyricsChoice.Match(records, request with { DurationSeconds = 190 }));
            Assert.IsTrue(SongLyricsChoice.Remember(settings, request with { DurationSeconds = 187 }, null));
            Assert.AreEqual(0, settings.SongLyricsChoices.Count);
            Assert.IsTrue(cache.TryGetValue("first", out var restored));
            Assert.AreSame(automatic, restored);
            Assert.IsTrue(cache.TryGetValue("other", out _));
            var preview = new LyricsRequest("Preview", "Band", "", 30, null, SourceAppId: "kwmusic.exe");
            SongLyricsChoice.Remember(settings, preview, new(source, selected));
            Assert.AreEqual("id2", SongLyricsChoice.Match(settings.SongLyricsChoices, preview with
                { DurationSeconds = null, ChoiceDurationSeconds = 30 })?.Entry);
        }
        finally { SettingsManager.Current = previous; }
    }

    [TestMethod]
    public void Bug884_EnglishMarkersMustFillTheWholeLine()
    {
        foreach (var line in new[] { "Piano lyrics...", "You're instrumental to me", "Techno lyrics all night", "A song with no lyrics" })
            Assert.IsFalse(LyricPlaceholderPolicy.IsPlaceholder(line));
        Assert.IsTrue(LyricPlaceholderPolicy.IsPlaceholder("(Instrumental)"));
        Assert.IsTrue(LyricPlaceholderPolicy.IsPlaceholder("No Lyrics Available"));
    }

    [TestMethod]
    public void Bug885_Bug886_Bug887_FocusBrowserAndResourceLifecycle()
    {
        var code = File.ReadAllText(Path.Combine(AppRoot(), "Views/Windows/FocusLyricsWindow.cs"));
        foreach (var flag in new[] { "AllowExternalDrop", "IsPinchZoomEnabled", "IsSwipeNavigationEnabled",
            "AreHostObjectsAllowed", "AreDefaultScriptDialogsEnabled", "IsPasswordAutosaveEnabled",
            "IsGeneralAutofillEnabled", "IsBuiltInErrorPageEnabled" })
            StringAssert.Contains(code, flag + " = false");
        foreach (var name in new[] { "FrameNavigationStarting", "NewWindowRequested", "PermissionRequested",
            "LaunchingExternalUriScheme", "DownloadStarting" })
        {
            StringAssert.Contains(code, name + " += Reject");
            StringAssert.Contains(code, name + " -= Reject");
        }
        StringAssert.Contains(code, "_sleeveChanged || mustForceFull || changedSong");
        StringAssert.Contains(code, "_sleeve = null;");
    }

    [STATestMethod]
    public void Bug888_Bug889_PooledSleevesKeepTransparentPixelsAndDetachedDecoder()
    {
        var png = File.ReadAllBytes(Path.Combine(AppRoot(), "Assets/Turntable/SupportersGold.png"));
        _ = System.Windows.Application.ResourceAssembly;
        var record = new BitmapImage();
        record.BeginInit();
        record.CacheOption = BitmapCacheOption.OnLoad;
        record.UriSource = new Uri("pack://application:,,,/AFMediaBar;component/Assets/Turntable/SupportersGold.png");
        record.DecodePixelWidth = 720;
        record.EndInit();
        Assert.AreEqual(720, record.PixelWidth);
        var decoded = (BitmapImage)new ByteArrayToImageSourceConverter().Convert(png, typeof(BitmapImage), null!,
            CultureInfo.InvariantCulture)!;
        Assert.IsTrue(decoded.IsFrozen);
        Assert.IsFalse(decoded.StreamSource.CanRead);
        var vinyl = SleevePress.Make(decoded, default).Vinyl;
        var pixels = new byte[vinyl.PixelWidth * vinyl.PixelHeight * 4];
        vinyl.CopyPixels(pixels, vinyl.PixelWidth * 4, 0);
        Assert.AreEqual(0, pixels[3]);
        Assert.AreEqual(0, pixels[4 * (256 * 512 + 256) + 3]);
        Assert.IsTrue(pixels.Length > 0 && pixels[4 * (256 * 512 + 32) + 3] != 0);
        StringAssert.Contains(File.ReadAllText(Path.Combine(AppRoot(), "Views/Pages/ThanksPage.xaml")), "DecodePixelWidth=\"720\"");
        if (Environment.GetEnvironmentVariable("MELOS_AUDIT_VISUALS") is not { } output) return;
        var surface = new DrawingVisual();
        using (var dc = surface.RenderOpen())
        {
            dc.DrawRectangle(Brushes.WhiteSmoke, null, new(0, 0, 360, 360));
            dc.DrawRectangle(Brushes.Black, null, new(360, 0, 360, 360));
            dc.DrawImage(record, new(0, 0, 360, 360));
            dc.DrawImage(vinyl, new(412, 52, 256, 256));
        }
        var target = new RenderTargetBitmap(1440, 720, 192, 192, PixelFormats.Pbgra32);
        target.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        Directory.CreateDirectory(output);
        using var destination = File.Create(Path.Combine(output, "BUG-888-889-sleeves-192dpi.png"));
        encoder.Save(destination);
    }

    [TestMethod]
    public void Bug890_EnhancedLrcCuesAndOffsets()
    {
        var doc = LyricsTextParser.Parse("[offset:200]\n[00:01.00]<00:01.00>Hello <00:02.00>world<00:03.000>\n[00:04.00]End",
            translationText: "[00:00.80]<00:00.80>你好", filterInfoLines: false);
        var first = doc.Lines.First();
        Assert.AreEqual("Hello world", first.Text);
        Assert.AreEqual("你好", first.Translation);
        Assert.AreEqual(2, first.Words.Count);
        Assert.AreEqual(.8, first.Words[0].Start, .001);
        Assert.AreEqual(2.8, first.Words[1].End, .001);
        Assert.AreEqual(LyricsSyncType.MixedSynced, doc.SyncType);
    }

    [TestMethod]
    public void Bug891_NegativeDurationsAndOverlappingSyllables()
    {
        var qrc = LyricsTextParser.Parse("[1000,3000]甲(1000,-20)乙(1800,500)", filterInfoLines: false);
        Assert.AreEqual("甲乙", qrc.Lines.Single().Text);
        Assert.IsFalse(qrc.Lines.Single().Words.Any(w => w.Text == "甲"));
        var line = LyricTimingPolicy.Resolve([new LyricLineDraft(1, 6, "AB",
            [new(0, 4, "A"), new(1, 2, "B"), new(4.5, 4.2, "X")])], 10).Single();
        Assert.AreEqual(2, line.Words.Count);
        Assert.AreEqual(1, line.Words.First().Start, .0001);
        Assert.AreEqual(.75, LyricHighlightPolicy.ResolveProgress(line, 3)!.Value, .001);
        var cues = new CapsuleLyricCues([new(0,1,1,5,0,0,5,0), new(1,1,2,3,0,0,3,0)], true);
        Assert.AreEqual(.75, cues.SourceProgress(3, 2), .001);
    }

    [TestMethod]
    public void Bug892_SessionTruncationAndRotationRespectGraphemeBoundaries()
    {
        foreach (var group in new[] { "👩‍⚖️", "각", "🎶" })
        {
            for (int i = 1; i < group.Length; i++)
            {
                Assert.AreEqual(group.Length, MarqueeTextBoundary.SnapForward(group, i));
                Assert.AreEqual(0, MarqueeTextBoundary.SnapBackward(group, i));
            }
            var stem = new string('A', 20);
            var title = stem + group + "xx";
            Assert.AreEqual("App · " + stem + "…", ConnectionPanelStatePolicy.FormatSessionChipLabel(
                new("key", "source", "App", true, true, title)));
            var truncate = typeof(ShellTrayIconService).GetMethod("Truncate", BindingFlags.NonPublic | BindingFlags.Static)!;
            Assert.AreEqual(stem, truncate.Invoke(null, [title, 21]));
        }
    }

    [TestMethod]
    public void Bug893_VersionMarkersAndPunctuation()
    {
        var track = new TrackMetadata { Title = "Piece", Artist = "Singer", DurationMs = 200000 };
        foreach (var label in new[] { "ライブ", "ライヴ", "라이브", "インスト", "반주", "Inst.", "минусовка" })
        {
            var release = new NeteaseSearchResult("Piece", ["Singer"], label, null, 200000, "1");
            Assert.AreEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, release), label);
        }
        Assert.AreEqual(LyricsMatchPolicy.NormalizeText("桜〜気・駅"), LyricsMatchPolicy.NormalizeText("樱~气·驿"));
        track.Title = "Piece feat. Guest (Remix)";
        var remix = new NeteaseSearchResult("Piece (Remix)", ["Singer","Guest"], "", null, 200000, "1");
        Assert.AreNotEqual(MatchType.NoMatch, LyricsMatchPolicy.Evaluate(track, remix));
    }

    [TestMethod]
    public void Bug894_ArtistScriptAliasesRemainSeparateFromVersions()
    {
        foreach (var name in new[] { "Beyoncé", "Dvořák", "Céline Dion", "Official髭男dism" })
        {
            Assert.IsTrue(QQMusicDesktopCatalog.SameArtist(name, name + " (艺名)", true), name);
            Assert.IsFalse(QQMusicDesktopCatalog.SameArtist(name, name + " (Live)", true));
        }
        Assert.IsTrue(QQMusicDesktopCatalog.SameArtist("水樹奈々", "水樹奈々 (Nana Mizuki)", true));
    }
}
