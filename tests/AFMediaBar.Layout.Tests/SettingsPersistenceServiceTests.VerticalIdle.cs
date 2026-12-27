using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AFMediaBar.Components;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Part = AFMediaBar.Classes.Settings.TaskbarRestComponent;

namespace AFMediaBar.Layout.Tests;

/// <summary>待机设置随实际方向解释用途，保留横向选择。 / Idle options follow the preview without losing horizontal choices.</summary>
public sealed partial class SettingsPersistenceServiceTests
{
    [TestMethod]
    public void VerticalIdle_HintsFollowTheSelectedHostAndKeepHorizontalEdits()
    {
        SettingsManager.Replace(new AppSettings
        {
            LayoutOrientationMode = LayoutOrientationMode.Auto,
            TaskbarTargetMonitorDeviceIds = ["DISPLAY1", "DISPLAY2"],
            TaskbarExperience = TaskbarExperienceSettings.Default with { IdleComponents = [Part.Volume] }
        });
        var primary = new object();
        var secondary = new object();
        var limits = new TaskbarLengthConstraintsService();
        limits.ReportLayout(secondary, "DISPLAY2", TaskbarEdge.Bottom, null);
        limits.ReportLayout(primary, "DISPLAY1", TaskbarEdge.Left, 80);
        using var language = new LocalizationService();
        var vm = new DisplayModesViewModel(new FakeDisplayMonitorService(), limits, language);
        var rows = vm.IdleComponentEntries.ToDictionary(item => item.Component);
        Assert.AreEqual(5, rows.Count);
        Assert.IsTrue(vm.CreateCapsulePreview(true).Vertical);
        Assert.AreEqual(0, vm.CreateCapsulePreview(true).Parts.Count);
        void CheckHints(bool vertical)
        {
            foreach (var (part, row) in rows)
            {
                var key = part switch
                {
                    Part.Artwork => TaskbarRestComponentSettingItem.QuickLaunchNoteDescriptionKey,
                    Part.MediaControls => "Settings.Preview.IdleControlsHint",
                    Part.Spectrum when vertical => "Settings.Preview.VerticalIdleSpectrum",
                    Part.OutputDevice when vertical => "DisplayModes.Rest.Row.DeviceButton.Vertical",
                    Part.Volume when vertical => "DisplayModes.Rest.Row.VolumeButton.Vertical",
                    _ => TaskbarRestComponentSettingItem.ResolveDescriptionKey(part)
                };
                Assert.AreEqual(Translations.Get(key), row.Description, part.ToString());
            }
        }
        CheckHints(true);
        foreach (var item in rows.Values) item.IsVisible = true;
        CollectionAssert.AreEqual(new[] { Part.Artwork }, vm.CreateCapsulePreview(true).Parts.ToArray());
        var saved = SettingsManager.Current.TaskbarExperience.IdleComponents!.ToArray();
        Assert.AreEqual(5, saved.Length);
        vm.Orientation = LayoutOrientationMode.Horizontal;
        CheckHints(true);
        limits.ReportLayout(primary, "DISPLAY1", TaskbarEdge.Bottom, null);
        CheckHints(false);
        CollectionAssert.AreEquivalent(saved, vm.CreateCapsulePreview(true).Parts.ToArray());
        vm.Orientation = LayoutOrientationMode.Auto;
        limits.ReportLayout(primary, "DISPLAY1", TaskbarEdge.Left, 80);
        CheckHints(true);
        limits.Remove(primary);
        CheckHints(false);
        CollectionAssert.AreEqual(saved, SettingsManager.Current.TaskbarExperience.IdleComponents!.ToArray());
    }

    [TestMethod]
    [DataRow("Spectrum", "待机频谱", "待機頻譜", "idle spectrum")]
    [DataRow("Controls", "待机媒体控制", "待機媒體控制", "standby media controls")]
    [DataRow("Device", "待机输出设备", "待機輸出裝置", "idle output device")]
    [DataRow("Volume", "待机音量", "待機音量", "idle volume")]
    [DataRow("Device", "待机输出设备按钮", "待機輸出裝置按鈕", "standby output device button")]
    [DataRow("Volume", "待机音量按钮", "待機音量按鈕", "idle volume button")]
    [DataRow("Volume", "待机时显示音量", "待機時顯示音量", "standby volume")]
    public void VerticalIdle_SearchDistinguishesStandbyFromPlayback(string option, string simplified, string traditional, string english)
    {
        foreach (var language in Enum.GetValues<LocalizationLanguage>())
        {
            var entries = SettingsSearchIndex.Build(language);
            foreach (var query in new[] { simplified, traditional, english })
            {
                var hit = SettingsSearchPolicy.Search(query, entries).FirstOrDefault();
                Assert.AreEqual("Settings.Capsule.Idle", hit.GroupKey, query);
                Assert.AreEqual("Settings.Preview.Idle" + option, hit.TargetKey, query);
                Assert.AreEqual(SettingsSearchMode.Taskbar, hit.Mode);
            }
        }
    }

    [TestMethod]
    public void VerticalIdle_UnqualifiedQueriesStillPreferTheMainControls()
    {
        foreach (var language in Enum.GetValues<LocalizationLanguage>())
        {
            var entries = SettingsSearchIndex.Build(language);
            foreach (var query in new[] { "频谱", "输出设备按钮", "音量按钮", "媒体控制", "媒體控制", "media controls", "volume button", "spectrum" })
                Assert.AreNotEqual("Settings.Capsule.Idle", SettingsSearchPolicy.Search(query, entries).First().GroupKey, query);
        }
    }

    [STATestMethod]
    public void VerticalIdle_SearchFocusesTheNamedSwitchWithoutChangingTheSetting()
    {
        var list = new ItemsControl();
        var group = new SettingsGroup { Content = list };
        var rows = new Dictionary<string, ToggleButton>();
        foreach (var (option, part) in new[] { ("Device", Part.OutputDevice), ("Volume", Part.Volume),
                     ("Controls", Part.MediaControls), ("Spectrum", Part.Spectrum) })
        {
            var button = new ToggleButton { IsChecked = false };
            var title = Translations.Get(TaskbarRestComponentSettingItem.ResolveNameKey(part));
            AutomationProperties.SetName(button, title);
            list.Items.Add(new SettingsRow { Title = title, Content = button });
            rows.Add(option, button);
        }
        group.Measure(new Size(420, 360));
        group.Arrange(new Rect(0, 0, 420, 360));
        foreach (var (option, button) in rows)
        {
            var hit = SettingsSearchIndex.FindTarget("Settings.Preview.Idle" + option)!.Value;
            var destination = SettingsSearchLocator.Locate(group, hit);
            Assert.AreSame(button, destination.Focus, option);
            Assert.AreEqual(false, button.IsChecked);
            Assert.AreSame(button, ((SettingsRow)destination.Anchor).Content);
        }
    }
}
