using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>逐字擦亮进度的纯策略测试。 / Pure policy tests for syllable highlight progress.</summary>
[TestClass]
public sealed class LyricHighlightPolicyTests
{
    private static LyricLine WordLine() => new(10, 12, "你好世界")
    {
        Words =
        [
            new LyricWord(10, 10.5, "你"),
            new LyricWord(10.5, 11, "好"),
            new LyricWord(11, 11.5, "世"),
            new LyricWord(11.5, 12, "界")
        ]
    };

    [TestMethod]
    public void HighlightSwitchOnlyChangesTheVisualLayer()
    {
        var enabled = ResolvePresentationState(highlightEnabled: true);
        var disabled = ResolvePresentationState(highlightEnabled: false);

        Assert.IsTrue(enabled.AdvanceTimeline);
        Assert.IsTrue(disabled.AdvanceTimeline);
        Assert.IsTrue(enabled.ShowHighlight);
        Assert.IsFalse(disabled.ShowHighlight);
    }

    [TestMethod]
    public void HighContrastHidesHighlightWithoutChangingTimelineMotion()
    {
        var presentation = ResolvePresentationState(highlightEnabled: true, highContrast: true);

        Assert.IsTrue(presentation.AdvanceTimeline);
        Assert.IsFalse(presentation.ShowHighlight);
    }

    [TestMethod]
    public void LineWithoutWindowHasNoProgress()
    {
        var line = new LyricLine(5, 5, "degenerate");
        Assert.IsNull(LyricHighlightPolicy.ResolveProgress(line, 5));
    }

    [TestMethod]
    public void LineLevelProgressIsLinear()
    {
        var line = new LyricLine(10, 20, "line");

        Assert.AreEqual(0d, LyricHighlightPolicy.ResolveProgress(line, 10)!.Value, 0.0001);
        Assert.AreEqual(0.5d, LyricHighlightPolicy.ResolveProgress(line, 15)!.Value, 0.0001);
        Assert.AreEqual(1d, LyricHighlightPolicy.ResolveProgress(line, 20)!.Value, 0.0001);
    }

    [TestMethod]
    public void PositionOutsideTheWindowIsClamped()
    {
        var line = new LyricLine(10, 20, "line");

        Assert.AreEqual(0d, LyricHighlightPolicy.ResolveProgress(line, 0)!.Value, 0.0001);
        Assert.AreEqual(1d, LyricHighlightPolicy.ResolveProgress(line, 99)!.Value, 0.0001);
    }

    [TestMethod]
    public void WordProgressLandsOnSyllableBoundaries()
    {
        var line = WordLine();

        Assert.AreEqual(0d, LyricHighlightPolicy.ResolveProgress(line, 10)!.Value, 0.0001);
        // 第一个音节结束时正好是 1/4。
        // Finishing the first syllable lands exactly on a quarter.
        Assert.AreEqual(0.25d, LyricHighlightPolicy.ResolveProgress(line, 10.5)!.Value, 0.0001);
        Assert.AreEqual(0.5d, LyricHighlightPolicy.ResolveProgress(line, 11)!.Value, 0.0001);
        Assert.AreEqual(1d, LyricHighlightPolicy.ResolveProgress(line, 12)!.Value, 0.0001);
    }

    [TestMethod]
    public void InsideOneSyllableProgressIsInterpolated()
    {
        var progress = LyricHighlightPolicy.ResolveProgress(WordLine(), 10.25);

        Assert.IsNotNull(progress);
        Assert.AreEqual(0.125d, progress!.Value, 0.0001);
    }

    [TestMethod]
    public void SingleUsableSyllableFallsBackToLinearProgress()
    {
        var line = new LyricLine(10, 20, "one")
        {
            Words = [new LyricWord(10, 11, "one")]
        };

        Assert.AreEqual(0.5d, LyricHighlightPolicy.ResolveProgress(line, 15)!.Value, 0.0001);
    }

    [TestMethod]
    public void NonFinitePositionHasNoProgress()
    {
        Assert.IsNull(LyricHighlightPolicy.ResolveProgress(new LyricLine(10, 20, "line"), double.NaN));
    }

    [TestMethod]
    public void ClipWidthScalesAndGuardsInvalidInput()
    {
        Assert.AreEqual(50d, LyricHighlightPolicy.ResolveClipWidth(0.5, 100), 0.0001);
        Assert.AreEqual(100d, LyricHighlightPolicy.ResolveClipWidth(2, 100), 0.0001);
        Assert.AreEqual(0d, LyricHighlightPolicy.ResolveClipWidth(-1, 100), 0.0001);
        Assert.AreEqual(0d, LyricHighlightPolicy.ResolveClipWidth(0.5, 0), 0.0001);
        Assert.AreEqual(0d, LyricHighlightPolicy.ResolveClipWidth(0.5, double.NaN), 0.0001);
    }

    [TestMethod]
    public void FirstCharacterRevealsFromStartOfPlayback()
    {
        var line = WordLine(); // "你好世界", 4 characters, 10s to 12s
        // At 10.0s (exact start of first word "你"): progress is 0.
        Assert.AreEqual(0d, LyricHighlightPolicy.ResolveProgress(line, 10)!.Value, 0.0001);

        // At 10.1s (1/5 of first word "你"): progress should be 1/5 of the first syllable (1/20 of whole line = 0.05).
        var p = LyricHighlightPolicy.ResolveProgress(line, 10.1);
        Assert.IsNotNull(p);
        Assert.AreEqual(0.05d, p!.Value, 0.0001);

        // Ensure clip width covers character 0 immediately.
        var clip = LyricHighlightPolicy.ResolveClipWidth(p.Value, 100);
        Assert.AreEqual(5d, clip, 0.0001);
    }

    [TestMethod]
    public void LineStartGuardKeepsFirstFrameFromSkipping()
    {
        var line = new LyricLine(9.8, 12, "你好世界")
        {
            Words =
            [
                new LyricWord(10, 10.5, "你"),
                new LyricWord(10.5, 11, "好"),
                new LyricWord(11, 11.5, "世"),
                new LyricWord(11.5, 12, "界")
            ]
        };

        // When position lands before word 0 due to SMTC snapshot lag, guard clamps to word 0 start (progress 0).
        var now = DateTimeOffset.UtcNow;
        var pBefore = LyricHighlightPolicy.ResolveProgress(line, 9.9, now);
        Assert.AreEqual(0d, pBefore!.Value, 0.0001);

        // Once position enters word 0, it reveals character 0.
        var pDuring = LyricHighlightPolicy.ResolveProgress(line, 10.25, now);
        Assert.AreEqual(0.125d, pDuring!.Value, 0.0001);
    }

    private static LyricHighlightPolicy.PresentationState ResolvePresentationState(
        bool highlightEnabled,
        bool highContrast = false) =>
        LyricHighlightPolicy.ResolvePresentationState(
            highlightEnabled,
            hasCurrentLine: true,
            connected: true,
            playing: true,
            lyricsVisible: true,
            controlVisible: true,
            isAdvancePruned: false,
            highContrast,
            useContinuousMotion: true);
}



