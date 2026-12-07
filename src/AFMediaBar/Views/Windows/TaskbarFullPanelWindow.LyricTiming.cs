using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;

namespace AFMediaBar.Views.Windows;

internal readonly record struct PanelLyricTimingTarget(
    string Key,
    string SourceId,
    string SourceName,
    string? PlayerKey,
    string Title,
    string Artist)
{
    internal static PanelLyricTimingTarget? FromSnapshot(MediaSnapshot? snapshot) =>
        snapshot is { LyricTimingKey: { } key }
            ? new(
                key,
                snapshot.SourceId,
                snapshot.SourceName,
                LyricTimingPolicy.CreatePlayerKey(snapshot.SourceId, snapshot.SourceName),
                snapshot.Title,
                snapshot.Artist)
            : null;
}

public partial class TaskbarFullPanelWindow
{
    internal event Action? LyricTimingTargetChanged;

    internal PanelLyricTimingTarget? CurrentLyricTimingTarget
    {
        get
        {
            var displayed = PanelLyricTimingTarget.FromSnapshot(_snapshot);
            var current = PanelLyricTimingTarget.FromSnapshot(_mediaSessionService.CurrentSnapshot);
            return !_isClosing && displayed == current ? displayed : null;
        }
    }
}
