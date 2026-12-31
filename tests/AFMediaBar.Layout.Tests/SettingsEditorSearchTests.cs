using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class SettingsEditorSearchTests
{
    [TestMethod, TestCategory("BUG-1431")]
    public void Bug1431_OtherModesFindsOneEditorPickerAndKeepsTheCurrentSurface()
    {
        foreach (var language in Enum.GetValues<LocalizationLanguage>())
        {
            var entries = SettingsSearchIndex.Build(language);
            foreach (string query in new[] { "其他模式", "其他显示模式", "其他顯示模式", "other modes", "Other display modes" })
            {
                var hit = SettingsSearchPolicy.Search(query, entries).Single();
                Assert.AreEqual("Settings.Edit.PickerTitle", hit.TargetKey);
                Assert.AreEqual(SettingsSearchMode.Taskbar, hit.Mode);
                foreach (var mode in new[] { SettingsSearchMode.Taskbar, SettingsSearchMode.DesktopCard, SettingsSearchMode.FullPanel })
                {
                    var contextual = SettingsSearchPolicy.Search(query, entries, currentMode: mode).Single();
                    Assert.AreEqual(hit.TargetKey, contextual.TargetKey);
                    Assert.AreEqual(mode, contextual.Mode);
                }
            }
            Assert.AreEqual(SettingsSearchMode.DesktopCard,
                SettingsSearchPolicy.Search("副屏", entries, currentMode: SettingsSearchMode.FullPanel).First().Mode);
            Assert.AreEqual(SettingsSearchMode.Taskbar,
                SettingsSearchPolicy.Search("游戏胶囊", entries, currentMode: SettingsSearchMode.DesktopCard).First().Mode);
        }
    }
}
