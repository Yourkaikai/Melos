using System;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 环境微光"流动"的启停条件：只有播放中、允许连续动效、未被后台剪枝时才漂移；
/// 暂停/精简动效/剪枝下一律静止，且幅度与时长必须留在"氛围"量级。
/// Flow gate for the ambient glow: it drifts only while playing, with continuous motion allowed,
/// and without background pruning; the span and timing must stay at ambience scale.
/// </summary>
[TestClass]
public sealed class AmbientGlowFlowPolicyTests
{
    [TestMethod]
    public void FlowsOnlyWhilePlayingWithMotion()
    {
        Assert.IsTrue(AmbientGlowFlowPolicy.ShouldFlow(
            isPlaying: true, useContinuousMotion: true, isAdvancePruned: false));
    }

    [TestMethod]
    public void PausedNeverFlows()
    {
        Assert.IsFalse(AmbientGlowFlowPolicy.ShouldFlow(
            isPlaying: false, useContinuousMotion: true, isAdvancePruned: false));
    }

    [TestMethod]
    public void ReducedMotionNeverFlows()
    {
        Assert.IsFalse(AmbientGlowFlowPolicy.ShouldFlow(
            isPlaying: true, useContinuousMotion: false, isAdvancePruned: false));
    }

    [TestMethod]
    public void AdvancePruneNeverFlows()
    {
        Assert.IsFalse(AmbientGlowFlowPolicy.ShouldFlow(
            isPlaying: true, useContinuousMotion: true, isAdvancePruned: true));
    }

    [TestMethod]
    public void DriftStaysSubtleAndSlow()
    {
        // 幅度不越过包围盒的四分之一、单程在 5 秒以上：任何一档超标都会从"氛围"跌成"动画"。
        // Span stays under a quarter of the box and one leg runs at least five seconds —
        // crossing either bound turns ambience into animation.
        Assert.IsTrue(AmbientGlowFlowPolicy.DriftDistance > 0 &&
                      AmbientGlowFlowPolicy.DriftDistance < 0.25);
        Assert.IsTrue(AmbientGlowFlowPolicy.DriftDuration >= TimeSpan.FromSeconds(5));
        Assert.IsTrue(AmbientGlowFlowPolicy.SettleDuration >= TimeSpan.FromMilliseconds(800));
    }
}
