using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Services.MediaSessionSelectionService;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class MediaSourceCompatibilityTests
{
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
    public void AutomaticSelectionPrefersMusicPlayersAndOnlyAutoSelectsFreshPlayingBrowsersWhenAlone()
    {
        // 1. Desktop music player wins even when paused and browser is actively playing.
        var desktopAndBrowser = new[]
        {
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: true, IsPlayingClaimed: true, IsFocused: true),
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: false, IsPlayingTrusted: false, IsPlayingClaimed: false, IsFocused: false)
        };
        Assert.AreEqual(1, ResolveAutomaticIndex(desktopAndBrowser));

        // 2. When NO desktop music player exists, an actively playing browser with a fresh timeline IS auto-selected.
        var freshPlayingBrowserOnly = new[]
        {
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: false, IsPlayingClaimed: true, IsFocused: false),
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: true, IsPlayingClaimed: true, IsFocused: true)
        };
        Assert.AreEqual(1, ResolveAutomaticIndex(freshPlayingBrowserOnly));

        // 3. Stale 0:00 browser claiming Playing or paused browser is NEVER auto-selected.
        var staleAndPausedBrowsers = new[]
        {
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: false, IsPlayingClaimed: true, IsFocused: true),
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: false, IsPlayingClaimed: false, IsFocused: false)
        };
        Assert.AreEqual(-1, ResolveAutomaticIndex(staleAndPausedBrowsers));
    }
}
