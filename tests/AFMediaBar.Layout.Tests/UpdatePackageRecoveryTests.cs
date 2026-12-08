using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Threading;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class UpdatePackageRecoveryTests
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "MelosUpdateTests", Guid.NewGuid().ToString("N"));
    private static readonly byte[] Package = [1, 2, 3, 4, 5];
    private static readonly string Digest = Convert.ToHexString(SHA256.HashData(Package));

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [STATestMethod]
    public void RetryRefreshesChangedHashAndCanRecoverACorruptReadyFile()
    {
        Directory.CreateDirectory(_directory);
        var manifestPath = Path.Combine(_directory, "latest.json");
        void WriteManifest(string digest) => File.WriteAllText(manifestPath, JsonSerializer.Serialize(new
        {
            product = "melos", version = "91.0", accelerators = Array.Empty<string>(),
            packages = new[] { new { url = "https://example.com/Melos-Setup-V91.exe", sha256 = digest } }
        }));
        WriteManifest(new string('a', 64));
        var previousOverride = Environment.GetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable);
        var previousSettings = SettingsManager.Current.Update;
        try
        {
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, manifestPath);
            var attempts = 0;
            using var client = new HttpClient(new Handler(_ =>
            {
                Interlocked.Increment(ref attempts);
                return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Package) });
            }));
            var store = new UpdatePackageStore(_directory);
            using var mutex = new InstallCoordinatorMutex();
            using var service = new UpdateService(new UpdateManifestClient(), new UpdatePackageDownloader(store, client,
                TimeSpan.FromSeconds(2)), store, new TestInstallation(_directory), mutex);
            var check = service.CheckAsync(manual: true);
            PumpUntil(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
            Assert.AreEqual(UpdatePhase.Available, service.CurrentState.Phase);
            service.StartDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Failed, service.CurrentState.Phase);
            Assert.IsNull(store.ReadPendingRecord());
            WriteManifest(Digest);
            service.StartDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
            Assert.AreEqual(2, attempts);

            var record = store.ReadPendingRecord()!;
            using (File.Open(record.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                service.RequestInstallAndExit();
                PumpUntil(() => !service.CurrentState.IsBusy);
                Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
                Assert.IsNotNull(service.CurrentState.FailureReason);
                Assert.AreEqual(record, store.ReadPendingRecord());
            }
            File.WriteAllBytes(record.Path, [9, 2, 3, 4, 5]);
            File.SetLastWriteTimeUtc(record.Path, record.ModifiedUtc.UtcDateTime);
            service.RequestInstallAndExit();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Failed, service.CurrentState.Phase);
            Assert.IsFalse(File.Exists(record.Path));
            Assert.IsNull(store.ReadPendingRecord());

            // An unavailable manifest must not trigger a transfer using stale metadata.
            File.Delete(manifestPath);
            service.StartDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Failed, service.CurrentState.Phase);
            Assert.IsNull(service.CurrentState.Manifest);
            Assert.AreEqual(UpdatePrimaryAction.Check, UpdatePresentationPolicy.ResolvePrimaryAction(service.CurrentState));
            Assert.AreEqual(2, attempts);

            WriteManifest(Digest);
            var recheck = service.CheckAsync(manual: true);
            PumpUntil(() => recheck.IsCompleted);
            recheck.GetAwaiter().GetResult();
            Assert.AreEqual(UpdatePhase.Available, service.CurrentState.Phase);
            Assert.AreEqual(UpdatePrimaryAction.Download, UpdatePresentationPolicy.ResolvePrimaryAction(service.CurrentState));
            Assert.AreEqual(2, attempts, "Checking must not start a new download without user input.");

            service.StartDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
            Assert.AreEqual(3, attempts);

            // The fixture matches its digest but has no executable image. CreateProcess must fail.
            service.RequestInstallAndExit();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
            Assert.IsNotNull(service.CurrentState.FailureReason);
            Assert.IsTrue(store.ReadPendingRecord()!.InstallAttempted);
            using var next = new UpdateService(new UpdateManifestClient(), new UpdatePackageDownloader(store),
                store, new TestInstallation(_directory), mutex);
            Assert.IsFalse(next.TryLaunchPendingInstallOnStartupAsync().GetAwaiter().GetResult());
            Assert.AreEqual(UpdatePhase.Idle, next.CurrentState.Phase);
        }
        finally
        {
            SettingsManager.Current.Update = previousSettings;
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, previousOverride);
        }
    }

    [STATestMethod]
    public void CancelDuringRetryRefreshKeepsNextDownloadBehindAFreshManifest()
    {
        var savedOverride = Environment.GetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable);
        var savedSettings = SettingsManager.Current.Update;
        try
        {
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, "https://example.com/latest.json");
            var manifestRequests = 0;
            var packageRequests = 0;
            var releaseFreshManifest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var manifests = new HttpClient(new Handler(async token =>
            {
                var request = Interlocked.Increment(ref manifestRequests);
                if (request == 2)
                    await Task.Delay(Timeout.Infinite, token);
                if (request >= 3)
                    await releaseFreshManifest.Task.WaitAsync(token);

                var json = JsonSerializer.Serialize(new
                {
                    product = "melos", version = "91.0", accelerators = Array.Empty<string>(),
                    packages = new[] { new { url = "https://example.com/Melos-Setup-V91.exe",
                        sha256 = request == 1 ? new string('a', 64) : Digest } }
                });
                return new HttpResponseMessage { Content = new StringContent(json) };
            }));
            using var packages = new HttpClient(new Handler(_ =>
            {
                Interlocked.Increment(ref packageRequests);
                return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Package) });
            }));
            var store = new UpdatePackageStore(_directory);
            using var mutex = new InstallCoordinatorMutex();
            using var service = new UpdateService(new UpdateManifestClient(manifests),
                new UpdatePackageDownloader(store, packages, TimeSpan.FromSeconds(2)), store, new TestInstallation(_directory), mutex);

            var check = service.CheckAsync(manual: true);
            PumpUntil(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
            Assert.AreEqual(UpdatePhase.Available, service.CurrentState.Phase);
            service.StartDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            var failed = service.CurrentState;
            Assert.AreEqual(UpdatePhase.Failed, failed.Phase);
            Assert.IsNotNull(failed.FailureReason);
            Assert.AreEqual(1, Volatile.Read(ref packageRequests));
            Assert.IsNull(store.ReadPendingRecord());

            service.StartDownload();
            PumpUntil(() => Volatile.Read(ref manifestRequests) == 2);
            service.CancelDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Failed, service.CurrentState.Phase);
            Assert.AreEqual(failed.FailureReason, service.CurrentState.FailureReason);
            Assert.AreEqual(UpdatePrimaryAction.Download, UpdatePresentationPolicy.ResolvePrimaryAction(service.CurrentState));
            Assert.AreEqual(1, Volatile.Read(ref packageRequests));

            service.StartDownload();
            PumpUntil(() => Volatile.Read(ref manifestRequests) == 3 || !service.CurrentState.IsBusy);
            Assert.AreEqual(3, Volatile.Read(ref manifestRequests));
            Assert.AreEqual(1, Volatile.Read(ref packageRequests), "No transfer before the fresh manifest arrives.");
            releaseFreshManifest.SetResult();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
            Assert.AreEqual(2, Volatile.Read(ref packageRequests));
            var record = store.ReadPendingRecord();
            Assert.IsNotNull(record);
            CollectionAssert.AreEqual(Package, File.ReadAllBytes(record.Path));
        }
        finally
        {
            SettingsManager.Current.Update = savedSettings;
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, savedOverride);
        }
    }

    [STATestMethod]
    public void DuplicateRunningAtStartupDefersInstallAndLeavesManualRetryAvailable()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "Melos-Setup-V91.exe");
        File.WriteAllBytes(path, Package);
        var store = new UpdatePackageStore(_directory);
        store.WritePendingRecord(new UpdatePendingFileRecord(
            path, "91.0", Digest, Package.Length, File.GetLastWriteTimeUtc(path)));

        var previousSettings = SettingsManager.Current.Update;
        try
        {
            SettingsManager.Current.Update = UpdateSettings.Default with { AutoCheckEnabled = false };
            using var mutex = new InstallCoordinatorMutex();
            using var service = new UpdateService(new UpdateManifestClient(), new UpdatePackageDownloader(store), store,
                new TestInstallation(_directory, hasDuplicate: true), mutex);

            Assert.IsFalse(service.TryLaunchPendingInstallOnStartupAsync().GetAwaiter().GetResult());
            Assert.IsFalse(store.ReadPendingRecord()!.InstallAttempted);
            service.Start();
            Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
            Assert.IsTrue(UpdatePresentationPolicy.CanInstallNow(service.CurrentState));

            service.RequestInstallAndExit();
            PumpUntil(() => !service.CurrentState.IsBusy);

            // The hash matches, but this fixture is not an executable. A start failure proves the manual path
            // reached Setup instead of being blocked by the other running copy.
            Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
            Assert.IsNotNull(service.CurrentState.FailureReason);
            Assert.IsTrue(store.ReadPendingRecord()!.InstallAttempted);
        }
        finally
        {
            SettingsManager.Current.Update = previousSettings;
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task StalledHeadersOrBodyFailWithoutCancellingTheUserAttempt(bool headers)
    {
        using var client = new HttpClient(new Handler(async token =>
        {
            if (headers)
                await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage { Content = new StreamContent(new SlowStream(stall: true)) };
        }));
        var outcome = await DownloadAsync(client, TimeSpan.FromMilliseconds(100));
        Assert.IsFalse(outcome.Canceled);
        Assert.IsFalse(outcome.Succeeded);
        Assert.IsNotNull(outcome.FailureReason);
        Assert.AreEqual(0, Directory.GetFiles(_directory).Length);
    }

    [TestMethod]
    public async Task SlowTransferCanOutlastTimeoutWhenEachReadMakesProgress()
    {
        using var client = new HttpClient(new Handler(_ => Task.FromResult(
            new HttpResponseMessage { Content = new StreamContent(new SlowStream(stall: false)) })));
        var outcome = await DownloadAsync(client, TimeSpan.FromMilliseconds(400));
        Assert.IsTrue(outcome.Succeeded, outcome.FailureReason);
        CollectionAssert.AreEqual(Package, File.ReadAllBytes(outcome.FilePath!));
    }

    private Task<UpdateDownloadOutcome> DownloadAsync(HttpClient client, TimeSpan timeout)
    {
        var store = new UpdatePackageStore(_directory);
        var asset = new UpdatePackageAsset("https://example.com/Melos-Setup.exe", Package.Length, Digest);
        return new UpdatePackageDownloader(store, client, timeout).DownloadAsync(
            new UpdateDownloadSource(asset.Url, "example.com", false), asset, "91.0", null, CancellationToken.None);
    }

    private static void PumpUntil(Func<bool> finished)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!finished() && DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Normal,
                (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
        Assert.IsTrue(finished(), "The updater did not leave its busy state.");
    }

    private sealed class TestInstallation(string directory, bool hasDuplicate = false) : InstalledApplicationProbe
    {
        public override InstalledApplicationInfo Probe() => new(true, false, directory, "1.0", null);
        internal override bool HasOtherInstanceInCurrentInstallation() => hasDuplicate;
    }

    private sealed class Handler(Func<CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(cancellationToken);
    }

    private sealed class SlowStream(bool stall) : MemoryStream(Package)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            await Task.Delay(stall ? Timeout.Infinite : 120, token);
            return await base.ReadAsync(buffer[..1], token);
        }
    }
}
