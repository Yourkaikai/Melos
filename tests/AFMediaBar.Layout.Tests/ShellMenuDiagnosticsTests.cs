using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>菜单打开与胶囊恢复分开记录。 / Keep menu entry and capsule recovery evidence separate.</summary>
[TestClass]
public sealed class ShellMenuDiagnosticsTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 23, 30, 0);
    private const string Prefix = "2026-12-31 23:02:01.001 [INF] [Taskbar] Dock ";
    private const string Menu = "menu: band=6 hit=Tray preview=Shown";

    [TestMethod]
    public void Bug1458_StartPressAndFailureStagesAreFixedAndPrivate()
    {
        foreach (string stage in Enum.GetNames<MenuFrameFailure>().Except(["Unknown"]).Append("StartPress").Append("Reserved").Append("Prepared"))
        {
            var data = Prefix + "frame: " + stage;
            var events = SupportDiagnostics.RecentEvents([data, data + " pid=4", data + "\nprivate"], Now);
            Assert.AreEqual("12-31 23:02:01  dock.frame  stage=" + stage, events.Single());
        }
    }

    [TestMethod]
    public void Bug1457_MenuFrameEventsDoNotExportContentOrHideFaults()
    {
        var lines = new[] { Prefix + "frame: Timeout", Prefix + "frame: Ready", Prefix + "frame: Shown title=private",
            Prefix + "frame: Hidden\npath", Prefix + "frame: Failed pid=365", Prefix + "frame: Exited hwnd=16",
            Prefix.Replace("[Taskbar]", "[App]") + "frame: Shown" };
        var events = SupportDiagnostics.RecentEvents(lines, Now);
        CollectionAssert.AreEqual(new[] { "12-31 23:02:01  dock.frame  stage=Timeout" }, events);
        events = SupportDiagnostics.RecentEvents(lines.Concat(Enumerable.Repeat(Prefix + "frame: Shown", 20)), Now);
        Assert.AreEqual(5, events.Length);
        StringAssert.EndsWith(events[0], "stage=Timeout");
        StringAssert.EndsWith(events[^1], "stage=Shown");
    }

    [TestMethod]
    public void Bug1451_ShortMenuNeedsNoWaitingSampleAndRetainsEventOrder()
    {
        var events = SupportDiagnostics.RecentEvents([
            Prefix + "band: held",
            Prefix + Menu,
            Prefix.Replace(".001", ".093") + "band: returned ms=92"
        ], Now);
        CollectionAssert.AreEqual(new[]
        {
            "12-31 23:02:01  dock.band  stage=held",
            "12-31 23:02:01  dock.menu  band=6 hit=Tray preview=Shown",
            "12-31 23:02:01  dock.band  stage=returned ms=92"
        }, events);
    }

    [TestMethod]
    public void Bug1451_OnlyBoundedMenuFieldsFromTheTaskbarAreExported()
    {
        foreach (var hit in new[] { "Unknown", "Capsule", "Tray", "Other" })
        foreach (var preview in new[] { "InPlace", "Shown", "Original", "NoSpace", "Unavailable", "Hidden" })
        foreach (int band in new[] { 0, 6, 99 })
        {
            var fields = $"band={band} hit={hit} preview={preview}";
            var events = SupportDiagnostics.RecentEvents([Prefix + "menu: " + fields], Now);
            Assert.AreEqual("12-31 23:02:01  dock.menu  " + fields, events.Single());
        }

        var rejected = SupportDiagnostics.RecentEvents([
            Prefix + Menu + " title=Private",
            Prefix + Menu + " pid=42 hwnd=5",
            Prefix + Menu + "\nPrivate",
            Prefix + Menu + "\r",
            Prefix + Menu.Replace("Tray", "Explorer"),
            Prefix + Menu.Replace("Shown", "Private"),
            Prefix + Menu.Replace("band=6", "band=100"),
            Prefix + Menu.Replace("band=6", "band=-1"),
            Prefix + Menu.Replace("band=6", "band=６"),
            Prefix.Replace("[Taskbar]", "[App]") + Menu,
            Prefix.Replace("12-31", "12-29") + Menu,
            Prefix.Replace("23:02", "23:40") + Menu
        ], Now);
        Assert.AreEqual(0, rejected.Length);
    }

    [TestMethod]
    public void Bug1451_MenuBurstsCannotEvictReturnFaultsOrEarlierWaitingEvidence()
    {
        var lines = new List<string>
        {
            Prefix + "surface: waiting band=6 ms=3000 cycles=1 order=False clip=True hit=Tray",
            Prefix + "band: returnedInMelos ms=8052",
            Prefix + "surface: check band=1 ms=560 cycles=2 order=True clip=False hit=Unknown",
            Prefix + "surface: retry band=1 ms=1120 cycles=2 order=True clip=True hit=Tray"
        };
        var before = SupportDiagnostics.RecentEvents(lines, Now);
        Assert.AreEqual(4, before.Length);
        for (int i = 2; i <= 9; i++)
        {
            var prefix = Prefix.Replace("23:02:01", $"23:02:0{i}");
            lines.Add(prefix + Menu);
            lines.Add(prefix + "surface: check band=1 ms=561 cycles=3 order=True clip=True hit=Capsule");
        }
        var events = SupportDiagnostics.RecentEvents(lines, Now);
        CollectionAssert.AreEqual(before, events.Take(4).ToArray());
        Assert.AreEqual(12, events.Length);
        for (int i = 0; i < 4; i++)
        {
            StringAssert.StartsWith(events[4 + i * 2], $"12-31 23:02:0{i + 6}  dock.menu  ");
            StringAssert.StartsWith(events[5 + i * 2], $"12-31 23:02:0{i + 6}  dock.surface  stage=check");
        }
    }
}
