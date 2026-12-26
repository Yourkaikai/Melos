using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal sealed class StandaloneMediaSelection
{
    private (string SourceId, string Title, string Artist)? _lastPlayingTrack;

    internal MediaSnapshot? Resolve(IEnumerable<MediaSnapshot?> sources, bool allowPausedFallback)
    {
        MediaSnapshot? firstConnected = null, firstPlaying = null, followed = null;
        foreach (var source in sources)
        {
            if (source is not { IsConnected: true }) continue;
            firstConnected ??= source;
            if (source.IsPlaying) firstPlaying ??= source;
            if (_lastPlayingTrack is not { } previous ||
                !string.Equals(source.SourceId, previous.SourceId, StringComparison.OrdinalIgnoreCase)) continue;
            // Preserve BUG-284: an unrelated paused recording is not evidence
            // this player is still active. While playing, ownership follows the player.
            if (source.IsPlaying || source.Title == previous.Title && source.Artist == previous.Artist) followed = source;
            if (source.IsPlaying) break;
        }

        var selected = followed is { IsPlaying: true } ? followed : firstPlaying ?? followed;
        if (selected is not null)
        {
            _lastPlayingTrack = (selected.SourceId, selected.Title, selected.Artist);
            return selected;
        }
        Clear();
        return allowPausedFallback ? firstConnected : null;
    }

    internal void Clear() => _lastPlayingTrack = null;
}
