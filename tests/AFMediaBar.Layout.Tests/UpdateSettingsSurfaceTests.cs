using System.Windows.Threading;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class UpdateSettingsSurfaceTests
{
    [TestMethod]
    public void Bug830_RetainedErrorsAndSourceNamesFollowCurrentLanguage()
    {
        var original = Translations.ActiveLanguage;
        try
        {
            Translations.SetActiveLanguage(LocalizationLanguage.SimplifiedChinese);
            var parsed = UpdateManifestParser.Parse("""{"product":"melos","version":"not-a-version"}""", "melos");
            var failed = UpdateState.Initial("1.0.0") with { Phase = UpdatePhase.Failed, FailureDetail = parsed.FailureDetail };
            var download = UpdateDownloadOutcome.Failure(new UpdateFailure("Update.Reason.DownloadHttp", 502), null);
            var http = failed with { FailureDetail = download.FailureDetail };
            foreach (var (language, browser, drive) in new[]
            {
                (LocalizationLanguage.TraditionalChinese, "QQ 瀏覽器", "夸克網盤"),
                (LocalizationLanguage.English, "QQ Browser", "Quark Cloud Drive")
            })
            {
                Translations.SetActiveLanguage(language);
                StringAssert.Contains(UpdatePresentationPolicy.ResolveStatusText(failed, null, DateTimeOffset.UtcNow),
                    Translations.Format("Update.Reason.ManifestVersionUnparsable", "not-a-version"));
                StringAssert.Contains(UpdatePresentationPolicy.ResolveStatusText(http, null, DateTimeOffset.UtcNow),
                    Translations.Format("Update.Reason.DownloadHttp", 502));
                Assert.AreEqual(browser, MediaSourceNameFormatter.GetDisplayName("QQBrowser.exe", "Unknown"));
                Assert.AreEqual(drive, MediaSourceNameFormatter.GetDisplayName("QuarkCloudDrive", "Unknown"));
                Assert.IsNull((http with { FailureReason = null }).FailureReason);
            }
        }
        finally { Translations.SetActiveLanguage(original); }
    }

    [STATestMethod]
    public void ProductionAboutCommandCanRetryAndReopenWithTheCurrentResult()
    {
        using var scope = App.Services.CreateScope();
        var updates = scope.ServiceProvider.GetRequiredService<UpdateService>();
        var about = scope.ServiceProvider.GetRequiredService<AboutViewModel>();
        var previousSettings = SettingsManager.Current.Update;
        var previousEndpoint = Environment.GetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable);
        var manifest = Path.Combine(Path.GetTempPath(), $"melos-about-{Guid.NewGuid():N}.json");
        try
        {
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, manifest);
            about.Activate();
            // An isolated preview suppresses automatic checks without overwriting the saved preference.
            Assert.AreEqual(about.HistoryVersions.First(), about.SelectedVersion);
            about.SelectedVersion = "V2.0.19";
            var offlineNotes = about.SelectedVersionChanges;
            Assert.IsTrue(offlineNotes.Count > 0);
            var isolated = SettingsPersistenceService.HasIsolatedDataDirectoryOverride;
            SettingsManager.SetUpdateSettings(previousSettings with { AutoCheckEnabled = true });
            Assert.AreEqual(!isolated, about.CanAutoCheck);
            Assert.AreEqual(!isolated, about.AutoCheckEnabled);
            about.AutoCheckEnabled = false;
            Assert.IsFalse(about.AutoCheckEnabled);
            Assert.AreEqual(isolated, SettingsManager.Current.Update.AutoCheckEnabled);
            RunOnDispatcher(about.RunUpdateActionCommand.ExecuteAsync(null));
            Assert.AreEqual(UpdatePhase.Failed, updates.CurrentState.Phase);
            Assert.AreEqual(Translations.Get("Update.Action.RetryCheck"), about.UpdateActionText);

            File.WriteAllText(manifest, """{"product":"melos","version":"0.0.0"}""");
            RunOnDispatcher(about.RunUpdateActionCommand.ExecuteAsync(null));
            Assert.AreEqual(UpdatePhase.UpToDate, updates.CurrentState.Phase);
            Assert.IsFalse(about.ShowUpdateHighlights);
            Assert.AreSame(offlineNotes, about.SelectedVersionChanges);
            StringAssert.Contains(about.UpdateStatus, UpdateVersionPolicy.FormatDisplay(updates.CurrentVersion));

            about.Deactivate();
            File.Delete(manifest);
            RunOnDispatcher(updates.CheckAsync(manual: true));
            Assert.AreEqual(Translations.Get("Update.Tray.Check"), about.UpdateActionText);
            about.Activate();
            Assert.AreEqual(Translations.Get("Update.Action.RetryCheck"), about.UpdateActionText);
            Assert.AreEqual("V2.0.19", about.SelectedVersion);
            CollectionAssert.AreEqual(offlineNotes.ToArray(), about.SelectedVersionChanges.ToArray());
        }
        finally
        {
            about.Deactivate();
            SettingsManager.Current.Update = previousSettings;
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, previousEndpoint);
            File.Delete(manifest);
        }
    }

    [TestMethod]
    public void BundledChangelogsCoverTheSameReleasesInDescendingOrder()
    {
        var chinese = UpdateHistory.Load(LocalizationLanguage.SimplifiedChinese);
        var traditional = UpdateHistory.Load(LocalizationLanguage.TraditionalChinese);
        var english = UpdateHistory.Load(LocalizationLanguage.English);
        var versions = chinese.Keys.ToArray();
        CollectionAssert.AreEqual(versions, english.Keys.ToArray());
        CollectionAssert.AreEqual(versions, traditional.Keys.ToArray());
        Assert.IsTrue(versions.Length >= 27);
        Assert.AreEqual("V1.0", versions.Last());
        for (int i = 1; i < versions.Length; i++)
            Assert.IsTrue(UpdateVersionPolicy.IsUpdateAvailable(versions[i], versions[i - 1]));
        foreach (var entry in chinese.Concat(english).Concat(traditional))
        {
            Assert.IsTrue(entry.Value.Count > 0, entry.Key);
            foreach (var item in entry.Value)
                Assert.IsFalse(string.IsNullOrWhiteSpace(item) || item.Contains("**") || item.Contains("]("), item);
        }

        StringAssert.Contains(chinese["V2.0.20"][0], "星尘");
        StringAssert.Contains(english["V2.0.20"][0], "Stardust");
        StringAssert.Contains(traditional["V2.0.20"][0], "星塵");
    }

    [DataTestMethod]
    [DataRow("更新日志")]
    [DataRow("歷史版本")]
    [DataRow("changelog")]
    public void SettingsSearchCanOpenTheOfflineHistory(string query)
    {
        var hit = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Entries).First();
        Assert.AreEqual(SettingsPageKey.About, hit.Page);
        Assert.AreEqual("Update.History.Title", hit.TargetKey);
    }

    [TestMethod]
    public void PortableAndBlockedInstalledCopiesOfferTheApplicableNextStep()
    {
        var ready = UpdateState.Initial("1.1") with { Phase = UpdatePhase.Ready };
        var portable = ready with { InstallBlockedReason = UpdateInstallPlanPolicy.PortableBlockedReason };
        Assert.AreEqual(UpdatePrimaryAction.OpenInstallWizard, UpdatePresentationPolicy.ResolvePrimaryAction(portable));
        Assert.AreEqual(Translations.Get("Update.Action.OpenInstallWizard"), UpdatePresentationPolicy.ResolvePrimaryActionText(portable));

        var blocked = ready with { InstallBlockedReason = UpdateInstallPlanPolicy.OtherInstancesBlockedReason };
        Assert.AreEqual(UpdatePrimaryAction.InstallAndRestart, UpdatePresentationPolicy.ResolvePrimaryAction(blocked));
        Assert.AreEqual(Translations.Get("Update.Action.RetryInstall"), UpdatePresentationPolicy.ResolvePrimaryActionText(blocked));

        var failed = ready with { FailureReason = Translations.Get("Update.Reason.InstallerStartFailed") };
        Assert.AreEqual(failed.FailureReason, UpdatePresentationPolicy.ResolveStatusText(failed, null, DateTimeOffset.UtcNow));
        Assert.AreEqual(Translations.Get("Update.Action.RetryInstall"), UpdatePresentationPolicy.ResolvePrimaryActionText(failed));

        var hit = SettingsSearchPolicy.Search("检查更新", SettingsSearchIndex.Entries).First();
        Assert.AreEqual(SettingsPageKey.About, hit.Page);
        Assert.AreEqual("Update.Group", hit.GroupKey);
        Assert.AreEqual("Update.Status.Title", hit.TargetKey);
    }

    private static void RunOnDispatcher(Task operation)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        void Stop() => frame.Continue = false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var registration = timeout.Token.Register(() => dispatcher.BeginInvoke(Stop));
        _ = operation.ContinueWith(_ => dispatcher.BeginInvoke(Stop, DispatcherPriority.ApplicationIdle), TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        Assert.IsTrue(operation.IsCompleted, "The update command did not complete on the UI dispatcher.");
        operation.GetAwaiter().GetResult();
    }
}
