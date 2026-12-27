using System.Net.Http;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class UpdatePackageRecoveryTests
{
    private sealed class PortableProbe : InstalledApplicationProbe
    {
        public override InstalledApplicationInfo Probe() => InstalledApplicationInfo.NotInstalled;
        internal override bool HasOtherInstanceInCurrentInstallation() => false;
    }

    [STATestMethod]
    [DataRow(false, false, false)]
    [DataRow(true, false, false)]
    [DataRow(true, false, true)]
    [DataRow(false, true, false)]
    [DataRow(true, true, false)]
    public void Bug389_ProfileOverrideRestrictsOnlyTheDefaultUpdateStore(bool installed, bool explicitStore, bool recover)
    {
        const string profile = SettingsPersistenceService.DataDirectoryEnvironmentVariable;
        var oldProfile = Environment.GetEnvironmentVariable(profile);
        var previous = SettingsManager.Current.Clone();
        var defaults = SettingsManager.UserDefaults;
        try
        {
            Environment.SetEnvironmentVariable(profile, _directory);
            var manifest = File.ReadAllText(WriteManifest());
            var folder = Path.Combine(_directory, "updates", "melos");
            var store = explicitStore ? new UpdatePackageStore(folder) : new UpdatePackageStore();
            using var prefs = new SettingsPersistenceService();
            Assert.AreEqual(folder, store.DirectoryPath);
            Assert.AreEqual(Path.Combine(_directory, "settings.json"), prefs.SettingsPath);
            if (recover) File.WriteAllText(prefs.SettingsPath, "{bad");
            else prefs.Initialize();
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "Melos-Setup-V91.exe");
            File.WriteAllBytes(path, Package);
            store.WritePendingRecord(new(path, "91.0", Digest, Package.Length, File.GetLastWriteTimeUtc(path)));
            if (recover) prefs.Initialize();
            Assert.AreEqual(recover ? SettingsRecoverySource.Defaults : SettingsRecoverySource.None, prefs.RecoverySource);

            int starts = 0, requests = 0, restarts = 0;
            using var http = new HttpClient(new Handler(_ =>
            {
                Interlocked.Increment(ref requests);
                return Task.FromResult(new HttpResponseMessage { Content = new StringContent(manifest) });
            }));
            using var mutex = new InstallCoordinatorMutex();
            using var service = new UpdateService(new UpdateManifestClient(() => "https://example.invalid/latest.json", http),
                new UpdatePackageDownloader(store, http, TimeSpan.FromSeconds(2)), store,
                installed ? new TestInstallation(_directory) : new PortableProbe(), mutex, prefs)
            {
                StartSetup = (_, _) => { Interlocked.Increment(ref starts); return Task.CompletedTask; }
            };
            service.RestartRequested += (_, _) => restarts++;
            if (!explicitStore)
            {
                var startup = service.TryLaunchPendingInstallOnStartupAsync();
                PumpUntil(() => startup.IsCompleted);
                Assert.IsFalse(startup.GetAwaiter().GetResult());
                var automatic = service.CheckAsync(manual: false);
                PumpUntil(() => automatic.IsCompleted);
                automatic.GetAwaiter().GetResult();
                Assert.AreEqual(0, requests);
            }
            using var localization = new LocalizationService();
            var about = new AboutViewModel(service, localization);
            Assert.AreEqual(explicitStore, about.CanAutoCheck);
            if (!explicitStore)
            {
                var preference = SettingsManager.Current.Update.AutoCheckEnabled;
                about.AutoCheckEnabled = !preference;
                Assert.IsFalse(about.AutoCheckEnabled);
                Assert.IsFalse(about.ShowPortableGuide);
                Assert.AreEqual(preference, SettingsManager.Current.Update.AutoCheckEnabled);
            }
            service.Start();
            var check = service.CheckAsync(manual: true);
            PumpUntil(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
            Assert.AreEqual(explicitStore ? UpdatePhase.Ready : UpdatePhase.ManualOnly, service.CurrentState.Phase);
            if (!explicitStore)
            {
                service.SkipCurrentVersion();
                Assert.AreEqual(UpdatePhase.Skipped, service.CurrentState.Phase);
                SettingsManager.SetUpdateSettings(SettingsManager.Current.Update with { SkippedVersion = null });
                Assert.AreEqual(UpdatePrimaryAction.OpenDownloadPage, UpdatePresentationPolicy.ResolvePrimaryAction(service.CurrentState));
                service.StartDownload();
                PumpUntil(() => !service.CurrentState.IsBusy);
            }
            service.RequestInstallAndExit();
            PumpUntil(() => restarts > 0 || !service.CurrentState.IsBusy);
            Assert.AreEqual(1, requests);
            Assert.AreEqual(explicitStore ? 1 : 0, starts);
            Assert.AreEqual(starts, restarts);
        }
        finally
        {
            Environment.SetEnvironmentVariable(profile, oldProfile);
            SettingsManager.SetUserDefaults(defaults);
            SettingsManager.Replace(previous);
        }
    }
}
