using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Resources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SettingsSearchContextTests
{
    [TestMethod]
    [DataRow("其他显示模式", LocalizationLanguage.SimplifiedChinese, SettingsSearchMode.DesktopCard, 1)]
    [DataRow("其他模式", LocalizationLanguage.SimplifiedChinese, SettingsSearchMode.DesktopCard, 1)]
    [DataRow("other modes", LocalizationLanguage.English, SettingsSearchMode.DesktopCard, 1)]
    [DataRow("Other display modes", LocalizationLanguage.English, SettingsSearchMode.DesktopCard, 1)]
    [DataRow("其他顯示模式", LocalizationLanguage.TraditionalChinese, SettingsSearchMode.DynamicIsland, 1)]
    [DataRow("other modes", LocalizationLanguage.SimplifiedChinese, SettingsSearchMode.FloatingBall, 0)]
    [DataRow("其他模式", LocalizationLanguage.English, SettingsSearchMode.Taskbar, 5)]
    public void CurrentDisplayModeSelectsTheSingleMatchingFoldout(
        string query, LocalizationLanguage language, SettingsSearchMode currentMode, int expectedIndex)
    {
        InLanguage(language, () =>
        {
            var title = Translations.Get("Settings.Capsule.OtherModes");
            var allMatches = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Entries, currentMode);
            var group = allMatches.Where(hit => hit.Page == SettingsPageKey.DisplayModes && hit.Title == title).ToArray();
            Assert.AreEqual(1, group.Length, "One visible suggestion for the common foldout.");
            Assert.AreEqual(currentMode, group[0].Mode, "Opening the hit must not switch the current mode.");
            Assert.AreEqual(expectedIndex, group[0].GroupIndex);
        });
    }

    [TestMethod]
    public void NoModeContextKeepsTheExistingTaskbarDefaultAndOtherGroupsStillWork()
    {
        InLanguage(LocalizationLanguage.SimplifiedChinese, () =>
        {
            var defaultPicker = SettingsSearchPolicy.Search("其他显示模式", SettingsSearchIndex.Entries)
                .Single(hit => hit.Page == SettingsPageKey.DisplayModes && hit.Title == Translations.Get("Settings.Capsule.OtherModes"));
            Assert.AreEqual(SettingsSearchMode.Taskbar, defaultPicker.Mode);
            Assert.AreEqual(5, defaultPicker.GroupIndex);

            var licenses = SettingsSearchPolicy.Search("Open-source licenses", SettingsSearchIndex.Entries, SettingsSearchMode.DesktopCard)
                .Single(hit => hit.Page == SettingsPageKey.About && hit.Title == Translations.Get("Common.Group.Licenses"));
            Assert.AreEqual(3, licenses.GroupIndex);
            Assert.IsTrue(SettingsSearchPolicy.Search("隐藏封面", SettingsSearchIndex.Entries, SettingsSearchMode.DesktopCard)
                .Any(hit => hit.Page == SettingsPageKey.PanelPreferences));
        });
    }

    [TestMethod]
    public void ModePreferenceOnlyBreaksTiesInsideOneGroup()
    {
        SettingsSearchEntry[] entries =
        [
            new(SettingsPageKey.About, 0, "About", "Other", "", []),
            new(SettingsPageKey.DisplayModes, 5, "Display", "Other", "", ["strong western"]),
            new(SettingsPageKey.DisplayModes, 1, "Display", "Other", "weak strong", [])
                { Mode = SettingsSearchMode.DesktopCard },
        ];
        var rankEqual = SettingsSearchPolicy.Search("Other", entries, SettingsSearchMode.DesktopCard);
        Assert.AreEqual(2, rankEqual.Count);
        Assert.AreEqual(SettingsPageKey.About, rankEqual[0].Page);
        Assert.AreEqual(SettingsSearchMode.DesktopCard, rankEqual[1].Mode);
        // A stronger Taskbar variant still wins even when a weaker DesktopCard variant also matches.
        var alternatives = entries.ToArray();
        alternatives[1] = alternatives[1] with { Description = "western strong", Keywords = [] };
        alternatives[2] = alternatives[2] with { Description = "", Keywords = ["strong"] };
        Assert.AreEqual(SettingsSearchMode.Taskbar, SettingsSearchPolicy.Search("strong", alternatives, SettingsSearchMode.DesktopCard).Single().Mode);
    }

    private static void InLanguage(LocalizationLanguage language, Action action)
    {
        var original = Translations.ActiveLanguage;
        try
        {
            Translations.SetActiveLanguage(language);
            action();
        }
        finally
        {
            Translations.SetActiveLanguage(original);
        }
    }
}
