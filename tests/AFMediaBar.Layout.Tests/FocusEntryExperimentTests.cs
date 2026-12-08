using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class FocusEntryExperimentTests
{
    [TestMethod]
    public void AbsentOrUnrecognisedSettingNeverEnablesTheBypass()
    {
        foreach (var setting in new string?[] { null, "", "0", "1", "true", "Direct", "direct ", "disabled" })
            Assert.AreEqual(FocusEntryArm.Off, FocusEntryExperiment.Parse(setting));
    }

    [TestMethod]
    public void OnlyTheExplicitDirectArmBypassesTheFlight()
    {
        Assert.AreEqual(FocusEntryArm.Flight, FocusEntryExperiment.Parse("flight"));
        Assert.AreEqual(FocusEntryArm.Direct, FocusEntryExperiment.Parse("direct"));
    }
}
