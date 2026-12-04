using AFMediaBar.Classes.Models.Layout;

using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services.Layout;

/// <summary>
/// 任务栏主题 - 横向布局（适配任务栏在屏幕顶部或底部）。
/// Taskbar theme - horizontal layout (for taskbar at top or bottom).
///
/// 特点 Features:
/// - 尺寸：300×36（在 48 DIP 任务栏里上下各留 6 DIP）
///   Size: 300×36 (leaves 6 DIPs above and below on a 48-DIP taskbar)
/// - 组件横向排列：封面 | 歌曲信息
///   Components arranged horizontally: artwork | song info
/// - 适合宽度有限的任务栏环境
///   Suitable for taskbar environment with limited width
///
/// 组件布局 Component Layout:
/// ┌────────────────────────────────────────┐
/// │  [封面]  歌曲标题 - 艺术家              │
/// │   30 DIP   240 DIP                      │
/// └────────────────────────────────────────┘
///    300 DIP × 36 DIP
/// </summary>
public static class TaskbarHorizontalLayout
{
    internal const double HeightDip = 36;
    internal const double ArtworkDiameterDip = 30;
    private const double ArtworkInsetDip = (HeightDip - ArtworkDiameterDip) / 2;

    public static LayoutSchema Create() => new()
    {
        Orientation = LayoutOrientation.Horizontal,
        Description = Translations.Get("Layout.Preset.TaskbarHorizontal"),
        Canvas = new CanvasConfig
        {
            Width = 300,
            Height = HeightDip,
            Background = "#00000000",
            CornerRadius = HeightDip / 2,
            Border = new BorderConfig
            {
                Thickness = 1.25,
                Color = "#00FFFFFF",
                TopOnly = true
            },
            Effects = new EffectsConfig
            {
                Blur = 80,
                BackgroundOpacity = 0.4
            }
        },
        Components = new List<ComponentConfig>
        {
            // 封面组件 Artwork Component
            new ComponentConfig
            {
                Id = "artwork",
                Type = "Artwork",
                SpacingAfter = 8,
                Bounds = new ComponentBounds(ArtworkInsetDip, ArtworkInsetDip, ArtworkDiameterDip, ArtworkDiameterDip),
                Properties = new Dictionary<string, object>
                {
                    ["cornerRadius"] = ArtworkDiameterDip / 2,
                    ["showPlaceholder"] = true,
                    ["placeholderIcon"] = "MusicNote220",
                    ["placeholderIconSize"] = 18.0
                }
            },

            // 歌曲信息组件 MediaText Component
            new ComponentConfig
            {
                Id = "song-info",
                Type = "MediaText",
                AutoSizePrimary = true,
                Bounds = new ComponentBounds(ArtworkInsetDip + ArtworkDiameterDip + 8, 2, 240, HeightDip - 4),
                Properties = new Dictionary<string, object>
                {
                    ["showTitle"] = true,
                    ["showArtist"] = true,
                    // 标题与歌词同字号：标题字号大于歌词时，播放起始的布局重算会把标题闪成大字再恢复
                    // （引擎与紧凑行的字号覆盖是两个写入源）。同字号后两个写入源值相等，任何路径都不闪。
                    // Title at the lyrics' size: a larger title font made the layout recompute at playback start
                    // flash the title large before recovering (the engine and the compact-inline override are two
                    // writers). Equal sizes make both writers agree, so no path flashes.
                    ["titleFontSize"] = 12.0,
                    ["artistFontSize"] = 12.0,
                    ["lyricsFontSize"] = 12.0,
                    ["artistOpacity"] = 0.5,
                    ["layout"] = "vertical",
                    ["verticalAlignment"] = "center"
                }
            }
        }
    };
}
