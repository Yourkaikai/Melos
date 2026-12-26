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

    // Keep enough room for the 18 DIP cover and both 1 DIP edges, even at 200% scaling.
    internal const double MinimumScaleFactor = MinimumCoverHeightDip / WidthDip;
    internal const double MinimumScalePercent = MinimumScaleFactor * 100d;

    internal const double WideVerticalTextMinimumBarWidthDip = 68d;
    internal const double TextSideInset = 4d;
    // Three legible 10 DIP CJK glyphs, a 2 DIP font allowance, side insets and the border.
    internal const double MinimumMeasuredWidth = 3 * 10 + 2 + 2 * (TextSideInset + ConnectedBorderDip);

    internal static bool CanMeasureText(double width) => double.IsFinite(width) && width >= MinimumMeasuredWidth;

    /// <summary>
    /// 未测得文字高度时，窄侧栏先显示完整封面。 / Start narrow sidebars with a complete cover until text is measured.
    /// </summary>
    public static bool UsesCompactPureCover(double barWidthDip) =>
        !double.IsFinite(barWidthDip) || barWidthDip < WideVerticalTextMinimumBarWidthDip;

    internal const double ConnectedBorderDip = 1;
    internal const double MinimumDiscSizeDip = 18;
    // Keep one complete disc and its playback border, even while showing the idle note.
    internal const double MinimumCoverHeightDip = MinimumDiscSizeDip + 2 * ConnectedBorderDip;
    internal const double MinimumTextHeightDip = 12;
    private const double MaximumHeightDip = 240;

    internal readonly record struct TextGeometry(double DiscInset, double DiscSize, double TextTop, double BottomReserve)
    {
        internal double HeightWithText(double textHeight) =>
            2 * ConnectedBorderDip + TextTop + Math.Max(MinimumTextHeightDip, textHeight) + BottomReserve;

        internal double MaximumTextHeight => Math.Floor(MaximumHeightDip - TextTop - BottomReserve - 2 * ConnectedBorderDip);

        internal bool Fits(double availableHeight, double textHeight) =>
            Math.Min(availableHeight, MaximumHeightDip) >= HeightWithText(textHeight);

        internal double DesiredHeight(double width, double primaryTextHeight, double fullTextHeight)
        {
            if (!Fits(MaximumHeightDip, primaryTextHeight)) return width;
            double textHeight = Fits(MaximumHeightDip, fullTextHeight) ? fullTextHeight : primaryTextHeight;
            return Math.Max(width, HeightWithText(textHeight));
        }
    }

    // 仅用于可显示文字的已连接竖栏。测量、绘制和预览应从同一个最小高度切换。
    // Connected sidebars use the same text-height threshold for measuring, rendering and previewing.
    internal static TextGeometry ResolveTextGeometry(double widthDip, bool showProgress)
    {
        double inner = widthDip - 2 * ConnectedBorderDip;
        double inset = Math.Clamp(inner * 0.14, 4, 8);
        double disc = Math.Clamp(inner - 2 * inset, MinimumDiscSizeDip, 56);
        return new(inset, disc, inset + disc + 6, showProgress ? 10 : 6);
    }

    // A partial text row yields the space back to the shell. The stored full-size request
    // stays intact, so a returning slot can immediately recover the artist and title.
    internal static double FitSlot(double widthDip, double availableHeightDip, bool showProgress,
        double primaryTextHeightDip, double fullTextHeightDip)
    {
        if (!double.IsFinite(widthDip) || !double.IsFinite(availableHeightDip)) return 0;
        if (!double.IsFinite(primaryTextHeightDip)) primaryTextHeightDip = 0;
        if (!double.IsFinite(fullTextHeightDip)) fullTextHeightDip = primaryTextHeightDip;
        if (availableHeightDip < MinimumCoverHeightDip || widthDip < MinimumCoverHeightDip) return 0;
        if (primaryTextHeightDip <= 0 || UsesCompactPureCover(widthDip, availableHeightDip, showProgress, primaryTextHeightDip))
            return Math.Min(widthDip, availableHeightDip);
        var geometry = ResolveTextGeometry(widthDip, showProgress);
        return geometry.Fits(availableHeightDip, fullTextHeightDip) ? availableHeightDip :
            Math.Min(availableHeightDip, Math.Max(widthDip, geometry.HeightWithText(primaryTextHeightDip)));
    }

    internal static bool UsesCompactPureCover(double widthDip, double availableHeightDip, bool showProgress,
        double primaryTextHeightDip = 0) =>
        !CanMeasureText(widthDip) ||
        (UsesCompactPureCover(widthDip) && !(primaryTextHeightDip > 0)) ||
        !ResolveTextGeometry(widthDip, showProgress).Fits(availableHeightDip, primaryTextHeightDip);

    /// <summary>
    /// 按侧栏可用宽度缩放，尽量留出外侧间距。 / Fit the available sidebar with margins where possible.
    /// </summary>
    public static double ResolveThicknessScalePercent(double availableCrossSizeDip, double requestedPercent)
    {
        requestedPercent = double.IsFinite(requestedPercent) ? Math.Clamp(requestedPercent, MinimumScalePercent, 125) : 100;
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
