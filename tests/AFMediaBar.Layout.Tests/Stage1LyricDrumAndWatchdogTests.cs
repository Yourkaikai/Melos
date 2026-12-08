using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 覆盖阶段 1 新增能力：歌词语言模式（双语/仅原文/优先中文）、胶囊下句预告开关、3D 滚轮开关与弧线投影、
/// 以及 UI 线程卡死看门狗分级判定。
/// Unit tests covering Stage 1 capabilities: lyric language presentation policy, capsule next-line toggle,
/// 3D lyric drum toggle &amp; cylindrical sine-arc projection, and UI freeze watchdog escalation policy.
/// </summary>
[TestClass]
public sealed class Stage1LyricDrumAndWatchdogTests
{
    [TestMethod]
    public void LyricLanguagePolicy_ResolvesBilingualOriginalAndTranslationFirstCleanly()
    {
        var words = new[] { new LyricWord(1.0, 2.0, "Hello"), new LyricWord(2.0, 3.0, "world") };
        var bilingualLine = new LyricLine(1.0, 4.0, "Hello world") { Words = words, Translation = "你好世界", Romanization = "he-lo" };
        var originalOnlyLine = new LyricLine(4.0, 7.0, "Only original");
        var romanizedOnlyLine = new LyricLine(7.0, 10.0, "さようなら") { Romanization = "sayounara" };

        var bilingual = LyricLanguagePresentationPolicy.ResolveLine(bilingualLine, LyricsLanguageMode.Bilingual);
        Assert.AreEqual("Hello world", bilingual.PrimaryText);
        Assert.AreEqual("你好世界", bilingual.SecondaryText);
        Assert.AreSame(bilingualLine, bilingual.TimingLine);
        Assert.IsFalse(bilingual.UsedTranslationAsPrimary);

        var romanized = LyricLanguagePresentationPolicy.ResolveLine(romanizedOnlyLine, LyricsLanguageMode.Bilingual);
        Assert.AreEqual("さようなら", romanized.PrimaryText);
        Assert.AreEqual("sayounara", romanized.SecondaryText);

        var original = LyricLanguagePresentationPolicy.ResolveLine(bilingualLine, LyricsLanguageMode.OriginalOnly);
        Assert.AreEqual("Hello world", original.PrimaryText);
        Assert.AreEqual(string.Empty, original.SecondaryText);
        Assert.AreSame(bilingualLine, original.TimingLine);

        var cnFirst = LyricLanguagePresentationPolicy.ResolveLine(bilingualLine, LyricsLanguageMode.TranslationFirst);
        Assert.AreEqual("你好世界", cnFirst.PrimaryText);
        Assert.AreEqual(string.Empty, cnFirst.SecondaryText);
        Assert.IsTrue(cnFirst.UsedTranslationAsPrimary);
        Assert.IsNotNull(cnFirst.TimingLine);
        Assert.AreEqual("你好世界", cnFirst.TimingLine!.Text);
        Assert.AreEqual(0, cnFirst.TimingLine.Words.Count);
        Assert.AreEqual(1.0, cnFirst.TimingLine.Start, 1e-6);
        Assert.AreEqual(4.0, cnFirst.TimingLine.End, 1e-6);

        var fallback = LyricLanguagePresentationPolicy.ResolveLine(originalOnlyLine, LyricsLanguageMode.TranslationFirst);
        Assert.AreEqual("Only original", fallback.PrimaryText);
        Assert.AreEqual(string.Empty, fallback.SecondaryText);
        Assert.IsFalse(fallback.UsedTranslationAsPrimary);
    }

    [TestMethod]
    public void LyricLanguagePolicy_CapsuleNextPreviewHonorsToggleAndLanguageMode()
    {
        var nextLine = new LyricLine(5.0, 9.0, "Tomorrow comes") { Translation = "明天总会到来" };

        Assert.AreEqual(string.Empty, LyricLanguagePresentationPolicy.ResolveCapsuleNextPreview(nextLine, LyricsLanguageMode.Bilingual, previewEnabled: false));
        Assert.AreEqual("Tomorrow comes", LyricLanguagePresentationPolicy.ResolveCapsuleNextPreview(nextLine, LyricsLanguageMode.Bilingual, previewEnabled: true));
        Assert.AreEqual("明天总会到来", LyricLanguagePresentationPolicy.ResolveCapsuleNextPreview(nextLine, LyricsLanguageMode.TranslationFirst, previewEnabled: true));
    }

