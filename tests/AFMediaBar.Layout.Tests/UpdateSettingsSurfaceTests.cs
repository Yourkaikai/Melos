using System.Windows.Threading;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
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
            about.AutoCheckEnabled = false;
            Assert.IsFalse(SettingsManager.Current.Update.AutoCheckEnabled);
            RunOnDispatcher(about.RunUpdateActionCommand.ExecuteAsync(null));
            Assert.AreEqual(UpdatePhase.Failed, updates.CurrentState.Phase);
            Assert.AreEqual(Translations.Get("Update.Action.RetryCheck"), about.UpdateActionText);

            File.WriteAllText(manifest, """{"product":"melos","version":"0.0.0"}""");
            RunOnDispatcher(about.RunUpdateActionCommand.ExecuteAsync(null));
            Assert.AreEqual(UpdatePhase.UpToDate, updates.CurrentState.Phase);
            StringAssert.Contains(about.UpdateStatus, UpdateVersionPolicy.FormatDisplay(updates.CurrentVersion));

            about.Deactivate();
            File.Delete(manifest);
            RunOnDispatcher(updates.CheckAsync(manual: true));
            Assert.AreEqual(Translations.Get("Update.Tray.Check"), about.UpdateActionText);
            about.Activate();
            Assert.AreEqual(Translations.Get("Update.Action.RetryCheck"), about.UpdateActionText);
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
        Assert.AreEqual(Translations.Get("Update.Group"), hit.Title);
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
