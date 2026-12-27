using System.Net.Http;
using System.Text;
using System.IO;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Services.NetEaseMusic;
using System.Reflection;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class MediaR4Tests
{
    [TestMethod]
    public void Bug1066_CookiesKeepLastValidAuthFieldAndRejectControlCharacters()
    {
        var credentials = QQMusicCookiePolicy.Parse("uin = o１２; qm_keyst=ok; qm_keyst=; skey=pair\r\nvalue; wxuin=; other=abc");
        Assert.AreEqual("qm_keyst=ok", credentials.RawCookie);
        Assert.IsFalse(credentials.IsWeChatLogin);
        Assert.AreEqual("", QQMusicCookiePolicy.NormalizeUin("１２"));
        Assert.AreEqual("", NetEaseCookiePolicy.BuildCookieString("evil; csrf=x"));
        Assert.AreEqual("MUSIC_U=ok", NetEaseCookiePolicy.Parse("MUSIC_U=ok; __csrf=ö; unknown=x").RawCookie);
        Assert.AreEqual("<Live> A <B-side>", QQMusicTrackMatchScorer.StripHtml("<Live> <em>A</em> <B-side>"));
    }

    [TestMethod]
    [DataRow(54936, "𠮷野家")]
    [DataRow(932, "こんにちは世界")]
    [DataRow(949, "안녕하세요")]
    [DataRow(950, "繁體中文歌詞")]
    [DataRow(1252, "Café déjà vu")]
    public void Bug1071_ReadsLegacySidecar(int codePage, string sample)
    {
        var path = Path.GetTempFileName();
        try
        {
            var text = "[00:01]" + sample;
            File.WriteAllBytes(path, CodePagesEncodingProvider.Instance.GetEncoding(codePage)!.GetBytes(text));
            Assert.AreEqual(text, MusicPlayer2LocalLyrics.ReadSidecar(path));
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void Bug1072_MergePureKanjiAlongsideKanaAndKeepChineseOriginal()
    {
        var doc = MusicPlayer2LocalLyrics.ReadFolderEntry("example.lrc",
            "[00:01]你好\n[00:01]Hello\n[00:02]あした\n[00:02]明天\n[00:03]世界\n[00:03]世界\n[00:03]sekai",
            new LyricsRequest("Song", "", "", 5, null))!.Document;
        Assert.AreEqual(3, doc.Lines.Count);
        Assert.AreEqual("你好", doc.Lines[0].Text);
        Assert.AreEqual("sekai", doc.Lines[2].Romanization);
    }

    [TestMethod]
    public void Bug1073_OnlyExactActiveFilesDetermineFavorite()
    {
        const string path = @"D:\Music\Album\Song.mp3";
        Assert.IsTrue(MusicPlayer2ClientControls.ExactFavorite([path], path));
        Assert.IsFalse(MusicPlayer2ClientControls.ExactFavorite([@"D:\Other\Song.mp3"], path));
        Assert.IsNull(MusicPlayer2ClientControls.ExactFavorite([path + "|1|2"], path));
        Assert.IsFalse(MusicPlayer2ClientControls.MatchesWindowTitle("Song (Live) - MusicPlayer2", "Song", "Artist"));
        Assert.IsFalse(MusicPlayer2ClientControls.MatchesWindowTitle("AC/DC - Song - MusicPlayer2", "Song", "AC & DC"));
    }

    [TestMethod]
    public async Task Bug1074_FoobarRetainsGateWhenCallerCancels()
    {
        using var blocker = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        var work = FoobarClientTimeline.ReadBoundedAsync<string>(() =>
        {
            started.Set();
            blocker.Wait(3000);
            return "late";
        }, cancel.Token);
        try
        {
            Assert.IsTrue(started.Wait(1500));
            cancel.Cancel();
            try { await work; Assert.Fail("Cancellation should stop waiting on the UIA thread."); }
            catch (OperationCanceledException) { }
            Assert.IsNull(await FoobarClientTimeline.ReadBoundedAsync(() => "second", default));
        }
        finally { blocker.Set(); }
        Assert.IsTrue(FoobarClientTimeline.TryParseWindowCaption("Artist - [X [Edition]] Title [foobar2000]",
            out var title, out _, out var album));
        Assert.AreEqual("X [Edition]", album);
        Assert.AreEqual("Title", title);
        Assert.IsTrue(FoobarClientTimeline.MatchesTrayTrack("A - B [foobar2000]", "A - B", false));
    }

    [TestMethod]
    public void Bug1081_DamagedPlayerDataIsAMiss()
    {
        Assert.IsFalse(AFMediaBar.Classes.Services.Players.NetEaseTrackMetadataReader.TryReadFromPlayingList(
            """{"list":[null]}""", "1", out _));
        Assert.IsFalse(AFMediaBar.Classes.Services.Players.NetEaseTrackMetadataReader.TryReadFromFmQueue(
            """{"currentIndex":0,"queue":[null]}""", "1", "Title", out _));
        Assert.IsFalse(LxMusicMediaProvider.TryParseStatusJson("""{"name":"\ud800","status":"playing"}""", out _));
        Assert.IsTrue(MediaSessionService.ShouldRunAppleWatchdogRefresh(DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddDays(1), TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    [DataRow("http://127.0.0.1/")]
    [DataRow("https://[::ffff:10.1.2.3]/")]
    [DataRow("http://[fe80::1]/")]
    [DataRow("http://192.168.1.2/")]
    [DataRow("https://user@cover.example/")]
    [DataRow("file:///C:/cover.jpg")]
    public void Bug1083_RejectsNonPublicArtworkUrls(string url)
    {
        Assert.IsFalse(AFMediaBar.Classes.Utils.ArtworkLoader.AllowsArtworkUrl(new Uri(url)));
        Assert.IsTrue(AFMediaBar.Classes.Utils.ArtworkLoader.AllowsArtworkUrl(new Uri("https://cover.example/a.jpg")));
    }

    [TestMethod]
    public void Bug1086_TrackChangeCancelsOnlyOutgoingCover()
    {
        var cache = new ProviderArtworkCache();
        cache.Select("A");
        Assert.IsTrue(cache.TryBeginLoad("A", default, out var previous));
        cache.Select("B");
        Assert.IsTrue(previous.IsCancellationRequested);
        Assert.IsTrue(cache.TryBeginLoad("B", default, out var current));
        cache.EndLoad("A");
        Assert.IsFalse(current.IsCancellationRequested);
        cache.Clear();
        Assert.IsTrue(current.IsCancellationRequested);
        cache.EndLoad("B");
    }

    [TestMethod]
    public void Bug1065_TrayActivationAvoidsToolWindowsAndDuplicateInstances()
    {
        Assert.IsTrue(MediaSourceActivationService.IsActivationCandidate(0x40000, 0, false, true, false, false, 960, 640));
        Assert.IsFalse(MediaSourceActivationService.IsActivationCandidate(0x40000, 0x80, false, true, true, false, 960, 640));
        Assert.IsFalse(MediaSourceActivationService.IsActivationCandidate(0, 0, false, true, true, false, 1200, 86));
        Assert.IsFalse(MediaSourceActivationService.IsActivationCandidate(0x40000, 0, true, true, false, false, 960, 640));
        Assert.IsTrue(MediaSourceActivationService.AvoidDuplicateLaunch("VLC"));
        Assert.IsTrue(MediaSourceActivationService.AvoidDuplicateLaunch("mpv"));
        Assert.IsTrue(MediaSourceActivationService.AvoidDuplicateLaunch("PotPlayerMini64"));
    }

    [TestMethod]
    public void Bug1084_SdkClientsAreBoundedBeforeTheFirstRequest()
    {
        LyricifyHttpTimeoutConfig.EnsureConfigured();
        var clients = new HashSet<HttpClient>();
        foreach (var type in new[] { typeof(Lyricify.Lyrics.Providers.Web.QQMusic.Api).BaseType!,
                     typeof(Lyricify.Lyrics.Providers.Web.QQMusic.Api), typeof(Lyricify.Lyrics.Providers.Web.SodaMusic.Api),
                     typeof(Lyricify.Lyrics.Decrypter.Krc.Helper) })
        {
            foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                if (field.FieldType == typeof(HttpClient) && field.GetValue(null) is HttpClient client)
                    clients.Add(client);
        }
        Assert.IsTrue(clients.Count >= 3);
        foreach (var client in clients)
        {
            Assert.IsTrue(client.MaxResponseContentBufferSize <= 4 * 1024 * 1024);
            var handler = typeof(HttpMessageInvoker).GetField("_handler",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(client);
            Assert.IsTrue(handler is HttpClientHandler { UseCookies: false, AllowAutoRedirect: false }
                or SocketsHttpHandler { UseCookies: false, AllowAutoRedirect: false });
        }
    }

    private sealed class CancelWhenReading(CancellationTokenSource owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            owner.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        }
    }

    [STATestMethod]
    public async Task Bug1045_RepeatCancellationDuringGetDoesNotReachTheDispatcher()
    {
        using var owner = new CancellationTokenSource();
        using var http = new HttpClient(new CancelWhenReading(owner));
        using var provider = new FoobarBeefwebProvider(new LyricsService([]), new OnlineArtworkService(),
            Dispatcher.CurrentDispatcher, http, isProcessRunning: () => true);
        typeof(FoobarBeefwebProvider).GetField("_beefwebAvailable", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(provider, true);
        Assert.IsFalse(await provider.TryCycleRepeatModeAsync(owner.Token));
        Assert.IsTrue(owner.IsCancellationRequested);
    }

    [TestMethod]
    public void Bug1057_WebAppsAndBrowserTimelineRespectTheHostAndPlaybackRate()
    {
        Assert.IsTrue(MediaSourceActivationService.UsesAppsFolder("Chrome._crx_cinhimbnkkaeohfgghhklpknlkffjgod"));
        Assert.IsFalse(MediaSourceActivationService.UsesAppsFolder("Spotify.exe"));
        Assert.IsNull(ConnectionLaunchPolicy.ShortcutSource(@"\\server\Music\Spotify.lnk"));
        var now = DateTimeOffset.UtcNow;
        var live = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true, Title = "Song", Artist = "Artist" };
        Assert.IsFalse(YouTubeMusicWebPollPolicy.IsClockStalled(live, now.AddMinutes(-1), now));
        Assert.IsTrue(YouTubeMusicFavorite.MatchesTrack(live, ["Artist"], live with { Artist = "Artist - トピック" }));
        Assert.AreEqual(YouTubeMusicControlButton.Pause, YouTubeMusicFavorite.ClassifyControlButton("一時停止"));
        Assert.AreEqual(YouTubeMusicControlButton.Next, YouTubeMusicFavorite.ClassifyControlButton("次へ", "next-button"));
        Assert.IsFalse(KuwoClientControls.IsSeekConfirmed(10, 12, 60, true, TimeSpan.FromSeconds(1), 12, playbackRate: 2));
        Assert.AreEqual(1, MediaSessionGuard.Rate(double.NaN));
    }

    [TestMethod]
    public void Bug1048_ConflictingEditionCannotSupplyAnOldClockOrSilenceNotifications()
    {
        var first = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true, Title = "Song",
            Artist = "Singer", LyricsAlbum = "Studio - Single (Explicit)", Duration = 160 };
        var notices = new TrackChangeNotificationPolicy();
        Assert.IsFalse(notices.ShouldNotify(first));
        var same = first with { LyricsAlbum = "Studio (Explicit)", Duration = 161 };
        Assert.IsTrue(PlaybackIdentity.Matches(first, same));
        Assert.IsFalse(notices.ShouldNotify(same));
        foreach (var next in new[] { first with { LyricsAlbum = "Live" }, first with { Duration = 184 },
            first with { Artist = "Other" }, first with { Title = "Next" } })
        {
            Assert.IsFalse(MediaSessionService.CanMergeProviderClock(first, next));
            Assert.IsFalse(PlaybackIdentity.Matches(first, next));
            Assert.IsTrue(notices.ShouldNotify(next));
            Assert.IsTrue(notices.ShouldNotify(first));
        }
        Assert.IsTrue(RecordingAlbum.Conflicts("Studio (Explicit) - EP", "Studio (Clean)"));
        StringAssert.Contains(TrackMetadataNormalizer.NormalizeForEnrichment("歌名（纯享版）", "歌手").Title, "纯享");
    }
}
