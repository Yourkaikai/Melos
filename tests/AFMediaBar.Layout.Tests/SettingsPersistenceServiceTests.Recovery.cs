using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    [TestMethod]
    public void ATemporaryLyricsChoiceCannotReplaceTheOtherRecordingsOnDisk()
    {
        var one = new SongLyricsChoice(new string('A', 64), LyricsSourceCatalog.QQMusic, "QQMusic:mid:one");
        var two = new SongLyricsChoice(new string('B', 64), LyricsSourceCatalog.Lrclib, "LRCLIB:2");
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            SettingsManager.Current.SongLyricsChoices = [one];
            writer.Flush();
        }
        using (var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1)))
        {
            using (File.Open(store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
                store.Initialize();
            Assert.IsTrue(store.IsStartupReadPending);
            SettingsManager.Current.SongLyricsChoices = [two];
            store.Flush();
            Assert.IsFalse(store.IsStartupReadPending);
        }
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        CollectionAssert.AreEqual(new[] { two, one }, SettingsManager.Current.SongLyricsChoices.ToArray());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Bug143_RetryRestoresBothDesktopCoordinatesFromTheSameMove(bool move)
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        string Payload(int x, int y, double scale) => FormattableString.Invariant($$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}},
              "settings": { "desktopCard": { "left": {{x}}, "top": {{y}}, "scale": {{scale}} } } }
            """);
        File.WriteAllText(main, Payload(854, 440, 1.25));
        File.WriteAllText(main + ".bak", Payload(-528, 320, 1.0));
        using (var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1)))
        {
            using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                store.Initialize();
                Assert.IsTrue(store.IsStartupReadPending);
                var card = SettingsManager.Current.DesktopCard;
                Assert.AreEqual<double?>(-528, card.Left);
                SettingsManager.SetDesktopCardSettings(move
                    ? card with { Top = 700 }
                    : card with { HideArtwork = true });
            }
            store.Flush();
            Assert.IsFalse(store.SaveFailed);
        }
        using var next = new SettingsPersistenceService(_directory);
        next.Initialize();
        var restored = SettingsManager.Current.DesktopCard;
        Assert.AreEqual<double?>(move ? -528 : 854, restored.Left);
        Assert.AreEqual<double?>(move ? 700 : 440, restored.Top);
        Assert.AreEqual(1.25, restored.Scale);
        Assert.AreEqual(!move, restored.HideArtwork);
    }

    [TestMethod]
    [DataRow(TaskbarBarPosition.Center, true)]
    [DataRow(TaskbarBarPosition.End, true)]
    [DataRow(TaskbarBarPosition.Center, false)]
    public void Bug136_PendingDockChoiceCannotInheritAnUnseenManualOffset(TaskbarBarPosition position, bool editDock)
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        File.WriteAllText(main, $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}},
              "settings": { "position": "Center", "taskbarBarSlotCenter": 0.4, "taskbarBarManualPadding": 81,
                            "taskbarBarCrossAxisOffsetDip": 4, "lyricsEnabled": false } }
            """);
        using (var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1)))
        {
            using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                store.Initialize();
                Assert.IsTrue(store.IsStartupReadPending);
                if (editDock)
                {
                    var vm = new DisplayModesViewModel(new DisplayMonitorService(), new TaskbarLengthConstraintsService(), new LocalizationService());
                    vm.ChooseTaskbarPositionCommand.Execute(position);
                    Assert.AreEqual(position, vm.TaskbarPosition);
                }
                else SettingsManager.Current.TaskbarBarPositionLocked = true;
            }
            store.Flush();
            Assert.IsFalse(store.SaveFailed);
        }

        using var next = new SettingsPersistenceService(_directory);
        next.Initialize();
        var saved = SettingsManager.Current;
        Assert.AreEqual(position, saved.Position);
        Assert.AreEqual(editDock ? 0 : 81, saved.TaskbarBarManualPadding);
        Assert.AreEqual(editDock ? null : (double?)0.4, saved.TaskbarBarSlotCenter);
        Assert.AreEqual(4, saved.TaskbarBarCrossAxisOffsetDip);
        Assert.IsFalse(saved.LyricsEnabled);
        if (!editDock) Assert.IsTrue(saved.TaskbarBarPositionLocked);
    }

    [TestMethod]
    public void Bug128_LockedStartupKeepsHiddenBackupUntilReadablePrimaryRestoresCapsule()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        var primary = $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}},
              "settings": { "taskbarBarEnabled": true } }
            """;
        File.WriteAllText(main, primary);
        File.WriteAllText(main + ".bak", primary.Replace("true", "false"));
        using var store = new SettingsPersistenceService(_directory);
        using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store.Initialize();
            Assert.IsFalse(SettingsManager.Current.TaskbarBarEnabled);
        }
        store.Flush();
        Assert.IsTrue(SettingsManager.Current.TaskbarBarEnabled);
        Assert.AreEqual(primary, File.ReadAllText(main));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LockedStartupCannotOverwriteUnreadSettingsOnExit_Bug122(bool backupOnly)
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        var protectedFile = backupOnly ? main + ".bak" : main;
        var original = $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}},
              "settings": { "lyricsEnabled": false, "launchAtStartup": false } }
            """;
        File.WriteAllText(protectedFile, original);
        using (var store = new SettingsPersistenceService(_directory))
        {
            using (File.Open(protectedFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                store.Initialize();
                Assert.IsFalse(store.IsFirstRun);
                store.Flush();
            }
        }
        Assert.AreEqual(original, File.ReadAllText(protectedFile));
        Assert.AreEqual(0, Directory.GetFiles(_directory, "*.invalid-*").Length);
        using var next = new SettingsPersistenceService(_directory);
        next.Initialize();
        Assert.IsFalse(SettingsManager.Current.LyricsEnabled);
        Assert.IsFalse(SettingsManager.Current.LaunchAtStartup);
    }

    [TestMethod]
    public void LockedStartupRetryPreservesNestedEditsAndRecoversUntouchedFields_Bug122()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        var original = $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}}, "settings": {
                "lyricsEnabled": false, "launchAtStartup": false, "lyricTimingOffsets": { "A": 7 },
                "taskbarExperience": { "componentSpacingDip": 11, "mediaFontSizePercent": 115 } } }
            """;
        var older = $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}},
              "settings": { "taskbarExperience": { "componentSpacingDip": 6 } } }
            """;
        File.WriteAllText(main, original);
        File.WriteAllText(main + ".bak", older);
        using (var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1)))
        {
            using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                store.Initialize();
                SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { ComponentSpacingDip = 8 };
                SettingsManager.Current.TwoLineLyricsEnabled = true;
                store.Flush();
                Assert.IsTrue(store.SaveFailed);
                Assert.AreEqual(older, File.ReadAllText(main + ".bak"));
            }
            store.Flush();
            Assert.IsFalse(store.SaveFailed);
            Assert.IsFalse(SettingsManager.Current.LaunchAtStartup);
            Assert.AreEqual(original, File.ReadAllText(main + ".bak"));
        }
        using var next = new SettingsPersistenceService(_directory);
        next.Initialize();
        Assert.IsTrue(SettingsManager.Current.TwoLineLyricsEnabled);
        Assert.IsFalse(SettingsManager.Current.LyricsEnabled);
        Assert.AreEqual(7, SettingsManager.Current.LyricTimingOffsets["A"]);
        Assert.AreEqual(8, SettingsManager.Current.TaskbarExperience.ComponentSpacingDip);
        Assert.AreEqual(115, SettingsManager.Current.TaskbarExperience.MediaFontSizePercent);
    }

    [TestMethod]
    public void MissingOrNullSectionsDoNotDiscardOtherSettingsDuringUpgrade_Bug122()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        var original = $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}}, "settings": {
                "appearance": null, "layoutLengthScalePercent": null, "lyricsEnabled": false,
                "lyricTimingOffsets": { "A": 7 }, "launchAtStartup": false } }
            """;
        File.WriteAllText(main, original);
        File.WriteAllText(Path.Combine(_directory, "user-defaults.json"), original);
        using var store = new SettingsPersistenceService(_directory);
        store.Initialize();
        Assert.IsFalse(SettingsManager.Current.LyricsEnabled);
        Assert.IsFalse(SettingsManager.Current.LaunchAtStartup);
        Assert.AreEqual(7, SettingsManager.Current.LyricTimingOffsets["A"]);
        Assert.AreEqual(original, File.ReadAllText(main));
        var defaults = store.LoadUserDefaults();
        Assert.IsNotNull(defaults);
        Assert.IsFalse(defaults.LyricsEnabled);
        Assert.AreEqual(0, defaults.LyricTimingOffsets.Count);
    }

    [TestMethod]
    public void StartupReadFailureAndSubsequentWriteFailureHaveDistinctRetryStates_Bug122()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        var original = $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}}, "settings": { "lyricsEnabled": false } }
            """;
        File.WriteAllText(main, original);
        using var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1));
        var states = new List<(bool PendingRead, bool Failed)>();
        store.SaveStatusChanged += (_, _) => states.Add((store.IsStartupReadPending, store.SaveFailed));
        using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store.Initialize();
            Assert.IsTrue(store.IsStartupReadPending);
            Assert.IsTrue(store.SaveFailed);
            SettingsManager.Current.TwoLineLyricsEnabled = true;
            store.Flush();
        }
        var restored = false;
        void Changed(object? sender, SettingsChangedEventArgs e) => restored |= e.ResetScope == SettingsResetScope.All;
        SettingsManager.SettingsChanged += Changed;
        try
        {
            using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                store.Flush();
                Assert.IsTrue(restored);
                Assert.IsFalse(store.IsStartupReadPending);
                Assert.IsTrue(store.SaveFailed);
                Assert.AreEqual(original, File.ReadAllText(main));
            }
            store.Flush();
            Assert.IsFalse(store.SaveFailed);
            CollectionAssert.AreEqual(new[] { (true, true), (false, true), (false, false) }, states);
        }
        finally { SettingsManager.SettingsChanged -= Changed; }
    }

    [STATestMethod]
    public void DeferredRetryNotifiesBindingsOnTheOwningDispatcher_Bug122()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        File.WriteAllText(main, $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}},
              "settings": { "launchAtStartup": false, "layoutLengthScalePercent": 113 } }
            """);
        var dispatcher = Dispatcher.CurrentDispatcher;
        var prior = SynchronizationContext.Current;
        var notifiedOnDispatcher = false;
        LayoutViewModel? viewModel = null;
        void Changed(object? sender, SettingsChangedEventArgs e)
        {
            if (e.ResetScope == SettingsResetScope.All) notifiedOnDispatcher = dispatcher.CheckAccess();
        }
        SettingsManager.SettingsChanged += Changed;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            using var store = new SettingsPersistenceService(_directory);
            using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
                store.Initialize();
            viewModel = new LayoutViewModel();
            var retry = Task.Run(() => store.FlushAsync());
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Normal, (_, _) => frame.Continue = false, dispatcher);
            _ = retry.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
            try { Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
            Assert.IsTrue(retry.IsCompleted);
            retry.GetAwaiter().GetResult();
            Assert.IsTrue(notifiedOnDispatcher);
            Assert.IsFalse(SettingsManager.Current.LaunchAtStartup);
            Assert.AreEqual(113d, viewModel.LayoutLengthScalePercent);
        }
        finally
        {
            SettingsManager.SettingsChanged -= Changed;
            if (viewModel is not null)
                SettingsManager.SettingsChanged -= typeof(LayoutViewModel)
                    .GetMethod("OnSettingsChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .CreateDelegate<EventHandler<SettingsChangedEventArgs>>(viewModel);
            SynchronizationContext.SetSynchronizationContext(prior);
        }
    }

    [TestMethod]
    public void InterruptedSaveKeepsCommittedSettingsAndUserDefaults_Bug122()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        var defaults = Path.Combine(_directory, "user-defaults.json");
        var committed = $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}}, "settings": { "lyricsEnabled": false } }
            """;
        File.WriteAllText(main, committed);
        File.WriteAllText(defaults, committed);
        File.WriteAllText(Path.Combine(_directory, $"settings.{Guid.NewGuid():N}.tmp"), "{");
        File.WriteAllText(Path.Combine(_directory, $"user-defaults.{Guid.NewGuid():N}.tmp"), "{");
        using var store = new SettingsPersistenceService(_directory);
        store.Initialize();
        Assert.IsFalse(SettingsManager.Current.LyricsEnabled);
        Assert.IsFalse(store.LoadUserDefaults()!.LyricsEnabled);
        Assert.AreEqual(committed, File.ReadAllText(main));
        Assert.AreEqual(committed, File.ReadAllText(defaults));
    }

    [TestMethod]
    public void TemporaryPreferencesCannotOverwritePersonalDefaults_Bug122()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        var defaults = Path.Combine(_directory, "user-defaults.json");
        var saved = $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}}, "settings": { "lyricsEnabled": false } }
            """;
        File.WriteAllText(main, saved);
        File.WriteAllText(defaults, saved);
        File.WriteAllText(main + ".bak", $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}}, "settings": {
                "lyricTimingOffsets": { "old": 4 }, "qqMusicFavorite": { "cookieCipher": "old-login" } } }
            """);
        using var store = new SettingsPersistenceService(_directory);
        using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store.Initialize();
            Assert.IsNull(SettingsManager.Current.QQMusicFavorite.CookieCipher);
            Assert.AreEqual(0, SettingsManager.Current.LyricTimingOffsets.Count);
            using (File.Open(defaults, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.IsNull(store.LoadUserDefaults());
                Assert.IsTrue(store.HasStoredUserDefaults);
            }
            Assert.IsFalse(string.IsNullOrWhiteSpace(store.SaveCurrentAsUserDefaults()));
            Assert.AreEqual(saved, File.ReadAllText(defaults));
            Assert.AreEqual(0, Directory.GetFiles(_directory, "*.tmp").Length);
        }
        store.Flush();
        Assert.IsFalse(store.IsStartupReadPending);
        Assert.IsFalse(store.LoadUserDefaults()!.LyricsEnabled);
        Assert.IsNull(store.SaveCurrentAsUserDefaults());
    }

    [TestMethod]
    public void UnreadStartupSettingsDeferExternalEffectsAndProtectExistingDefaults_Bug122()
    {
        // Exercise the WPF entry points without modifying HKCU or starting an installer.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar.slnx")))
            root = root.Parent;
        Assert.IsNotNull(root);
        var app = Path.Combine(root.FullName, "src", "AFMediaBar");
        var startup = File.ReadAllText(Path.Combine(app, "App.xaml.cs"));
        StringAssert.Contains(startup, "!settingsPersistenceService.IsStartupReadPending && await _updates.TryLaunchPendingInstallOnStartupAsync()");
        StringAssert.Contains(startup, "settingsPersistenceService.SaveStatusChanged += OnStartupSettingsAvailable;");
        StringAssert.Contains(startup, "settingsPersistenceService.SaveStatusChanged -= OnStartupSettingsAvailable;");
        var retry = startup.IndexOf("void OnStartupSettingsAvailable(", StringComparison.Ordinal);
        var apply = startup.IndexOf("void ApplyStartupPreferences()", StringComparison.Ordinal);
        Assert.IsTrue(retry > 0 && apply > retry);
        Assert.IsFalse(startup[retry..apply].Contains("TryLaunchPendingInstallOnStartupAsync", StringComparison.Ordinal));
        var guard = startup.IndexOf("if (!settingsPersistenceService.ShouldApplyStartupRegistration) return;", apply, StringComparison.Ordinal);
        var restore = startup.IndexOf("registration.Restore(SettingsManager.Current.LaunchAtStartup)", apply, StringComparison.Ordinal);
        Assert.IsTrue(guard > apply && restore > guard);
        Assert.IsFalse(startup.Contains("registration.Apply(", StringComparison.Ordinal), "Startup must not simulate a user's explicit opt-in.");
        var page = File.ReadAllText(Path.Combine(app, "Views", "Pages", "ApplicationPage.xaml.cs"));
        StringAssert.Contains(page, "ViewModel.HasUserDefaults || _persistence.HasStoredUserDefaults");
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PendingListChangesMergeWithTheOriginalAndRefreshQuickLaunch_Bug122(bool withOldBackup)
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        var original = $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}}, "settings": {
                "quickLaunch": { "entries": [
                    { "id": "A", "displayName": "Original A", "kind":"Executable", "target": "C:/Test/A.exe" },
                    { "id": "B", "displayName": "Original B", "kind":"Executable", "target": "C:/Test/B.exe" } ] },
                "smtcSourceFilter": { "enabled": true, "allowedSourceIds": ["QQMusic.exe", "Spotify.exe"] },
                "taskbarTargetMonitorDeviceIds": ["FIRST", "SECOND"],
                "lyricsArtistSeparators": { "separators": ["/", "Feat."] } } }
            """;
        File.WriteAllText(main, original);
        if (withOldBackup)
            File.WriteAllText(main + ".bak", $$"""
                { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}}, "settings": {
                    "quickLaunch": { "entries": [
                        { "id": "A", "displayName": "Old A", "kind":"Executable", "target": "C:/Test/A.exe" } ] },
                    "smtcSourceFilter": { "enabled": true, "allowedSourceIds": ["qqmusic.exe", "Obsolete.exe"] },
                    "taskbarTargetMonitorDeviceIds": ["first"],
                    "lyricsArtistSeparators": { "separators": ["/"] } } }
                """);

        // Use real WPF bindings but bypass media discovery, process polling and player activation.
        var sessions = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(MediaSessionService).GetField("_lastDiscoveredSources", members)!
            .SetValue(sessions, Array.Empty<MediaSourceDescriptor>());
        using var localization = new LocalizationService();
        using (var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1)))
        {
            using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
                store.Initialize();
            var vm = new ExtraFeaturesViewModel(sessions, new FakeDisplayMonitorService(), localization, null!);
            var view = CollectionViewSource.GetDefaultView(vm.QuickLaunchEntries);
            try
            {
                Assert.AreEqual(0, vm.QuickLaunchEntries.Count, "Never offer launch targets from an old backup.");
                SettingsManager.SetQuickLaunchSettings(new QuickLaunchSettings([
                    new("copy", "Duplicate by target", QuickLaunchTargetKind.Executable, "C:/Test/a.EXE"),
                    new("B", "Duplicate by ID", QuickLaunchTargetKind.Executable, "C:/Test/other.exe"),
                    new("C", "Added C", QuickLaunchTargetKind.Executable, "C:/Test/C.exe"),
                    new("D", "Added D", QuickLaunchTargetKind.Executable, "C:/Test/D.exe"),
                    new("E", "Removed again", QuickLaunchTargetKind.Executable, "C:/Test/E.exe")]));
                vm.RemoveQuickLaunchCommand.Execute(vm.QuickLaunchEntries.Last());
                vm.MoveQuickLaunchUpCommand.Execute(vm.QuickLaunchEntries.Last());
                SettingsManager.Current.SmtcSourceFilter = new SmtcSourceFilterSettings(true, ["AIMP.exe", "spotify.EXE"]);
                SettingsManager.Current.TaskbarTargetMonitorDeviceIds = ["THIRD"];
                SettingsManager.Current.LyricsArtistSeparators = new ArtistSeparatorSettings(["feat."]);
                store.Flush();
                CollectionAssert.AreEqual(new[] { "A", "B", "D", "C" },
                    view.Cast<QuickLaunchEntry>().Select(entry => entry.Id).ToArray());
                Assert.AreEqual("Original A", vm.QuickLaunchEntries.First().DisplayName);
                Assert.AreEqual("C:/Test/B.exe", vm.QuickLaunchEntries[1].Target);
                Assert.AreEqual(original, File.ReadAllText(main + ".bak"));

                // A second save rotates the backup, so the restored entries must be in live state too.
                SettingsManager.Current.LyricsEnabled = false;
                store.Flush();
            }
            finally
            {
                SettingsManager.SettingsChanged -= typeof(ExtraFeaturesViewModel)
                    .GetMethod("OnSettingsChanged", members)!.CreateDelegate<EventHandler<SettingsChangedEventArgs>>(vm);
            }
        }

        using var next = new SettingsPersistenceService(_directory);
        next.Initialize();
        var saved = SettingsManager.Current;
        CollectionAssert.AreEqual(new[] { "A", "B", "D", "C" }, saved.QuickLaunch.Entries!.Select(entry => entry.Id).ToArray());
        CollectionAssert.AreEqual(withOldBackup ? new[] { "AIMP.exe", "Spotify.exe" } : new[] { "AIMP.exe", "QQMusic.exe", "Spotify.exe" },
            saved.SmtcSourceFilter.AllowedSourceIds!.ToArray());
        CollectionAssert.AreEqual(withOldBackup ? new[] { "SECOND", "THIRD" } : new[] { "FIRST", "SECOND", "THIRD" },
            saved.TaskbarTargetMonitorDeviceIds!.ToArray());
        CollectionAssert.AreEqual(new[] { "Feat.", "feat." }, saved.LyricsArtistSeparators.Separators!.ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PendingSourceOrderCannotSilentlyReactivateDisabledProviders_Bug122(bool disableAll)
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        File.WriteAllText(main, $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}}, "settings": {
                "lyricsSource": { "enabledSourceIds": ["Netease", "QQMusic", "Kugou"] },
                "lyricsSecondaryLine": { "order": ["Translation", "NextLine"] },
                "taskbarExperience": { "idleComponents": ["Volume"] } } }
            """);
        using var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1));
        using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store.Initialize();
            var order = LyricsSourceCatalog.DefaultOrder.Where(id => id != LyricsSourceCatalog.Kugou).Reverse().ToArray();
            SettingsManager.Current.LyricsSource = new LyricsSourceSettings(disableAll ? [] : order);
            SettingsManager.Current.LyricsSecondaryLine = new LyricsSecondaryLineSettings(
                [LyricsSecondaryLineMode.Romanization, LyricsSecondaryLineMode.Translation]);
            SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with { IdleComponents = [] };
        }
        store.Flush();
        CollectionAssert.AreEqual(disableAll ? Array.Empty<string>() : new[] { "QQMusic", "Netease" },
            SettingsManager.Current.LyricsSource.EnabledSourceIds!.ToArray());
        CollectionAssert.AreEqual(new[] { LyricsSecondaryLineMode.Translation },
            SettingsManager.Current.LyricsSecondaryLine.Order!.ToArray());
        Assert.AreEqual(0, SettingsManager.Current.TaskbarExperience.IdleComponents!.Count);
    }

    [STATestMethod]
    public void Bug126_UnlockedStartupRestoresPreferencesOnDispatcherWithoutAnotherEdit()
    {
        Directory.CreateDirectory(_directory);
        var main = Path.Combine(_directory, "settings.json");
        var original = $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}}, "settings": {
                "launchAtStartup": false, "taskbarBarManualPadding": 220, "lyricTimingOffsets": { "keep": 4 } } }
            """;
        File.WriteAllText(main, original);
        File.WriteAllText(main + ".bak", original.Replace("220", "24"));
        var dispatcher = Dispatcher.CurrentDispatcher;
        var prior = SynchronizationContext.Current;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Normal,
            (_, _) => frame.Continue = false, dispatcher);
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            using var store = new SettingsPersistenceService(_directory);
            var restoredOnOwner = false;
            var statuses = new List<bool>();
            store.SaveStatusChanged += (_, _) =>
            {
                statuses.Add(store.SaveFailed);
                if (!store.SaveFailed)
                {
                    restoredOnOwner = dispatcher.CheckAccess();
                    frame.Continue = false;
                }
            };
            using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                store.Initialize();
                Assert.AreEqual(24, SettingsManager.Current.TaskbarBarManualPadding);
                Assert.IsTrue(store.IsStartupReadPending);
            }

            // No change notification, manual retry, settings window, or application restart.
            Dispatcher.PushFrame(frame);
            Assert.IsTrue(restoredOnOwner);
            CollectionAssert.AreEqual(new[] { true, false }, statuses);
            Assert.AreEqual(220, SettingsManager.Current.TaskbarBarManualPadding);
            Assert.AreEqual(4, SettingsManager.Current.LyricTimingOffsets["keep"]);
            Assert.IsFalse(SettingsManager.Current.LaunchAtStartup);
            Assert.AreEqual(original, File.ReadAllText(main));
            Assert.AreEqual(original.Replace("220", "24"), File.ReadAllText(main + ".bak"));
        }
        finally
        {
            timer.Stop();
            SynchronizationContext.SetSynchronizationContext(prior);
        }
    }

    [TestMethod]
    public void Bug126_TemporaryWriteLockClearsWithoutAnotherSaveOrEdit()
    {
        using var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1));
        store.Initialize();
        using var recovered = new ManualResetEventSlim(false);
        store.SaveStatusChanged += (_, _) => { if (!store.SaveFailed) recovered.Set(); };
        using (File.Open(store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            SettingsManager.Current.LyricsEnabled = false;
            store.Flush();
            Assert.IsTrue(store.SaveFailed);
            SettingsManager.Current.TaskbarBarManualPadding = 72;
            store.Flush();
            Assert.IsTrue(store.SaveFailed);
        }

        Assert.IsTrue(recovered.Wait(TimeSpan.FromSeconds(6)));
        Assert.IsFalse(store.SaveFailed);
        Assert.AreEqual(0, Directory.GetFiles(_directory, "*.tmp").Length);
        store.Dispose();
        using var reopened = new SettingsPersistenceService(_directory);
        reopened.Initialize();
        Assert.IsFalse(SettingsManager.Current.LyricsEnabled);
        Assert.AreEqual(72, SettingsManager.Current.TaskbarBarManualPadding);
    }

    [TestMethod]
    public void Bug126_PersistentFailureStopsRetryingInsteadOfPollingForever()
    {
        CollectionAssert.AreEqual(new[] { 1, 2, 4, 8, 16, 32 },
            Enumerable.Range(0, 6).Select(i => (int)SettingsPersistenceService.RetryDelay(i)!.Value.TotalSeconds).ToArray());
        Assert.IsNull(SettingsPersistenceService.RetryDelay(6));
        Assert.IsNull(SettingsPersistenceService.RetryDelay(int.MaxValue));
    }
}
