using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.Layout;

/// <summary>
/// 独立桌面音乐卡片四套样式的几何规格快照。
/// Resolved geometry specification for a standalone desktop music card style and size.
/// </summary>
/// <param name="Style">已归一化的样式枚举。 / Normalized style enum.</param>
/// <param name="Size">已归一化的尺寸枚举。 / Normalized size enum.</param>
/// <param name="BaseWidth">未缩放时的机身宽度（DIP）。 / Unscaled vessel width in DIP.</param>
/// <param name="BaseHeight">未缩放时的机身高度（DIP）。 / Unscaled vessel height in DIP.</param>
/// <param name="CornerRadius">机身圆角半径（DIP）。 / Vessel corner radius in DIP.</param>
/// <param name="ScaleFactor">尺寸缩放倍率（Small=0.88, Medium=1.00, Large=1.12）。 / Size scale factor.</param>
/// <param name="ShadowMarginHorizontal">窗口水平阴影留白（单侧 DIP）。 / Horizontal shadow halo margin per side in DIP.</param>
/// <param name="ShadowMarginTop">窗口顶部阴影留白（DIP）。 / Top shadow halo margin in DIP.</param>
/// <param name="ShadowMarginBottom">窗口底部阴影留白（DIP）。 / Bottom shadow halo margin in DIP.</param>
public readonly record struct DesktopCardGeometrySpec(
    DesktopCardStyle Style,
    DesktopCardSize Size,
    double BaseWidth,
    double BaseHeight,
    double CornerRadius,
    double ScaleFactor,
    double ShadowMarginHorizontal,
    double ShadowMarginTop,
    double ShadowMarginBottom)
{
    /// <summary>缩放后的视觉机身宽度（DIP）。 / Scaled vessel width in DIP.</summary>
    public double ScaledVesselWidth => Math.Round(BaseWidth * ScaleFactor, 1);

    /// <summary>缩放后的视觉机身高度（DIP）。 / Scaled vessel height in DIP.</summary>
    public double ScaledVesselHeight => Math.Round(BaseHeight * ScaleFactor, 1);

    /// <summary>包含阴影外边距后的窗口总宽度（DIP）。 / Total window width including shadow margins in DIP.</summary>
    public double WindowWidth => Math.Round(ScaledVesselWidth + ShadowMarginHorizontal * 2.0, 1);

    /// <summary>包含阴影外边距后的窗口总高度（DIP）。 / Total window height including shadow margins in DIP.</summary>
    public double WindowHeight => Math.Round(ScaledVesselHeight + ShadowMarginTop + ShadowMarginBottom, 1);
}

/// <summary>
/// 为独立桌面音乐卡片四套样式与连续自由拖拽缩放（0.72×–1.65×）提供纯函数布局尺寸解析。
/// Pure layout policy resolving base dimensions, corner radii, proportional shadow margins, and scale factors for all 4 desktop card styles across continuous scaling (0.72x–1.65x).
/// </summary>
public static class DesktopCardLayoutPolicy
{
    /// <summary>
    /// 解析指定样式、连续缩放倍率与歌词显隐下的桌面卡片几何规格；倍率自动夹紧在 [0.72, 1.65]，阴影留白同步等比扩展以避免任何倍率下的阴影裁切。
    /// Resolves the geometry specification for the requested desktop card style, continuous scale factor (clamped to [0.72, 1.65]), and lyrics visibility, scaling shadow margins proportionally to prevent clipping at any scale.
    /// </summary>
    /// <param name="style">桌面卡片视觉样式。 / Desktop card visual style.</param>
    /// <param name="customScale">自由缩放倍率（0.72–1.65）。 / Continuous custom scale factor (0.72–1.65).</param>
    /// <param name="lyricsVisible">是否展示同步歌词区域。 / Whether the synced lyrics section is visible.</param>
    /// <returns>解析后的几何规格快照。 / Resolved geometry specification.</returns>
    public static DesktopCardGeometrySpec Resolve(
        DesktopCardStyle style,
        double customScale,
        bool lyricsVisible)
    {
        double clampedScale = double.IsFinite(customScale)
            ? Math.Clamp(customScale, DesktopCardSettings.MinimumScale, DesktopCardSettings.MaximumScale)
            : DesktopCardSettings.DefaultScale;
        DesktopCardSize derivedSize = clampedScale < 0.94
            ? DesktopCardSize.Small
            : clampedScale > 1.06
                ? DesktopCardSize.Large
                : DesktopCardSize.Medium;
        return ResolveCore(style, derivedSize, clampedScale, lyricsVisible);
    }

