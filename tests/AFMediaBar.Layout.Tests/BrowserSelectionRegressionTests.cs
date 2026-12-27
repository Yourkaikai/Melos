using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Media;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class BrowserSelectionRegressionTests
{
    [TestMethod]
    public void Bug944_Bug1089_AudiblePlaybackMayKeepItsOriginalTimestampOrHaveNone()
    {
        var now = DateTimeOffset.UtcNow;
        bool Can(string id, DateTimeOffset stamp, MediaPlaybackType? kind = MediaPlaybackType.Music,
            bool playing = true, bool muted = false, float volume = 1) =>
            MediaSessionSelectionService.CanFollowAudioTab(id, kind, playing, stamp, now) &&
            ApplicationVolumeService.CanConfirmBrowserAudio("chrome", volume, muted);

        Assert.IsTrue(Can("chrome.exe", now));
        Assert.IsTrue(Can("chrome.exe", now, null));
        foreach (var stamp in new[] { now.AddSeconds(-16), now.AddHours(-1),
            DateTimeOffset.MinValue, MediaPlaybackClaimPolicy.WinRtEpoch })
        {
            Assert.IsTrue(Can("chrome.exe", stamp));
            Assert.IsTrue(Can("firefox.exe", stamp));
            Assert.IsFalse(Can("chrome.exe", stamp, muted: true));
            Assert.IsFalse(Can("chrome.exe", stamp, playing: false));
            Assert.IsFalse(MediaPlaybackClaimPolicy.IsTimelineFresh(stamp, now));
        }
        Assert.IsFalse(Can("chrome.exe", now.AddHours(1)));
        Assert.IsFalse(Can("chrome.exe", now, playing: false));
        Assert.IsFalse(Can("chrome.exe", now, muted: true));
        Assert.IsFalse(Can("chrome.exe", now, volume: 0));
        Assert.IsFalse(Can("chrome.exe", now, MediaPlaybackType.Video));
        Assert.IsFalse(Can("chrome.exe", now, MediaPlaybackType.Image));
        Assert.IsFalse(Can("Chrome._crx_lbcjgenimblbafdkichkjmgoloijdbmh", now));
        Assert.IsFalse(Can("MSEdge._crx_some_unknown_pwa", now));
        Assert.IsTrue(ApplicationVolumeService.CanConfirmBrowserAudio("iTunes", 0, true));
        Assert.IsTrue(MediaSessionSelectionService.MatchesBrowserMedia(true, MediaPlaybackType.Video));
    }

    [TestMethod]
    public void Bug944_RecognizesOnlyKnownBrowserAliases()
    {
        foreach (var id in new[] { "egolite", "OperaGXStable", "OperaStable", "ChromeBeta", "ChromeCanary",
                     "MSEdgeDev", "360chromeX.exe" })
            Assert.IsTrue(MediaSourceKindPolicy.CanFollowBrowser(id), id);
        foreach (var id in new[] { "Egotist", "NotChromeBeta.exe", "ChromeInstaller.exe", "Chrome.TikTok" })
            Assert.IsFalse(MediaSourceKindPolicy.CanFollowBrowser(id), id);
        var resolver = new MediaSourceProcessResolver();
        CollectionAssert.Contains(resolver.ResolveProcessNames("egolite").ToArray(), "egolite");
        foreach (string host in new[] { "egolite", "360chromeX" })
        {
            string pwa = host + "._crx_cinhimbnkkaeohfgghhklpknlkffjgod";
            CollectionAssert.Contains(resolver.ResolveProcessNames(pwa).ToArray(), host);
            CollectionAssert.Contains(YouTubeMusicFavorite.BrowserProcesses(pwa), host);
            Assert.IsFalse(AudioMonitorService.CanFollowPlayer(pwa));
        }
        Assert.IsFalse(AudioMonitorService.CanFollowPlayer("YouTubeMusic.Web:ego"));
        Assert.AreEqual("MyArtist", MediaSourceNameFormatter.GetDisplayName(@"C:\Chrome\MyArtist.exe", ""));
        Assert.AreEqual("My_Label", MediaSourceNameFormatter.GetDisplayName("My_Label!App", ""));
    }

    private static BrowserSmtcSnapshot Tab(int index, bool playing) =>
        new("egolite", $"Track{index}", "Artist", "", playing, 20, 180, DateTimeOffset.UtcNow, null);

    [TestMethod]
    public async Task Bug945_ActiveFifthTabWinsAndPausedSiblingsDoNotSuppressDiscovery()
    {
        var result = await MediaSessionCatalog.ReadBrowserCandidatesAsync(Enumerable.Range(0, 5),
            i => i == 4, (i, _) => Task.FromResult(Tab(i, i == 4)), CancellationToken.None, TimeSpan.FromSeconds(2));
        Assert.AreEqual(4, result.Count);
        Assert.AreEqual("Track4", result[0].Title);
        Assert.AreEqual("Track4", YouTubeMusicWebProvider.GetEgoDiscoveryTrack(result)?.Title);
        Assert.IsNull(YouTubeMusicWebProvider.GetEgoDiscoveryTrack([.. result, Tab(5, true)]));
    }

    [TestMethod]
    public async Task Bug945_SlowOrClosedTabsCannotConsumeOneDeadlinePerTab()
    {
        var blocked = new TaskCompletionSource<BrowserSmtcSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = await MediaSessionCatalog.ReadBrowserCandidatesAsync(Enumerable.Range(0, 6),
            i => true, (i, _) => i switch {
                0 => blocked.Task,
                1 => Task.FromException<BrowserSmtcSnapshot>(new InvalidOperationException()),
                _ => Task.FromResult(Tab(i, true))
            }, CancellationToken.None, TimeSpan.FromMilliseconds(150)).WaitAsync(TimeSpan.FromSeconds(3));
        CollectionAssert.AreEqual(new[] { "Track2", "Track3", "Track4", "Track5" }, result.Select(x => x.Title).ToArray());

        using var stop = new CancellationTokenSource();
        var canceled = MediaSessionCatalog.ReadBrowserCandidatesAsync([0], _ => true, (_, _) => blocked.Task,
            stop.Token, TimeSpan.FromSeconds(3));
        stop.Cancel();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(async () => await canceled);
        blocked.SetResult(Tab(0, false));
    }

    [TestMethod]
    public void Bug946_PortableExecutablesKeepExactIdentities()
    {
        var resolver = new MediaSourceProcessResolver();
        foreach (var (id, family, process) in new[]
        {
            (@"C:\Apps\Spotify\iTunes.exe", "itunes", "iTunes"),
            (@"D:\Apps\NeriPlayer\neri-player-desktop.exe", "neriplayer", "NeriPlayer"),
            (@"C:\Program Files\HuaweiMusic\HuaweiMusic.exe", "huaweimusic", "HuaweiMusic")
        })
        {
            Assert.AreEqual(family, MediaSourceKindPolicy.TryResolveCanonicalFamily(id));
            Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(id, default));
            Assert.IsTrue(resolver.ResolveProcessNames(id).Contains(process));
        }
        foreach (var id in new[] { @"C:\iTunes\helper.exe", "https://host/iTunes.exe", "MyHuaweiMusic.exe", "Chrome.neri-player-desktop" })
            Assert.IsNull(MediaSourceKindPolicy.TryResolveCanonicalFamily(id));
    }

    [TestMethod]
    public void Bug946_DesktopClientsHaveDiagnosticsWithoutAMediaSession()
    {
        foreach (var (process, family) in new[] { ("AIMP64", "aimp"), ("AIMP2", "aimp"), ("MyPlayerGO", "myplayergo"),
            ("Cider", "cider"), ("TIDAL", "tidal"), ("Qobuz", "qobuz"), ("Deezer", "deezer") })
        {
            var player = RunningPlayerDiagnosticPolicy.Evaluate([process], [process], [], [], default).Single();
            Assert.AreEqual(family, player.PlayerId);
            Assert.IsTrue(player.HasAudioSession);
            Assert.AreEqual(0, RunningPlayerDiagnosticPolicy.Evaluate([process], [process], [process + ".exe"], [], default).Count);
        }
    }

    [TestMethod]
    public void Bug947_ProfilesSharePermissionWithoutLeakingItToMusicAndVideoApps()
    {
        Assert.IsTrue(MediaSourceFilterPolicy.IsListed("Chrome.UserData.Profile2", ["chrome.exe"]));
        Assert.IsTrue(MediaSourceFilterPolicy.IsListed("MSEdgeDev", ["MicrosoftEdge"]));
        Assert.IsTrue(MediaSourceFilterPolicy.IsListed("308046B0AF4A39CB", ["firefox.exe"]));
        foreach (var id in new[] { "msedge", "Firefox", "NotChrome.exe", "Chrome._crx_other", "Chrome._crx_hkomlnnppghjdiehabdmefmjdnecddif" })
            Assert.IsFalse(MediaSourceFilterPolicy.IsListed(id, ["chrome.exe"]), id);
        foreach (var id in new[] { "WeChat.exe", "bilibili.exe", "Weixin.exe", "QQLive.exe" })
            Assert.IsTrue(MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(id, MediaPlaybackType.Music, true));
    }

    [TestMethod]
    public void Bug1091_ManualBrowserPermissionIncludesExplicitFamiliesWithoutFollowingQuark()
    {
        foreach (var (id, family) in new[]
        {
            ("QuarkBrowser.exe", "quark"), ("Quark.UserData.Profile2", "quark"),
            ("360se6.exe", "360se"), ("360se6.Profile", "360se"),
            ("6F193CCC56814779", "firefox"), ("e433d88eb334121f", "firefox"),
            ("CA9422711AE1A81C", "firefox"), ("ffd4edb6baa7d4c3", "firefox"),
            ("FirefoxNightly", "firefox"), ("FirefoxDeveloperEdition", "firefox")
        })
        {
            var settings = new AFMediaBar.Classes.Settings.SmtcSourceFilterSettings(true, [family + ".exe"], true);
            Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(id, settings), id);
            Assert.IsTrue(MediaSourceFilterPolicy.IsListed(family, [id]), id);
            Assert.AreEqual(family != "quark", MediaSourceKindPolicy.CanFollowBrowser(id), id);
        }
        foreach (var id in new[] { "QuarkCloudDrive", "Quark._crx_unknown", "Not360se6.exe", "360se6Installer",
            "FirefoxInstaller", "0123456789abcdef", "Chrome._crx_360se6" })
            Assert.IsFalse(MediaSourceFilterPolicy.IsListed(id, ["quark", "360se", "firefox"]), id);
        var resolver = new MediaSourceProcessResolver();
        CollectionAssert.Contains(resolver.ResolveProcessNames("360se6.exe").ToArray(), "360se6");
        CollectionAssert.DoesNotContain(resolver.ResolveProcessNames("360se6.exe").ToArray(), "360chrome");
    }

    [TestMethod]
    public void Bug947_DedicatedWebAppsUseOnlyTheirOwnBrowserForDiagnosis()
    {
        const string tidal = "Chrome._crx_hkomlnnppghjdiehabdmefmjdnecddif";
        bool HasAudio(string process) =>
            RunningPlayerDiagnosticPolicy.Evaluate([], [process], [], [tidal], default).Single().HasAudioSession;
        Assert.IsTrue(HasAudio("chrome"));
        Assert.IsFalse(HasAudio("msedge"));
        Assert.AreEqual(0, RunningPlayerDiagnosticPolicy.Evaluate(["chrome"], ["chrome"], [], [], default).Count);
    }
}
