using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class TrackPresentationPolicyTests
{
    private static MediaSnapshot Track => MediaSnapshot.Disconnected with
    {
        IsConnected = true, Title = "First track", Artist = "Artist", SourceId = "player", SourceName = "Player",
        IsPlaying = true, Position = 30, Duration = 210
    };

    [TestMethod]
    public void FirstSnapshot_HasNoOutgoingContent() =>
        Assert.IsFalse(TrackPresentationPolicy.Compare(null, Track).HasChanges);

    [TestMethod]
    public void PositionPlaybackLyricsAndAvailabilityUpdates_DoNotRestartTransition()
    {
        var previous = Track;
        var change = TrackPresentationPolicy.Compare(previous, previous with
        {
            Position = 31, IsPlaying = false, Duration = 211, CanSeek = true,
            CanSkipNext = true, TimelineUpdatedAt = DateTimeOffset.UtcNow
        });
        Assert.IsFalse(change.HasChanges);
    }

    [TestMethod]
    public void TrackMetadataChange_OnlyTransitionsCaptionsWhenAlbumIsUnchanged()
    {
        var previous = Track;
        var change = TrackPresentationPolicy.Compare(previous, previous with { Title = "Second track" });
        Assert.IsTrue(change.CaptionChanged);
        Assert.IsFalse(change.ArtworkChanged);
    }

    [TestMethod]
    public void LateArtwork_OnlyTransitionsThePhoto()
    {
        var previous = Track;
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[] { 80, 100, 200, 255 }, 4);
        bitmap.Freeze();
        var change = TrackPresentationPolicy.Compare(previous, previous with { Artwork = bitmap });
        Assert.IsFalse(change.CaptionChanged);
        Assert.IsTrue(change.ArtworkChanged);
        Assert.IsFalse(TrackPresentationPolicy.Compare(previous with { Artwork = bitmap }, previous with { Artwork = bitmap }).HasChanges);
    }

    [TestMethod]
    public void ReducedHiddenDisconnectedClosingAndZeroStrengthStates_SettleImmediately()
    {
        var full = MotionPolicy.Resolve(true, false, false);
        Assert.IsTrue(TrackPresentationPolicy.ShouldAnimate(true, true, true, false, full, 1));
        Assert.IsFalse(TrackPresentationPolicy.ShouldAnimate(false, true, true, false, full, 1));
        Assert.IsFalse(TrackPresentationPolicy.ShouldAnimate(true, false, true, false, full, 1));
        Assert.IsFalse(TrackPresentationPolicy.ShouldAnimate(true, true, false, false, full, 1));
        Assert.IsFalse(TrackPresentationPolicy.ShouldAnimate(true, true, true, true, full, 1));
        Assert.IsFalse(TrackPresentationPolicy.ShouldAnimate(true, true, true, false, full, 0));
        Assert.IsFalse(TrackPresentationPolicy.ShouldAnimate(true, true, true, false, full, double.NaN));
        Assert.IsFalse(TrackPresentationPolicy.ShouldAnimate(true, true, true, false, MotionPolicy.Resolve(true, true, false), 1));
        Assert.IsFalse(TrackPresentationPolicy.ShouldAnimate(true, true, true, false, MotionPolicy.Resolve(false, false, false), 1));
    }
}
