using System.Net;
using System.Net.Http;
using System.Text.Json;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class UpdatePackageRecoveryTests
{
    // PR #7 / #8. Keep the package URL constant and serve all data in memory.
    [STATestMethod]
    [DataRow("replaced", UpdatePhase.Ready, 2)]
    [DataRow("unchanged", UpdatePhase.Failed, 2)]
    [DataRow("cancel", UpdatePhase.Ready, 2)]
    [DataRow("offline", UpdatePhase.Failed, 1)]
    [DataRow("invalid", UpdatePhase.Failed, 1)]
    [DataRow("different", UpdatePhase.Available, 1)]
    [DataRow("manual", UpdatePhase.ManualOnly, 1)]
    [DataRow("withdrawn", UpdatePhase.UpToDate, 1)]
    public void Bug1428_RetryNeedsAFreshTrustedManifestAndConsentForAnotherRelease(
        string scenario, UpdatePhase expected, int packageRequests)
    {
        var previous = SettingsManager.Current.Update;
        int reads = 0, transfers = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var manifests = new HttpClient(new Handler(async token =>
            {
                int read = Interlocked.Increment(ref reads);
                if (scenario == "cancel" && read == 2) await Task.Delay(Timeout.Infinite, token);
                if (scenario == "cancel" && read == 3) await release.Task.WaitAsync(token);
                if (read > 1 && scenario == "offline") return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                if (read > 1 && scenario == "invalid") return new HttpResponseMessage { Content = new StringContent("{") };
                string version = read == 1 ? "91.0" : scenario switch
                {
                    "different" => "92.0", "withdrawn" => "0.1", _ => "91.0"
                };
                var asset = new
                {
                    url = "https://example.com/Melos-Setup-V91.exe", size = Package.Length,
                    sha256 = read == 1 || scenario == "unchanged" ? new string('a', 64) : Digest
                };
                string json = JsonSerializer.Serialize(new
                {
                    product = "melos", version, accelerators = Array.Empty<string>(),
                    packages = read > 1 && scenario == "manual" ? [] : new[] { asset }
                });
                return new HttpResponseMessage { Content = new StringContent(json) };
            }));
            using var packages = new HttpClient(new Handler(_ =>
            {
                Interlocked.Increment(ref transfers);
                return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Package) });
            }));
            var store = new UpdatePackageStore(_directory);
            using var mutex = new InstallCoordinatorMutex();
            using var service = new UpdateService(new UpdateManifestClient(() => "https://example.com/latest.json", manifests),
                new UpdatePackageDownloader(store, packages, TimeSpan.FromSeconds(2)), store, new TestInstallation(_directory), mutex);
            var check = service.CheckAsync(manual: true);
            PumpUntil(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
            service.StartDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            var failed = service.CurrentState;
            Assert.AreEqual(UpdatePhase.Failed, failed.Phase);
            Assert.IsNull(store.ReadPendingRecord());
            Assert.AreEqual(1, transfers);
            service.StartDownload();
            if (scenario == "cancel")
            {
                PumpUntil(() => reads == 2 || !service.CurrentState.IsBusy);
                Assert.AreEqual(2, reads);
                service.CancelDownload();
                PumpUntil(() => !service.CurrentState.IsBusy);
                Assert.AreEqual(failed, service.CurrentState);
                Assert.AreEqual(1, transfers);
                service.StartDownload();
                PumpUntil(() => reads == 3 || !service.CurrentState.IsBusy);
                Assert.AreEqual(3, reads);
                Assert.AreEqual(1, transfers);
                service.StartDownload();
                release.SetResult();
            }
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(scenario == "cancel" ? 3 : 2, reads);
            Assert.AreEqual(packageRequests, transfers);
            Assert.AreEqual(expected, service.CurrentState.Phase);
            if (scenario is "offline" or "invalid")
            {
                Assert.IsNull(service.CurrentState.Manifest);
                Assert.AreEqual(UpdatePrimaryAction.Check, UpdatePresentationPolicy.ResolvePrimaryAction(service.CurrentState));
                service.StartDownload();
                Assert.IsFalse(service.CurrentState.IsBusy);
                Assert.AreEqual(1, transfers);
            }
            if (scenario == "different") Assert.AreEqual("92.0", service.CurrentState.AvailableVersion);
            if (expected == UpdatePhase.Ready) Assert.AreEqual(Digest, store.ReadPendingRecord()?.Sha256, true);
            else Assert.IsNull(store.ReadPendingRecord());
        }
        finally
        {
            release.TrySetResult();
            SettingsManager.Current.Update = previous;
        }
    }
}
