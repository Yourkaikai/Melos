using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    [TestMethod]
    public void Bug175_LauncherIdentitySurvivesConflictingAndMalformedImports()
    {
        var a = new QuickLaunchEntry("same", "First", QuickLaunchTargetKind.Executable, "C:/Test/a.exe");
        var b = new QuickLaunchEntry(" SAME ", "Second", QuickLaunchTargetKind.Shortcut, "C:/Test/b.lnk");
        var c = new QuickLaunchEntry("third", "", QuickLaunchTargetKind.Executable, "C:/Test/c.exe");
        var raw = new QuickLaunchSettings([
            null!, a, c with { Target = " C:/Test/A.EXE " }, b, b with { Target = " " },
            c with { Kind = (QuickLaunchTargetKind)99 }, c, a with { Id = "", Target = "C:/Test/d.exe" }]);
        var entries = raw.Normalize().Entries!.ToList();
        CollectionAssert.AreEqual(new[] { "C:/Test/a.exe", "C:/Test/b.lnk", "C:/Test/c.exe", "C:/Test/d.exe" }, entries.Select(e => e.Target).ToArray());
        Assert.AreEqual("same", entries[0].Id);
        Assert.AreEqual("third", entries[2].Id);
        Assert.AreEqual("c", entries[2].DisplayName);
        Assert.IsTrue(entries.All(e => !string.IsNullOrWhiteSpace(e.Id)));
        Assert.AreEqual(entries.Count, entries.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        CollectionAssert.AreEqual(entries, new QuickLaunchSettings(entries).Normalize().Entries!.ToList());

        // Taskbar wheel preview resumes from the previously selected ID.
        int current = entries.FindIndex(e => e.Id == entries[1].Id);
        Assert.AreEqual(c.Target, entries[DeferredCircularSelection.Move(current, -120, entries.Count)].Target);
    }

    [STATestMethod]
    public void Bug175_OnlyTheSelectedLauncherMovesOrDisappearsAfterReload()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), $$"""
            { "schemaVersion": {{SettingsPersistenceService.CurrentSchemaVersion}}, "settings": {
                "quickLaunch": { "entries": [null,
                    { "id": "X", "displayName": "Audio", "kind": "Executable", "target": "C:/Test/A.exe" },
                    { "id": "X", "displayName": "Audio", "kind": "Shortcut", "target": "C:/Test/B.lnk" },
                    { "id": "Y", "displayName": "Player C", "kind": "Executable", "target": "C:/Test/C.exe" }
                ] } } }
            """);
        string secondId = "";
        using (var writer = new SettingsPersistenceService(_directory))
        {
            writer.Initialize();
            WithQuickLaunchPage(vm =>
            {
                var entries = vm.QuickLaunchEntries;
                Assert.AreEqual(3, entries.Count);
                var second = entries[1];
                secondId = second.Id;
                Assert.AreNotEqual("X", secondId);
                vm.MoveQuickLaunchUpCommand.Execute(second);
                Assert.AreSame(second, entries[0]);
                vm.RemoveQuickLaunchCommand.Execute(entries[1]);
                CollectionAssert.AreEqual(new[] { "C:/Test/B.lnk", "C:/Test/C.exe" }, entries.Select(e => e.Target).ToArray());
                writer.Flush();
            });
        }

        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        var saved = SettingsManager.Current.QuickLaunch.Entries!;
        CollectionAssert.AreEqual(new[] { "C:/Test/B.lnk", "C:/Test/C.exe" }, saved.Select(e => e.Target).ToArray());
        Assert.AreEqual(secondId, saved[0].Id);
    }

    [STATestMethod]
    public void Bug175_AddFeedbackStaysLocalAndDuplicateTargetsDoNotRewriteSettings()
    {
        SettingsManager.SetQuickLaunchSettings(QuickLaunchSettings.Default);
        Directory.CreateDirectory(_directory);
        string shortcut = Path.Combine(_directory, "Example.lnk");
        File.WriteAllText(shortcut, string.Empty);
        WithQuickLaunchPage(vm =>
        {
            vm.AddQuickLaunchFile(Path.Combine(_directory, "missing.exe"));
            Assert.AreEqual(Translations.Get("Media.Status.OnlyExistingFiles"), vm.StatusText);
            Assert.AreEqual(0, vm.QuickLaunchEntries.Count);
            vm.AddQuickLaunchFile(shortcut);
            Assert.AreEqual(Translations.Get("Media.Status.AddedToQuickLaunch"), vm.StatusText);
            Assert.AreEqual(string.Empty, vm.SourceStatusText);
            var snapshot = SettingsManager.Current.QuickLaunch.Entries;
            vm.AddQuickLaunchFile(shortcut);
            Assert.AreEqual(Translations.Get("Media.Status.AlreadyInQuickLaunch"), vm.StatusText);
            Assert.AreSame(snapshot, SettingsManager.Current.QuickLaunch.Entries);

            var source = new MediaSourceDescriptor("demo", "Demo", QuickLaunchTargetKind.Shortcut, shortcut.ToUpperInvariant());
            var duplicate = new MediaSourceSettingItem(source, true);
            var other = new MediaSourceSettingItem(source with { SourceId = "other", LaunchTarget = "C:/Test/other.lnk" }, true);
            vm.Sources.Add(duplicate);
            vm.Sources.Add(other);
            vm.AddDetectedSourceCommand.Execute(duplicate);
            Assert.AreEqual(Translations.Get("Media.Status.AlreadyInQuickLaunch"), vm.SourceStatusText);
            Assert.IsTrue(duplicate.IsQuickLaunchFeedbackTarget);
            Assert.IsFalse(other.IsQuickLaunchFeedbackTarget);
            Assert.AreSame(snapshot, SettingsManager.Current.QuickLaunch.Entries);
            vm.AddDetectedSourceCommand.Execute(other);
            Assert.IsFalse(duplicate.IsQuickLaunchFeedbackTarget);
            Assert.IsTrue(other.IsQuickLaunchFeedbackTarget);
            Assert.AreEqual(2, vm.QuickLaunchEntries.Count);
            Assert.AreEqual(Translations.Get("Media.Status.AddedToQuickLaunch"), vm.SourceStatusText);
            Assert.AreEqual(string.Empty, vm.StatusText);
            vm.RefreshMediaDiagnosticsCommand.Execute(null);
            Assert.AreEqual(Translations.Get("Media.Diagnostic.Status.Refreshed"), vm.DiagnosticStatusText);
            Assert.AreEqual(Translations.Get("Media.Status.AddedToQuickLaunch"), vm.SourceStatusText);

            vm.RemoveQuickLaunchCommand.Execute(vm.QuickLaunchEntries[1]);
            Assert.AreEqual(string.Empty, vm.SourceStatusText);
            Assert.AreEqual(Translations.Get("Media.Status.RemovedFromQuickLaunch"), vm.StatusText);
            Assert.AreEqual(Translations.Get("Media.Diagnostic.Status.Refreshed"), vm.DiagnosticStatusText);
            vm.AddDetectedSourceCommand.Execute(null);
            Assert.AreEqual(Translations.Get("Media.Status.SourceLaunchUnresolved"), vm.SourceStatusText);
            vm.ResetExtraFeatures();
            Assert.AreEqual(string.Empty, vm.SourceStatusText);
            Assert.AreEqual(string.Empty, vm.DiagnosticStatusText);
            Assert.AreEqual(string.Empty, vm.StatusText);
        });
    }

    [STATestMethod]
    public void Bug176_CommandsTrackBothEndsAndRejectStaleRows()
    {
        SettingsManager.SetQuickLaunchSettings(QuickLaunchSettings.Default);
        WithQuickLaunchPage(vm =>
        {
            var first = new QuickLaunchEntry("a", "A", QuickLaunchTargetKind.Executable, "C:/Test/A.exe");
            var up = vm.MoveQuickLaunchUpCommand;
            var down = vm.MoveQuickLaunchDownCommand;
            var remove = vm.RemoveQuickLaunchCommand;
            int upEvents = 0, downEvents = 0;
            up.CanExecuteChanged += (_, _) => upEvents++;
            down.CanExecuteChanged += (_, _) => downEvents++;
            Assert.IsFalse(up.CanExecute(null));
            Assert.IsFalse(down.CanExecute(first));
            Assert.IsFalse(remove.CanExecute(first));
            SettingsManager.SetQuickLaunchSettings(new QuickLaunchSettings([first]));
            Assert.IsFalse(up.CanExecute(first));
            Assert.IsFalse(down.CanExecute(first));
            Assert.IsTrue(remove.CanExecute(first));
            SettingsManager.SetQuickLaunchSettings(new QuickLaunchSettings([
                first, first with { Id = "b", Target = "C:/Test/B.exe" }, first with { Id = "c", Target = "C:/Test/C.exe" }]));
            var row = vm.QuickLaunchEntries[0];
            upEvents = downEvents = 0;
            for (int i = 1; i < 3; i++)
            {
                Assert.IsTrue(down.CanExecute(row));
                down.Execute(row);
                Assert.AreSame(row, vm.QuickLaunchEntries[i]);
                Assert.AreEqual(Translations.Format("Media.Status.QuickLaunchMoved", i + 1, 3), vm.StatusText);
                Assert.IsTrue(up.CanExecute(row));
            }
            Assert.IsTrue(upEvents >= 2 && downEvents >= 2);
            Assert.IsFalse(down.CanExecute(row));
            down.Execute(row);
            Assert.AreSame(row, vm.QuickLaunchEntries[^1]);

            SettingsManager.SetQuickLaunchSettings(new QuickLaunchSettings([first with { Target = "C:/Test/replacement.exe" }]));
            Assert.IsFalse(remove.CanExecute(row));
            remove.Execute(row);
            Assert.AreEqual("C:/Test/replacement.exe", vm.QuickLaunchEntries.Single().Target);
            Assert.AreEqual(string.Empty, vm.StatusText);
        });
    }

    [STATestMethod]
    public void Bug176_OrderingChangesWhichAppsFitInTheMenus()
    {
        WithQuickLaunchPage(vm =>
        {
            var rows = Enumerable.Range(0, QuickOpenMenuPolicy.MaximumItems + 1)
                .Select(i => new QuickLaunchEntry(i.ToString(), $"Player {i}", QuickLaunchTargetKind.Executable, $"C:/Test/{i}.exe")).ToArray();
            SettingsManager.SetQuickLaunchSettings(new QuickLaunchSettings(rows));
            StringAssert.Contains(vm.QuickLaunchEntriesDescription, QuickOpenMenuPolicy.MaximumItems.ToString());
            Assert.IsFalse(QuickOpenMenuPolicy.Select(SettingsManager.Current.QuickLaunch).Contains(rows[^1]));
            vm.MoveQuickLaunchUpCommand.Execute(rows[^1]);
            Assert.AreEqual(rows[^1], QuickOpenMenuPolicy.Select(SettingsManager.Current.QuickLaunch)[^1]);
            Assert.AreEqual(rows.Length, vm.QuickLaunchEntries.Count);
        });
    }

    [STATestMethod]
    public void Bug176_SearchSkipsDisabledActionsAndOffersBrowseForShortLists()
    {
        var browse = new Button { Content = Translations.Get("Media.QuickLaunch.Browse") };
        var panel = new StackPanel { Children = { browse } };
        var group = new SettingsGroup { Content = panel };
        var hit = SettingsSearchPolicy.Search("上移启动项", SettingsSearchIndex.Entries).First();
        Assert.AreEqual("Media.QuickLaunch.MoveUp", hit.TargetKey);
        var empty = SettingsSearchLocator.Locate(group, hit);
        Assert.AreSame(browse, empty.Focus);
        Assert.AreEqual(Translations.Get("Media.QuickLaunch.NeedsTwo"), empty.Notice);
        Button Action(string id) => new()
        {
            ToolTip = hit.Title,
            CommandParameter = new QuickLaunchEntry(id, id, QuickLaunchTargetKind.Executable, "C:/Test/" + id + ".exe")
        };
        var first = Action("a");
        first.IsEnabled = false;
        panel.Children.Add(first);
        var second = Action("b");
        panel.Children.Add(second);
        group.Measure(new Size(440, 480));
        group.Arrange(new Rect(0, 0, 440, 480));
        var result = SettingsSearchLocator.Locate(group, hit);
        Assert.AreSame(second, result.Focus);
        Assert.IsNull(result.Notice);
        Assert.IsFalse(first.IsEnabled);

        var remove = Action("a");
        remove.ToolTip = Translations.Get("Media.QuickLaunch.Remove");
        panel.Children.Clear();
        panel.Children.Add(browse);
        panel.Children.Add(remove);
        group.Measure(new Size(440, 480));
        group.Arrange(new Rect(0, 0, 440, 480));
        var generic = SettingsSearchPolicy.Search("启动项排序", SettingsSearchIndex.Entries).First();
        Assert.AreSame(browse, SettingsSearchLocator.Locate(group, generic).Focus);
        var deletion = SettingsSearchPolicy.Search("删除启动项", SettingsSearchIndex.Entries).First();
        Assert.AreSame(remove, SettingsSearchLocator.Locate(group, deletion).Focus);
    }

    [TestMethod]
    public void Bug176_TabStopsAndScreenReaderNamesBelongToTheActions()
    {
        var page = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Pages/ExtraFeaturesPage.xaml"));
        var group = page.Descendants().Single(node =>
            (string?)node.Attribute("Header") == "{DynamicResource Loc.Common.Group.QuickLaunch}");
        var items = group.Descendants().Single(node =>
            (string?)node.Attribute("ItemsSource") == "{Binding ViewModel.QuickLaunchEntries}");
        Assert.AreEqual("False", (string?)items.Attribute("Focusable"));
        Assert.IsNotNull(items.Attribute("ButtonBase.Click"));
        Assert.IsTrue(group.Descendants().Where(node => node.Name.LocalName == "SettingsRow")
            .All(row => (string?)row.Attribute("Focusable") == "False"));
        var buttons = items.Descendants().Where(node => node.Name.LocalName == "Button").ToArray();
        Assert.AreEqual(3, buttons.Length);
        Assert.IsTrue(buttons.All(button => (string?)button.Attribute("Style") == "{StaticResource QuickLaunchAction}"));
        var name = items.Descendants().Single(node => (string?)node.Attribute("Property") == "AutomationProperties.Name");
        CollectionAssert.AreEquivalent(new[] { "ToolTip", "DisplayName" },
            name.Descendants().Attributes("Path").Select(x => x.Value).ToArray());
        Assert.IsTrue(items.Descendants().Any(node => (string?)node.Attribute("Property") == "AutomationProperties.HelpText"
            && (string?)node.Attribute("Value") == "{Binding Target}"));
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug369_IdenticalRestoredRowsDoNotReviveRetiredButtons(bool background)
    {
        var a = new QuickLaunchEntry("a", "A", QuickLaunchTargetKind.Executable, "C:/Test/a.exe");
        var b = a with { Id = "b", Target = "C:/Test/b.exe" };
        var c = a with { Id = "c", Target = "C:/Test/c.exe" };
        SettingsManager.SetQuickLaunchSettings(QuickLaunchSettings.Default);
        WithQuickLaunchPage(vm =>
        {
            SettingsManager.SetQuickLaunchSettings(new([a, b, c]));
            var old = vm.QuickLaunchEntries[0];
            vm.MoveQuickLaunchDownCommand.Execute(a);
            vm.MoveQuickLaunchDownCommand.Execute(a);
            Assert.AreSame(old, vm.QuickLaunchEntries[2]);
            if (background)
            {
                Task.Run(() =>
                {
                    SettingsManager.SetQuickLaunchSettings(new([b, c]));
                    SettingsManager.SetQuickLaunchSettings(new([b, c, a]));
                }).GetAwaiter().GetResult();
            }
            else
            {
                vm.RemoveQuickLaunchCommand.Execute(old);
                SettingsManager.SetQuickLaunchSettings(new([b, c, a]));
            }
            var saved = SettingsManager.Current.QuickLaunch.Entries;
            Assert.IsFalse(vm.RemoveQuickLaunchCommand.CanExecute(old));
            vm.RemoveQuickLaunchCommand.Execute(old);
            vm.RemoveQuickLaunchCommand.Execute(a);
            vm.MoveQuickLaunchUpCommand.Execute(old);
            Assert.AreSame(saved, SettingsManager.Current.QuickLaunch.Entries);
            Assert.AreEqual(3, vm.QuickLaunchEntries.Count);
            var restored = vm.QuickLaunchEntries[2];
            Assert.AreNotSame(old, restored);
            DrainLaunchNotifications();
            Assert.AreSame(restored, vm.QuickLaunchEntries[2]);
            vm.MoveQuickLaunchUpCommand.Execute(restored);
            vm.MoveQuickLaunchUpCommand.Execute(restored);
            Assert.AreSame(restored, vm.QuickLaunchEntries[0]);
            Assert.IsTrue(vm.RemoveQuickLaunchCommand.CanExecute(restored));
        });
    }

    [STATestMethod]
    [DataRow("remove")]
    [DataRow("move")]
    [DataRow("add")]
    [DataRow("duplicate")]
    public void Bug369_AnExternalEditCannotBeReplacedByTheUnrefreshedList(string action)
    {
        Directory.CreateDirectory(_directory);
        var file = Path.Combine(_directory, "new.exe");
        File.WriteAllText(file, "");
        var a = new QuickLaunchEntry("a", "A", QuickLaunchTargetKind.Executable, "C:/Test/a.exe");
        var b = a with { Id = "b", Target = "C:/Test/b.exe" };
        var x = a with { Id = "x", Target = action == "duplicate" ? file : "C:/Test/x.exe" };
        SettingsManager.SetQuickLaunchSettings(new([a, b]));
        WithQuickLaunchPage(vm =>
        {
            var old = vm.QuickLaunchEntries[0];
            Task.Run(() => SettingsManager.SetQuickLaunchSettings(new([x, a]))).GetAwaiter().GetResult();
            var saved = SettingsManager.Current.QuickLaunch.Entries;
            if (action == "remove") vm.RemoveQuickLaunchCommand.Execute(old);
            else if (action == "move") vm.MoveQuickLaunchDownCommand.Execute(old);
            else vm.AddQuickLaunchFile(file);
            if (action != "add") Assert.AreSame(saved, SettingsManager.Current.QuickLaunch.Entries);
            var expected = action == "add" ? new[] { x.Target, a.Target, file } : [x.Target, a.Target];
            CollectionAssert.AreEqual(expected, vm.QuickLaunchEntries.Select(row => row.Target).ToArray());
            DrainLaunchNotifications();
            CollectionAssert.AreEqual(expected, SettingsManager.Current.QuickLaunch.Entries!.Select(row => row.Target).ToArray());
            var live = vm.QuickLaunchEntries[0];
            SettingsManager.Replace(SettingsManager.Current.Clone(), SettingsResetScope.Lyrics);
            Assert.AreSame(live, vm.QuickLaunchEntries[0]);
            Assert.IsTrue(vm.RemoveQuickLaunchCommand.CanExecute(live));
        });
    }

    private static void DrainLaunchNotifications() =>
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
            static () => { }, System.Windows.Threading.DispatcherPriority.Background);

    [STATestMethod]
    public void Bug454_DiagnosticsFollowTitleRecoveryOnlyWhileThePageIsOpen()
    {
        WithQuickLaunchPage(vm =>
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var media = (MediaSessionService)typeof(ExtraFeaturesViewModel).GetField("_mediaSessions", flags)!.GetValue(vm)!;
            void Publish(MediaSnapshot snapshot)
            {
                typeof(MediaSessionService).GetProperty(nameof(MediaSessionService.CurrentSnapshot))!.SetValue(media, snapshot);
                var changed = typeof(MediaSessionService).GetField("SnapshotChanged", flags)!.GetValue(media);
                (changed as EventHandler<MediaSnapshot>)?.Invoke(media, snapshot);
            }
            vm.RefreshMediaDiagnosticsCommand.Execute(null);
            var spotify = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "Spotify.exe", SourceName = "Spotify" };
            int updates = 0;
            vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(vm.DiagnosticStatusText)) updates++; };
            vm.WatchDiagnostics(true);
            vm.WatchDiagnostics(true);
            Publish(spotify with { Title = " " });
            Assert.AreEqual(Translations.Get("Media.Diagnostic.Status.Refreshed"), vm.DiagnosticStatusText);
            Publish(spotify with { Title = "A" });
            Assert.AreEqual(Translations.Format("Media.Diagnostic.Status.Receiving", "Spotify"), vm.DiagnosticStatusText);
            Publish(spotify with { Title = "B" });
            Assert.AreEqual(2, updates);
            vm.WatchDiagnostics(false);
            Publish(MediaSnapshot.Disconnected);
            Assert.AreEqual(2, updates);
        });
    }

    private static void WithQuickLaunchPage(Action<ExtraFeaturesViewModel> exercise)
    {
        // A disconnected stand-in keeps refresh commands away from running players and session APIs.
        var sessions = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(MediaSessionService).GetField("_lastDiscoveredSources", members)!
            .SetValue(sessions, Array.Empty<MediaSourceDescriptor>());
        typeof(MediaSessionService).GetField("_isDisposed", members)!.SetValue(sessions, true);
        using var localization = new LocalizationService();
        var vm = new ExtraFeaturesViewModel(sessions, new FakeDisplayMonitorService(), localization, null!);
        try
        {
            exercise(vm);
        }
        finally
        {
            SettingsManager.SettingsChanged -= typeof(ExtraFeaturesViewModel)
                .GetMethod("OnSettingsChanged", members)!.CreateDelegate<EventHandler<SettingsChangedEventArgs>>(vm);
        }
    }
}
