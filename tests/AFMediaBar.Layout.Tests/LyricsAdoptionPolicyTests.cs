using AFMediaBar.Classes.Services.Lyrics;
using Lyricify.Lyrics.Searchers.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 取词采纳规则的测试：评分换算、QQ 门、择优与同源优先、平分回退用户顺序。
/// Tests for the adoption rules: score mapping, the QQ gate, best-score and same-source preference, and the
/// user-order tie-break.
/// </summary>
[TestClass]
public sealed class LyricsAdoptionPolicyTests
{
    [TestMethod]
    public void ToScore_MatchesTheLadder()
    {
        Assert.AreEqual(100, LyricsAdoptionPolicy.ToScore(CompareHelper.MatchType.Perfect));
        Assert.AreEqual(85, LyricsAdoptionPolicy.ToScore(CompareHelper.MatchType.VeryHigh));
        Assert.AreEqual(70, LyricsAdoptionPolicy.ToScore(CompareHelper.MatchType.High));
        Assert.AreEqual(55, LyricsAdoptionPolicy.ToScore(CompareHelper.MatchType.PrettyHigh));
        Assert.AreEqual(40, LyricsAdoptionPolicy.ToScore(CompareHelper.MatchType.Medium));
        Assert.AreEqual(25, LyricsAdoptionPolicy.ToScore(CompareHelper.MatchType.Low));
        Assert.AreEqual(10, LyricsAdoptionPolicy.ToScore(CompareHelper.MatchType.VeryLow));
        // 无匹配与未知（含 NoMatch——它在枚举末尾数值最大，绝不能当最高分）都是 0。
        // No match and unknown (NoMatch included — it sits last in the enum and must never score top) are 0.
        Assert.AreEqual(0, LyricsAdoptionPolicy.ToScore(CompareHelper.MatchType.NoMatch));
        Assert.AreEqual(0, LyricsAdoptionPolicy.ToScore(null));
    }

    [TestMethod]
    public void QQGate_ThresholdMeansAtLeastVeryHigh()
    {
        Assert.IsFalse(LyricsAdoptionPolicy.PassesQQMusicGate(LyricsAdoptionPolicy.QQMusicImmediateThreshold - 1));
        // 80 这个数值本身达不到（等级阶梯只有 85/100 在其上）——判定按"≥80"表达，与上游 85→80 的语义一致。
        // The value 80 itself is unreachable (only 85/100 sit above it) — the check is expressed as ">= 80",
        // matching upstream's 85→80 semantics.
        Assert.IsTrue(LyricsAdoptionPolicy.PassesQQMusicGate(85));
        Assert.IsTrue(LyricsAdoptionPolicy.PassesQQMusicGate(100));
    }

    [TestMethod]
    public void Adopt_PlayerNativeSourceWinsUnconditionally()
    {
        string? winner = LyricsAdoptionPolicy.Adopt(
        [
            ("Netease", 70),
            ("Kugou", 100)
        ],
        "Netease",
        ["Netease", "QQMusic", "Kugou"]);
        Assert.AreEqual("Netease", winner);
    }

    [TestMethod]
    public void Adopt_HighestScoreWinsWithoutPreference()
    {
        string? winner = LyricsAdoptionPolicy.Adopt(
        [
            ("Netease", 70),
            ("Kugou", 85),
            ("SodaMusic", 85)
        ],
        null,
        ["Netease", "QQMusic", "Kugou", "SodaMusic"]);
        // 85 持平：用户顺序里 Kugou 在 SodaMusic 之前。/ An 85 tie: Kugou ranks before SodaMusic.
        Assert.AreEqual("Kugou", winner);
    }

    [TestMethod]
    public void Adopt_PreferenceAbsentFromCandidates_FallsThroughToScore()
    {
        string? winner = LyricsAdoptionPolicy.Adopt(
        [
            ("Kugou", 85),
            ("SodaMusic", 70)
        ],
        "Netease",
        ["Netease", "Kugou", "SodaMusic"]);
        Assert.AreEqual("Kugou", winner);
    }

    [TestMethod]
    public void Adopt_EmptyCandidates_ReturnsNull()
    {
        Assert.IsNull(LyricsAdoptionPolicy.Adopt([], "Netease", ["Netease"]));
    }
}
