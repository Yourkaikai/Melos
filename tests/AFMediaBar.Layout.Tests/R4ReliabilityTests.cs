using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;
using System.Text.Json;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class R4ReliabilityTests
{

    [TestMethod]
    public void Bug1340_StartupSnapshotsKeepOtherScreens()
    {
        var initial = new AppSettings { MonitorDocks = [new("A", TaskbarBarPosition.Center, 10, null)] };
        var changed = initial.Clone();
        var saved = new AppSettings { TaskbarTargetMonitorDeviceIds = ["B"],
            MonitorDocks = [new("B", TaskbarBarPosition.Center, 11, null), new("A", TaskbarBarPosition.Center, 7, null)] };
        var edits = new PendingSettingsEdits(initial, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        changed.MonitorDocks = [new("A", TaskbarBarPosition.Center, 5, null)];
        edits.Observe(changed, nameof(AppSettings.MonitorDocks));
        changed.MonitorDocks = initial.MonitorDocks;
        changed.TaskbarTargetMonitorDeviceIds = [];
        edits.Observe(changed, nameof(AppSettings.MonitorDocks));
        var merged = edits.Apply(changed, saved);
        Assert.AreEqual(2, merged.MonitorDocks.Count);
        Assert.AreEqual(10d, merged.MonitorDocks.Single(d => d.DeviceId == "A").PaddingDip);
        Assert.AreEqual("B", merged.TaskbarTargetMonitorDeviceIds!.Single());
        edits.Observe(initial, null);
        Assert.AreEqual(7d, edits.Apply(initial, saved).MonitorDocks.Single(d => d.DeviceId == "A").PaddingDip);
    }

    [TestMethod]
    public void Bug1341_LegacyConfigurationKeepsPreferences()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(path, """
                { "schemaVersion":2,"settings":{
                  "appearance":{"customPlayerFont":"Melos_Uninstalled_42"},
                  "taskbarExperience":{"restComponentOrder":["Unknown","Artwork"]},
                  "spectrumComponent":{"contentHeightDip":null},
                  "trayWheelBehavior":{"future":[]},
                  "monitorDocks":[{"deviceId":"D","position":"Future"}]}}
                """);
            using var store = new SettingsPersistenceService(dir.FullName);
            store.Initialize();
            var copy = SettingsManager.Current.Clone().Normalize();
            Assert.AreEqual("Melos_Uninstalled_42", copy.Appearance.CustomPlayerFont);
            Assert.AreEqual(100, copy.TaskbarExperience.MediaFontSizePercent);
            Assert.AreEqual(SpectrumStyle.Bars, copy.SpectrumComponent.Style);
            Assert.AreEqual(0, copy.MonitorDocks.Count);
            Assert.AreEqual(1, copy.TaskbarExperience.RestComponentOrder!.Count);
            File.SetAttributes(path, FileAttributes.ReadOnly);
            File.Copy(path, path + ".bak", true);
            SettingsManager.Current.LaunchAtStartup = !copy.LaunchAtStartup;
            store.Flush();
            Assert.IsFalse(store.SaveFailed);
            Assert.IsTrue(File.ReadAllText(path).Contains("Melos_Uninstalled_42"));
        }
        finally
        {
            foreach (var item in dir.GetFiles()) item.IsReadOnly = false;
            dir.Delete(true);
        }
    }


    private sealed class BrokenException : Exception
    {
        public override string Message => throw new InvalidOperationException();
        public override string ToString() => throw new NotSupportedException();
    }

    [TestMethod]
    public void Bug1342_CrashLogIsPrivateEvenIfFormattingFails()
    {
        var timestamp = new DateTimeOffset(2024, 2, 3, 4, 5, 6, TimeSpan.Zero);
        var report = StartupCrashLogWriter.FormatCrashReport("test", new BrokenException(), false, timestampUtc: timestamp);
        StringAssert.Contains(report, "2024-02-03T04:05:06");
        foreach (var name in new[]{"qqmusic_key", "qm_keyst", "musickey", "p_skey"})
            Assert.IsFalse(AppLogService.Sanitize($"{name}=private").Contains("private"));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var log = new AppLogService(dir.FullName);
            log.Error("test", "abc", new Exception("bad\rmalformed"));
            log.Flush(TimeSpan.FromSeconds(2));
            Assert.IsFalse(File.ReadAllLines(log.FilePath).Any(row => row.StartsWith("malformed")));
        }
        finally { dir.Delete(true); }
    }

    [STATestMethod]
    public void Bug1343_PowerSignalDisarmsProbeWithoutDispatcher()
    {
        using var power = new PowerStateMonitor();
        using var catalog = new MediaSessionCatalog();
        using var trimmer = new ProcessMemoryTrimmer();
        using var coordinator = new MemoryPruneCoordinator(power, catalog, trimmer, []);
        coordinator.AttachForWindowCreation();
        using var watch = new UiFreezeWatchdog(null!, trimmer);
        watch.Start(System.Windows.Threading.Dispatcher.CurrentDispatcher);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        Task.Run(() => typeof(PowerStateMonitor).GetMethod("SetSuspended", flags)!.Invoke(power, [true])).GetAwaiter().GetResult();
        Assert.AreEqual(true, typeof(UiFreezeWatchdog).GetField("_suspended", flags)!.GetValue(watch));
    }


    [TestMethod]
    public void Bug1345_SetupPinsTheSelectedFolderAndUsesTheMachineRecord()
    {
        var dir = Directory.CreateTempSubdirectory();
        var child = dir.CreateSubdirectory("install");
        var package = Path.Combine(child.FullName, "setup.exe");
        File.WriteAllText(package, string.Empty);
        try
        {
            using var guard = InstallerPathGuard.PinParents(package);
            var user = new InstalledApplicationInfo(true, false, child.FullName, "2.0", null);
            var machine = user with { IsMachineWide = true };
            Assert.AreSame(machine, InstalledApplicationProbe.SelectRunningInstallation(package, user, machine));
            StringAssert.Contains(UpdateInstallPlanPolicy.BuildArguments(machine, "file", 1, false), "/LANG=");
            Assert.ThrowsException<IOException>(() => Directory.Move(child.FullName, Path.Combine(dir.FullName, "moved")));
        }
        finally { dir.Delete(true); }
    }


    [TestMethod]
    public void Bug1354_ContextButtonsExposeText()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar.slnx"))) root = root.Parent;
        Assert.IsNotNull(root);
        foreach (var label in new[] { "ViewFullChangelogLabel", "UpdateNowLabel", "CeremonyPrimaryActionLabel", "CeremonyManualDownloadLabel" })
            StringAssert.Contains(File.ReadAllText(Path.Combine(root.FullName, "src/AFMediaBar/Views/Windows/UpdateCeremonyCardWindow.xaml")),
                "AutomationProperties.Name=\"{Binding Text, ElementName=" + label + "}\"");
    }


    [TestMethod]
    public void Bug1359_LocalTargetsAndIconResourcesUseWindowsSyntax()
    {
        foreach (var value in new[] { @"\\server\share\player.exe", @"\\?\C:\player.exe", @"C:player.exe", @"..\player.exe" })
        {
            Assert.IsFalse(QuickLaunchSettings.IsLocalFileTarget(value));
            Assert.IsNull(AFMediaBar.Classes.Services.Audio.ApplicationIconService.NormalizeIconPath(value));
        }
        var old = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new("ar-SA");
            const string path = @"C:\Apps\Test Player\player.exe";
            Assert.IsTrue(QuickLaunchSettings.IsLocalFileTarget(path));
            Assert.AreEqual(path, AFMediaBar.Classes.Services.Audio.ApplicationIconService.NormalizeIconPath(path + ",-123"));
            Assert.IsTrue(StartupRegistrationPolicy.Matches(path + " --startup", path));
            Assert.IsFalse(StartupRegistrationPolicy.Matches(path + ".old --startup", path));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = old; }
    }

    [TestMethod]
    public void Bug1360_ValidateSolidInkAndRejectWhitespaceInsideHex()
    {
        foreach (var bad in new[] { "# 12345", "#  FF00", "#  112233" })
            Assert.IsFalse(AFMediaBar.Classes.Utils.ColorHex.TryParse(bad, out _));
        for (int i = 0; i < 256; i++)
        {
            byte level = (byte)i;
            var color = System.Windows.Media.Color.FromRgb(level, level, level);
            var palette = SolidCardThemePalette.BuildColorFieldPalette(color);
            Assert.AreEqual(palette.IsLightSurface, palette.LyricSung.R < level, $"sung {i}");
            Assert.AreEqual(palette.IsLightSurface, palette.LyricUnsung.R < level, $"context {i}");
            Assert.AreEqual(palette.IsLightSurface, palette.ProgressTrack.R < level, $"rail {i}");
        }
    }


    [STATestMethod]
    [DataRow("")]
    [DataRow("Arial")]
    [DataRow("Melos_Uninstalled_Font_A2F917")]
    public void Bug1363_FontSelectorSurvivesRefresh(string key)
    {
        var current = SettingsManager.Current;
        var old = current.Appearance;
        var field = typeof(AppSettings).GetField("_appearance",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        try
        {
            field.SetValue(current, old with { CustomPlayerFont = key });
            using var locale = new AFMediaBar.Classes.Services.Localization.LocalizationService();
            using var vm = new AFMediaBar.ViewModels.Pages.AppearanceViewModel(locale);
            var picker = new System.Windows.Controls.ComboBox { SelectedValuePath = "Key" };
            picker.SetBinding(System.Windows.Controls.ItemsControl.ItemsSourceProperty,
                new System.Windows.Data.Binding("PlayerFontChoices") { Source = vm });
            picker.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty,
                new System.Windows.Data.Binding("CustomPlayerFont") { Source = vm });
            var initial = picker.SelectedItem;
            Assert.IsNotNull(initial);
            vm.RefreshInstalledFonts();
            Assert.AreSame(initial, picker.SelectedItem);
            Assert.AreEqual(key, picker.SelectedValue);
            System.Windows.Data.BindingOperations.ClearAllBindings(picker);
        }
        finally { field.SetValue(current, old); }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(7)]
    [DataRow(20)]
    public void Bug1350_AnAbandonedSessionRecordIsNotAHost(int count)
    {
        var name = "Melos.Tests." + Guid.NewGuid().ToString("N");
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)));
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Melos", "Sessions");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{process.SessionId}-{key}.lock");
        File.WriteAllBytes(path, new byte[count]);
        using (var instance = SingleInstanceActivation.StartOrNotify(name, count == 7))
        {
            Assert.IsNotNull(instance);
            Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, false));
        }
        Assert.IsFalse(File.Exists(path));
    }

}
