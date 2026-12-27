using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Data;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Resources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    [STATestMethod]
    public void Bug171_TemporaryUnplugDoesNotEraseTheNotificationScreen()
    {
        SettingsManager.Replace(new AppSettings
        {
            TrackChangeNotification = TrackChangeNotificationSettings.Default with
            {
                Enabled = true, FixedMonitorDeviceId = "DISPLAY2"
            }
        });
        WithMediaSettings((vm, screens) =>
        {
            var picker = new ComboBox { DisplayMemberPath = nameof(DisplayMonitorOption.DisplayName) };
            picker.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.MonitorOptions)) { Source = vm });
            picker.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty,
                new Binding(nameof(vm.SelectedNotificationMonitor)) { Source = vm, Mode = BindingMode.TwoWay });
            Assert.AreEqual("DISPLAY2", (picker.SelectedItem as DisplayMonitorOption)?.DeviceId);

            screens.Replace(Monitor("DISPLAY1", true));
            Assert.AreEqual("DISPLAY2", SettingsManager.Current.TrackChangeNotification.FixedMonitorDeviceId);
            Assert.AreEqual("DISPLAY2", (picker.SelectedItem as DisplayMonitorOption)?.DeviceId);
            Assert.IsFalse(((DisplayMonitorOption)picker.SelectedItem).IsAvailable);
            Assert.IsFalse(string.IsNullOrWhiteSpace(picker.Text));
            Assert.IsFalse(string.IsNullOrWhiteSpace(vm.NotificationMonitorHint));
            Assert.AreEqual("DISPLAY1", screens.ResolveFixedMonitor(vm.SelectedNotificationMonitor?.DeviceId)?.DeviceId);
            vm.TrackChangeNotificationDurationSeconds = 6;
            screens.Replace(Monitor("DISPLAY1", true), Monitor("DISPLAY2", false));
            Assert.AreEqual("DISPLAY2", (picker.SelectedItem as DisplayMonitorOption)?.DeviceId);
            Assert.IsTrue(((DisplayMonitorOption)picker.SelectedItem).IsAvailable);
            Assert.IsTrue(picker.Text.Contains("DISPLAY2", StringComparison.Ordinal));
            Assert.AreEqual(string.Empty, vm.NotificationMonitorHint);
            Assert.AreEqual("DISPLAY2", SettingsManager.Current.TrackChangeNotification.FixedMonitorDeviceId);
            Assert.AreEqual(6, vm.TrackChangeNotificationDurationSeconds);

            screens.Replace(Monitor("DISPLAY1", true));
            picker.SelectedItem = vm.MonitorOptions.Single(m => m.DeviceId == "DISPLAY1");
            Assert.AreEqual(1, vm.MonitorOptions.Count);
            screens.Replace(Monitor("DISPLAY1", true), Monitor("DISPLAY2", false));
            Assert.AreEqual("DISPLAY1", vm.SelectedNotificationMonitor?.DeviceId);
            Assert.AreEqual("DISPLAY1", SettingsManager.Current.TrackChangeNotification.FixedMonitorDeviceId);
            BindingOperations.ClearAllBindings(picker);
        });
    }

    [STATestMethod]
    public void Bug172_ChangesToSpacingAndSpectrumNeverRebuildUnrelatedSettingsLists()
    {
        SettingsManager.Replace(new AppSettings());
        WithMediaSettings((vm, _) =>
        {
            int resets = 0;
            vm.Sources.CollectionChanged += (_, _) => resets++;
            vm.QuickLaunchEntries.CollectionChanged += (_, _) => resets++;
            vm.UnconnectedPlayers.CollectionChanged += (_, _) => resets++;
            var monitors = vm.MonitorOptions;
            for (int i = 0; i < 100; i++)
            {
                SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { ComponentSpacingDip = i % 12 };
                vm.SpectrumSensitivityPercent = 10 + i % 20 * 10;
                vm.TrackChangeNotificationDurationSeconds = 1 + i % 10;
            }
            Assert.AreEqual(0, resets);
            Assert.AreSame(monitors, vm.MonitorOptions);
            SettingsManager.SetQuickLaunchSettings(new QuickLaunchSettings([
                new("first", "Test", QuickLaunchTargetKind.Executable, "C:/Test/test.exe")]));
            Assert.AreEqual("Test", vm.QuickLaunchEntries.Single().DisplayName);
        });
    }

    [STATestMethod]
    public void Bug172_EditingTheAllowListKeepsTheActivePlayerRow()
    {
        SettingsManager.Replace(new AppSettings());
        WithMediaSettings((vm, _) =>
        {
            vm.SmtcFilterEnabled = true;
            var row = vm.Sources.Single();
            row.IsAllowed = true;
            Assert.AreSame(row, vm.Sources.Single());
            Assert.IsFalse(vm.IsAllowListEmptyWarningVisible);
            Assert.AreEqual(row.Descriptor.SourceId, SettingsManager.Current.SmtcSourceFilter.AllowedSourceIds!.Single());
            SettingsManager.Current.SmtcSourceFilter = SettingsManager.Current.SmtcSourceFilter with { AllowedSourceIds = [] };
            Assert.IsFalse(row.IsAllowed);
            Assert.IsTrue(vm.IsAllowListEmptyWarningVisible);
            Assert.AreSame(row, vm.Sources.Single());
        });
    }

    [STATestMethod]
    public void Bug173_SpectrumResetRepublishesTheHeightAndItsReadout()
    {
        SettingsManager.Replace(new AppSettings());
        WithMediaSettings((vm, _) =>
        {
            var slider = new Slider { Minimum = 14, Maximum = 34 };
            var label = new TextBlock();
            slider.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                new Binding(nameof(vm.SpectrumContentHeightDip)) { Source = vm, Mode = BindingMode.TwoWay });
            label.SetBinding(TextBlock.TextProperty, new Binding(nameof(vm.SpectrumContentHeightText)) { Source = vm });
            vm.SpectrumContentHeightDip = 34;
            Assert.AreEqual(34d, slider.Value);
            vm.ResetExtraFeatures();
            Assert.AreEqual(SpectrumComponentSettings.Default.ContentHeightDip, slider.Value);
            Assert.AreEqual(vm.SpectrumContentHeightText, label.Text);
            SettingsManager.Current.SpectrumComponent = SpectrumComponentSettings.Default with { ContentHeightDip = 28 };
            Assert.AreEqual(28d, slider.Value);
            Assert.AreEqual(vm.SpectrumContentHeightText, label.Text);
            BindingOperations.ClearAllBindings(slider);
            BindingOperations.ClearAllBindings(label);
        });
    }

    [STATestMethod]
    public void Bug241_MediaSummariesFollowTheSettingsWithoutExposingCredentials()
    {
        SettingsManager.Replace(new AppSettings());
        WithMediaSettings((vm, _) =>
        {
            TextBlock Label(string name)
            {
                var label = new TextBlock();
                label.SetBinding(TextBlock.TextProperty, new Binding(name) { Source = vm });
                return label;
            }
            var sources = Label(nameof(vm.SourceListSummary));
            var quick = Label(nameof(vm.QuickLaunchSummary));
            var account = Label(nameof(vm.AccountsSummary));
            var spectrum = Label(nameof(vm.SpectrumSummary));
            Assert.IsTrue(vm.HasDetectedSources);
            vm.SmtcFilterEnabled = true;
            StringAssert.Contains(sources.Text, "0");
            vm.Sources.Single().IsAllowed = true;
            Assert.IsFalse(sources.Text.Contains('0'));
            vm.SmtcFilterEnabled = false;
            Assert.IsTrue(vm.Sources.Single().IsAllowed);

            var original = quick.Text;
            SettingsManager.SetQuickLaunchSettings(new QuickLaunchSettings([
                new("player", "Demo", QuickLaunchTargetKind.AppUserModelId, "Melos.Demo")]));
            StringAssert.Contains(quick.Text, "1");
            vm.RemoveQuickLaunchCommand.Execute(vm.QuickLaunchEntries.Single());
            Assert.AreEqual(original, quick.Text);

            var states = new HashSet<string> { account.Text };
            const string secret = "not-a-real-credential";
            SettingsManager.SetQQMusicFavoriteSettings(new(true, secret));
            states.Add(account.Text);
            SettingsManager.SetNetEaseFavoriteSettings(new(true, "dpapi:v1:" + secret));
            states.Add(account.Text);
            SettingsManager.SetQQMusicFavoriteSettings(new(true, null));
            states.Add(account.Text);
            vm.QQMusicFavoriteEnabled = false;
            states.Add(account.Text);
            Assert.AreEqual(5, states.Count);
            Assert.IsTrue(states.All(line => !line.Contains(secret, StringComparison.Ordinal)));

            vm.SpectrumVisible = false;
            string off = spectrum.Text;
            vm.SpectrumVisible = true;
            vm.SpectrumStyle = SpectrumStyle.Waveform;
            StringAssert.Contains(spectrum.Text, AFMediaBar.Resources.Translations.Get("Media.Spectrum.Style.Waveform"));
            StringAssert.Contains(spectrum.Text, vm.SpectrumRefreshRateHz.ToString());
            vm.SpectrumVisible = false;
            Assert.AreEqual(off, spectrum.Text);

            foreach (var item in new[] { sources, quick, account, spectrum })
                BindingOperations.ClearAllBindings(item);
        });
    }

    [STATestMethod]
    public void Bug275_DetectedAndSavedSourcesStayDistinctEvenWhenTheirDescriptorsAreIdentical()
    {
        SettingsManager.Replace(new AppSettings
        {
            SmtcSourceFilter = new SmtcSourceFilterSettings(true, ["Player", "QQMusic.exe"])
        });
        WithMediaSettings((vm, _, sessions) =>
        {
            var first = vm.Sources.Single(x => x.Descriptor.SourceId == "Player");
            var qq = vm.Sources.Single(x => x.Descriptor.SourceId == "QQMusic.exe");
            Assert.IsTrue(first.IsDetected);
            Assert.IsFalse(qq.IsDetected);
            Assert.AreEqual(Translations.Format("Media.SourceList.MixedSelected", 1, 1, 2), vm.SourceListSummary);
            var live = first.Descriptor;
            var saved = qq.Descriptor;
            var detail = new TextBlock();
            detail.SetBinding(TextBlock.TextProperty, new Binding(nameof(first.StatusText)) { Source = first });
            var resets = 0;
            vm.Sources.CollectionChanged += (_, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
            };

            void Discover(params MediaSourceDescriptor[] sources)
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(MediaSessionService).GetField("_lastDiscoveredSources", flags)!.SetValue(sessions, sources);
                var publish = (Action<IReadOnlyList<MediaSourceDescriptor>>)typeof(MediaSessionService)
                    .GetField(nameof(MediaSessionService.DiscoveredSourcesChanged), flags)!.GetValue(sessions)!;
                publish(sources);
            }

            Discover();
            Assert.IsTrue(vm.HasDetectedSources, "Saved choices can still be edited.");
            Assert.IsFalse(first.IsDetected);
            Assert.AreEqual(live, first.Descriptor);
            Assert.AreEqual(Translations.Get("Media.SourceList.Saved"), detail.Text);
            Assert.AreEqual(Translations.Format("Media.SourceList.SavedOnly", 2), vm.SourceListSummary);
            var current = saved with { SourceId = "Tencent.QQMusic", LaunchKind = QuickLaunchTargetKind.AppUserModelId, LaunchTarget = "Demo" };
            Discover(live, current);
            Assert.AreEqual(2, vm.Sources.Count);
            Assert.AreSame(first, vm.Sources.Single(x => x.Descriptor.SourceId == live.SourceId));
            Assert.AreSame(qq, vm.Sources.Single(x => x.Descriptor.SourceId == current.SourceId));
            Assert.IsTrue(vm.Sources.All(x => x.IsAllowed && x.IsDetected));
            Assert.IsTrue(qq.Descriptor.CanQuickLaunch);
            Assert.AreEqual(string.Empty, detail.Text);
            Assert.AreEqual(Translations.Format("Media.SourceList.Selected", 2, 2), vm.SourceListSummary);

            Discover(live);
            Assert.IsFalse(qq.Descriptor.CanQuickLaunch);
            Assert.IsFalse(qq.IsDetected);
            vm.SmtcFilterEnabled = false;
            Assert.AreEqual(Translations.Format("Media.SourceList.Mixed", 1, 1), vm.SourceListSummary);
            Assert.AreEqual(2, SettingsManager.Current.SmtcSourceFilter.AllowedSourceIds!.Count);
            int removedAt = -1;
            vm.SourceRemoving += item =>
            {
                Assert.AreSame(qq, item);
                removedAt = vm.Sources.IndexOf(item);
            };
            int oldIndex = vm.Sources.IndexOf(qq);
            qq.IsAllowed = false;
            Assert.AreEqual(oldIndex, removedAt, "The page must capture the position before WPF detaches the focused row.");
            Assert.AreSame(first, vm.Sources.Single());
            qq.IsAllowed = true;
            Assert.AreEqual("Player", SettingsManager.Current.SmtcSourceFilter.AllowedSourceIds!.Single());
            Assert.AreEqual(0, resets, "A full list reset would drop keyboard focus.");
            BindingOperations.ClearAllBindings(detail);
        });
    }

    [TestMethod]
    public void Bug538_OnlyDisabledServiceEvidenceTriggersRepairAdvice()
    {
        var startup = new System.Runtime.InteropServices.COMException("localized", unchecked((int)0x80070422));
        Assert.IsTrue(MediaSessionCatalog.IsServiceDisabled(new InvalidOperationException("wrapped", startup), null));
        Assert.IsTrue(MediaSessionCatalog.IsServiceDisabled(new System.ComponentModel.Win32Exception(1058), null));
        Assert.IsTrue(MediaSessionCatalog.IsServiceDisabled(null, 4));
        Assert.IsFalse(MediaSessionCatalog.IsServiceDisabled(null, 3));
        Assert.IsFalse(MediaSessionCatalog.IsServiceDisabled(new UnauthorizedAccessException(), null));
        Assert.IsFalse(MediaSessionCatalog.IsServiceDisabled(new TimeoutException(), 2));
    }

    [STATestMethod]
    public void Bug538_ServiceRecoveryClearsAdviceEvenWhenTheSessionListStaysEmpty()
    {
        WithMediaSettings((vm, _, sessions) =>
        {
            var status = typeof(MediaSessionService).GetProperty("SystemMediaServiceDisabled",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var changed = typeof(MediaSessionService).GetField("SystemMediaAvailabilityChanged",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            int updates = 0;
            vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(vm.DiagnosticStatusText)) updates++; };
            vm.WatchDiagnostics(true);
            try
            {
                foreach (bool disabled in new[] { true, false })
                {
                    int before = updates;
                    status.SetValue(sessions, disabled);
                    ((Action)changed.GetValue(sessions)!).Invoke();
                    Assert.AreEqual(before + 1, updates);
                    Assert.AreEqual(disabled, vm.DiagnosticStatusText.Contains(
                        Translations.Get("Panel.Connect.ServiceDisabled"), StringComparison.Ordinal));
                    Assert.AreEqual(disabled, vm.DiagnosticStatusText.Contains("NPSMSvc", StringComparison.Ordinal));
                }
            }
            finally { vm.WatchDiagnostics(false); }
            Assert.IsNull(changed.GetValue(sessions));
        });
    }

    private static void WithMediaSettings(Action<ExtraFeaturesViewModel, FakeDisplayMonitorService> check) =>
        WithMediaSettings((vm, screens, _) => check(vm, screens));

    private static void WithMediaSettings(Action<ExtraFeaturesViewModel, FakeDisplayMonitorService, MediaSessionService> check)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var sessions = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        typeof(MediaSessionService).GetField("_lastDiscoveredSources", fields)!
            .SetValue(sessions, new MediaSourceDescriptor[] { new("Player", "Player", null, null) });
        using var loc = new LocalizationService();
        var screens = new FakeDisplayMonitorService();
        var vm = new ExtraFeaturesViewModel(sessions, screens, loc, null!);
        try { check(vm, screens, sessions); }
        finally
        {
            SettingsManager.SettingsChanged -= typeof(ExtraFeaturesViewModel)
                .GetMethod("OnSettingsChanged", fields)!.CreateDelegate<EventHandler<SettingsChangedEventArgs>>(vm);
        }
    }
}
