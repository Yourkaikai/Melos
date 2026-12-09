using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Media;
using static AFMediaBar.Classes.Services.MediaSessionSelectionService;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class NativeVideoSelectionTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void NativeVideoCannotBeatPlayingOrPausedMusicOrConnectAlone(bool allowBrowserAutoFollow)
    {
        var quark = Candidate("QuarkCloudDrive", null, plays: true, focused: true);
        var unknownVideo = Candidate("Example.VideoApp", MediaPlaybackType.Video, plays: true, focused: true);
        var mislabeledQuarkVideo = Candidate("QuarkCloudDrive", MediaPlaybackType.Music, plays: true, focused: true);
        foreach (var video in new[] { quark, unknownVideo, mislabeledQuarkVideo })
        {
            foreach (var plays in new[] { true, false })
            {
                var qq = Candidate("Tencent.QQMusic", MediaPlaybackType.Music, plays, focused: false);
                Assert.AreEqual(1, ResolveAutomaticIndex([video, qq], allowBrowserAutoFollow));
                Assert.AreEqual(0, ResolveAutomaticIndex([qq, video], allowBrowserAutoFollow));
            }

            Assert.AreEqual(-1, ResolveAutomaticIndex([video], allowBrowserAutoFollow));
        }
    }

    [TestMethod]
    public void OnlyKnownMusicRemainsEligibleEvenWhenOtherAppsClaimMusic()
    {
        var video = Candidate("QuarkCloudDrive", MediaPlaybackType.Video, plays: true, focused: true);
        var appleMusic = Candidate("MSEdge.music.apple.com", MediaPlaybackType.Video, plays: true, focused: false);
        var unknownAudio = Candidate("Example.AudioApp", MediaPlaybackType.Music, plays: true, focused: false);
        var untypedAudio = Candidate("Example.UntypedAudio", null, plays: true, focused: false);
        foreach (var player in new[] { appleMusic, Candidate("Spotify.exe", MediaPlaybackType.Music, plays: true, focused: false) })
            Assert.AreEqual(1, ResolveAutomaticIndex([video, player], allowBrowserAutoFollow: false));

        var browser = Candidate("chrome.exe", MediaPlaybackType.Video, plays: true, focused: false);
        foreach (var rejected in new[] { browser, unknownAudio, untypedAudio })
            Assert.AreEqual(-1, ResolveAutomaticIndex([video, rejected], allowBrowserAutoFollow: true));
    }

    [TestMethod]
    public void PausedQqCannotSwitchToExcludedVideoAndManualSelectionStaysPinned()
    {
        var grace = TimeSpan.FromSeconds(1);
        var prior = new MediaAutoSwitchSignals(true, false, false, false, false, true, true, grace, grace);
        Assert.AreEqual(MediaAutoSwitchDecision.Switch, MediaAutoSwitchPolicy.Resolve(prior));
        var actualVideoCandidate = Candidate("QuarkCloudDrive", MediaPlaybackType.Music, plays: true, focused: true);
        Assert.AreEqual(MediaAutoSwitchDecision.Stay,
            MediaAutoSwitchPolicy.Resolve(prior with { HasPlayingReplacement = actualVideoCandidate.IsUsable }));
        Assert.AreEqual(MediaAutoSwitchDecision.Stay,
            MediaAutoSwitchPolicy.Resolve(prior with { IsManualSelection = true }));
    }

    [TestMethod]
    public async Task UnintegratedSourcesAreNeverOfferedOrTargetedByTransport()
    {
        foreach (var source in new[] { "QuarkCloudDrive", "quark_cloud_drive.exe", "QuarkBrowser", "quark.exe", "chrome.exe", "firefox.exe", "GenericMusicApp", "VLC.exe", "PotPlayerMini64.exe" })
        {
            Assert.IsTrue(MediaSourceKindPolicy.IsBlockedSource(source));
            Assert.IsTrue(MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(source, MediaPlaybackType.Music));
            Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed(source, new SmtcSourceFilterSettings(false, [])));
            Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed(source, new SmtcSourceFilterSettings(true, [source])));
            var saved = new SmtcSourceFilterSettings(true, [source, "Tencent.QQMusic"]).Normalize();
            CollectionAssert.AreEqual(new[] { "Tencent.QQMusic" }, saved.AllowedSourceIds!.ToArray());
            Assert.AreEqual(0, (await NativeMediaTransport.FindCurrentAsync(source)).Length);
        }
        foreach (var source in new[] { "Tencent.QQMusic", "cloudmusic.exe", "AppleMusic", "Spotify.exe", "YouTubeMusic.Web.chrome", "MusicBee.exe", "MusicPlayer2.exe" })
        {
            Assert.IsFalse(MediaSourceKindPolicy.IsBlockedSource(source));
            Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(source, new SmtcSourceFilterSettings(true, [source])));
        }
    }

    private static AutomaticSelectionCandidate Candidate(string id, MediaPlaybackType? type, bool plays, bool focused) =>
        new(!MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(id, type),
            MediaSourceKindPolicy.IsBrowser(id), plays, plays, focused);
}
