using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 媒体来源种类判定：媒体条只管音乐，浏览器页面音频不接管——识别表必须盖住
/// Chromium 派生浏览器（Comet/Arc/Brave/Vivaldi/Opera 用自有 AUMId，只认 chrome/msedge 会漏），
/// 且音乐播放器的 AUMId 不得误判为浏览器。
/// Media-source kind rules: the bar manages music only and browsers never take over — the identification
/// table must cover Chromium-derived browsers (their own AUMIds), and music players must never be
/// misclassified as browsers.
/// </summary>
[TestClass]
public sealed class MediaSourceKindPolicyTests
{
    [TestMethod]
    public void ChromiumDerivedBrowsersAreRecognised()
    {
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("Comet"));
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("arc"));
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("BraveSoftware/Brave"));
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("Vivaldi"));
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("Opera"));
        // 经典两家仍有效。/ The two classics still work.
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("chrome.exe"));
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("Microsoft.MicrosoftEdge"));
        Assert.IsTrue(MediaSourceKindPolicy.IsBrowser("firefox"));
    }

    [TestMethod]
    public void MusicPlayersAreNeverBrowsers()
    {
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("QQMusic.exe"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("cloudmusic"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("Spotify.exe"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("foobar2000"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser(""));
    }

    [TestMethod]
    public void FamilyMatchingSupportsTheRecreationGrace()
    {
        Assert.AreEqual("chrome", MediaSourceKindPolicy.GetBrowserFamily("Chrome"));
        Assert.AreEqual("comet", MediaSourceKindPolicy.GetBrowserFamily("COMET"));
        Assert.IsNull(MediaSourceKindPolicy.GetBrowserFamily("QQMusic.exe"));
        Assert.IsTrue(MediaSourceKindPolicy.IsSameBrowserSource("comet", "Comet"));
        Assert.IsFalse(MediaSourceKindPolicy.IsSameBrowserSource("comet", "chrome"));
        Assert.IsFalse(MediaSourceKindPolicy.IsSameBrowserSource("QQMusic.exe", "QQMusic.exe"));
    }

    [TestMethod]
    public void DedicatedMusicWebAppsAreNotTreatedAsGenericBrowsers()
    {
        const string ytMusicChromePwa = "Chrome._crx_cinhimbnkkaeohfgghhklpknlkffjgod";
        const string ytMusicEdgePwa = "MSEdge._crx_cinhimbnkkaeohfgghhklpknlkffjgod";

        Assert.IsTrue(MediaSourceKindPolicy.IsDedicatedMusicWebApp(ytMusicChromePwa));
        Assert.IsTrue(MediaSourceKindPolicy.IsDedicatedMusicWebApp(ytMusicEdgePwa));
        Assert.IsTrue(MediaSourceKindPolicy.IsDedicatedMusicWebApp("youtube-music.exe"));
        Assert.IsTrue(MediaSourceKindPolicy.IsDedicatedMusicWebApp("ytmdesktop.exe"));

        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser(ytMusicChromePwa));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser(ytMusicEdgePwa));
        Assert.IsNull(MediaSourceKindPolicy.GetBrowserFamily(ytMusicChromePwa));
        Assert.IsFalse(MediaSourceKindPolicy.IsDedicatedMusicWebApp("chrome.exe"));
    }

    [TestMethod]
    public void CanonicalFamilyMatchesAumidVariantsForKnownPlayers()
    {
        Assert.AreEqual("netease", MediaSourceKindPolicy.TryResolveCanonicalFamily("cloudmusic"));
        Assert.AreEqual("netease", MediaSourceKindPolicy.TryResolveCanonicalFamily("cloudmusic.exe"));
        Assert.AreEqual("kugou", MediaSourceKindPolicy.TryResolveCanonicalFamily("kugou"));
        Assert.AreEqual("kugou", MediaSourceKindPolicy.TryResolveCanonicalFamily("KuGou.exe"));
        Assert.AreEqual("kugou", MediaSourceKindPolicy.TryResolveCanonicalFamily("kgmusic.exe"));
        Assert.AreEqual("sodamusic", MediaSourceKindPolicy.TryResolveCanonicalFamily("SodaMusic.exe"));
        Assert.AreEqual("lxmusic", MediaSourceKindPolicy.TryResolveCanonicalFamily("cn.toside.music.desktop"));
        Assert.AreEqual("lxmusic", MediaSourceKindPolicy.TryResolveCanonicalFamily("lx-music-desktop.exe"));
        Assert.AreEqual("anylisten", MediaSourceKindPolicy.TryResolveCanonicalFamily("any-listen.exe"));
        Assert.AreEqual("aimp", MediaSourceKindPolicy.TryResolveCanonicalFamily("AIMP.exe"));
        Assert.AreEqual("foobar2000", MediaSourceKindPolicy.TryResolveCanonicalFamily("foobar2000.exe"));
        Assert.AreEqual("foobar2000", MediaSourceKindPolicy.TryResolveCanonicalFamily("foobar2000"));
        Assert.AreEqual("foobar2000", MediaSourceKindPolicy.TryResolveCanonicalFamily("Resolute.foobar2000modern_12345!App"));
        Assert.AreEqual("youtubemusic", MediaSourceKindPolicy.TryResolveCanonicalFamily("Chrome._crx_cinhimbnkkaeohfgghhklpknlkffjgod"));
        Assert.IsNull(MediaSourceKindPolicy.TryResolveCanonicalFamily("chrome.exe"));
    }
}
