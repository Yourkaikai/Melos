using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 封面旋转的启停条件：只有播放中、有封面、允许连续动效、未被后台剪枝时才转。
/// Spin gate for the artwork disc: it spins only while playing, with artwork,
/// with continuous motion allowed, and without background pruning.
/// </summary>
[TestClass]
public sealed class ArtworkSpinPolicyTests
{
    [TestMethod]
    public void SpinsOnlyWhilePlayingWithArtworkAndMotion()
    {
        Assert.IsTrue(ArtworkSpinPolicy.ShouldSpin(
            isPlaying: true, hasArtwork: true, useContinuousMotion: true, isAdvancePruned: false));
    }

    [TestMethod]
    public void PausedNeverSpins()
    {
        Assert.IsFalse(ArtworkSpinPolicy.ShouldSpin(
            isPlaying: false, hasArtwork: true, useContinuousMotion: true, isAdvancePruned: false));
    }

    [TestMethod]
    public void PlaceholderNoteNeverSpins()
    {
        Assert.IsFalse(ArtworkSpinPolicy.ShouldSpin(
            isPlaying: true, hasArtwork: false, useContinuousMotion: true, isAdvancePruned: false));
    }

    [TestMethod]
    public void ReducedMotionNeverSpins()
    {
        Assert.IsFalse(ArtworkSpinPolicy.ShouldSpin(
            isPlaying: true, hasArtwork: true, useContinuousMotion: false, isAdvancePruned: false));
    }

    [TestMethod]
    public void PrunedNeverSpins()
    {
        Assert.IsFalse(ArtworkSpinPolicy.ShouldSpin(
            isPlaying: true, hasArtwork: true, useContinuousMotion: true, isAdvancePruned: true));
    }

    [TestMethod]
    public void SpinTimingConstantsArePositive()
    {
        Assert.IsTrue(ArtworkSpinPolicy.RevolutionDuration > TimeSpan.Zero);
        Assert.IsTrue(ArtworkSpinPolicy.SlowStopDuration > TimeSpan.Zero);
    }
}
