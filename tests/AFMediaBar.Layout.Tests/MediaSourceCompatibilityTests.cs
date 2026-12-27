using System.Security.Cryptography;
using System.Text;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Services.MediaSessionSelectionService;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class MediaSourceCompatibilityTests
{
    [TestMethod]
    public void Bug938_OnlyTheNativeStoreSessionCanVerifyLengthWithoutTimestampByAudio()
    {
        var unset = MediaPlaybackClaimPolicy.WinRtEpoch;
        const string app = AppleMusicTimeline.SourceId;
        Assert.IsTrue(MediaPlaybackClaimPolicy.CanVerifyByAudio(unset, 215, false, app));
        Assert.IsTrue(MediaPlaybackClaimPolicy.CanVerifyByAudio(default, 215, false, app.ToLowerInvariant()));
        Assert.IsFalse(MediaPlaybackClaimPolicy.CanVerifyByAudio(DateTimeOffset.UnixEpoch, 215, false, app));
        Assert.IsFalse(MediaPlaybackClaimPolicy.CanVerifyByAudio(unset, 215, true, app));
        foreach (var source in new[] { "AppleMusic.exe", "AppleInc.AppleMusicWin_nzyj5cx40ttqa!LibraryServer",
                                       "MSEdge._/music.apple.com", "chrome", "Spotify.exe" })
            Assert.IsFalse(MediaPlaybackClaimPolicy.CanVerifyByAudio(unset, 215, false, source));
    }

    [TestMethod]
    public void Bug938_AppleLibraryAudioRequiresTheDesktopPlayerAndDoesNotBypassFilters()
    {
        const string app = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";
        Assert.AreEqual(app, AppleMusicTimeline.SourceId);
        string[] both = ["AppleMusic", "AMPLibraryAgent"];
        string[] audio = ["AMPLibraryAgent"];
        var normal = SmtcSourceFilterSettings.Default;
        Assert.AreEqual(0, RunningPlayerDiagnosticPolicy.Evaluate(audio, audio, [], [], normal).Count);
        Assert.AreEqual(PlayerDiagnosticState.RunningWithoutSmtc,
            RunningPlayerDiagnosticPolicy.Evaluate(both, [], [], [], normal).Single().State);
        var playing = RunningPlayerDiagnosticPolicy.Evaluate(both, audio, [], [], normal).Single();
        Assert.AreEqual(PlayerDiagnosticState.PlayingWithoutSmtc, playing.State);
        Assert.AreEqual("AppleMusic", playing.ProcessName);
        Assert.AreEqual(PlayerDiagnosticState.ConnectedEmptyTitle,
            RunningPlayerDiagnosticPolicy.Evaluate(both, audio, [], [app], normal, [app]).Single().State);
        Assert.AreEqual(PlayerDiagnosticState.FilteredByAllowList,
            RunningPlayerDiagnosticPolicy.Evaluate(both, audio, [app], [app], new(true, ["Spotify.exe"])).Single().State);
        Assert.AreEqual(0, RunningPlayerDiagnosticPolicy.Evaluate(both, audio, [app], [app], normal).Count);
    }

    [TestMethod]
    [DataRow("moe.ouom.neriplayer.desktop", "neriplayer", "neri-player-desktop")]
    [DataRow("NeriPlayer.exe", "neriplayer", "NeriPlayer")]
    [DataRow("neri-player-desktop.exe", "neriplayer", "neri-player-desktop")]
    [DataRow("华为音乐", "huaweimusic", "HuaweiMusic")]
    [DataRow("HuaweiMusic.exe", "huaweimusic", "HuaweiMusic")]
    [DataRow("iTunes.exe", "itunes", "iTunes")]
    [DataRow("iTunes.SMTC.exe", "itunes", "iTunes")]
    [DataRow("49586DaveAntoine.MediaControllerforiTunes_publisher!App", "itunes", "iTunes")]
    public void Bug593_DesktopSessionsShareDiagnosticsAndAudioRouting(string id, string family, string process)
    {
        Assert.AreEqual(family, MediaSourceKindPolicy.TryResolveCanonicalFamily(id));
        Assert.IsTrue(RunningPlayerDiagnosticPolicy.MatchesGuidePlayer(family, id));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(id, new(true, [process + ".exe"])));
        CollectionAssert.Contains(new MediaSourceProcessResolver().ResolveProcessNames(id).ToArray(), process);
        Assert.IsFalse(MediaSourceKindPolicy.IsSupportedMusicSource("MSEdge." + id));
        Assert.IsFalse(MediaSourceKindPolicy.IsSupportedMusicSource(id + ".helper"));
    }

    [TestMethod]
    [DataRow("cn.MoeKoe.Music")]
    [DataRow("MoeKoe Music.exe")]
    [DataRow("MoeKoeMusic.exe")]
    public void Bug470_MoeKoeIsRecognizedWithoutOptingIntoOtherSources(string source)
    {
        Assert.AreEqual("moekoemusic", MediaSourceKindPolicy.TryResolveCanonicalFamily(source));
        Assert.AreEqual("MoeKoe Music", MediaSourceNameFormatter.GetDisplayName(source, "Unknown"));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(source, SmtcSourceFilterSettings.Default));
        Assert.IsFalse(MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(source, null));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(source, new(true, ["cn.MoeKoe.Music"])));
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed(source, new(true, ["KuGou.exe"])));
        CollectionAssert.Contains(new MediaSourceProcessResolver().ResolveProcessNames(source).ToArray(), "MoeKoe Music");
        var track = MediaSnapshot.Disconnected with { SourceId = source, Title = "Demo", IsConnected = true };
        Assert.IsTrue(ConnectionPanelStatePolicy.HasGuideTitle(track, "moekoemusic"));
    }

    [TestMethod]
    public void Bug469_OnlyExplicitListenOneIdentityEnablesAutomaticSelection()
    {
        const string id = "kpgjdijijmkpjjfdjdgmlilebmlggdka";
        foreach (string source in new[] { $"MSEdge._crx_{id}", $"extension://{id}/listen1.html" })
        {
            Assert.AreEqual("listen1", MediaSourceKindPolicy.TryResolveCanonicalFamily(source));
            Assert.AreEqual("Listen 1", MediaSourceNameFormatter.GetDisplayName(source, "Unknown"));
            Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(source, SmtcSourceFilterSettings.Default));
            Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed(source, new(true, ["Spotify"])));
            Assert.IsFalse(MediaSourceKindPolicy.IsBrowser(source));
            Assert.IsFalse(MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(source, null));
        }
        foreach (var other in new[] { "MSEdge", "Chrome", "Edge.Listen1", $"MSEdge.{id}", $"MSEdge._crx_{id[..^1]}b" })
            Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed(other, SmtcSourceFilterSettings.Default), other);
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("MSEdge", new(false, [], true)));
        Assert.IsTrue(MediaSourceKindPolicy.IsExcludedFromAutomaticSelection("MSEdge", Windows.Media.MediaPlaybackType.Music, true));
    }

    [TestMethod]
    public void Bug447_BackgroundArtworkCannotRewindTheSameBrowserTrack()
    {
        var latest = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "egolite", Title = "One", Artist = "A",
            IsPlaying = false, Position = 18, TimelineUpdatedAt = DateTimeOffset.UnixEpoch.AddSeconds(18)
        };
        var stale = latest with { IsPlaying = true, Position = 3, TimelineUpdatedAt = DateTimeOffset.UnixEpoch, CanSeek = true };
        var safe = MediaSessionService.PreserveNewerBrowserClock(latest, stale);
        Assert.AreEqual(latest with { CanSeek = true }, safe);
        foreach (var other in new[]
        {
            stale with { Title = "Two" }, stale with { Artist = "B" }, stale with { IsConnected = false },
            stale with { SourceId = "chrome" }, stale with { TimelineUpdatedAt = default },
            stale with { TimelineUpdatedAt = latest.TimelineUpdatedAt.AddSeconds(1) }
        })
            Assert.AreSame(other, MediaSessionService.PreserveNewerBrowserClock(latest, other));
        var client = stale with { SourceId = "QQMusic" };
        Assert.AreSame(client, MediaSessionService.PreserveNewerBrowserClock(latest with { SourceId = "QQMusic" }, client));
    }

    [TestMethod]
    public void Bug447_ConfirmedPlaybackIsNotOverwrittenByThePreviousBrowserState()
    {
        foreach (var command in new[] { "play", "pause", "toggle" })
        {
            Assert.IsFalse(MediaSessionService.ShouldRefreshAfterNativeReadback(command, published: true));
            Assert.IsTrue(MediaSessionService.ShouldRefreshAfterNativeReadback(command, published: false));
        }
        foreach (var command in new[] { "next", "previous" })
            Assert.IsTrue(MediaSessionService.ShouldRefreshAfterNativeReadback(command, published: true));
    }

    [TestMethod]
    [DataRow("spotify", "Spotify", "https://open.spotify.com/?utm_source=pwa_install")]
    [DataRow("tidal", "TIDAL", "https://tidal.com/com.tidal.web")]
    [DataRow("soundcloud", "SoundCloud", "https://soundcloud.com/discover")]
    public void Bug445_ManifestIdentityRoutesOnlyTheDedicatedMusicApp(string family, string name, string manifestId)
    {
        // Chrome 158 Page.getAppId, 2026-12-14. Chromium converts the first 16 bytes of a double SHA-256 to a-p.
        var digest = SHA256.HashData(SHA256.HashData(Encoding.UTF8.GetBytes(manifestId)));
        var id = string.Concat(Convert.ToHexString(digest, 0, 16).Select(hex => (char)('a' + Convert.ToInt32(hex.ToString(), 16))));
        foreach (var (browser, process) in new[] { ("Chrome", "chrome"), ("MSEdge", "msedge") })
        {
            var source = $"{browser}._crx_{id}";
            Assert.AreEqual(family, MediaSourceKindPolicy.TryResolveCanonicalFamily(source), source);
            Assert.IsTrue(MediaSourceKindPolicy.IsDedicatedMusicWebApp(source));
            Assert.IsFalse(MediaSourceKindPolicy.IsBrowser(source));
            Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(source, SmtcSourceFilterSettings.Default));
            Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed(source, new(true, ["QQMusic.exe"])));
            Assert.AreEqual(name, MediaSourceNameFormatter.GetDisplayName(source, "Unknown"));
            var track = MediaSnapshot.Disconnected with { SourceId = source, Title = "Track", IsConnected = true };
            Assert.IsTrue(ConnectionPanelStatePolicy.HasGuideTitle(track, family));
            var processes = new MediaSourceProcessResolver().ResolveProcessNames(source).ToArray();
            CollectionAssert.Contains(processes, process);
            CollectionAssert.DoesNotContain(processes, name);
            foreach (var unrelated in new[] { browser + ".exe", $"{browser}._crx_{id[..^1]}z", $"{browser}.{id}" })
                Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed(unrelated, SmtcSourceFilterSettings.Default), unrelated);
        }
    }

    [TestMethod]
    public void Bug444_SodaChineseSessionUsesTheDesktopIdentityWithoutRenamingIt()
    {
        const string native = "汽水音乐";
        const string desktop = "SodaMusic.exe";
        Assert.AreEqual("sodamusic", MediaSourceKindPolicy.TryResolveCanonicalFamily(native));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(native, SmtcSourceFilterSettings.Default));
        Assert.IsFalse(MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(native, null));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(native, new(true, [desktop])));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("qishui.exe", new(true, [native])));
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed(native, new(true, ["cloudmusic.exe"])));
        Assert.AreEqual(MediaSourceNameFormatter.GetDisplayName(desktop, "Unknown"),
            MediaSourceNameFormatter.GetDisplayName(native, "Unknown"));
        CollectionAssert.AreEqual(new[] { "SodaMusic" }, new MediaSourceProcessResolver().ResolveProcessNames(native).ToArray());
        var track = MediaSnapshot.Disconnected with { SourceId = native, Title = "Demo", IsConnected = true };
        Assert.IsTrue(ConnectionPanelStatePolicy.HasGuideTitle(track, "sodamusic"));
        Assert.IsTrue(SodaFavorite.Supports(track));
        Assert.AreEqual(native, track.SourceId);
    }

    [TestMethod]
    [DataRow("Chrome.汽水音乐")]
    [DataRow("汽水音乐助手")]
    [DataRow("Douyin.汽水音乐")]
    public void Bug444_OnlyTheExactLocalizedIdMayClaimTheDesktopPlayer(string unrelated)
    {
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed(unrelated, SmtcSourceFilterSettings.Default));
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed(unrelated, new(true, ["SodaMusic.exe"], true)));
        CollectionAssert.DoesNotContain(new MediaSourceProcessResolver().ResolveProcessNames(unrelated).ToArray(), "SodaMusic");
    }

    [DataTestMethod]
    [DataRow("Chrome._crx_cinhimbnkkaeohfgghhklpknlkffjgod", "YouTube Music")]
    [DataRow("MSEdge._crx_cinhimbnkkaeohfgghhklpknlkffjgod", "YouTube Music")]
    [DataRow("youtube-music.exe", "YouTube Music")]
    [DataRow("any-listen.exe", "AnyListen")]
    [DataRow("com.anylisten.desktop", "AnyListen")]
    [DataRow("AIMP.exe", "AIMP")]
    [DataRow("MusicBee.exe", "MusicBee")]
    [DataRow("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", "Apple Music")]
    [DataRow("YesPlayMusic.exe", "YesPlayMusic")]
    [DataRow("BraveSoftware/Brave", "Brave")]
    [DataRow("Arc.exe", "Arc")]
    [DataRow("Opera.exe", "Opera")]
    [DataRow("Vivaldi.exe", "Vivaldi")]
    public void FormatterProducesCleanNamesForModernPlayersAndBrowsers(string sourceId, string expected)
    {
        Assert.AreEqual(expected, MediaSourceNameFormatter.GetDisplayName(sourceId, "Unknown"));
    }

    [TestMethod]
    public void ProcessResolverMapsOpenSourceLocalAndStreamingPlayers()
    {
        var resolver = new MediaSourceProcessResolver();
        CollectionAssert.Contains(resolver.ResolveProcessNames("cn.toside.music.desktop").ToArray(), "lx-music-desktop");
        CollectionAssert.Contains(resolver.ResolveProcessNames("com.anylisten.desktop").ToArray(), "any-listen");
        CollectionAssert.Contains(resolver.ResolveProcessNames("AIMP.exe").ToArray(), "AIMP");
        CollectionAssert.Contains(resolver.ResolveProcessNames("MusicBee.exe").ToArray(), "MusicBee");
        CollectionAssert.Contains(resolver.ResolveProcessNames("SodaMusic.exe").ToArray(), "SodaMusic");
        var appleProcesses = resolver.ResolveProcessNames("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App").ToArray();
        Assert.AreEqual("AppleMusic", appleProcesses[0]);
        CollectionAssert.Contains(appleProcesses, "AMPLibraryAgent");
        CollectionAssert.Contains(resolver.ResolveProcessNames("PotPlayer64.exe").ToArray(), "PotPlayer64");
        CollectionAssert.Contains(resolver.ResolveProcessNames("Chrome._crx_cinhimbnkkaeohfgghhklpknlkffjgod").ToArray(), "chrome_proxy");
    }

    [TestMethod]
    public void Bug539_NativeNetEaseCannotChangeBrowserVolumeOrReuseAPreviousBrowserMatch()
    {
        var resolver = new MediaSourceProcessResolver();
        foreach (var source in new[] { "cloudmusic", "CloudMusic.exe", @"C:\Music\cloudmusic.exe" })
        {
            resolver.Remember(source, "网易云音乐", "msedge");
            Assert.IsTrue(resolver.Matches(source, "网易云音乐", "cloudmusic", "Cloud Music"));
            Assert.IsFalse(resolver.Matches(source, "网易云音乐", "msedge", "网易云音乐"));
            Assert.IsFalse(resolver.Matches(source, "网易云音乐", "chrome", "Chrome"));
            CollectionAssert.AreEquivalent(new[] { "cloudmusic" }, resolver.ResolveProcessNames(source)
                .Select(s => s.ToLowerInvariant()).ToArray());
        }
        Assert.IsTrue(resolver.Matches("Chrome._/music.163.com", "网易云音乐", "chrome", "Chrome"));
        Assert.IsTrue(resolver.Matches("msedge.exe", "Edge", "msedge", "Edge"));
    }

    [TestMethod]
    [DataRow("Tencent.QQMusic", "QQMusic")]
    [DataRow("QQMusic", "QQMusic")]
    [DataRow("ytmdesktop.exe", "ytmdesktop")]
    [DataRow("YouTube Music.exe", "YouTube Music")]
    [DataRow(@"D:\Players\youtube-music.exe", "youtube-music")]
    [DataRow("pear-desktop.exe", "pear-desktop")]
    [DataRow(@"C:\Music\QQMusic.exe", "QQMusic")]
    [DataRow("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", "AppleMusic")]
    [DataRow("AppleMusic.exe", "AMPLibraryAgent")]
    [DataRow("Spotify.exe", "Spotify")]
    [DataRow("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!App", "Spotify")]
    [DataRow("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [DataRow(@"C:\Apps\TIDAL.exe", "TIDAL")]
    [DataRow("Qobuz.exe", "Qobuz")]
    [DataRow(@"D:\Music\deezer.exe", "Deezer")]
    public void Bug630_NativeMusicSourceNeverTargetsAnAudibleBrowser(string source, string expected)
    {
        var resolver = new MediaSourceProcessResolver();
        var names = resolver.ResolveProcessNames(source);
        Assert.IsTrue(names.Contains(expected, StringComparer.OrdinalIgnoreCase));
        foreach (var browser in new[] { "chrome", "msedge", "chrome_proxy", "msedge_proxy", "firefox" })
        {
            resolver.Remember(source, "Playlist", browser);
            Assert.IsFalse(resolver.Matches(source, "Playlist", browser, "Playlist"), browser);
            Assert.IsFalse(names.Contains(browser, StringComparer.OrdinalIgnoreCase), browser);
            Assert.IsTrue(resolver.Matches(source, "Playlist", expected, "Music"));
        }
    }

    [TestMethod]
    [DataRow("Chrome._/music.163.com", "chrome", "cloudmusic")]
    [DataRow("Chrome._/y.qq.com", "chrome", "QQMusic")]
    [DataRow("MSEdge._/music.apple.com", "msedge", "AppleMusic")]
    [DataRow("MSEdge._/open.spotify.com", "msedge", "Spotify")]
    [DataRow("MSEdge._crx_mlagnjgnlogjknoojlbndlaohlggdfip", "msedge", "Spotify")]
    [DataRow("Chrome._crx_cinhimbnkkaeohfgghhklpknlkffjgod", "chrome", "YouTube Music")]
    public void Bug630_ExplicitWebHostKeepsItsOwnBrowserAndProxy(string source, string host, string native)
    {
        var resolver = new MediaSourceProcessResolver();
        resolver.Remember(source, "Music", native);
        Assert.IsTrue(resolver.Matches(source, "Music", host, "Browser"));
        Assert.IsTrue(resolver.Matches(source, "Music", host + "_proxy", "Browser"));
        Assert.IsFalse(resolver.Matches(source, "Music", native, "Music"));
        Assert.IsFalse(resolver.Matches(source, "Music", host == "chrome" ? "msedge" : "chrome", "Music"));
        CollectionAssert.AreEquivalent(new[] { host, host + "_proxy" }, resolver.ResolveProcessNames(source).ToArray());
    }

    [TestMethod]
    public void Bug630_UnknownSourceKeepsLearnedProcessFallback()
    {
        var resolver = new MediaSourceProcessResolver();
        resolver.Remember("example.player.custom", "Player", "ExampleAudio");
        Assert.IsTrue(resolver.Matches("example.player.custom", "Player", "ExampleAudio", "Audio"));
    }

    [TestMethod]
    public void ProcessResolverMatchesAppleMusicLibraryAgentEvenAfterRememberingMainProcess()
    {
        var resolver = new MediaSourceProcessResolver();
        const string sourceId = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App";

        resolver.Remember(sourceId, "Apple Music", "AppleMusic");

        Assert.IsTrue(resolver.Matches(sourceId, "Apple Music", "AMPLibraryAgent", string.Empty));
        Assert.IsTrue(resolver.IsRemembered(sourceId, "Apple Music", "AppleMusic"));
        Assert.IsFalse(resolver.IsRemembered(sourceId, "Apple Music", "AMPLibraryAgent"));
    }

    [TestMethod]
    public void FilterPolicyAllowsCanonicalFamilyAliasesWithoutRelaxingUnrelatedApps()
    {
        var netEaseFilter = new SmtcSourceFilterSettings(true, ["cloudmusic.exe"]).Normalize();
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("cloudmusic", netEaseFilter));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(@"{6D809377}\NetEase\CloudMusic\cloudmusic.exe", netEaseFilter));
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed("QQMusic.exe", netEaseFilter));

        var kugouFilter = new SmtcSourceFilterSettings(true, ["kugou"]).Normalize();
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("KuGou.exe", kugouFilter));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("kgmusic.exe", kugouFilter));
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed("Spotify.exe", kugouFilter));
    }

    [TestMethod]
    public void AutomaticSelectionPrefersMusicPlayersAndNeverAutoSelectsGenericBrowsers()
    {
        // 1. Desktop music player wins even when paused and browser is actively playing.
        var desktopAndBrowser = new[]
        {
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: true, IsPlayingClaimed: true, IsFocused: true),
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: false, IsPlayingTrusted: false, IsPlayingClaimed: false, IsFocused: false)
        };
        Assert.AreEqual(1, ResolveAutomaticIndex(desktopAndBrowser));

        // 2. Even when NO desktop music player exists, generic browser sessions never auto-connect (manual selection only).
        var freshPlayingBrowserOnly = new[]
        {
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: false, IsPlayingClaimed: true, IsFocused: false),
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: true, IsPlayingClaimed: true, IsFocused: true)
        };
        Assert.AreEqual(-1, ResolveAutomaticIndex(freshPlayingBrowserOnly));

        // 3. Stale 0:00 browser claiming Playing or paused browser is NEVER auto-selected.
        var staleAndPausedBrowsers = new[]
        {
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: false, IsPlayingClaimed: true, IsFocused: true),
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: false, IsPlayingClaimed: false, IsFocused: false)
        };
        Assert.AreEqual(-1, ResolveAutomaticIndex(staleAndPausedBrowsers));
    }
}
