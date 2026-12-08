using AFMediaBar.Classes.Services.Layout;

namespace AFMediaBar.Classes.Settings;

/// <summary>
/// 独立桌面音乐卡片的视觉样式家族：全部沿用 Melos 专辑色场、无色带光晕与无缝播控基因。
/// Visual style family for the standalone desktop music card, all extending Melos's living album color-field and frameless transport DNA.
/// </summary>
public enum DesktopCardStyle
{
    /// <summary>宽幅旗舰：与展开大卡同源的横版双栏桌宠大卡，左满幅封面、右 3D 双语歌词滚轮与完整播控。 / Flagship widescreen: desktop-native sibling of the expanded card with full-bleed cover and 3D bilingual lyric drum.</summary>
    FlagshipWidescreen = 0,

    /// <summary>竖版唱片：经典竖版典藏大封面卡片，带双语三行滚动歌词、进度缝与完整播控。 / Portrait vinyl: signature vertical album sleeve card with bilingual 3-line lyrics and full transport.</summary>
    PortraitVinyl = 1,

    /// <summary>极简歌词条：超薄横向悬浮玻璃歌词栏，适合码字、阅读和游戏时轻度陪伴。 / Minimal lyric bar: sleek horizontal floating lyric strip with mini artwork and whisper controls.</summary>
    MinimalLyricBar = 2,

    /// <summary>方形黑胶：1:1 画廊级满幅方形专辑封面桌面组件，悬停浮现居中播控与底部轻歌词。 / Square sleeve: gallery-grade 1:1 full-bleed album cover widget with hover transport and optional caption lyric.</summary>
    SquareSleeve = 3
}

/// <summary>
/// 独立桌面音乐卡片的尺寸档位。
/// Size presets for the standalone desktop music card.
/// </summary>
public enum DesktopCardSize
{
    /// <summary>紧凑小号（88%）。 / Compact small scale (88%).</summary>
    Small = 0,

    /// <summary>标准中号（100%）。 / Standard medium scale (100%).</summary>
    Medium = 1,

    /// <summary>舒展大号（112%）。 / Generous large scale (112%).</summary>
    Large = 2
}

/// <summary>
/// 独立桌面音乐卡片的用户设置（开关状态、置顶、停放坐标、歌词显隐、样式与自由缩放倍率）。
/// User settings for the standalone desktop music card (open state, topmost pinning, saved position, lyrics visibility, visual style, and continuous drag scale).
/// </summary>
/// <param name="IsOpen">独立桌面卡片是否处于打开状态。 / Whether the standalone desktop music card is currently open.</param>
/// <param name="Topmost">独立桌面卡片是否始终置顶显示。 / Whether the standalone desktop music card stays topmost.</param>
/// <param name="Left">卡片上次保存的屏幕左坐标（DIP）；为 null 时使用默认停放位置。 / Last saved screen left coordinate in DIP, or null for default placement.</param>
/// <param name="Top">卡片上次保存的屏幕上坐标（DIP）；为 null 时使用默认停放位置。 / Last saved screen top coordinate in DIP, or null for default placement.</param>
/// <param name="LyricsVisible">卡片内是否展示同步歌词区域。 / Whether the synced lyrics stage is visible on the card.</param>
/// <param name="Style">独立桌面卡片的视觉样式。 / Visual style preset of the desktop music card.</param>
/// <param name="Size">旧版尺寸档位枚举（仅保留用于向后兼容反序列化）。 / Legacy size preset enum retained solely for backward-compatible JSON deserialization.</param>
/// <param name="Scale">卡片自由拖拽缩放倍率（0.72–1.65，默认 1.00）。 / Continuous drag-to-resize scale factor clamped to [0.72, 1.65] (default 1.00).</param>
public sealed record DesktopCardSettings(
    bool IsOpen = false,
    bool Topmost = true,
    double? Left = null,
    double? Top = null,
    bool LyricsVisible = true,
    DesktopCardStyle Style = DesktopCardStyle.PortraitVinyl,
    DesktopCardSize Size = DesktopCardSize.Medium,
    double Scale = DesktopCardSettings.DefaultScale)
{
    /// <summary>主屏进入全屏应用或游戏且正在播放音乐时，是否在副屏角落自动弹出桌面音乐卡片，退出全屏后自动收起（不关闭用户手动打开的卡片）。 / Whether to automatically show the desktop music card on a secondary monitor when the primary monitor enters fullscreen during playback, and retract it upon exiting fullscreen without closing user-opened cards.</summary>
    public bool AutoShowOnSecondaryWhenPrimaryFullscreen { get; init; }

    /// <summary>是否隐藏桌面音乐卡片的专辑封面，仅保留歌词与播控（方形黑胶样式以封面为主体，自动保留封面）。 / Whether to hide album artwork on the desktop music card for a lyrics-and-controls layout (SquareSleeve always retains its cover).</summary>
    public bool HideArtwork { get; init; }

    /// <summary>主屏全屏时在副屏工作区自动弹出桌面卡片的目标角落（默认右下角）。 / Target corner of the secondary monitor work area where the desktop card auto-shows during primary fullscreen (default BottomRight).</summary>
    public SecondaryMonitorCorner AutoShowSecondaryCorner { get; init; } = SecondaryMonitorCorner.BottomRight;

    /// <summary>桌面卡片允许的最小自由缩放倍率。 / Minimum continuous drag-to-resize scale factor for the desktop music card.</summary>
    public const double MinimumScale = 0.72;

    /// <summary>桌面卡片允许的最大自由缩放倍率。 / Maximum continuous drag-to-resize scale factor for the desktop music card.</summary>
    public const double MaximumScale = 1.65;

    /// <summary>桌面卡片的默认原生缩放倍率（100%）。 / Default native scale factor (100%) for the desktop music card.</summary>
    public const double DefaultScale = 1.0;

    /// <summary>默认桌面卡片设置：默认关闭、置顶开启、坐标自适应、歌词开启、竖版唱片、100% 原生缩放。 / Default desktop card settings.</summary>
    public static DesktopCardSettings Default { get; } = new();

    /// <summary>
    /// 归一化设置：重置非有限坐标为 null（保留多屏合法负坐标），夹紧自由缩放倍率至 [0.72, 1.65]，并将非法枚举值回退至默认值。
    /// Normalizes saved coordinates, clamps continuous scale to [0.72, 1.65], and resets invalid enum values while preserving valid multi-monitor negative coordinates.
    /// </summary>
    /// <returns>归一化后的设置实例。 / Normalized settings instance.</returns>
    public DesktopCardSettings Normalize() => this with
    {
        Left = Left is { } left && double.IsFinite(left) ? left : null,
        Top = Top is { } top && double.IsFinite(top) ? top : null,
        Style = Enum.IsDefined(Style) ? Style : DesktopCardStyle.PortraitVinyl,
        Size = Enum.IsDefined(Size) ? Size : DesktopCardSize.Medium,
        Scale = double.IsFinite(Scale) ? Math.Clamp(Scale, MinimumScale, MaximumScale) : DefaultScale,
        AutoShowSecondaryCorner = Enum.IsDefined(AutoShowSecondaryCorner)
            ? AutoShowSecondaryCorner
            : SecondaryMonitorCorner.BottomRight
    };
}
