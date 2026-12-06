using AFMediaBar.Classes.Models.Layout;

using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services.Layout;

/// <summary>
/// 任务栏主题 - 竖向布局（适配任务栏在屏幕左侧或右侧）。
/// Taskbar theme - vertical layout (for taskbar at left or right).
///
/// 特点 Features:
/// - 尺寸：80×168（适配竖向任务栏宽度）
///   Size: 80×168 (adapted for vertical taskbar width)
/// - 组件竖向排列：封面 ↓ 歌曲信息
///   Components arranged vertically: artwork ↓ song info
/// - 封面更大（58×58），文字居中对齐
///   Larger artwork (58×58), center-aligned text
///
/// 组件布局 Component Layout:
/// ┌──────────┐
/// │  [封面]  │  52×52
/// │          │
/// ├──────────┤
/// │  歌曲名  │
/// │          │  80px
/// │  艺术家  │
/// ├──────────┤
/// │ [控制]   │  24px
/// └──────────┘
///   80px × 168px
/// </summary>
public static class TaskbarVerticalLayout
{
    /// <summary>竖向任务栏预设基准宽度（DIP）。/ Base vertical taskbar preset width in DIPs.</summary>
    internal const double WidthDip = 80;

    /// <summary>竖向任务栏最小横轴缩放系数（0.35 = 28 DIP，完整适配 48px @ 150% DPI = 32 DIP 的高分窄侧栏）。/ Minimum vertical cross-axis scale factor (0.35 = 28 DIP, fitting 48px @ 150% DPI = 32 DIP narrow sidebars).</summary>
    internal const double MinimumScaleFactor = 0.35;

    /// <summary>竖向任务栏最小横轴缩放百分比。/ Minimum vertical cross-axis scale percentage.</summary>
    internal const double MinimumScalePercent = MinimumScaleFactor * 100d;

    /// <summary>启用竖向文字的最小胶囊宽度（DIP）；低于此值（含 48px 与 62px 侧边任务栏）使用纯净可点击封面图腾模式。/ Minimum capsule width in DIPs that shows wrapped vertical text; narrower sidebars (48px &amp; 62px tiers) render the pure-cover totem.</summary>
    internal const double WideVerticalTextMinimumBarWidthDip = 68d;

    /// <summary>
    /// 判断给定竖向胶囊宽度是否应采用纯封面紧凑图腾模式（48px/62px 侧边任务栏及 125%–150% 高 DPI 场景不排挤迫换行文字）。
    /// Determines whether a vertical capsule width uses the compact pure-cover totem tier (48px/62px and high-DPI sidebars render a crisp clickable album cover with no cramped wrapped text).
    /// </summary>
    public static bool UsesCompactPureCover(double barWidthDip) =>
        !double.IsFinite(barWidthDip) || barWidthDip < WideVerticalTextMinimumBarWidthDip;

    /// <summary>
    /// 根据竖向任务栏可用宽度解析实际横轴缩放百分比；允许缩至 35%（28 DIP）以无裁切适配 48px @ 150% DPI（32 DIP）到 100+ DIP 的全部侧边任务栏，同时保留两侧呼吸留白。
    /// Resolves the rendered thickness scale percentage for a vertical taskbar, scaling down to 35% (28 DIP) to fit everything from 48px @ 150% DPI (32 DIP) to 100+ DIP sidebars with breathing margins.
    /// </summary>
    public static double ResolveThicknessScalePercent(double availableCrossSizeDip, double requestedPercent)
    {
        requestedPercent = Math.Clamp(requestedPercent, MinimumScalePercent, 125);
        if (availableCrossSizeDip <= 0 || double.IsNaN(availableCrossSizeDip) || double.IsInfinity(availableCrossSizeDip))
            return Math.Clamp(requestedPercent, 70, 125);

        var crossMarginDip = availableCrossSizeDip >= 56
            ? 8d
            : availableCrossSizeDip >= 44
                ? 6d
                : 4d;
        var usableCrossDip = Math.Max(WidthDip * MinimumScaleFactor, availableCrossSizeDip - crossMarginDip);
        var maximumPercent = Math.Clamp(usableCrossDip / WidthDip * 100d, MinimumScalePercent, 125d);
        return Math.Min(requestedPercent, maximumPercent);
    }

    public static LayoutSchema Create() => new()
    {
        Orientation = LayoutOrientation.Vertical,
        Description = Translations.Get("Layout.Preset.TaskbarVertical"),
        Canvas = new CanvasConfig
        {
            Width = 80,
            Height = 168,
            Background = "#00000000",
            CornerRadius = 6,
            Border = new BorderConfig
            {
                Thickness = 1.25,
                Color = "#00FFFFFF",
                TopOnly = false
            },
            Effects = new EffectsConfig
            {
                Blur = 80,
                BackgroundOpacity = 0.4
            }
        },
        Components = new List<ComponentConfig>
        {
            // 封面组件（更大）Artwork Component (Larger)
            new ComponentConfig
            {
                Id = "artwork",
                Type = "Artwork",
                SpacingAfter = 8,
                Bounds = new ComponentBounds(11, 8, 58, 58),
                Properties = new Dictionary<string, object>
                {
                    ["cornerRadius"] = 6.5,
                    ["showPlaceholder"] = true,
                    ["placeholderIcon"] = "MusicNote220",
                    ["placeholderIconSize"] = 35.0
                }
            },

            // 歌曲信息组件（居中对齐，支持换行）MediaText Component (Center-aligned, wrap enabled)
            new ComponentConfig
            {
                Id = "song-info",
                Type = "MediaText",
                AutoSizePrimary = true,
                Bounds = new ComponentBounds(4, 74, 72, 90),
                Properties = new Dictionary<string, object>
                {
                    ["showTitle"] = true,
                    ["showArtist"] = true,
                    ["titleFontSize"] = 12.0,
                    ["artistFontSize"] = 11.0,
                    ["lyricsFontSize"] = 11.0,
                    ["artistOpacity"] = 0.5,
                    ["layout"] = "vertical",
                    ["textAlignment"] = "center",
                    ["maxLines"] = 4,
                    ["textWrapping"] = "wrap"
                }
            }
        }
    };
}
