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
}
