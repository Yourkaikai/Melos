using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal sealed class StandaloneMediaSelection
{
    private (string SourceId, string Title, string Artist)? _lastPlayingTrack;

    internal MediaSnapshot? Resolve(IEnumerable<MediaSnapshot?> sources, bool allowPausedFallback)
    {
        MediaSnapshot? firstConnected = null;
        MediaSnapshot? followedTrack = null;
        foreach (var source in sources)
        {
            if (source is not { IsConnected: true })
                continue;

            var track = (source.SourceId, source.Title, source.Artist);
            if (source.IsPlaying)
            {
                _lastPlayingTrack = track;
                return source;
            }

            firstConnected ??= source;
            if (_lastPlayingTrack is { } lastPlayingTrack && lastPlayingTrack == track)
                followedTrack = source;
        }

        // Keep the resume control on the same paused track while there is no playing replacement.
        if (followedTrack is not null)
            return followedTrack;

        Clear();
        return allowPausedFallback ? firstConnected : null;
    }

    internal void Clear() => _lastPlayingTrack = null;
}
