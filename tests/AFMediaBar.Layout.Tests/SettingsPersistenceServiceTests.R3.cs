using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.Json;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    [TestMethod]
    public void Bug955_PartialAppearanceAndSurfacesPreserveExplicitZeroAndFactoryDefaults()
    {
        SeedPreferences("settings.json", """
            {"appearance":{},"taskbarSurface":{"cornerRadiusDip":0},
             "dynamicIslandSurface":{"backgroundOpacityPercent":43}}
            """);
        using var store = new SettingsPersistenceService(_directory);
        store.Initialize();
        var actual = SettingsManager.Current;
        var defaults = new AppSettings();
        Assert.AreEqual(defaults.Appearance, actual.Appearance);
        Assert.AreEqual(defaults.TaskbarSurface with { CornerRadiusDip = 0 }, actual.TaskbarSurface);
        Assert.AreEqual(defaults.DynamicIslandSurface with { BackgroundOpacityPercent = 43 }, actual.DynamicIslandSurface);
    }

    [TestMethod]
    public void Bug955_ExplicitDockResetWinsOverDelayedSettingsRecovery()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var original = new AppSettings();
        var pending = new PendingSettingsEdits(original, options);
        var moved = original.Clone();
        moved.MonitorDocks = [new("second", TaskbarBarPosition.Center, 16, 0.25)];
        pending.Observe(moved, nameof(AppSettings.MonitorDocks));
        moved.MonitorDocks = [];
        pending.Observe(moved, nameof(AppSettings.MonitorDocks));
        var saved = original.Clone();
        saved.MonitorDocks = [new("first", TaskbarBarPosition.End, 12, null)];
        Assert.AreEqual(0, pending.Apply(moved, saved).MonitorDocks.Count);
        Assert.AreEqual(1, new PendingSettingsEdits(original, options).Apply(original, saved).MonitorDocks.Count);
    }

    [TestMethod]
    public void Bug955_GroupResetOwnsDesktopIslandPlacementAndBackground()
    {
        var current = SettingsManager.Current;
        current.DynamicIslandLeft = 314;
        current.DynamicIslandTop = -279;
        current.DynamicIslandBackgroundMode = DynamicIslandBackgroundMode.Transparent;
        var plan = new SurfaceResetPlan(SettingsResetScope.DisplayModes);
        Assert.IsTrue(plan.Groups.Any(g => g.LabelKey == "Common.Group.ScreenAndPlacement"));
        var result = plan.GetConfirmedSettings();
        Assert.IsNotNull(result);
        var defaults = new AppSettings();
        Assert.AreEqual(defaults.DynamicIslandLeft, result.DynamicIslandLeft);
        Assert.AreEqual(defaults.DynamicIslandTop, result.DynamicIslandTop);
        Assert.AreEqual(defaults.DynamicIslandBackgroundMode, result.DynamicIslandBackgroundMode);
    }

    [TestMethod]
    public void Bug966_PendingDragOnlyReplacesOneRecoveredMonitor()
    {
        var original = new AppSettings();
        var pending = new PendingSettingsEdits(original, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var moved = original.Clone();
        moved.RememberDock("screen-a", 1, TaskbarBarPosition.Center, 27, 0.3);
        pending.Observe(moved, nameof(AppSettings.MonitorDocks));
        var disk = new AppSettings();
        disk.RememberDock("screen-b", 1, TaskbarBarPosition.Center, 81, 0.1);
        disk.RememberDock("SCREEN-A", 1, TaskbarBarPosition.Center, 33, 0.2);
        var result = pending.Apply(moved, disk);
        Assert.AreEqual(2, result.MonitorDocks.Count);
        Assert.AreEqual(27, result.DockFor("screen-a", 1).ManualPadding);
        Assert.AreEqual(81, result.DockFor("screen-b", 1).ManualPadding);
    }

    [TestMethod]
    public void Bug967_DuplicateKeysDoNotEscapeTheDamagedDefaultsPath()
    {
        SeedPreferences("user-defaults.json", """{"appearance":{"latinFont":"SegoeUi","LATINFONT":"SegoeUi"}}""");
        using var store = new SettingsPersistenceService(_directory);
        store.Initialize();
        Assert.IsNull(store.LoadUserDefaults());
        Assert.IsTrue(store.IsUserDefaultsDamaged);
        Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(_directory, "user-defaults.json")));
    }
}
