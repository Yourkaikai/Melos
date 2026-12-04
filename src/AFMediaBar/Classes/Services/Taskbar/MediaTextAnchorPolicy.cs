namespace AFMediaBar.Classes.Services;

/// <summary>
/// 居中媒体文字的锚定策略：文字区比内容宽出太多时，居中的留白会吞掉整条胶囊——
/// 固定长度（如 420 DIP）下一条短歌词会带着两侧各几十 DIP 的空白"浮"在胶囊正中，
/// 封面与播控组之间只剩一片空地。封顶每侧留白后，短文字仍居中、但整体锚向封面一侧；
/// 长文字与溢出文字不受影响（封顶宽度只会收窄到"内容 + 两侧余量"，恒不小于内容本身，
/// 因此跑马灯的溢出判定不会被打扰）。
/// Anchoring policy for centred media text: when the text zone is far wider than the content, the centring
/// slack swallows the whole capsule — under a fixed length (say 420 DIP) a short lyric floats in the middle
/// flanked by tens of DIP of empty space on each side, with bare ground between the artwork and the transport
/// group. Capping the per-side slack keeps short text centred while anchoring it towards the artwork; long and
/// overflowing text is untouched (the capped width only shrinks to "content plus the two margins" and is never
/// smaller than the content, so the marquee's overflow decision is not disturbed).
/// </summary>
public static class MediaTextAnchorPolicy
{
    /// <summary>居中留白的每侧封顶（DIP）：小于它时居中观感不变，大于它时把多余空白收回来。
    /// Per-side cap of the centring slack, in DIP: below it the centred look is unchanged, above it the surplus is reclaimed.</summary>
    public const double MaximumCenteringSlackDip = 28;

    /// <summary>
    /// 居中渲染应使用的宽度：内容加上两侧封顶留白，再夹在文字区宽度之内。
    /// The width a centred line should render at: the content plus the capped margins on both sides, clamped into the text zone.
    /// </summary>
    /// <param name="zoneWidth">文字区宽度（DIP）。/ Width of the text zone, in DIP.</param>
    /// <param name="contentWidth">当前内容的实测宽度（DIP）。/ Measured width of the current content, in DIP.</param>
    public static double ResolveCenteredWidth(double zoneWidth, double contentWidth)
    {
        if (!double.IsFinite(zoneWidth) || zoneWidth <= 0)
            return 0;

        // 内容宽度测不出来时不能按 0 收拢：那会把真实存在的文字挤进两侧留白里裁掉。
        // 退回整区，最坏也只是维持收拢前的观感。
        // An unmeasurable content width must not be treated as zero: that would squeeze real text into the
        // margins and clip it. Fall back to the whole zone — the worst case is the pre-cap look.
        if (!double.IsFinite(contentWidth) || contentWidth < 0)
            return zoneWidth;

        return Math.Min(zoneWidth, contentWidth + 2 * MaximumCenteringSlackDip);
    }
}
