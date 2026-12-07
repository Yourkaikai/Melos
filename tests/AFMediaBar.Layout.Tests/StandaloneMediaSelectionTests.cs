using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class StandaloneMediaSelectionTests
{
    [TestMethod]
    [DataRow("cloudmusic")]
    [DataRow("AIMP.exe")]
    [DataRow("lx-music-desktop.exe")]
    public void AFollowedSourceCanResumeTheSameTrackWhenTheWindowsSessionIsPaused(string sourceId)
    {
        var selection = new StandaloneMediaSelection();
        var playing = Track(sourceId, "First song");
        var paused = playing with { IsPlaying = false, Position = 42 };

        Assert.IsNull(selection.Resolve([paused], allowPausedFallback: false));
        Assert.AreSame(playing, selection.Resolve([playing], allowPausedFallback: false));
        Assert.AreSame(paused, selection.Resolve([paused], allowPausedFallback: false));
        Assert.AreSame(playing, selection.Resolve([playing], allowPausedFallback: false));
    }

    [TestMethod]
    public void AnotherSourceStartingPlaybackTakesOverAFormerlyPlayingPausedTrack()
    {
        var selection = new StandaloneMediaSelection();
        var playing = Track("AIMP.exe", "First song");
        var paused = playing with { IsPlaying = false };
        var replacement = Track("lx-music-desktop.exe", "Second song");
        selection.Resolve([playing], allowPausedFallback: false);

        Assert.AreSame(replacement, selection.Resolve([paused, replacement], allowPausedFallback: false));
        Assert.IsNull(selection.Resolve([paused], allowPausedFallback: false));
    }

    [TestMethod]
    public void WithoutAWindowsSessionTheFollowedPausedTrackWinsOverAnUnrelatedPausedTrack()
    {
        var selection = new StandaloneMediaSelection();
        var playing = Track("AIMP.exe", "First song");
        var paused = playing with { IsPlaying = false };
        var otherPaused = Track("cloudmusic", "Other song") with { IsPlaying = false };

        Assert.AreSame(playing, selection.Resolve([otherPaused, playing], allowPausedFallback: true));
        Assert.AreSame(paused, selection.Resolve([otherPaused, paused], allowPausedFallback: true));
        Assert.AreSame(otherPaused, selection.Resolve([otherPaused], allowPausedFallback: true));
    }

    [TestMethod]
    public void ChangingTracksOrDisconnectingReleasesThePausedSource()
    {
        var selection = new StandaloneMediaSelection();
        var playing = Track("AIMP.exe", "First song");
        var paused = playing with { IsPlaying = false };
        selection.Resolve([playing], allowPausedFallback: false);

        Assert.IsNull(selection.Resolve([paused with { Title = "Second song" }], allowPausedFallback: false));
        Assert.IsNull(selection.Resolve([paused], allowPausedFallback: false));

        selection.Resolve([playing], allowPausedFallback: false);
        Assert.IsNull(selection.Resolve([null, MediaSnapshot.Disconnected], allowPausedFallback: false));
        Assert.IsNull(selection.Resolve([paused], allowPausedFallback: false));
    }

    [TestMethod]
    public void AManualSourceChangeReleasesThePreviousAutomaticSelection()
    {
        var selection = new StandaloneMediaSelection();
        var playing = Track("cloudmusic", "First song");
        var paused = playing with { IsPlaying = false };
        selection.Resolve([playing], allowPausedFallback: false);

        selection.Clear();

        Assert.IsNull(selection.Resolve([paused], allowPausedFallback: false));
        Assert.AreSame(paused, selection.Resolve([paused], allowPausedFallback: true));
    }

    private static MediaSnapshot Track(string sourceId, string title) => MediaSnapshot.Disconnected with
    {
        IsConnected = true,
        IsPlaying = true,
        SourceId = sourceId,
        Title = title,
        Artist = "Artist"
    };
}
