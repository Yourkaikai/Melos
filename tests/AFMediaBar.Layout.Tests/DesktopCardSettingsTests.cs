using System.Text.Json;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 独立桌面音乐卡片设置归一化、四套样式几何策略与向后兼容反序列化单测。
/// Unit tests for <see cref="DesktopCardSettings"/> defaults, normalization, and <see cref="DesktopCardLayoutPolicy"/> geometry across all 4 styles and 3 sizes.
/// </summary>
[TestClass]
public sealed class DesktopCardSettingsTests
{
    [TestMethod]
    public void Default_HasExpectedClosedTopmostLyricsStyleAndSizeValues()
    {
        var def = DesktopCardSettings.Default;
        Assert.IsFalse(def.IsOpen);
        Assert.IsTrue(def.Topmost);
        Assert.IsTrue(def.LyricsVisible);
        Assert.IsNull(def.Left);
        Assert.IsNull(def.Top);
        Assert.AreEqual(DesktopCardStyle.PortraitVinyl, def.Style);
        Assert.AreEqual(DesktopCardSize.Medium, def.Size);
    }

    [TestMethod]
    public void Normalize_PreservesNegativeSecondaryMonitorCoordsAndClearsInvalidFields()
    {
        var valid = new DesktopCardSettings(
            IsOpen: true,
            Topmost: false,
            Left: -1420.5,
            Top: 120.0,
            LyricsVisible: true,
            Style: DesktopCardStyle.FlagshipWidescreen,
            Size: DesktopCardSize.Large).Normalize();
        Assert.AreEqual(-1420.5, valid.Left);
        Assert.AreEqual(120.0, valid.Top);
        Assert.AreEqual(DesktopCardStyle.FlagshipWidescreen, valid.Style);
        Assert.AreEqual(DesktopCardSize.Large, valid.Size);

        var invalid = new DesktopCardSettings(
            IsOpen: true,
            Topmost: true,
            Left: double.NaN,
            Top: double.PositiveInfinity,
            LyricsVisible: false,
            Style: (DesktopCardStyle)999,
            Size: (DesktopCardSize)(-1)).Normalize();
        Assert.IsNull(invalid.Left);
        Assert.IsNull(invalid.Top);
        Assert.IsTrue(invalid.IsOpen);
        Assert.IsFalse(invalid.LyricsVisible);
        Assert.AreEqual(DesktopCardStyle.PortraitVinyl, invalid.Style);
        Assert.AreEqual(DesktopCardSize.Medium, invalid.Size);
    }

    [TestMethod]
    public void LegacyJson_WithoutStyleOrSize_DeserializesCleanlyToDefaults()
    {
        const string legacyJson = """{"IsOpen":true,"Topmost":false,"Left":100,"Top":200,"LyricsVisible":true}""";
        var parsed = JsonSerializer.Deserialize<DesktopCardSettings>(legacyJson)?.Normalize();
        Assert.IsNotNull(parsed);
        Assert.IsTrue(parsed.IsOpen);
        Assert.IsFalse(parsed.Topmost);
        Assert.AreEqual(DesktopCardStyle.PortraitVinyl, parsed.Style);
        Assert.AreEqual(DesktopCardSize.Medium, parsed.Size);
    }

    [TestMethod]
    public void LayoutPolicy_ResolvesDistinctProportionsForAllFourStylesAndThreeSizes()
    {
        var wide = DesktopCardLayoutPolicy.Resolve(DesktopCardStyle.FlagshipWidescreen, DesktopCardSize.Medium, lyricsVisible: true);
        var portraitOn = DesktopCardLayoutPolicy.Resolve(DesktopCardStyle.PortraitVinyl, DesktopCardSize.Medium, lyricsVisible: true);
        var portraitOff = DesktopCardLayoutPolicy.Resolve(DesktopCardStyle.PortraitVinyl, DesktopCardSize.Medium, lyricsVisible: false);
        var bar = DesktopCardLayoutPolicy.Resolve(DesktopCardStyle.MinimalLyricBar, DesktopCardSize.Medium, lyricsVisible: true);
        var square = DesktopCardLayoutPolicy.Resolve(DesktopCardStyle.SquareSleeve, DesktopCardSize.Medium, lyricsVisible: true);

        Assert.IsTrue(wide.BaseWidth > wide.BaseHeight * 2.0, "FlagshipWidescreen should be wide horizontal.");
        Assert.IsTrue(portraitOn.BaseHeight > portraitOn.BaseWidth * 1.5, "PortraitVinyl should be vertical.");
        Assert.IsTrue(portraitOn.BaseHeight > portraitOff.BaseHeight, "PortraitVinyl should compact when lyrics are hidden.");
        Assert.IsTrue(bar.BaseWidth > bar.BaseHeight * 5.0, "MinimalLyricBar should be a sleek horizontal strip.");
        Assert.AreEqual(square.BaseWidth, square.BaseHeight, 0.001, "SquareSleeve must be strictly 1:1.");

        var small = DesktopCardLayoutPolicy.Resolve(DesktopCardStyle.FlagshipWidescreen, DesktopCardSize.Small, true);
        var large = DesktopCardLayoutPolicy.Resolve(DesktopCardStyle.FlagshipWidescreen, DesktopCardSize.Large, true);
        Assert.IsTrue(small.ScaleFactor < wide.ScaleFactor && wide.ScaleFactor < large.ScaleFactor);
        Assert.IsTrue(small.WindowWidth < wide.WindowWidth && wide.WindowWidth < large.WindowWidth);
        Assert.IsTrue(small.WindowHeight < wide.WindowHeight && wide.WindowHeight < large.WindowHeight);
    }
}
