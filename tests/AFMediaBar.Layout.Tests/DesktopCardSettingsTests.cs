using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 独立桌面音乐卡片设置归一化与默认值单测。
/// Unit tests for <see cref="DesktopCardSettings"/> defaults and coordinate normalization.
/// </summary>
[TestClass]
public sealed class DesktopCardSettingsTests
{
    [TestMethod]
    public void Default_HasExpectedClosedTopmostLyricsValues()
    {
        var def = DesktopCardSettings.Default;
        Assert.IsFalse(def.IsOpen);
        Assert.IsTrue(def.Topmost);
        Assert.IsTrue(def.LyricsVisible);
        Assert.IsNull(def.Left);
        Assert.IsNull(def.Top);
    }

    [TestMethod]
    public void Normalize_PreservesNegativeSecondaryMonitorCoordsAndClearsNonFinite()
    {
        var valid = new DesktopCardSettings(IsOpen: true, Topmost: false, Left: -1420.5, Top: 120.0, LyricsVisible: true).Normalize();
        Assert.AreEqual(-1420.5, valid.Left);
        Assert.AreEqual(120.0, valid.Top);

        var invalid = new DesktopCardSettings(IsOpen: true, Topmost: true, Left: double.NaN, Top: double.PositiveInfinity, LyricsVisible: false).Normalize();
        Assert.IsNull(invalid.Left);
        Assert.IsNull(invalid.Top);
        Assert.IsTrue(invalid.IsOpen);
        Assert.IsFalse(invalid.LyricsVisible);
    }
}
