using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class CapsuleLyricCuesTests
{
    [TestMethod]
    public void WordClockSeparatesQuickPickupsHeldVowelsAndSilence()
    {
        var line = new LyricLine(10, 14, "晚风轻轻吹过")
        {
            Words = [new(10, 10.16, "晚"), new(10.16, 10.32, "风"), new(10.32, 10.45, "轻"),
                new(10.45, 11.55, "轻"), new(12.05, 12.35, "吹"), new(12.35, 13.2, "过")]
        };
        var cues = CapsuleLyricCues.From(line);
        var first = cues.Groups[0];
        var held = cues.Groups[3];
        var joined = cues.Groups[1];
        Assert.IsTrue(first.At(10.08).LiftEm is > 0 and < 0.025);
        Assert.AreEqual(0.5, first.At(10.08).Fill, 0.001);
        Assert.IsTrue(first.At(joined.Onset).LiftEm > 0 && joined.At(joined.Onset).LiftEm > 0);
        Assert.AreEqual(0, joined.At(joined.Onset).Fill);
        Assert.AreEqual(1, first.At(joined.Onset).Fill);
        Assert.AreEqual(0, held.At(10.449).Fill);
        Assert.IsTrue(held.At(10.9).Fill is > 0.4 and < 1);
        Assert.IsTrue(held.At(10.9).LiftEm > first.At(10.10).LiftEm + 0.05);
        Assert.IsTrue(held.At(10.9).LiftEm < 0.14);
        Assert.IsTrue(held.At(11.45).LiftEm > 0.4 * held.At(10.9).LiftEm);
        Assert.IsTrue(held.At(11.45).LiftEm < held.At(10.9).LiftEm);
        Assert.IsTrue(cues.Groups.All(cue => cue.At(11.84).LiftEm == 0));
        Assert.AreEqual(4d / 6, cues.SourceProgress(11.84, line.Text.Length), 1e-8);
        Assert.AreEqual(1, held.At(13).Fill);
        Assert.AreEqual(0, held.At(10).Fill);
    }

    [TestMethod]
    public void EstimatedLineHasACommaRestAWeightedCadenceAndABoundedInstrumentalTail()
    {
        var line = new LyricLine(3, 7, "听风，慢慢来");
        var cues = CapsuleLyricCues.From(line);
        Assert.IsFalse(cues.Timed);
        var comma = cues.Groups[1];
        var afterComma = cues.Groups[2];
        var last = cues.Groups[^1];
        Assert.IsTrue(afterComma.Onset - comma.End > 0.15);
        Assert.IsTrue(last.Onset > 5.5 && last.End <= 7);
        Assert.IsTrue(last.End - last.Onset > afterComma.End - afterComma.Onset);
        Assert.AreEqual(3d / line.Text.Length,
            cues.SourceProgress((comma.End + afterComma.Onset) / 2, line.Text.Length), 1e-8);

        var shortLine = CapsuleLyricCues.From(new LyricLine(10, 40, "晚安"));
        Assert.IsTrue(shortLine.SettledAt < 13);
    }

    [TestMethod]
    public void MissingSyllablesDoNotDiscardProviderAnchorsOrSplitCombiningSequences()
    {
        var line = new LyricLine(10, 16, "月亮 écoute 海")
        {
            Words = [new(10, 11.5, "月亮"), new(14.5, 15.5, "海")]
        };
        var cues = CapsuleLyricCues.From(line);
        Assert.IsTrue(cues.Timed);
        Assert.AreEqual(10, cues.Groups[0].Onset);
        Assert.AreEqual(10.75, cues.Groups[1].Onset, 1e-8);
        Assert.AreEqual(11.5, cues.Groups[2].Onset);
        Assert.AreEqual(14.5, cues.Groups[^1].Onset);
        var combining = CapsuleLyricCues.From(new LyricLine(0, 3, "e\u0301coute 🫶🏽"));
        Assert.AreEqual(2, combining.Groups.Length);
        Assert.AreEqual("e\u0301coute ".Length, combining.Groups[1].Start);
    }

    [STATestMethod]
    public void Bug960_CapsulePreviewUsesDisplayedPrefixForProviderTimings()
    {
        var source = new TextBlock { FontSize = 20, FontFamily = new FontFamily("Segoe UI") };
        var layer = new CapsuleLyricGlyphLayer();
        foreach (var text in new[] { "   Hello   ", "\u00a0\u3000Hello\u3000", " Hello  " })
        {
            var line = new LyricLine(1, 6, text) { Words = [new(1, 5, "Hello")] };
            var primary = text.Trim();
            var display = primary + "\u2002–\u2002Hi";
            var cues = CapsuleLyricCues.ForDisplay(line, primary);
            Assert.IsTrue(cues.Timed);
            Assert.AreEqual(0, cues.Groups[0].Start);
            Assert.AreEqual(primary.Length, cues.Groups[^1].Start + cues.Groups[^1].Length);
            layer.Shape(display, primary.Length, source, 1, CultureInfo.InvariantCulture, 16, cues.Groups);
            // Even a stale provider range cannot touch a preview or exceed the formatted string.
            layer.Shape(display, primary.Length, source, 1, CultureInfo.InvariantCulture, 16, CapsuleLyricCues.From(line).Groups);
        }
    }

    [STATestMethod]
    public void PanelFollowsMeasuredWordBoundsAndHoldsItsPlaceBetweenWords()
    {
        var panel = new KineticLyricPresenter { LyricFontFamily = new FontFamily("Segoe UI") };
        var line = new LyricLine(10, 17, "iiii唱")
        {
            Words = [new(10, 11, "iiii"), new(13, 14, "唱")]
        };
        panel.SetLine(line.Text, isPlaceholder: false, line);
        var edge = panel.ResolveProgress(line, 11)!.Value;
        // Four narrow i's occupy far less than four fifths of the rendered line.
        Assert.IsTrue(edge is > 0 and < 0.7, $"Unexpected measured word edge {edge}.");
        Assert.AreEqual(edge, panel.ResolveProgress(line, 12.9)!.Value, 0.0001);
        Assert.AreEqual((edge + 1) / 2, panel.ResolveProgress(line, 13.5)!.Value, 0.0001);
        Assert.AreEqual(1, panel.ResolveProgress(line, 15)!.Value, 0.0001);

        var lineOnly = new LyricLine(10, 40, "晚安");
        panel.SetLine(lineOnly.Text, isPlaceholder: false, lineOnly);
        Assert.AreEqual(1, panel.ResolveProgress(lineOnly, 15)!.Value, 0.0001);
    }

    [STATestMethod]
    public void HeldWordPaintsItsOwnPartialInkInTheMiddleOfALine()
    {
        const string text = "永永永";
        var line = new LyricLine(10, 14, text)
        {
            Words = [new(10, 10.5, "永"), new(11, 12, "永"), new(13, 14, "永")]
        };
        var layer = new CapsuleLyricGlyphLayer();
        var source = new TextBlock { FontSize = 20, FontFamily = new FontFamily("Microsoft YaHei UI") };
        layer.Shape(text, text.Length, source, 1, CultureInfo.GetCultureInfo("zh-CN"), 16,
            CapsuleLyricCues.From(line).Groups);
        layer.Measure(new Size(80, 36));
        layer.Arrange(new Rect(0, 0, 80, 36));
        int[] Coverage(double unsungOpacity)
        {
            layer.SetTime(11.45, Colors.White, unsungOpacity, Colors.SteelBlue, lightStrength: 0);
            var bitmap = new RenderTargetBitmap(80, 36, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(layer);
            var pixels = new byte[80 * 36 * 4];
            bitmap.CopyPixels(pixels, 80 * 4, 0);
            var coverage = new int[3];
            for (int y = 0; y < 36; y++)
                for (int x = 0; x < 60; x++)
                    coverage[x / 20] += pixels[(y * 80 + x) * 4 + 3];
            return coverage;
        }

        var coverage = Coverage(0.45).Zip(Coverage(1), (dim, full) => dim / (double)full).ToArray();
        Assert.IsTrue(coverage[0] > 0.99 && coverage[1] is > 0.58 and < 0.95 && coverage[2] is > 0.43 and < 0.47,
            $"Unexpected ink coverage of sung, held and upcoming glyphs: {string.Join(", ", coverage)}.");
    }

    [STATestMethod]
    public void Bug1269_MixedDirectionTrailingSpacesCannotReverseTheWordBrush()
    {
        foreach (var (before, word, after, rtl) in new[] {
            ("שלום ", "Love", " עולם", true), ("שלום ", "1999", " עולם", true),
            ("Hello ", "שלום", " world", false), ("Hello ", "مرحبا", " world", false) })
        {
            var text = before + word + after;
            var layer = new CapsuleLyricGlyphLayer();
            var source = new TextBlock { FontFamily = new FontFamily("Segoe UI"), FontSize = 22,
                FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            layer.Shape(text, text.Length, source, 1, CultureInfo.InvariantCulture, 15,
                [new(before.Length, word.Length + 1, 0, 1, 0, 0, 1, 1)]);
            var drawing = (DrawingGroup)typeof(CapsuleLyricGlyphLayer)
                .GetField("_drawing", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(layer)!;
            var brush = WordBrush(drawing);
            Assert.IsNotNull(brush, text);
            Assert.AreEqual(!rtl, brush.StartPoint.X > brush.EndPoint.X, text);
        }

        static LinearGradientBrush? WordBrush(DrawingGroup group)
        {
            foreach (Drawing item in group.Children)
            {
                if (item is GlyphRunDrawing { ForegroundBrush: LinearGradientBrush brush }) return brush;
                if (item is DrawingGroup child && WordBrush(child) is { } found) return found;
            }
            return null;
        }
    }
}
