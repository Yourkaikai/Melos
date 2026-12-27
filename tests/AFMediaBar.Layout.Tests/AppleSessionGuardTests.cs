using AFMediaBar.Classes.Models;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class AppleSessionGuardTests
{
    [TestMethod]
    public void Bug997_ScriptActivationRejectsDialogsAndTransientWindows()
    {
        Assert.IsTrue(ITunesAutomation.CanActivate("iTunes", true, false));
        Assert.IsFalse(ITunesAutomation.CanActivate("iTunes", false, false));
        Assert.IsFalse(ITunesAutomation.CanActivate("#32770", true, false));
        Assert.IsFalse(ITunesAutomation.CanActivate("iTunesHelper", true, false));
        Assert.IsFalse(ITunesAutomation.CanActivate("Saving library", true, false));
    }

    [TestMethod]
    public void Bug999_Bug1091_RecognizesExactAppleSessionIdsWithoutAuthorizingBrowserOrLookalikes()
    {
        foreach (string id in new[] { "Apple Music", "AppleMusic.exe", @"C:\Apple\AppleMusic.exe",
            "AppleInc.AppleMusicWin_alternate!App", "AMPLibraryAgent.exe", "AMPLibraryAgent",
            @"D:\Apple Music\AMPLibraryAgent.EXE" })
        {
            Assert.IsTrue(NativeMediaTransport.IsAppleMusic(id), id);
            Assert.IsTrue(MediaSourceKindPolicy.IsSupportedMusicSource(id), id);
            var track = MediaSnapshot.Disconnected with { SourceId = id, Title = "A", Artist = "B",
                IsConnected = true, IsPlaying = true, Duration = 240, Position = 10, TimelineUpdatedAt = DateTimeOffset.UtcNow };
            Assert.IsTrue(AppleMusicFavorite.Supports(track), id);
            Assert.IsTrue(new AppleMusicTimeline().Apply(track, new object(), "", 1, DateTimeOffset.UtcNow).AppleMusicClock.HasValue, id);
        }
        foreach (string id in new[] { "chrome.music.apple.com", "MSEdge.AppleMusic.exe", "NotAMPLibraryAgent.exe", "MSEdge.AMPLibraryAgent",
            "AppleInc.AppleMusicWin_alternate!LibraryServer" })
            Assert.IsFalse(NativeMediaTransport.IsAppleMusic(id), id);
        Assert.IsFalse(NativeMediaTransport.IsStoreAppleMusic("AppleMusic.exe"));
        var guide = RunningPlayerDiagnosticPolicy.Evaluate(["AppleMusic"], ["AMPLibraryAgent"], [], [],
            SmtcSourceFilterSettings.Default).Single();
        Assert.AreEqual("Media.Diagnostic.Guide.AppleMusicPlaying", guide.GuideKey);
    }

    [TestMethod]
    public void Bug1000_Bug1091_AppleMayResumeLatestPausedHandleButNeverGuessesOnAmbiguity()
    {
        var now = DateTimeOffset.UtcNow;
        NativeSessionSignal Read(string handle) => handle switch
        {
            "stale" => new(Status.Paused, now.AddDays(-1), default),
            "paused" or "tied" => new(Status.Paused, now, default),
            "unset" => new(Status.Paused, MediaPlaybackClaimPolicy.WinRtEpoch, default),
            "changing" => new(Status.Changing, now, default),
            "unknown" => default,
            _ => new(Status.Playing, now.AddMinutes(-1), default)
        };
        string? Pick(params string[] matches) => NativeMediaTransport.SelectAppleTarget(matches, Read);
        Assert.AreEqual("new", Pick("stale", "new", "paused"));
        Assert.AreEqual("paused", Pick("stale", "paused"));
        Assert.AreEqual("paused", Pick("paused", "stale", "unset"));
        Assert.IsNull(Pick("new", "second"));
        Assert.IsNull(Pick("new", "unknown"));
        Assert.IsNull(Pick("stale", "changing"));
        Assert.IsNull(Pick("stale", "paused", "tied"));
        Assert.IsNull(Pick("unset", "unset"));
    }

    [TestMethod]
    public void Bug1001_RollbackReleasesSeekAndAcceptsFreshAppleClock()
    {
        var old = DateTimeOffset.UtcNow;
        var now = old.AddHours(-8);
        var song = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, CanSeek = true, Title = "Test",
            Duration = 180, Position = 48, TimelineUpdatedAt = old, SourceId = "AppleMusic.exe"
        };
        var timeline = new AppleMusicTimeline();
        var session = new object();
        var first = timeline.Apply(song, session, "", 1, old);
        var corrected = timeline.Apply(song with { TimelineUpdatedAt = now, Position = 49 }, session, "", 1, now);
        Assert.AreEqual(now, corrected.TimelineUpdatedAt);
        Assert.AreEqual(49d, corrected.Position);
        Assert.IsTrue(corrected.AppleMusicClock.HasValue);
        var pending = new PanelSeekConfirmation();
        pending.Begin(first, 120, old);
        Assert.AreEqual(PanelSeekOutcome.TimedOut, pending.Read(corrected, now).Outcome);
        Assert.IsFalse(pending.IsPending);
        var plain = corrected with { AppleMusicClock = null };
        Assert.AreSame(plain, MediaSessionService.RebaseExpiredClock(plain, old, now));
    }
}
