using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class PlayerFavoritesAndKuwoTests
{
    [TestMethod]
    public void KuwoParseCaptionHandlesNormalRotatedAndAmbiguousTitles()
    {
        const string raw = "酷我音乐 Melo Kugou QA 1-Melo QA-";
        var parsed = KuwoClientControls.ParseCaption(raw);
        Assert.IsNotNull(parsed);
        Assert.AreEqual("Melo Kugou QA 1", parsed.Title);
        Assert.AreEqual("Melo QA", parsed.Artist);

        // Rotating across both the marker and track text must yield the same reading.
        foreach (int shift in new[] { 1, 2, 3, 5, 11, raw.Length - 2 })
        {
            var rotated = raw[shift..] + raw[..shift];
            var reading = KuwoClientControls.ParseCaption(rotated);
            Assert.IsNotNull(reading, $"Shift {shift} failed for '{rotated}'");
            Assert.AreEqual("Melo Kugou QA 1", reading.Title);
            Assert.AreEqual("Melo QA", reading.Artist);
        }

        // Ambiguous extra hyphen preserves full text as Title without splitting arbitrarily.
        var hyphenated = KuwoClientControls.ParseCaption("酷我音乐 99 Problems-Jay-Z-");
        Assert.IsNotNull(hyphenated);
        Assert.AreEqual("99 Problems-Jay-Z", hyphenated.Title);
        Assert.AreEqual(string.Empty, hyphenated.Artist);
    }

    [DataTestMethod]
    [DataRow("酷我音乐")]
    [DataRow("酷我音乐 ")]
    [DataRow("酷我音乐 没有末尾横杠")]
    [DataRow("酷我音乐 -无歌名-")]
    [DataRow("酷我音乐 歌名无歌手-")]
    [DataRow("酷我音乐 A-B-酷我音乐 C-D-")]
    [DataRow("无关窗口标题")]
    public void KuwoParseCaptionRejectsNonTrackCaptions(string caption) =>
        Assert.IsNull(KuwoClientControls.ParseCaption(caption));

    [TestMethod]
    public void KuwoSourceClassificationFormattingAndFilteringMatchAliases()
    {
        Assert.AreEqual("kuwo", MediaSourceKindPolicy.TryResolveCanonicalFamily("KwMusic.exe"));
        Assert.AreEqual("kuwo", MediaSourceKindPolicy.TryResolveCanonicalFamily("kuwo"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("KwMusic.exe"));

        var filter = new SmtcSourceFilterSettings(true, ["kuwo"]).Normalize();
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("KwMusic.exe", filter));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("kwmusic", filter));
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed("KuGou.exe", filter));

        var resolver = new MediaSourceProcessResolver();
        CollectionAssert.Contains(resolver.ResolveProcessNames("KwMusic.exe").ToArray(), "KwMusic");
        CollectionAssert.Contains(resolver.ResolveProcessNames("kuwo").ToArray(), "KwMusic");
    }

    [TestMethod]
    public void PlayerFavoritesRoutesEachSupportedDesktopClientAndRejectsIncompleteTracks()
    {
        var baseTrack = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            Title = "Test Song",
            Artist = "Test Artist"
        };

        Assert.IsNotNull(PlayerFavorites.For(baseTrack with { SourceId = AppleMusicTimeline.SourceId }));
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = AppleMusicTimeline.SourceId, Artist = "" }));
        Assert.IsNotNull(PlayerFavorites.For(baseTrack with { SourceId = "lx-music-desktop.exe" }));
        Assert.IsNotNull(PlayerFavorites.For(baseTrack with { SourceId = "KuGou.exe" }));
        Assert.IsNotNull(PlayerFavorites.For(baseTrack with { SourceId = "KwMusic.exe" }));
        Assert.IsNotNull(PlayerFavorites.For(baseTrack with { SourceId = "SodaMusic.exe" }));

        // Disconnected or blank-title snapshots must never match.
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "KwMusic.exe", IsConnected = false }));
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "KuGou.exe", Title = "   " }));

        // Sources handled by dedicated favorite pipelines stay outside PlayerFavorites.For.
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "YouTubeMusic.Web:ego" }));
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "Spotify.exe" }));
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "Tencent.QQMusic" }));
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "cloudmusic.exe" }));
    }

    [TestMethod]
    public void YouTubeMusicBrowserProcessesScopesWebSourcesStrictly()
    {
        CollectionAssert.AreEqual(new[] { "ego" }, YouTubeMusicFavorite.BrowserProcesses("YouTubeMusic.Web:ego"));
        CollectionAssert.AreEqual(new[] { "chrome" }, YouTubeMusicFavorite.BrowserProcesses("YouTubeMusic.Web:chrome"));
        Assert.AreEqual(0, YouTubeMusicFavorite.BrowserProcesses("YouTubeMusic.Web:unknown").Length);
        CollectionAssert.AreEqual(new[] { "chrome" }, YouTubeMusicFavorite.BrowserProcesses("Chrome._crx_cinhimbnkkaeohfgghhklpknlkffjgod"));
        CollectionAssert.AreEqual(new[] { "msedge" }, YouTubeMusicFavorite.BrowserProcesses("MSEdge._crx_cinhimbnkkaeohfgghhklpknlkffjgod"));
    }

    [STATestMethod]
    public async Task DisposedProvidersAndInvalidHandlesReturnSafelyWithoutThrowing()
    {
        Assert.IsNull(KuwoFooter.Read(0));
        Assert.IsNull(SodaFavorite.ReadPlayerIcon(0, 0, 0, 20, 20));

        var kuwo = new KuwoMusicMediaProvider();
        kuwo.Dispose();
        kuwo.ForceRefreshNow();
        kuwo.Prune(MemoryPruneLevel.None);
        Assert.IsFalse(await kuwo.TryExecuteCommandAsync(MediaTransportCommand.Play));

        var soda = new SodaMusicMediaProvider();
        soda.Dispose();
        soda.ForceRefreshNow();
        soda.Prune(MemoryPruneLevel.None);
        Assert.IsFalse(await soda.TryExecuteCommandAsync(MediaTransportCommand.Play));

        var yt = new YouTubeMusicWebProvider();
        yt.Dispose();
        yt.SetSelected(true);
        yt.Discover([]);
        Assert.IsFalse(await yt.TryExecuteCommandAsync(MediaTransportCommand.Play));
    }
}
