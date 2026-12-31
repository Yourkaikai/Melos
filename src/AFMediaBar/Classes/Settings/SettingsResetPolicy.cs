namespace AFMediaBar.Classes.Settings;

/// <summary>
/// 恢复与撤销共用同一组字段边界。未经用户明确选择，页面不能恢复其它页面或个人数据。
/// Reset and undo use the same field boundaries. A page cannot restore other surfaces or personal data.
/// </summary>
internal static class SettingsResetPolicy
{
    // Login, calibrations and history are never a source of preferences. The preferences snapshot on
    // disk uses empty data, and actual resets always use the latest live data, even for legacy snapshots.
    internal static AppSettings WithPersonalDataFrom(AppSettings preferences, AppSettings data)
    {
        var result = preferences.Clone();
        result.QQMusicFavorite = result.QQMusicFavorite with { CookieCipher = data.QQMusicFavorite.CookieCipher };
        result.NetEaseFavorite = result.NetEaseFavorite with { CookieCipher = data.NetEaseFavorite.CookieCipher };
        result.QuickLaunch = data.QuickLaunch;
        result.LyricTimingOffsets = data.LyricTimingOffsets;
        result.LyricsFolders = data.LyricsFolders;
        result.SpwLyrics = data.SpwLyrics;
        result.PreferEmbeddedLyrics = data.PreferEmbeddedLyrics;
        result.SongLyricsChoices = data.SongLyricsChoices;
        result.PlayerLyricTimingOffsets = data.PlayerLyricTimingOffsets;
        result.Update = data.Update with { AutoCheckEnabled = preferences.Update.AutoCheckEnabled };
        result.LaunchAtStartup = data.LaunchAtStartup;
        result.DesktopCard = result.DesktopCard with { IsOpen = data.DesktopCard.IsOpen };
        return result;
    }

    // A backup predates the last successful save. It may still contain a signed-out
    // account or a deleted shortcut. Timing corrections are safe to recover.
    internal static AppSettings FromBackup(AppSettings backup) =>
        WithPersonalDataFrom(backup, new AppSettings
        {
            LyricTimingOffsets = backup.LyricTimingOffsets,
            LyricsFolders = backup.LyricsFolders,
            SongLyricsChoices = backup.SongLyricsChoices,
            PlayerLyricTimingOffsets = backup.PlayerLyricTimingOffsets
        });

    // Entries are grouped by what the person is editing, not by how the JSON is nested.
    private static TaskbarExperienceSettings CapsulePreferences(AppSettings current, AppSettings source) =>
        source.TaskbarExperience with
        {
            FullPanel = current.TaskbarExperience.FullPanel,
            MediaFontSizePercent = current.TaskbarExperience.MediaFontSizePercent,
            SpectrumVisible = current.TaskbarExperience.SpectrumVisible
        };

    private static FullPanelPresentationSettings PanelPreferences(AppSettings current, AppSettings source) =>
        source.FullPanelPresentation with
        {
            // Drum belongs to the lyrics page. Theme and bilingual focus are panel controls.
            LyricDrumEnabled = current.FullPanelPresentation.LyricDrumEnabled
        };

    private static DesktopCardSettings DesktopPreferences(AppSettings current, AppSettings source) =>
        source.DesktopCard with { IsOpen = current.DesktopCard.IsOpen };

    internal static bool CanRestoreSurface(SettingsResetScope scope, AppSettings current, AppSettings source) => scope switch
    {
        SettingsResetScope.DisplayModes =>
            !SameExperience(current.TaskbarExperience, CapsulePreferences(current, source)) ||
            !SameTarget(current, source) || !SameCapsulePlacement(current, source),
        SettingsResetScope.FullPanel =>
            current.FullPanelPresentation != PanelPreferences(current, source) ||
            current.TaskbarExperience.FullPanel != source.TaskbarExperience.FullPanel,
        SettingsResetScope.DesktopCard => current.DesktopCard != DesktopPreferences(current, source),
        _ => throw new ArgumentOutOfRangeException(nameof(scope))
    };

