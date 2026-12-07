using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 打包字体的预设解析：Inter（西文）与 Noto Sans SC（中文）走程序集内 pack URI，
/// 系统字体保留在链后为子集化裁掉的生僻字兜底。
/// Preset resolution for bundled fonts: Inter (Latin) and Noto Sans SC (CJK) resolve
/// to in-assembly pack URIs, while system fonts stay behind in the chain to cover
/// the rare glyphs the subset drops.
/// </summary>
[TestClass]
public sealed class AppearanceFontFamilyTests
{
    [TestMethod]
    public void BundledPresetsResolveToPackUrisWithSystemFallback()
    {
        var settings = AppearanceSettings.Default with
        {
            LatinFont = LatinFontPreset.Inter,
            CjkFont = CjkFontPreset.NotoSansSc,
        };

        var source = settings.ResolveFontFamilySource("Microsoft YaHei UI");

        Assert.IsTrue(
            source.StartsWith("pack://application:,,,/Resources/Fonts/#Inter", StringComparison.Ordinal),
            $"Latin entry should lead with the bundled Inter pack URI, got: {source}");
        StringAssert.Contains(source, "pack://application:,,,/Resources/Fonts/#Noto Sans SC");
        var yahei = source.IndexOf("Microsoft YaHei UI", StringComparison.Ordinal);
        var noto = source.IndexOf("#Noto Sans SC", StringComparison.Ordinal);
        Assert.IsTrue(yahei > noto, $"System YaHei must follow bundled Noto as subset fallback, got: {source}");
    }

    [TestMethod]
    public void FactoryDefaultUsesBundledFonts()
    {
        Assert.AreEqual(LatinFontPreset.Inter, AppearanceSettings.Default.LatinFont);
        Assert.AreEqual(CjkFontPreset.NotoSansSc, AppearanceSettings.Default.CjkFont);
    }

    [TestMethod]
    public void PlayerTypographyUsesBundledInterAndNotoWithSystemFallbackWhenSyncDisabled()
    {
        var legacy = AppearanceSettings.Default with
        {
            LatinFont = LatinFontPreset.SegoeUi,
            CjkFont = CjkFontPreset.MicrosoftYaHei,
            ApplyFontsToPlayerAndLyrics = false,
        };

        var source = legacy.ResolvePlayerFontFamilySource("Microsoft YaHei UI");

        StringAssert.Contains(source, "pack://application:,,,/Resources/Fonts/#Inter");
        StringAssert.Contains(source, "pack://application:,,,/Resources/Fonts/#Noto Sans SC");
        var inter = source.IndexOf("#Inter", StringComparison.Ordinal);
        var noto = source.IndexOf("#Noto Sans SC", StringComparison.Ordinal);
        var yahei = source.IndexOf("Microsoft YaHei UI", StringComparison.Ordinal);
        Assert.IsTrue(inter < noto && noto < yahei, $"Player stack lost its CJK font or fallback: {source}");
    }

    [TestMethod]
    public void PlayerTypographyAppliesCustomUserFontsWhenSyncEnabledAndPreservesCuratedDefaults()
    {
        var custom = AppearanceSettings.Default with
        {
            LatinFont = LatinFontPreset.Consolas,
            CjkFont = CjkFontPreset.KaiTi,
            ApplyFontsToPlayerAndLyrics = true,
        };

        var customSource = custom.ResolvePlayerFontFamilySource("Microsoft YaHei UI");
        var consolas = customSource.IndexOf("Consolas", StringComparison.Ordinal);
        var kaiti = customSource.IndexOf("KaiTi", StringComparison.Ordinal);
        var inter = customSource.IndexOf("#Inter", StringComparison.Ordinal);
        Assert.IsTrue(consolas >= 0 && kaiti > consolas && inter > kaiti, $"Custom fonts should precede bundled fallback: {customSource}");
        StringAssert.Contains(custom.ResolveFocusFontFamilyCss(), "KaiTi");

        var systemCjk = AppearanceSettings.Default with
        {
            LatinFont = LatinFontPreset.Inter,
            CjkFont = CjkFontPreset.SystemDefault,
            ApplyFontsToPlayerAndLyrics = true,
        };
        var defaultSource = systemCjk.ResolvePlayerFontFamilySource("Microsoft YaHei UI");
        Assert.IsTrue(defaultSource.StartsWith(AppearanceSettings.BundledInterFamilySource, StringComparison.Ordinal), defaultSource);
        StringAssert.Contains(defaultSource, AppearanceSettings.BundledNotoSansScFamilySource);
        Assert.AreEqual(string.Empty, systemCjk.ResolveFocusFontFamilyCss());
    }

