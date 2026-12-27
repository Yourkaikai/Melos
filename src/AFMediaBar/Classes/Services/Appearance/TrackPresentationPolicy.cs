using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>Caption/artwork changes are separate from high-frequency position and playback snapshots.</summary>
public static class TrackPresentationPolicy
{
    public static TrackPresentationChange Compare(MediaSnapshot? previous, MediaSnapshot next) => previous is null
        ? default
        : new(
            previous.IsConnected != next.IsConnected || previous.Title != next.Title || previous.Artist != next.Artist ||
            previous.SourceId != next.SourceId || previous.SourceName != next.SourceName || !PlaybackIdentity.Matches(previous, next),
            !ReferenceEquals(previous.Artwork, next.Artwork));

    public static bool ShouldAnimate(bool initialized, bool visible, bool connected, bool closing, MotionProfile motion, double strength) =>
        initialized && visible && connected && !closing && motion.UseDecorativeEffects && double.IsFinite(strength) && strength > 0;
}

/// <summary>记录曲目文案和封面是否各自发生变化。 / Indicates whether the track caption and artwork changed independently.</summary>
public readonly record struct TrackPresentationChange(bool CaptionChanged, bool ArtworkChanged)
{
    public bool HasChanges => CaptionChanged || ArtworkChanged;
}
