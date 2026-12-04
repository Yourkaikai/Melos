using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 居中媒体文字的锚定策略：居中留白按内容收拢、每侧封顶，溢出与非法输入不吃影响。
/// Anchoring policy for centred media text: the centring slack follows the content with a per-side cap;
/// overflow and invalid inputs pass through untouched.
/// </summary>
[TestClass]
public sealed class MediaTextAnchorPolicyTests
{
    [TestMethod]
    public void ShortContentAnchorsWithCappedSlack()
    {
        // 275 宽的文字区放 122 宽的短歌词：留白从每侧 76 收到 28。
        // A 122-wide short lyric in a 275-wide zone: the per-side slack shrinks from 76 to 28.
        Assert.AreEqual(122 + 2 * MediaTextAnchorPolicy.MaximumCenteringSlackDip,
            MediaTextAnchorPolicy.ResolveCenteredWidth(275, 122), 0.01);
    }

    [TestMethod]
    public void SlackBelowCapKeepsWholeZone()
    {
        // 留白本来就小于封顶时居中观感不变：返回整个文字区。
        // When the slack is already below the cap the centred look is unchanged: the whole zone comes back.
        Assert.AreEqual(140, MediaTextAnchorPolicy.ResolveCenteredWidth(140, 122), 0.01);
    }

    [TestMethod]
    public void OverflowContentKeepsZoneWidth()
    {
        // 溢出时必须交回整个文字区，跑马灯的溢出判定才不受影响。
        // Overflowing content must get the whole zone back so the marquee's overflow decision is undisturbed.
        Assert.AreEqual(100, MediaTextAnchorPolicy.ResolveCenteredWidth(100, 122), 0.01);
    }

    [TestMethod]
    public void CappedWidthNeverFallsBelowContent()
    {
        // 恒等式：内容放得下时封顶宽度不小于内容本身，跑马灯不会误判溢出。
        // Invariant: with the content fitting, the capped width never falls below the content, so the marquee
        // never sees a false overflow.
        var random = new Random(20260924);
        for (var index = 0; index < 200; index++)
        {
            var zone = random.Next(1, 800);
            var content = random.Next(0, 800);
            var anchored = MediaTextAnchorPolicy.ResolveCenteredWidth(zone, content);
            if (content <= zone)
                Assert.IsTrue(anchored >= content, $"zone={zone} content={content} anchored={anchored}");
            else
                Assert.AreEqual(zone, anchored, 0.01);
        }
    }

    [TestMethod]
    public void ZeroOrEmptyContentAnchorsToMarginsOnly()
    {
        // 空内容按两侧封顶留白锚定，不缩成零宽（零宽会让居中退化为左缘）。
        // Empty content anchors on the capped margins alone instead of collapsing to zero width
        // (a zero width would degrade centring to the left edge).
        Assert.AreEqual(2 * MediaTextAnchorPolicy.MaximumCenteringSlackDip,
            MediaTextAnchorPolicy.ResolveCenteredWidth(275, 0), 0.01);
    }

    [TestMethod]
    public void InvalidInputsPassThrough()
    {
        Assert.AreEqual(0, MediaTextAnchorPolicy.ResolveCenteredWidth(0, 122));
        Assert.AreEqual(0, MediaTextAnchorPolicy.ResolveCenteredWidth(-5, 122));
        Assert.AreEqual(0, MediaTextAnchorPolicy.ResolveCenteredWidth(double.NaN, 122));
        // 内容宽度测不出来时按整区放行：按 0 收拢会把真实文字挤进留白里裁掉。
        // An unmeasurable content width passes the zone through: capping at zero would squeeze real text into the margins.
        Assert.AreEqual(275, MediaTextAnchorPolicy.ResolveCenteredWidth(275, double.NaN), 0.01);
        Assert.AreEqual(275, MediaTextAnchorPolicy.ResolveCenteredWidth(275, -3), 0.01);
    }
}