    [TestMethod]
    public void LegacyPresetsStillResolveToSystemFonts()
    {
        var settings = AppearanceSettings.Default with
        {
            LatinFont = LatinFontPreset.SegoeUi,
            CjkFont = CjkFontPreset.MicrosoftYaHei,
        };

        var source = settings.ResolveFontFamilySource("Microsoft YaHei UI");

        StringAssert.Contains(source, "Segoe UI");
        StringAssert.Contains(source, "Microsoft YaHei UI");
        Assert.IsFalse(source.Contains("pack://", StringComparison.Ordinal), $"Legacy presets must stay system-only, got: {source}");
    }

    [TestMethod]
    public void CreateFontFamilyPreservesPackBaseUriWithoutCommaSplitting()
    {
        var source = AppearanceSettings.Default.ResolvePlayerFontFamilySource("Microsoft YaHei UI");
        var family = AppearanceSettings.CreateFontFamily(source);

        Assert.AreEqual(new Uri("pack://application:,,,/"), family.BaseUri);
        Assert.IsFalse(family.Source.Contains("pack://", StringComparison.OrdinalIgnoreCase),
            $"Family name list must not contain pack:// commas, got: {family.Source}");
        StringAssert.Contains(family.Source, "/AFMediaBar;component/Resources/Fonts/#Inter");
        StringAssert.Contains(family.Source, "/AFMediaBar;component/Resources/Fonts/#Noto Sans SC");
    }

    [STATestMethod]
    public void SmallPlayerTextUsesRealBoldCjkAndSemiboldLatin()
    {
        var family = AppearanceSettings.CreateFontFamily(AppearanceSettings.Default.ResolvePlayerFontFamilySource("Microsoft YaHei UI"));
        var weight = FontWeight.FromOpenTypeWeight(AppearanceSettings.ResolvePlayerTextFontWeight(200));
        var face = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
        var text = new FormattedText("心碎 Love", CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
            face, 15, Brushes.White, 1.75);
        var drawing = new DrawingGroup();
        using (var context = drawing.Open()) context.DrawText(text, new Point());

        var glyphs = new List<GlyphRun>();
        void Collect(Drawing node)
        {
            if (node is GlyphRunDrawing glyph) glyphs.Add(glyph.GlyphRun);
            if (node is DrawingGroup group) foreach (var child in group.Children) Collect(child);
        }
        Collect(drawing);
        var actual = string.Join(", ", glyphs.Select(run => $"{run.GlyphTypeface.FontUri} ({run.GlyphTypeface.Weight})"));
        Assert.IsTrue(glyphs.Any(run => run.Characters.Contains('心') &&
            run.GlyphTypeface.Weight == FontWeights.Bold && run.GlyphTypeface.StyleSimulations == StyleSimulations.None), actual);
        Assert.IsTrue(glyphs.Any(run => run.Characters.Contains('L') &&
            run.GlyphTypeface.Weight == FontWeights.SemiBold && run.GlyphTypeface.StyleSimulations == StyleSimulations.None), actual);
    }

    [TestMethod]
    public void PlayerTextFontWeightFloorsAtSemiBoldAndPreservesHeavierWeights()
    {
        Assert.AreEqual(600, AppearanceSettings.ResolvePlayerTextFontWeight(100));
        Assert.AreEqual(600, AppearanceSettings.ResolvePlayerTextFontWeight(200));
        Assert.AreEqual(600, AppearanceSettings.ResolvePlayerTextFontWeight(300));
        Assert.AreEqual(600, AppearanceSettings.ResolvePlayerTextFontWeight(400));
        Assert.AreEqual(600, AppearanceSettings.ResolvePlayerTextFontWeight(500));
        Assert.AreEqual(600, AppearanceSettings.ResolvePlayerTextFontWeight(600));
        Assert.AreEqual(700, AppearanceSettings.ResolvePlayerTextFontWeight(700));
        Assert.AreEqual(900, AppearanceSettings.ResolvePlayerTextFontWeight(900));
    }
}
