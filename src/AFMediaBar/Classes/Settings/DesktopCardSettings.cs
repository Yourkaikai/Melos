namespace AFMediaBar.Classes.Settings;

/// <summary>
/// 独立桌面音乐卡片的用户设置（开关状态、置顶、停放坐标与歌词显隐）。
/// User settings for the standalone desktop music card (open state, topmost pinning, saved position, and lyrics visibility).
/// </summary>
/// <param name="IsOpen">独立桌面卡片是否处于打开状态。 / Whether the standalone desktop music card is currently open.</param>
/// <param name="Topmost">独立桌面卡片是否始终置顶显示。 / Whether the standalone desktop music card stays topmost.</param>
/// <param name="Left">卡片上次保存的屏幕左坐标（DIP）；为 null 时使用默认停放位置。 / Last saved screen left coordinate in DIP, or null for default placement.</param>
/// <param name="Top">卡片上次保存的屏幕上坐标（DIP）；为 null 时使用默认停放位置。 / Last saved screen top coordinate in DIP, or null for default placement.</param>
/// <param name="LyricsVisible">卡片内是否展示同步歌词区域。 / Whether the synced lyrics stage is visible on the card.</param>
public sealed record DesktopCardSettings(
    bool IsOpen = false,
    bool Topmost = true,
    double? Left = null,
    double? Top = null,
    bool LyricsVisible = true)
{
    /// <summary>默认桌面卡片设置：默认关闭、置顶开启、坐标自适应、歌词开启。 / Default desktop card settings: closed, topmost on, automatic placement, lyrics visible.</summary>
    public static DesktopCardSettings Default { get; } = new();

    /// <summary>
    /// 归一化坐标：将非有限数值（NaN / Infinity）重置为 null，避免异常坐标将窗口移出可视区域；保留多屏合法负坐标。
    /// Normalizes saved coordinates: resets non-finite values (NaN / Infinity) to null while preserving valid multi-monitor negative coordinates.
    /// </summary>
    /// <returns>归一化后的设置实例。 / Normalized settings instance.</returns>
    public DesktopCardSettings Normalize() => this with
    {
        Left = Left is { } left && double.IsFinite(left) ? left : null,
        Top = Top is { } top && double.IsFinite(top) ? top : null
    };
}
