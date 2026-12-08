using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>根据媒体源和当前循环模式决定按钮可用性。 / Determines repeat-button availability for a media source and its current mode.</summary>
public static class MediaRepeatAvailability
{
    internal static bool IsQQMusic(string? sourceId) =>
        string.Equals(sourceId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(System.IO.Path.GetFileName(sourceId), "QQMusic.exe", StringComparison.OrdinalIgnoreCase);

    internal static bool IsFoobar(string? sourceId) =>
        MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.FoobarIdFragments);

    internal static bool UsesNativeMode(string? sourceId) =>
        IsQQMusic(sourceId) || NetEaseTransport.IsSource(sourceId) || KugouClientControls.IsSource(sourceId);

    /// <summary>
    /// 来源不支持循环模式且无可用后端时是否隐藏重复按钮，避免在浏览器或零插件 foobar2000 上留下点了无反应的禁用死按钮。
    /// Whether to hide the repeat button when repeat control is unavailable (such as browsers or plugin-free foobar2000).
    /// </summary>
    public static bool ShouldHideWhenUnavailable(string? sourceId) =>
        !string.IsNullOrWhiteSpace(sourceId) &&
        (MediaSourceKindPolicy.IsBrowser(sourceId) ||
         IsFoobar(sourceId) ||
         MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.KuwoIdFragments));

    public static bool IsClickable(MediaRepeatMode mode, string? sourceId) =>
        mode != MediaRepeatMode.Unavailable && !string.IsNullOrEmpty(sourceId);
}
