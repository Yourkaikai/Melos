using AFMediaBar.Classes.Models;
using Windows.Media;

namespace AFMediaBar.Classes.Services;

internal static class SystemPlaybackModePolicy
{
    internal static bool IsShuffle(MediaRepeatMode mode) =>
        mode is MediaRepeatMode.Shuffle or MediaRepeatMode.ShuffleAll or MediaRepeatMode.ShuffleOne;

    internal static MediaPlaybackAutoRepeatMode Repeat(MediaRepeatMode mode) => mode switch
    {
        MediaRepeatMode.All or MediaRepeatMode.ShuffleAll => MediaPlaybackAutoRepeatMode.List,
        MediaRepeatMode.One or MediaRepeatMode.ShuffleOne => MediaPlaybackAutoRepeatMode.Track,
        _ => MediaPlaybackAutoRepeatMode.None
    };

    internal static MediaRepeatMode From(MediaPlaybackAutoRepeatMode? repeat, bool? shuffle) => (repeat, shuffle) switch
    {
        (MediaPlaybackAutoRepeatMode.List, true) => MediaRepeatMode.ShuffleAll,
        (MediaPlaybackAutoRepeatMode.Track, true) => MediaRepeatMode.ShuffleOne,
        (_, true) => MediaRepeatMode.Shuffle,
        (MediaPlaybackAutoRepeatMode.List, _) => MediaRepeatMode.All,
        (MediaPlaybackAutoRepeatMode.Track, _) => MediaRepeatMode.One,
        (MediaPlaybackAutoRepeatMode.None, _) or (_, false) => MediaRepeatMode.Off,
        _ => MediaRepeatMode.Unavailable
    };

    // With both switches available, each step changes exactly one setting.
    internal static MediaRepeatMode Next(MediaRepeatMode current, bool repeat, bool shuffle)
    {
        if (current is MediaRepeatMode.Unavailable or MediaRepeatMode.Radar or MediaRepeatMode.Once || (!repeat && !shuffle)) return current;
        if (!repeat) return From(Repeat(current), !IsShuffle(current));
        if (!shuffle)
        {
            var next = Repeat(current) switch
            {
                MediaPlaybackAutoRepeatMode.List => MediaPlaybackAutoRepeatMode.Track,
                MediaPlaybackAutoRepeatMode.Track => MediaPlaybackAutoRepeatMode.None,
                _ => MediaPlaybackAutoRepeatMode.List
            };
            return From(next, IsShuffle(current));
        }
        return current switch
        {
            MediaRepeatMode.Off => MediaRepeatMode.All,
            MediaRepeatMode.All => MediaRepeatMode.One,
            MediaRepeatMode.One => MediaRepeatMode.ShuffleOne,
            MediaRepeatMode.ShuffleOne => MediaRepeatMode.ShuffleAll,
            MediaRepeatMode.ShuffleAll => MediaRepeatMode.Shuffle,
            _ => MediaRepeatMode.Off
        };
    }
}
