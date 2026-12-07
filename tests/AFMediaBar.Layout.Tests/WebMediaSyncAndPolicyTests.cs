using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Services.MediaSessionSelectionService;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class WebMediaSyncAndPolicyTests
{
    [TestMethod]
    public void BrowserAutoFollowOptionPreservesDefaultAndYieldsOnlyWhenDesktopIsPaused()
    {
        Assert.IsFalse(SmtcSourceFilterSettings.Default.AutoFollowBrowserMedia);
        var enabled = (SmtcSourceFilterSettings.Default with { AutoFollowBrowserMedia = true }).Normalize();
        Assert.IsTrue(enabled.AutoFollowBrowserMedia);

        // Paused desktop player + fresh playing browser:
        // - Default (false): desktop player stays selected
        // - Enabled (true): fresh playing browser takes over
        var pausedDesktopAndPlayingBrowser = new[]
        {
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: true, IsPlayingClaimed: true, IsFocused: true),
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: false, IsPlayingTrusted: false, IsPlayingClaimed: false, IsFocused: false)
        };
        Assert.AreEqual(1, ResolveAutomaticIndex(pausedDesktopAndPlayingBrowser, allowBrowserAutoFollow: false));
        Assert.AreEqual(0, ResolveAutomaticIndex(pausedDesktopAndPlayingBrowser, allowBrowserAutoFollow: true));

        // Playing desktop player ALWAYS wins over playing browser even when AutoFollowBrowserMedia is enabled.
        var bothPlaying = new[]
        {
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: true, IsPlayingClaimed: true, IsFocused: true),
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: false, IsPlayingTrusted: true, IsPlayingClaimed: true, IsFocused: false)
        };
        Assert.AreEqual(1, ResolveAutomaticIndex(bothPlaying, allowBrowserAutoFollow: true));

        // Stale 0:00 browser NEVER wins over paused desktop player even when AutoFollowBrowserMedia is enabled.
        var pausedDesktopAndStaleBrowser = new[]
        {
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: true, IsPlayingTrusted: false, IsPlayingClaimed: true, IsFocused: true),
            new AutomaticSelectionCandidate(IsUsable: true, IsBrowser: false, IsPlayingTrusted: false, IsPlayingClaimed: false, IsFocused: false)
        };
        Assert.AreEqual(1, ResolveAutomaticIndex(pausedDesktopAndStaleBrowser, allowBrowserAutoFollow: true));
    }

    [TestMethod]
    public void DedicatedMusicWebAppsAndRegionalBrowsersAreClassifiedCleanly()
    {
        Assert.IsTrue(MediaSourceKindPolicy.IsDedicatedMusicWebApp("Chrome._/music.apple.com"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("Chrome._/music.apple.com"));
        Assert.AreEqual("Apple Music", MediaSourceNameFormatter.GetDisplayName("Chrome._/music.apple.com", "Unknown"));

        Assert.IsTrue(MediaSourceKindPolicy.IsDedicatedMusicWebApp("MSEdge._/open.spotify.com"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("MSEdge._/open.spotify.com"));
        Assert.AreEqual("Spotify", MediaSourceNameFormatter.GetDisplayName("MSEdge._/open.spotify.com", "Unknown"));

        Assert.IsTrue(MediaSourceKindPolicy.IsDedicatedMusicWebApp("Chrome._/y.qq.com"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("Chrome._/y.qq.com"));
        Assert.AreEqual("qqmusic", MediaSourceKindPolicy.TryResolveCanonicalFamily("Chrome._/y.qq.com"));

        Assert.IsTrue(MediaSourceKindPolicy.IsDedicatedMusicWebApp("Chrome._/music.163.com"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("Chrome._/music.163.com"));
        Assert.AreEqual("netease", MediaSourceKindPolicy.TryResolveCanonicalFamily("Chrome._/music.163.com"));

        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("QQBrowser.exe"));
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("360chrome.exe"));
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("quark.exe"));
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("QuarkBrowser.exe"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("QuarkCloudDrive"));
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("ego.exe"));
        Assert.AreEqual("QQ 浏览器", MediaSourceNameFormatter.GetDisplayName("QQBrowser.exe", "Unknown"));
        Assert.AreEqual("夸克浏览器", MediaSourceNameFormatter.GetDisplayName("quark.exe", "Unknown"));
        Assert.AreEqual("夸克网盘", MediaSourceNameFormatter.GetDisplayName("QuarkCloudDrive", "Unknown"));

        var resolver = new MediaSourceProcessResolver();
        CollectionAssert.Contains(resolver.ResolveProcessNames("Chrome._/music.163.com").ToArray(), "chrome_proxy");
        CollectionAssert.Contains(resolver.ResolveProcessNames("QQBrowser.exe").ToArray(), "QQBrowser");
    }

    [TestMethod]
    public void StandbyConnectionPolicySurfacesClaimedPlayingWebMusicAndOrdersItFirst()
    {
        var webMusicNoTick = new MediaSessionOption(
            Key: "chrome.exe",
            SourceId: "chrome.exe",
            DisplayName: "Google Chrome",
            IsPlaying: false,
            IsSelected: false,
            TrackTitle: "晴天 - 周杰伦 - QQ音乐",
            IsBrowser: true,
            IsClaimedPlaying: true);

        var pausedBrowser = new MediaSessionOption(
            Key: "msedge.exe",
            SourceId: "msedge.exe",
            DisplayName: "Microsoft Edge",
            IsPlaying: false,
            IsSelected: false,
            TrackTitle: "Paused Video",
            IsBrowser: true,
            IsClaimedPlaying: false);

        // Standby with a claimed-playing titled browser tab shows one-click takeover overlay.
        var resolution = ConnectionPanelStatePolicy.Resolve(
            MediaSnapshot.Disconnected,
            [],
            [webMusicNoTick],
            hasManualSelection: false);
        Assert.AreEqual(ConnectionPanelState.DesktopPausedBrowserPlaying, resolution.State);
        Assert.IsTrue(resolution.ShowFullGuideOverlay);

        // Standby with only a paused browser tab stays quiet (NoPlayerDetected).
        var quietResolution = ConnectionPanelStatePolicy.Resolve(
            MediaSnapshot.Disconnected,
            [],
            [pausedBrowser],
            hasManualSelection: false);
        Assert.AreEqual(ConnectionPanelState.NoPlayerDetected, quietResolution.State);

        // Switcher chip ordering puts unselected playing browser ahead of paused selected desktop player.
        var pausedDesktop = new MediaSessionOption("QQMusic.exe", "QQMusic.exe", "QQ 音乐", IsPlaying: false, IsSelected: true, TrackTitle: "稻香", IsBrowser: false, IsClaimedPlaying: false);
        var ordered = ConnectionPanelStatePolicy.OrderSelectableSessions([pausedDesktop, pausedBrowser, webMusicNoTick]);
        Assert.AreEqual("chrome.exe", ordered[0].Key);
        Assert.AreEqual("QQMusic.exe", ordered[1].Key);
    }

    [TestMethod]
    public void TrackMetadataNormalizerCleansChineseAndGlobalWebMusicTitles()
    {
        var neteaseWeb = TrackMetadataNormalizer.NormalizeForEnrichment("晴天 - 周杰伦 - 单曲 - 网易云音乐", "网易云音乐");
        Assert.AreEqual("晴天", neteaseWeb.Title);
        Assert.AreEqual("周杰伦", neteaseWeb.Artist);

        var qqWeb = TrackMetadataNormalizer.NormalizeForEnrichment("▶ 七里香 - 周杰伦 - QQ音乐-千万正版音乐海量无损曲库", null);
        Assert.AreEqual("七里香", qqWeb.Title);
        Assert.AreEqual("周杰伦", qqWeb.Artist);

        var spotifySong = TrackMetadataNormalizer.NormalizeForEnrichment("Blinding Lights - song and lyrics by The Weeknd | Spotify", "Spotify");
        Assert.AreEqual("Blinding Lights", spotifySong.Title);
        Assert.AreEqual("The Weeknd", spotifySong.Artist);

        var spotifyBullet = TrackMetadataNormalizer.NormalizeForEnrichment("Anti-Hero • Taylor Swift", "");
        Assert.AreEqual("Anti-Hero", spotifyBullet.Title);
        Assert.AreEqual("Taylor Swift", spotifyBullet.Artist);

        var appleWeb = TrackMetadataNormalizer.NormalizeForEnrichment("稻香 - Apple Music", "Apple Music");
        Assert.AreEqual("稻香", appleWeb.Title);
        Assert.AreEqual(string.Empty, appleWeb.Artist);

        // Existing YouTube Artist - Title convention remains intact.
        var yt = TrackMetadataNormalizer.NormalizeForEnrichment("周杰伦 - 晴天 [Official MV] - YouTube", "YouTube");
        Assert.AreEqual("晴天", yt.Title);
        Assert.AreEqual("周杰伦", yt.Artist);
    }

    [TestMethod]
    public void SecondaryLyricCleanerDropsSlashOnlyPlaceholders()
    {
        Assert.IsNull(LyricsTextParser.CleanSecondaryLyricText("//"));
        Assert.IsNull(LyricsTextParser.CleanSecondaryLyricText(" / ／ "));
        Assert.IsNull(LyricsTextParser.CleanSecondaryLyricText(" — "));
        Assert.AreEqual("你在焰火那边", LyricsTextParser.CleanSecondaryLyricText("  你在焰火那边  "));

        var settings = new LyricsSecondaryLineSettings([LyricsSecondaryLineMode.Translation, LyricsSecondaryLineMode.NextLine]);
        Assert.AreEqual("下一句", LyricsSecondaryLinePolicy.Resolve(settings, "下一句", "//", null));
    }

    [TestMethod]
    public void PostUpdateBannerPolicyAndLastSeenVersionWorkAcrossInstallAndUpgradePaths()
    {
        Assert.IsNull(UpdateSettings.Default.LastSeenVersion);
        Assert.AreEqual(
            "1.2.0",
            (UpdateSettings.Default with { LastSeenVersion = "  1.2.0  " }).Normalize().LastSeenVersion);
        Assert.IsNull(
            (UpdateSettings.Default with { LastSeenVersion = "   " }).Normalize().LastSeenVersion);

        // Brand-new install suppresses the post-update banner (first-run guide takes precedence).
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowPostUpdateBanner(true, null, "1.2.0", false));

        // Upgrade from older build with no recorded LastSeenVersion shows the banner.
        Assert.IsTrue(ConnectionPanelStatePolicy.ShouldShowPostUpdateBanner(false, null, "1.2.0", false));

        // Upgrade from older version shows the banner.
        Assert.IsTrue(ConnectionPanelStatePolicy.ShouldShowPostUpdateBanner(false, "1.1.0", "1.2.0", false));

        // Same version already seen does not show the banner.
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowPostUpdateBanner(false, "1.2.0", "1.2.0", false));

        // Already shown during this session does not show again.
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowPostUpdateBanner(false, "1.1.0", "1.2.0", true));

        // Higher seen version (downgrade / dev build) does not show the banner.
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowPostUpdateBanner(false, "1.3.0", "1.2.0", false));

        // Unparseable current version suppresses the banner.
        Assert.IsFalse(ConnectionPanelStatePolicy.ShouldShowPostUpdateBanner(false, null, "invalid", false));
    }
}