    [TestMethod]
    public void SettingsDefaultsAndBackwardCompatibleDeserialization_PreserveDrumAndCapsulePreviewOn()
    {
        var defaults = new AppSettings();
        Assert.IsTrue(defaults.CapsuleNextLinePreviewEnabled);
        Assert.AreEqual(LyricsLanguageMode.Bilingual, defaults.LyricsLanguageMode);
        Assert.IsTrue(defaults.FullPanelPresentation.LyricDrumEnabled);
        Assert.IsFalse(defaults.FullPanelPresentation.HideArtwork);

        var legacyPanel = JsonSerializer.Deserialize<FullPanelPresentationSettings>("{\"Compact\":true}");
        Assert.IsTrue(legacyPanel.Compact);
        Assert.IsTrue(legacyPanel.LyricDrumEnabled);
        Assert.IsFalse(legacyPanel.HideArtwork);

        var disabledPanel = new FullPanelPresentationSettings { LyricDrumEnabled = false, HideArtwork = true };
        var normalizedPanel = disabledPanel.Normalize();
        Assert.IsFalse(normalizedPanel.LyricDrumEnabled);
        Assert.IsTrue(normalizedPanel.HideArtwork);

        var invalidLang = new AppSettings { LyricsLanguageMode = (LyricsLanguageMode)99, CapsuleNextLinePreviewEnabled = false };
        var normalized = invalidLang.Normalize();
        Assert.AreEqual(LyricsLanguageMode.Bilingual, normalized.LyricsLanguageMode);
        Assert.IsFalse(normalized.CapsuleNextLinePreviewEnabled);
    }

    [TestMethod]
    public void LyricDrumProjectionPolicy_ArcRemainingMatchesLinearWhenFlatAndCurvesWhenDrumEnabled()
    {
        Assert.AreEqual(1.0, LyricDrumProjectionPolicy.EvaluateArcRemaining(64.0, 0.0, 0.0, drumStrength: 1.0), 1e-6);
        Assert.AreEqual(0.0, LyricDrumProjectionPolicy.EvaluateArcRemaining(64.0, 0.0, 1.0, drumStrength: 1.0), 1e-6);

        double flatMid = LyricDrumProjectionPolicy.EvaluateArcRemaining(78.0, 0.0, 0.5, drumStrength: 0.0);
        Assert.AreEqual(0.5, flatMid, 1e-6);

        // At angular midpoint 39° on a 78° -> 0° roll, sin(39°)/sin(78°) ≈ 0.643 > 0.50 (compressed near rim, faster across center).
        double drumMid = LyricDrumProjectionPolicy.EvaluateArcRemaining(78.0, 0.0, 0.5, drumStrength: 1.0);
        Assert.IsTrue(drumMid > 0.58 && drumMid < 0.72, $"Expected cylindrical sine projection midpoint around 0.64, got {drumMid:0.000}");
    }

    [TestMethod]
    public void UiFreezeWatchdogPolicy_EscalatesOncePerStageAndIgnoresSystemWakeGaps()
    {
        Assert.IsFalse(UiFreezeWatchdogPolicy.ShouldEmitWarning(1800, 0, out int stage));
        Assert.AreEqual(0, stage);

        Assert.IsTrue(UiFreezeWatchdogPolicy.ShouldEmitWarning(2600, 0, out stage));
        Assert.AreEqual(1, stage);

        Assert.IsFalse(UiFreezeWatchdogPolicy.ShouldEmitWarning(4000, stage, out stage));
        Assert.AreEqual(1, stage);

        Assert.IsTrue(UiFreezeWatchdogPolicy.ShouldEmitWarning(8500, stage, out stage));
        Assert.AreEqual(2, stage);

        Assert.IsTrue(UiFreezeWatchdogPolicy.ShouldEmitWarning(26000, stage, out stage));
        Assert.AreEqual(3, stage);

        Assert.IsFalse(UiFreezeWatchdogPolicy.ShouldEmitWarning(45000, stage, out _));

        Assert.IsFalse(UiFreezeWatchdogPolicy.IsLikelySystemWakeGap(2000));
        Assert.IsTrue(UiFreezeWatchdogPolicy.IsLikelySystemWakeGap(25000));
    }

    [TestMethod]
    public void LyricsViewModel_SynchronizesLanguageModeDrumAndCapsulePreview()
    {
        var previous = SettingsManager.Current.Clone();
        try
        {
            SettingsManager.Replace(new AppSettings());
            var vm = new LyricsViewModel(new LocalizationService());

            Assert.AreEqual(LyricsLanguageMode.Bilingual, vm.LanguageMode);
            Assert.IsTrue(vm.LyricDrumEnabled);
            Assert.IsTrue(vm.CapsuleNextLinePreviewEnabled);

            vm.LanguageMode = LyricsLanguageMode.TranslationFirst;
            vm.LyricDrumEnabled = false;
            vm.CapsuleNextLinePreviewEnabled = false;

            Assert.AreEqual(LyricsLanguageMode.TranslationFirst, SettingsManager.Current.LyricsLanguageMode);
            Assert.IsFalse(SettingsManager.Current.FullPanelPresentation.LyricDrumEnabled);
            Assert.IsFalse(SettingsManager.Current.CapsuleNextLinePreviewEnabled);
        }
        finally
        {
            SettingsManager.Replace(previous);
        }
    }
}