    /// <summary>
    /// 按旧版三档尺寸枚举解析桌面卡片几何规格（委托至连续缩放解析重载，保证既有调用与测试完全兼容）。
    /// Resolves the geometry specification from a legacy discrete size preset by delegating to the continuous-scale resolver.
    /// </summary>
    /// <param name="style">桌面卡片视觉样式。 / Desktop card visual style.</param>
    /// <param name="size">旧版尺寸档位枚举。 / Legacy discrete size preset.</param>
    /// <param name="lyricsVisible">是否展示同步歌词区域。 / Whether the synced lyrics section is visible.</param>
    /// <returns>解析后的几何规格快照。 / Resolved geometry specification.</returns>
    public static DesktopCardGeometrySpec Resolve(
        DesktopCardStyle style,
        DesktopCardSize size,
        bool lyricsVisible)
    {
        DesktopCardSize safeSize = Enum.IsDefined(size) ? size : DesktopCardSize.Medium;
        double scale = safeSize switch
        {
            DesktopCardSize.Small => 0.88,
            DesktopCardSize.Large => 1.12,
            _ => DesktopCardSettings.DefaultScale
        };
        return ResolveCore(style, safeSize, scale, lyricsVisible);
    }

    private static DesktopCardGeometrySpec ResolveCore(
        DesktopCardStyle style,
        DesktopCardSize safeSize,
        double scale,
        bool lyricsVisible)
    {
        DesktopCardStyle safeStyle = Enum.IsDefined(style) ? style : DesktopCardStyle.PortraitVinyl;

        // 阴影与外发光随缩放等比延展，保证 0.72x 不冗余且 1.65x 绝不裁切外圈羽化。
        // Scale outer shadow & contour margins proportionally so 0.72x stays tidy and 1.65x never clips feathered shadows.
        double hMargin = Math.Max(13, Math.Ceiling(18 * scale));
        double topMargin = Math.Max(11, Math.Ceiling(14 * scale));
        double bottomMargin = Math.Max(18, Math.Ceiling(24 * scale));

        return safeStyle switch
        {
            DesktopCardStyle.FlagshipWidescreen => new DesktopCardGeometrySpec(
                safeStyle, safeSize,
                BaseWidth: 636,
                BaseHeight: 236,
                CornerRadius: 20,
                ScaleFactor: scale,
                ShadowMarginHorizontal: hMargin,
                ShadowMarginTop: topMargin,
                ShadowMarginBottom: bottomMargin),

            DesktopCardStyle.MinimalLyricBar => new DesktopCardGeometrySpec(
                safeStyle, safeSize,
                BaseWidth: 576,
                BaseHeight: 76,
                CornerRadius: 20,
                ScaleFactor: scale,
                ShadowMarginHorizontal: hMargin,
                ShadowMarginTop: topMargin,
                ShadowMarginBottom: Math.Max(16, Math.Ceiling(22 * scale))),

            DesktopCardStyle.SquareSleeve => new DesktopCardGeometrySpec(
                safeStyle, safeSize,
                BaseWidth: 272,
                BaseHeight: 272,
                CornerRadius: 22,
                ScaleFactor: scale,
                ShadowMarginHorizontal: hMargin,
                ShadowMarginTop: topMargin,
                ShadowMarginBottom: bottomMargin),

            _ => new DesktopCardGeometrySpec(
                safeStyle, safeSize,
                BaseWidth: 304,
                BaseHeight: lyricsVisible ? 544 : 448,
                CornerRadius: 22,
                ScaleFactor: scale,
                ShadowMarginHorizontal: hMargin,
                ShadowMarginTop: topMargin,
                ShadowMarginBottom: bottomMargin)
        };
    }
}
