using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using Lyricify.Lyrics.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 深度性能优化热路径的回归与等价性测试。
/// Regression and equivalence tests for deep performance optimizations on rendering, lyric sync, and color sampling hot paths.
/// </summary>
[TestClass]
public sealed class DeepPerformanceOptimizationTests
{
    [TestMethod]
    public void OklchColor_SrgbByteToLinear_MatchesExactIeeeFormulaAcrossAll256Values()
    {
        for (int i = 0; i < 256; i++)
        {
            double c = i / 255.0;
            double expected = c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            double actual = OklchColor.SrgbByteToLinear((byte)i);
            Assert.AreEqual(expected, actual, 1e-12, $"Mismatch at sRGB byte {i}.");
        }
    }

    [TestMethod]
    public void ArtworkColorSampler_FrozenBitmapCachesDeterministicallyAndUnfrozenReflectsMutation()
    {
        var frozen = CreateFrozenSolidBitmap(36, 36, Color.FromRgb(0xD8, 0x28, 0x38));
        Assert.IsTrue(ArtworkColorSampler.TrySample(frozen, out var first));
        Assert.IsTrue(ArtworkColorSampler.TrySample(frozen, out var second));
        Assert.AreEqual(first, second);
        Assert.IsTrue(first.IsChromatic);
        Assert.IsTrue(first.RawPrimary.R > first.RawPrimary.B);

        var mutable = CreateMutableSolidBitmap(36, 36, Color.FromRgb(0xD8, 0x28, 0x38));
        Assert.IsFalse(mutable.IsFrozen);
        Assert.IsTrue(ArtworkColorSampler.TrySample(mutable, out var beforeMutation));
        Assert.IsTrue(beforeMutation.RawPrimary.R > beforeMutation.RawPrimary.B);

        RepaintBitmap(mutable, Color.FromRgb(0x20, 0x60, 0xD8));
        Assert.IsTrue(ArtworkColorSampler.TrySample(mutable, out var afterMutation));
        Assert.IsTrue(afterMutation.RawPrimary.B > afterMutation.RawPrimary.R,
            $"Unfrozen bitmap must bypass frozen cache after repaint, got {afterMutation.RawPrimary}.");
    }

    [TestMethod]
    public void PanelColorFieldPolicy_FrozenAndUnfrozenBitmapsPreserveColorFieldAndSoftenContrast()
    {
        var frozen = CreateFrozenTwoToneBitmap(36, 36, Color.FromRgb(0x1E, 0x8A, 0x62), Color.FromRgb(0xD9, 0x8A, 0x2B));
        var album1 = PanelColorFieldPolicy.Resolve(frozen, Colors.Gray, useAlbumLights: true);
        var album2 = PanelColorFieldPolicy.Resolve(frozen, Colors.Gray, useAlbumLights: true);
        var material1 = PanelColorFieldPolicy.Resolve(frozen, Colors.Gray, useAlbumLights: false);
        var material2 = PanelColorFieldPolicy.Resolve(frozen, Colors.Gray, useAlbumLights: false);

        Assert.AreEqual(album1, album2);
        Assert.AreEqual(material1, material2);

        var softenedDark = PanelColorFieldPolicy.Soften(album1);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(softenedDark.LyricSung, softenedDark.FieldMid) >= 4.5);

