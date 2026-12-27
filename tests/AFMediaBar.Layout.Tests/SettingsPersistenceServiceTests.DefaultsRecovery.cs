using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    private string SeedPreferences(string name, string settings)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, $$"""{"schemaVersion":{{SettingsPersistenceService.CurrentSchemaVersion}},"settings":{{settings}} }""");
        return path;
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug229_PendingReselectionIsAnEditEvenOnImmediateExit(bool close)
    {
        var main = SeedPreferences("settings.json", """
            {"performanceMode":"High","interfaceLanguage":"TraditionalChinese","launchAtStartup":false,
             "lyricsEnabled":false,"twoLineLyricsEnabled":true}
            """);
        using (var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1)))
        {
            using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                store.Initialize();
                Assert.IsFalse(store.CanRestoreDefaults);
                SettingsManager.SetPerformanceMode(PerformanceTierPreference.Minimal);
                SettingsManager.SetPerformanceMode(PerformanceTierPreference.Auto);
                SettingsManager.SetLyricsEnabled(false);
                SettingsManager.SetLyricsEnabled(true);
            }
            if (!close) store.Flush();
        }
        using var reopened = new SettingsPersistenceService(_directory);
        reopened.Initialize();
        var result = SettingsManager.Current;
        Assert.AreEqual(PerformanceTierPreference.Auto, result.PerformanceMode);
        Assert.IsTrue(result.LyricsEnabled);
        Assert.IsTrue(result.TwoLineLyricsEnabled);
        Assert.IsFalse(result.LaunchAtStartup);
        Assert.AreEqual(InterfaceLanguage.TraditionalChinese, result.InterfaceLanguage);
    }

    [TestMethod]
    public void Bug229_OnlyTheReselectedLeavesOverrideOriginalSettings()
    {
        var main = SeedPreferences("settings.json", """
            {"taskbarExperience":{"componentSpacingDip":11,"mediaFontSizePercent":115,"idleComponents":["Volume"],
                "fullPanel":{"mediaInfoVisible":false,"mediaControlsVisible":true,"audioControlsVisible":false}},
             "desktopCard":{"left":200,"top":300,"scale":1.25},
             "position":"Center","taskbarBarSlotCenter":0.6,"taskbarBarManualPadding":52}
            """);
        SeedPreferences("settings.json.bak", """
            {"taskbarExperience":{"componentSpacingDip":6,"fullPanel":{"mediaInfoVisible":true,"mediaControlsVisible":true,"audioControlsVisible":true}},
             "desktopCard":{"left":10,"top":20},"position":"Auto"}
            """);
        using var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1));
        using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store.Initialize();
            var s = SettingsManager.Current;
            var bar = s.TaskbarExperience;
            s.TaskbarExperience = bar with
            {
                ComponentSpacingDip = 8,
                FullPanel = bar.FullPanel with { MediaInfoVisible = false },
                IdleComponents = [TaskbarRestComponent.Artwork]
            };
            s.TaskbarExperience = bar;
            s.Position = TaskbarBarPosition.End;
            s.Position = TaskbarBarPosition.Auto;
            var card = s.DesktopCard;
            s.DesktopCard = card with { Top = 50 };
            s.DesktopCard = card;
        }
        store.Flush();
        var restored = SettingsManager.Current;
        Assert.AreEqual(6, restored.TaskbarExperience.ComponentSpacingDip);
        Assert.AreEqual(115, restored.TaskbarExperience.MediaFontSizePercent);
        Assert.IsTrue(restored.TaskbarExperience.FullPanel.MediaInfoVisible);
        Assert.IsFalse(restored.TaskbarExperience.FullPanel.AudioControlsVisible);
        Assert.IsNull(restored.TaskbarExperience.IdleComponents);
        Assert.AreEqual<double?>(10, restored.DesktopCard.Left);
        Assert.AreEqual<double?>(20, restored.DesktopCard.Top);
        Assert.AreEqual(1.25, restored.DesktopCard.Scale);
        Assert.AreEqual(TaskbarBarPosition.Auto, restored.Position);
        Assert.IsNull(restored.TaskbarBarSlotCenter);
        Assert.AreEqual(new AppSettings().TaskbarBarManualPadding, restored.TaskbarBarManualPadding);
    }

    [TestMethod]
    public void Bug229_UndoAndRemovingANewShortcutLeaveUnseenPreferencesUntouched()
    {
        var main = SeedPreferences("settings.json", """
            {"taskbarBarEnabled":false,"taskbarExperience":{"componentSpacingDip":7},
             "quickLaunch":{"entries":[{"id":"A","displayName":"Old","kind":"Executable","target":"C:/Test/Old.exe"}]}}
            """);
        using var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1));
        using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store.Initialize();
            var edits = new SurfaceEditHistory();
            edits.Edit(SettingsResetScope.DisplayModes, () =>
                SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { ComponentSpacingDip = 9 });
            edits.Undo(SettingsResetScope.DisplayModes);
            edits.Edit(SettingsResetScope.DisplayModes, () => SettingsManager.Current.TaskbarBarEnabled = false);
            edits.Undo(SettingsResetScope.DisplayModes);
            Assert.IsTrue(SettingsManager.Current.TaskbarBarEnabled);
            var previous = SettingsManager.Current.QuickLaunch;
            SettingsManager.Current.QuickLaunch = new([new("B", "New", QuickLaunchTargetKind.Executable, "C:/Test/New.exe")]);
            SettingsManager.Current.QuickLaunch = previous;
        }
        store.Flush();
        Assert.AreEqual(7, SettingsManager.Current.TaskbarExperience.ComponentSpacingDip);
        Assert.IsFalse(SettingsManager.Current.TaskbarBarEnabled);
        Assert.AreEqual("A", SettingsManager.Current.QuickLaunch.Entries!.Single().Id);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug230_DefaultsReadRetriesWithoutUndoingCurrentChangesOrRestoringAnOldLogin(bool remove)
    {
        SeedPreferences("settings.json", """{"performanceMode":"High","launchAtStartup":false}""");
        var defaults = SeedPreferences("user-defaults.json", """
            {"performanceMode":"Balanced","launchAtStartup":true,"qqMusicFavorite":{"cookieCipher":"old-placeholder"}}
            """);
        using var store = new SettingsPersistenceService(_directory);
        store.Initialize();
        using var localization = new LocalizationService();
        var vm = new ApplicationViewModel(store, null!, localization);
        using (File.Open(defaults, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            SettingsManager.SetUserDefaults(store.LoadUserDefaults());
            Assert.IsTrue(vm.SettingsReady);
            Assert.IsTrue(vm.WillReplaceDefaults);
            Assert.IsFalse(store.CanRestoreDefaults);
            Assert.AreEqual(Translations.Get("About.Defaults.Unavailable"), vm.UserDefaultsSourceText);
            Assert.AreEqual(Translations.Get("About.Defaults.ReadPending"), vm.UserDefaultsStatusText);
            vm.ResetAll();
            Assert.AreEqual(PerformanceTierPreference.High, SettingsManager.Current.PerformanceMode);
            store.RetryUserDefaultsRead();
            Assert.IsTrue(store.IsUserDefaultsReadPending);
            SettingsManager.SetPerformanceMode(PerformanceTierPreference.Minimal);
        }

        if (remove) File.Delete(defaults);
        store.RetryUserDefaultsRead();
        Assert.IsTrue(store.CanRestoreDefaults);
        Assert.AreEqual(!remove, vm.HasUserDefaults);
        Assert.AreEqual(PerformanceTierPreference.Minimal, SettingsManager.Current.PerformanceMode);
        vm.ResetAll();
        Assert.AreEqual(remove ? PerformanceTierPreference.Auto : PerformanceTierPreference.Balanced, SettingsManager.Current.PerformanceMode);
        Assert.IsFalse(vm.LaunchAtStartup);
        Assert.IsNull(SettingsManager.Current.QQMusicFavorite.CookieCipher);
    }
}