    internal static AppSettings RestoreSurface(SettingsResetScope scope, AppSettings current, AppSettings source)
    {
        var next = current.Clone();
        switch (scope)
        {
            case SettingsResetScope.DisplayModes:
                next.TaskbarExperience = CapsulePreferences(current, source);
                next.LayoutOrientationMode = source.LayoutOrientationMode;
                next.CapsulePlacement = source.CapsulePlacement;
                next.DynamicIslandLeft = source.DynamicIslandLeft;
                next.DynamicIslandTop = source.DynamicIslandTop;
                next.DynamicIslandEdge = source.DynamicIslandEdge;
                next.DynamicIslandEdgeDocked = source.DynamicIslandEdgeDocked;
                next.DynamicIslandBackgroundMode = source.DynamicIslandBackgroundMode;
                next.TaskbarTargetMonitorDeviceIds = source.TaskbarTargetMonitorDeviceIds;
                next.TaskbarTargetMonitorDeviceId = source.TaskbarTargetMonitorDeviceId;
                next.TaskbarDock = source.TaskbarDock;
                next.MonitorDocks = source.MonitorDocks;
                next.TaskbarBarCrossAxisOffsetDip = source.TaskbarBarCrossAxisOffsetDip;
                next.TaskbarBarAvoidIcons = source.TaskbarBarAvoidIcons;
                next.TaskbarBarPositionLocked = source.TaskbarBarPositionLocked;
                break;
            case SettingsResetScope.FullPanel:
                next.FullPanelPresentation = PanelPreferences(current, source);
                next.TaskbarExperience = current.TaskbarExperience with { FullPanel = source.TaskbarExperience.FullPanel };
                break;
            case SettingsResetScope.DesktopCard:
                next.DesktopCard = DesktopPreferences(current, source);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scope));
        }
        return next;
    }

    // Normalization copies list instances. A null idle selection means automatic, an empty one means none.
    private static bool SameList<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.SequenceEqual(b));

    internal static bool SameExperience(TaskbarExperienceSettings a, TaskbarExperienceSettings b) =>
        a with { RestComponentOrder = b.RestComponentOrder, IdleComponents = b.IdleComponents } == b &&
        SameList(a.RestComponentOrder, b.RestComponentOrder) && SameList(a.IdleComponents, b.IdleComponents);

    internal static bool SameTarget(AppSettings a, AppSettings b) =>
        string.Equals(a.TaskbarTargetMonitorDeviceId, b.TaskbarTargetMonitorDeviceId, StringComparison.OrdinalIgnoreCase) &&
        (a.TaskbarTargetMonitorDeviceIds ?? []).SequenceEqual(b.TaskbarTargetMonitorDeviceIds ?? [], StringComparer.OrdinalIgnoreCase);

    internal static bool SameCapsulePlacement(AppSettings a, AppSettings b) =>
        a.CapsulePlacement == b.CapsulePlacement &&
        a.DynamicIslandLeft == b.DynamicIslandLeft &&
        a.DynamicIslandTop == b.DynamicIslandTop &&
        a.DynamicIslandEdge == b.DynamicIslandEdge &&
        a.DynamicIslandEdgeDocked == b.DynamicIslandEdgeDocked &&
        a.DynamicIslandBackgroundMode == b.DynamicIslandBackgroundMode &&
        a.LayoutOrientationMode == b.LayoutOrientationMode && a.TaskbarDock == b.TaskbarDock && a.MonitorDocks.SequenceEqual(b.MonitorDocks) &&
        a.TaskbarBarCrossAxisOffsetDip == b.TaskbarBarCrossAxisOffsetDip &&
        a.TaskbarBarAvoidIcons == b.TaskbarBarAvoidIcons && a.TaskbarBarPositionLocked == b.TaskbarBarPositionLocked;
}