        var paperPalette = PanelColorFieldPolicy.BuildFromColor(Color.FromRgb(0xEE, 0xE9, 0xE0), null, isLightCover: true, isChromatic: false);
        var softenedPaper = PanelColorFieldPolicy.Soften(paperPalette);
        Assert.IsTrue(softenedPaper.IsLightSurface);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(softenedPaper.LyricSung, softenedPaper.FieldMid) >= 4.5);

        var mutable = CreateMutableSolidBitmap(36, 36, Color.FromRgb(0xC8, 0x26, 0x3A));
        var redField = PanelColorFieldPolicy.Resolve(mutable, Colors.Gray, useAlbumLights: true);
        Assert.IsTrue(redField.Orb1Core.R > redField.Orb1Core.B);

        RepaintBitmap(mutable, Color.FromRgb(0x24, 0x5C, 0xD6));
        var blueField = PanelColorFieldPolicy.Resolve(mutable, Colors.Gray, useAlbumLights: true);
        Assert.IsTrue(blueField.Orb1Core.B > blueField.Orb1Core.R,
            $"Unfrozen bitmap must reflect mutated cover colors, got {blueField.Orb1Core}.");
    }

    [TestMethod]
    public void ArtworkColorExtractor_FrozenCachesPerThemeAndUnfrozenReflectsMutation()
    {
        var frozen = CreateFrozenSolidBitmap(32, 32, Color.FromRgb(96, 138, 159));
        var dark1 = ArtworkColorExtractor.ExtractAccentColor(frozen, isDarkTheme: true);
        var light1 = ArtworkColorExtractor.ExtractAccentColor(frozen, isDarkTheme: false);
        var dark2 = ArtworkColorExtractor.ExtractAccentColor(frozen, isDarkTheme: true);
        var light2 = ArtworkColorExtractor.ExtractAccentColor(frozen, isDarkTheme: false);

        Assert.IsNotNull(dark1);
        Assert.IsNotNull(light1);
        Assert.AreEqual(dark1, dark2);
        Assert.AreEqual(light1, light2);

        var mutable = CreateMutableSolidBitmap(32, 32, Color.FromRgb(220, 48, 84));
        var redAccent = ArtworkColorExtractor.ExtractAccentColor(mutable, isDarkTheme: true);
        Assert.IsNotNull(redAccent);
        Assert.IsTrue(redAccent.Value.R > redAccent.Value.B);

        RepaintBitmap(mutable, Color.FromRgb(32, 168, 224));
        var blueAccent = ArtworkColorExtractor.ExtractAccentColor(mutable, isDarkTheme: true);
        Assert.IsNotNull(blueAccent);
        Assert.IsTrue(blueAccent.Value.B > blueAccent.Value.R);
    }

    [TestMethod]
    public void DominantColorCalculator_HistogramAndKMeansProduceExpectedDominantColors()
    {
        Assert.AreEqual(0, DominantColorCalculator.Calculate([], 0, 0, 1).Count);
        Assert.AreEqual(0, DominantColorCalculator.Calculate(new byte[16], 2, 2, 0).Count);

        // Transparent buffer: single-color preserves fallback bin, multi-color stays empty.
        var transparent = new byte[4 * 4 * 4];
        Assert.AreEqual(1, DominantColorCalculator.Calculate(transparent, 4, 4, 1).Count);
        Assert.AreEqual(0, DominantColorCalculator.Calculate(transparent, 4, 4, 3).Count);

        // Single-color histogram peak on a uniform teal buffer.
        var tealPixels = CreateSolidBgraBuffer(24, 24, Color.FromRgb(0x28, 0x9C, 0xA8));
        var single = DominantColorCalculator.Calculate(tealPixels, 24, 24, 1);
        Assert.AreEqual(1, single.Count);
        Assert.IsTrue(single[0].G > single[0].R && single[0].B > single[0].R);

        // 3 distinct pixels with colorCount == 3: Fisher-Yates picks all 3 exact colors deterministically.
        var threePixels = new byte[3 * 4];
        // Pixel 0: Red (BGRA)
        threePixels[0] = 20; threePixels[1] = 20; threePixels[2] = 230; threePixels[3] = 255;
        // Pixel 1: Green (BGRA)
        threePixels[4] = 20; threePixels[5] = 220; threePixels[6] = 20; threePixels[7] = 255;
        // Pixel 2: Blue (BGRA)
        threePixels[8] = 230; threePixels[9] = 30; threePixels[10] = 20; threePixels[11] = 255;

        var multi = DominantColorCalculator.Calculate(threePixels, 3, 1, colorCount: 3, maxIterations: 10);
        Assert.AreEqual(3, multi.Count);
        // AdjustForTheme applies 35% desaturation toward luminance, so assert dominant-channel separation rather than raw 230/20 bounds.
        Assert.IsTrue(multi.Any(c => c.R > 170 && c.R - c.G > 60 && c.R - c.B > 60));
        Assert.IsTrue(multi.Any(c => c.G > 170 && c.G - c.R > 60 && c.G - c.B > 60));
        Assert.IsTrue(multi.Any(c => c.B > 170 && c.B - c.R > 60 && c.B - c.G > 60));
    }

    [TestMethod]
    public void LyricHighlightPolicy_ZeroAllocWordProgressMatchesBoundariesAndSkipsUnusableWords()
    {
        var line = new LyricLine(10, 14, "你好世界")
        {
            Words =
            [
                new LyricWord(10.0, 10.0, "无效零长"),
                new LyricWord(10.0, 11.0, "你"),
                new LyricWord(11.0, 11.5, ""),
                new LyricWord(11.0, 12.0, "好"),
                new LyricWord(12.0, 13.0, "世"),
                new LyricWord(13.0, 14.0, "界")
            ]
        };

        Assert.IsTrue(LyricHighlightPolicy.HasWordTiming(line));
        Assert.AreEqual(0.0, LyricHighlightPolicy.ResolveProgress(line, 9.5)!.Value, 0.0001);
        Assert.AreEqual(0.25, LyricHighlightPolicy.ResolveProgress(line, 11.0)!.Value, 0.0001);
        Assert.AreEqual(0.375, LyricHighlightPolicy.ResolveProgress(line, 11.5)!.Value, 0.0001);
        Assert.AreEqual(0.75, LyricHighlightPolicy.ResolveProgress(line, 13.0)!.Value, 0.0001);
        Assert.AreEqual(1.0, LyricHighlightPolicy.ResolveProgress(line, 14.5)!.Value, 0.0001);

        var singleUsable = new LyricLine(10, 20, "solo")
        {
            Words =
            [
                new LyricWord(10, 10, "zero"),
                new LyricWord(10, 12, "solo"),
                new LyricWord(12, 15, "")
            ]
        };
        Assert.IsFalse(LyricHighlightPolicy.HasWordTiming(singleUsable));
        Assert.AreEqual(0.5, LyricHighlightPolicy.ResolveProgress(singleUsable, 15)!.Value, 0.0001);
    }

    [TestMethod]
    public void LyricLinePresenter_CursorFastPathHandlesSequentialTiesSeeksAndDocumentSwitch()
    {
        var presenter = new LyricLinePresenter();
        var doc1 = new LyricDocument(
            [
                new LyricLine(10, 10, "TieFirst"),
                new LyricLine(10, 15, "TieSecond") { Translation = "译文B" },
                new LyricLine(15, 20, "Third"),
                new LyricLine(20, 25, "Fourth")
            ],
            LyricsSyncType.LineSynced,
            "Lrc");
        var res1 = new LyricsResult("Test", doc1);

        // Before first line
        var u0 = presenter.Update(res1, 5.0);
        Assert.IsTrue(u0.Changed);
        Assert.IsNull(u0.CurrentLine);
        Assert.AreEqual(string.Empty, u0.Text);

        // Duplicate timestamp: upper-bound selects the last line sharing 10.0
        var u1 = presenter.Update(res1, 10.0);
        Assert.IsTrue(u1.Changed);
        Assert.AreEqual("TieSecond", u1.Text);
        Assert.AreEqual("Third", u1.NextText);
        Assert.AreEqual("译文B", u1.TranslationText);

        // Same line steady tick (O(1) fast path)
        var u2 = presenter.Update(res1, 12.5);
        Assert.IsFalse(u2.Changed);
        Assert.AreEqual("TieSecond", u2.Text);

        // Immediate next line (O(1) fast path)
        var u3 = presenter.Update(res1, 15.0);
        Assert.IsTrue(u3.Changed);
        Assert.AreEqual("Third", u3.Text);
        Assert.AreEqual("Fourth", u3.NextText);

        // Forward jump beyond next line
        var u4 = presenter.Update(res1, 22.0);
        Assert.IsTrue(u4.Changed);
        Assert.AreEqual("Fourth", u4.Text);
        Assert.AreEqual(string.Empty, u4.NextText);

        // Backward seek
        var u5 = presenter.Update(res1, 11.0);
        Assert.IsTrue(u5.Changed);
        Assert.AreEqual("TieSecond", u5.Text);

        // Non-finite position yields no active line without corrupting cursor
        var uNan = presenter.Update(res1, double.NaN);
        Assert.IsTrue(uNan.Changed);
        Assert.IsNull(uNan.CurrentLine);

        // Recover cleanly after NaN
        var uRecover = presenter.Update(res1, 16.0);
        Assert.IsTrue(uRecover.Changed);
        Assert.AreEqual("Third", uRecover.Text);

        // Switch document instance
        var doc2 = new LyricDocument([new LyricLine(0, 10, "NewSong")], LyricsSyncType.LineSynced, "Lrc");
        var uSwap = presenter.Update(new LyricsResult("Test", doc2), 2.0);
        Assert.IsTrue(uSwap.Changed);
        Assert.AreEqual("NewSong", uSwap.Text);

        // Clear
        var uClear = presenter.Update(null, 0);
        Assert.IsTrue(uClear.Changed);
        Assert.IsNull(uClear.CurrentLine);
    }

    [TestMethod]
    public void LyricInkLight_MonotonicCursorAndOutOfOrderFallbackMatchExpectedPositions()
    {
        var light = new LyricInkLight { Accent = Color.FromRgb(0x40, 0xB8, 0xFF) };
        var spans = new[]
        {
            new LyricInkLight.Span(new CapsuleLyricCue(0, 2, 1.0, 2.0, 0.05, 0.1, 2.2, 0.5), 0, 40),
            new LyricInkLight.Span(new CapsuleLyricCue(2, 2, 2.0, 3.0, 0.05, 0.1, 3.2, 0.5), 40, 80),
            new LyricInkLight.Span(new CapsuleLyricCue(4, 2, 3.0, 4.0, 0.05, 0.1, 4.2, 0.5), 80, 120)
        };
        light.SetLine(spans, 20);

        Assert.AreEqual(0.0, light.GetCursorX(0.5)!.Value, 0.01);
        Assert.AreEqual(20.0, light.GetCursorX(1.5)!.Value, 0.01);
        Assert.AreEqual(60.0, light.GetCursorX(2.5)!.Value, 0.01);
        Assert.AreEqual(100.0, light.GetCursorX(3.5)!.Value, 0.01);
        // Backward seek
        Assert.AreEqual(20.0, light.GetCursorX(1.5)!.Value, 0.01);

        light.SetTime(2.5, 1.0);
        Assert.IsTrue(light.Strength > 0);
        Assert.IsTrue(light.Reaches(50, 70));

        // Out-of-order onset forces linear fallback path safely
        var nonMonotonic = new[]
        {
            new LyricInkLight.Span(new CapsuleLyricCue(0, 2, 2.0, 3.0, 0.05, 0.1, 3.2, 0.5), 0, 40),
            new LyricInkLight.Span(new CapsuleLyricCue(2, 2, 1.0, 2.0, 0.05, 0.1, 2.2, 0.5), 40, 80)
        };
        light.SetLine(nonMonotonic, 20);
        Assert.AreEqual(0.0, light.GetCursorX(1.5)!.Value, 0.01);
        Assert.AreEqual(80.0, light.GetCursorX(2.5)!.Value, 0.01);
    }

    [TestMethod]
    public void CapsuleLyricCues_BinarySearchSourceProgressMatchesSequentialAndSeeks()
    {
        var line = new LyricLine(10, 14, "你好世界")
        {
            Words =
            [
                new LyricWord(10.0, 10.8, "你"),
                new LyricWord(11.0, 11.8, "好"),
                new LyricWord(12.0, 12.8, "世"),
                new LyricWord(13.0, 14.0, "界")
            ]
        };

        var cues = CapsuleLyricCues.From(line);
        Assert.IsTrue(cues.Timed);
        Assert.IsTrue(cues.SettledAt >= 14.0);

        Assert.AreEqual(0.0, cues.SourceProgress(9.5, line.Text.Length), 0.0001);
        Assert.AreEqual(0.125, cues.SourceProgress(10.4, line.Text.Length), 0.0001);
        // Inter-syllable hold between 10.8 and 11.0 stays at 1/4
        Assert.AreEqual(0.25, cues.SourceProgress(10.9, line.Text.Length), 0.0001);
        Assert.AreEqual(0.5, cues.SourceProgress(11.9, line.Text.Length), 0.0001);
        Assert.AreEqual(1.0, cues.SourceProgress(15.0, line.Text.Length), 0.0001);
        // Backward seek and NaN
        Assert.AreEqual(0.125, cues.SourceProgress(10.4, line.Text.Length), 0.0001);
        Assert.AreEqual(1.0, cues.SourceProgress(double.NaN, line.Text.Length), 0.0001);

        // Zero-duration + overlapping fallback equivalence
        var overlapping = new CapsuleLyricCues(
            [
                new CapsuleLyricCue(0, 2, 1.0, 3.0, 0, 0.1, 3.1, 0),
                new CapsuleLyricCue(2, 2, 2.0, 4.0, 0, 0.1, 4.1, 0)
            ],
            Timed: true);
        Assert.AreEqual(0.25, overlapping.SourceProgress(2.0, 4), 0.0001);
    }

    [TestMethod]
    public void LyricsTextParser_BinarySearchNearbyTranslationMatchesExactToleranceAndTieBreak()
    {
        var mainBuilder = new StringBuilder();
        var transBuilder = new StringBuilder();
        for (int i = 0; i < 60; i++)
        {
            int seconds = i * 3;
            mainBuilder.AppendLine($"[{seconds / 60:D2}:{seconds % 60:D2}.00]Line {i}");
            transBuilder.AppendLine($"[{seconds / 60:D2}:{seconds % 60:D2}.00]Trans {i}");
        }

        var largeDoc = LyricsTextParser.Parse(mainBuilder.ToString(), transBuilder.ToString(), filterInfoLines: false);
        Assert.AreEqual(60, largeDoc.Lines.Count);
        Assert.AreEqual("Trans 0", largeDoc.Lines[0].Translation);
        Assert.AreEqual("Trans 59", largeDoc.Lines[59].Translation);

        // Boundary tolerance (+0.50s hit, +0.51s miss), equidistant tie-break (later wins), and "//" strip
        const string mainLrc =
            "[00:10.00]Tie line\n" +
            "[00:20.00]Boundary hit\n" +
            "[00:30.00]Boundary miss\n" +
            "[00:40.00]Slash placeholder";
        const string transLrc =
            "[00:09.75]Earlier tie\n" +
            "[00:10.25]Later tie\n" +
            "[00:20.50]Exact half second\n" +
            "[00:30.51]Too far\n" +
            "[00:40.00] // ";

        var edgeDoc = LyricsTextParser.Parse(mainLrc, transLrc, filterInfoLines: false);
        Assert.AreEqual(4, edgeDoc.Lines.Count);
        Assert.AreEqual("Later tie", edgeDoc.Lines[0].Translation);
        Assert.AreEqual("Exact half second", edgeDoc.Lines[1].Translation);
        Assert.IsNull(edgeDoc.Lines[2].Translation);
        Assert.IsNull(edgeDoc.Lines[3].Translation);
        Assert.IsNull(LyricsTextParser.CleanSecondaryLyricText("  ///  "));
        Assert.AreEqual("有效译文", LyricsTextParser.CleanSecondaryLyricText("  有效译文  "));
    }

    [TestMethod]
    public void LyricPlaceholderPolicy_PreNormalizedMarkersMatchWrappedAndRejectLongLyrics()
    {
        Assert.IsTrue(LyricPlaceholderPolicy.IsPlaceholder("暂无歌词"));
        Assert.IsTrue(LyricPlaceholderPolicy.IsPlaceholder("  （ 暂无歌词。 ） "));
        Assert.IsTrue(LyricPlaceholderPolicy.IsPlaceholder("( no lyrics )"));
        Assert.IsTrue(LyricPlaceholderPolicy.IsPlaceholder("纯音乐，请欣赏"));
        Assert.IsTrue(LyricPlaceholderPolicy.IsPlaceholder("本曲暂无歌词"));
        Assert.IsFalse(LyricPlaceholderPolicy.IsPlaceholder("这一句是很长很长很长很长的真实歌词虽然里面提到了暂无歌词四个字"));
        Assert.IsFalse(LyricPlaceholderPolicy.IsPlaceholder("晴天里的微风轻轻吹过窗台"));
    }

    [TestMethod]
    public void LyricsFormatDetector_GeneratedRegexAndWhitespaceSkipDetectAllFormats()
    {
        Assert.AreEqual(LyricsRawTypes.Lrc, LyricsFormatDetector.Detect("   \r\n  [00:01.00]Hello"));
        Assert.AreEqual(LyricsRawTypes.Yrc, LyricsFormatDetector.Detect("\t[1000,2000](1000,500,0)你(1500,500,0)好"));
        Assert.AreEqual(LyricsRawTypes.Qrc, LyricsFormatDetector.Detect("  [5000,1000]你(5000,400)好(5400,600)"));
        Assert.AreEqual(LyricsRawTypes.Krc, LyricsFormatDetector.Detect("  [1000,2000]<0,500,0>你<500,500,0>好"));
        Assert.AreEqual(LyricsRawTypes.LyricifySyllable, LyricsFormatDetector.Detect("[0]你(1000,500)好(1500,500)"));
        Assert.AreEqual(LyricsRawTypes.LyricifyLines, LyricsFormatDetector.Detect("[1000,2000]Line 1\n[4000,2000]Line 2"));
        Assert.AreEqual(LyricsRawTypes.YrcFull, LyricsFormatDetector.Detect("  {\"yrc\":{\"lyric\":\"[1000,2000](1000,500,0)Hi\"}}"));
        Assert.AreEqual(LyricsRawTypes.Yrc, LyricsFormatDetector.Detect("  {\"t\":0,\"c\":[{\"tx\":\"作词\"}]}\n[1000,2000](1000,500,0)你"));
        Assert.AreEqual(LyricsRawTypes.QrcFull, LyricsFormatDetector.Detect("  <QrcInfos><Lyric_1 LyricContent=\"[0,1000]a(0,500)\"/></QrcInfos>"));
        Assert.AreEqual(LyricsRawTypes.Ttml, LyricsFormatDetector.Detect("  <tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div><p begin=\"00:01.00\">Hi</p></div></body></tt>"));
        Assert.AreEqual(LyricsRawTypes.Unknown, LyricsFormatDetector.Detect("plain untimed text"));

        Assert.AreEqual("晴天", LyricsMatchPolicy.WithoutTitleTranslation("晴天 (Sunny Day)"));
        Assert.AreEqual("Yellow (Live)", LyricsMatchPolicy.WithoutTitleTranslation("Yellow (Live)"));
    }

    [TestMethod]
    public void LyricTimingPolicy_WithDisplayOffsetAndResolvePreserveOrderAndStability()
    {
        var sortedDrafts = new LyricLineDraft[]
        {
            new(1.0, null, "First"),
            new(5.0, null, ""),
            new(10.0, 12.0, "Second",
                Words: [new LyricWord(0.0, 1.0, "Sec"), new LyricWord(1.0, 2.0, "ond")],
                Translation: "第二句")
        };

        var resolvedSorted = LyricTimingPolicy.Resolve(sortedDrafts, durationSeconds: 20.0);
        Assert.AreEqual(2, resolvedSorted.Count);
        Assert.AreEqual(5.0, resolvedSorted[0].End, 0.0001);
        Assert.IsTrue(resolvedSorted[0].HasExplicitEnd);
        // Relative QRC-style words restored to [10, 11] and [11, 12]
        Assert.AreEqual(2, resolvedSorted[1].Words.Count);
        Assert.AreEqual(10.0, resolvedSorted[1].Words[0].Start, 0.0001);
        Assert.AreEqual(12.0, resolvedSorted[1].Words[1].End, 0.0001);

        // Unsorted drafts with duplicate timestamps must remain stably ordered
        var unsortedDrafts = new LyricLineDraft[]
        {
            new(10.0, null, "FirstAtTen"),
            new(2.0, null, "Early"),
            new(10.0, null, "SecondAtTen")
        };
        var resolvedUnsorted = LyricTimingPolicy.Resolve(unsortedDrafts, durationSeconds: 30.0);
        Assert.AreEqual(3, resolvedUnsorted.Count);
        Assert.AreEqual("Early", resolvedUnsorted[0].Text);
        Assert.AreEqual("FirstAtTen", resolvedUnsorted[1].Text);
        Assert.AreEqual("SecondAtTen", resolvedUnsorted[2].Text);

        var source = new LyricsResult("Test", new LyricDocument(resolvedSorted, LyricsSyncType.SyllableSynced, "Yrc"));
        Assert.AreSame(source, LyricTimingPolicy.WithDisplayOffset(source, 0));

        var shifted = LyricTimingPolicy.WithDisplayOffset(source, 5);
        Assert.AreEqual(0.5, shifted.Document.Lines[0].Start, 0.0001);
        Assert.AreEqual(9.5, shifted.Document.Lines[1].Words[0].Start, 0.0001);
        Assert.AreEqual("第二句", shifted.Document.Lines[1].Translation);
    }

    [TestMethod]
    public void DesktopMusicCardWindow_XamlAvoidsGpuDropShadowAndCollapsesHiddenHoverOverlay()
    {
        var xamlPath = Path.Combine(
            FindRepositoryRoot(),
            "src", "AFMediaBar", "Views", "Windows", "DesktopMusicCardWindow.xaml");
        var document = XDocument.Load(xamlPath);

        var dropShadows = document.Descendants()
            .Where(e => string.Equals(e.Name.LocalName, "DropShadowEffect", StringComparison.Ordinal))
            .ToList();
        Assert.AreEqual(0, dropShadows.Count,
            "DesktopMusicCardWindow.xaml should not allocate GPU DropShadowEffect shader passes on transport icons.");

        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        var hoverOverlay = document.Descendants()
            .Single(e => string.Equals((string?)e.Attribute(xNs + "Name"), "SquareHoverOverlay", StringComparison.Ordinal));
        Assert.AreEqual("Collapsed", (string?)hoverOverlay.Attribute("Visibility"),
            "SquareHoverOverlay must start Collapsed so hidden hit-testing and composition layers stay inactive.");
    }

    private static BitmapSource CreateFrozenSolidBitmap(int width, int height, Color color)
    {
        var pixels = CreateSolidBgraBuffer(width, height, color);
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource CreateFrozenTwoToneBitmap(int width, int height, Color left, Color right)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var c = x < width / 2 ? left : right;
                int i = (y * width + x) * 4;
                pixels[i] = c.B;
                pixels[i + 1] = c.G;
                pixels[i + 2] = c.R;
                pixels[i + 3] = 255;
            }
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static WriteableBitmap CreateMutableSolidBitmap(int width, int height, Color color)
    {
        var wb = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        RepaintBitmap(wb, color);
        return wb;
    }

    private static void RepaintBitmap(WriteableBitmap wb, Color color)
    {
        var pixels = CreateSolidBgraBuffer(wb.PixelWidth, wb.PixelHeight, color);
        wb.WritePixels(new Int32Rect(0, 0, wb.PixelWidth, wb.PixelHeight), pixels, wb.PixelWidth * 4, 0);
    }

    private static byte[] CreateSolidBgraBuffer(int width, int height, Color color)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = 255;
        }
        return pixels;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "src", "AFMediaBar", "AFMediaBar.csproj")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Cannot locate repository root.");
    }
}
