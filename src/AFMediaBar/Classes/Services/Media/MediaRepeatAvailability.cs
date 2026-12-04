using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>根据媒体源和当前循环模式决定按钮可用性。 / Determines repeat-button availability for a media source and its current mode.</summary>
public static class MediaRepeatAvailability
{
    internal static bool IsQQMusic(string? sourceId) =>
        string.Equals(sourceId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(System.IO.Path.GetFileName(sourceId), "QQMusic.exe", StringComparison.OrdinalIgnoreCase);

    internal static bool UsesNativeMode(string? sourceId) =>
        IsQQMusic(sourceId) || NetEaseTransport.IsSource(sourceId) || KugouClientControls.IsSource(sourceId);

    public static bool IsClickable(MediaRepeatMode mode, string? sourceId) =>
        mode != MediaRepeatMode.Unavailable && !string.IsNullOrEmpty(sourceId);
}
