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
public sealed partial class UpdatePackageRecoveryTests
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
    public void Bug453_CheckAndReuseNeverContactPackageHosts()
    {
        var manifest = WriteManifest();
        File.WriteAllText(manifest, JsonSerializer.Serialize(new
        {
            product = "melos", version = "91.0",
            packages = new[] { new { url = "https://github.com/example/project/releases/download/V91/setup.exe", sha256 = Digest } }
        }));
        var previousSettings = SettingsManager.Current.Update;
        try
        {
            var testEndpoint = manifest;
            int calls = 0;
            using var client = new HttpClient(new Handler(async token =>
            {
                Interlocked.Increment(ref calls);
                await Task.Delay(Timeout.Infinite, token);
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }));
            var store = new UpdatePackageStore(_directory);
            using var mutex = new InstallCoordinatorMutex();
            using var service = new UpdateService(new UpdateManifestClient(() => testEndpoint), new UpdatePackageDownloader(store, client,
                TimeSpan.FromSeconds(2)), store, new TestInstallation(_directory), mutex);
            var check = service.CheckAsync(manual: true);
            PumpUntil(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
            Assert.AreEqual(UpdatePhase.Available, service.CurrentState.Phase);
            Assert.AreEqual(0, calls);
            Assert.AreEqual(4, UpdateSourcePlanPolicy.BuildDownloadPlan(service.CurrentState.Manifest).Count);

            service.StartDownload();
            PumpUntil(() => Volatile.Read(ref calls) == 4);
            Assert.IsTrue(service.CurrentState.IsChoosingSource);
            service.CancelDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Available, service.CurrentState.Phase);
            Assert.IsNull(store.ReadPendingRecord());
            Assert.AreEqual(4, calls);

            // A previous instance completed a download while the update invitation was open.
            calls = 0;
            CreatePending(store);
            service.StartDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
            Assert.AreEqual(0, calls);
        }
        finally
        {
            SettingsManager.Current.Update = previousSettings;
        }
    }

    [STATestMethod]
    public void Bug490_FullscreenUsesTheLastVerifiedHostAndNeverLearnsFromABadCopy()
    {
        var path = WriteManifest();
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            product = "melos", version = "91.0",
            packages = new[] { new { url = "https://github.com/example/repo/releases/download/V91/setup.exe", sha256 = Digest } },
            accelerators = new[] { "https://bad.example/", "https://good.example/" }
        }));
        var saved = SettingsManager.Current.Update;
        try
        {
            var testEndpoint = path;
            SettingsManager.Current.Update = saved with { LastVerifiedDownloadHost = "bad.example" };
            var store = new UpdatePackageStore(_directory);
            using var mutex = new InstallCoordinatorMutex();
            var attempts = new List<string>();
            using var client = new HttpClient(new RouteHandler(request =>
            {
                var host = request.RequestUri!.Host;
                attempts.Add(host);
                return new HttpResponseMessage { Content = new ByteArrayContent(host == "good.example" ? Package : [0, 0, 0]) };
            }));
            using var service = new UpdateService(new UpdateManifestClient(() => testEndpoint),
                new UpdatePackageDownloader(store, client, TimeSpan.FromSeconds(2), () => true),
                store, new TestInstallation(_directory), mutex);
            var check = service.CheckAsync(true);
            PumpUntil(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
            Assert.AreEqual(0, attempts.Count);
            service.StartDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
            Assert.AreEqual("bad.example", attempts.First());
            Assert.AreEqual("good.example", attempts.Last());
            Assert.AreEqual(1, attempts.Count(h => h == "bad.example"));
            Assert.AreEqual("good.example", SettingsManager.Current.Update.LastVerifiedDownloadHost);
            var restored = JsonSerializer.Deserialize<UpdateSettings>(JsonSerializer.Serialize(SettingsManager.Current.Update));
            Assert.AreEqual("good.example", restored.Normalize().LastVerifiedDownloadHost);
            CollectionAssert.AreEqual(Package, File.ReadAllBytes(store.ReadPendingRecord()!.Path));
        }
        finally
        {
            SettingsManager.Current.Update = saved;
        }
    }

    private sealed class RouteHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    [STATestMethod]
    public void RetryAfterAllSourcesFailedDownloadsAgainAndCanRecoverACorruptReadyFile()
    {
        var manifestPath = WriteManifest();
        var previousSettings = SettingsManager.Current.Update;
        try
        {
            var testEndpoint = manifestPath;
            var attempts = 0;
            using var client = new HttpClient(new Handler(_ =>
                Interlocked.Increment(ref attempts) == 1
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))
                    : Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Package) })));
            var store = new UpdatePackageStore(_directory);
            using var mutex = new InstallCoordinatorMutex();
            using var service = new UpdateService(new UpdateManifestClient(() => testEndpoint), new UpdatePackageDownloader(store, client,
                TimeSpan.FromSeconds(2)), store, new TestInstallation(_directory), mutex);
            var check = service.CheckAsync(manual: true);
            PumpUntil(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
            Assert.AreEqual(UpdatePhase.Available, service.CurrentState.Phase);
            service.StartDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Failed, service.CurrentState.Phase);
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
            using var next = new UpdateService(new UpdateManifestClient(() => testEndpoint), new UpdatePackageDownloader(store),
                store, new TestInstallation(_directory), mutex);
            Assert.IsFalse(next.TryLaunchPendingInstallOnStartupAsync().GetAwaiter().GetResult());
            Assert.AreEqual(UpdatePhase.Idle, next.CurrentState.Phase);
        }
        finally
        {
            SettingsManager.Current.Update = previousSettings;
        }
    }

    [STATestMethod]
    public void LockedPendingRecordIsNotAnInstructionToPurgeTheInstaller_Bug123()
    {
        var store = new UpdatePackageStore(_directory);
        var pending = CreatePending(store);
        using var mutex = new InstallCoordinatorMutex();
        using var service = new UpdateService(new UpdateManifestClient(), new UpdatePackageDownloader(store),
            store, new TestInstallation(_directory), mutex);
        using (File.Open(store.PendingRecordPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.IsFalse(service.TryLaunchPendingInstallOnStartupAsync().GetAwaiter().GetResult());
            service.Start();
        }
        Assert.AreEqual(pending, store.ReadPendingRecord());
        CollectionAssert.AreEqual(Package, File.ReadAllBytes(pending.Path));
    }

    [TestMethod]
    [DataRow("91.0")]
    [DataRow("v91.0.0")]
    public async Task RecheckingACancelledInstallerCannotRearmAutomaticSetup_Bug123(string equivalentVersion)
    {
        var store = new UpdatePackageStore(_directory);
        var pending = CreatePending(store);
        var asset = new UpdatePackageAsset("https://example.com/Melos-Setup-V91.exe", Package.Length, Digest);
        var verified = await new UpdatePackageDownloader(store).VerifyAsync(
            pending.Path, asset, equivalentVersion, null, CancellationToken.None);
        Assert.IsTrue(verified.Succeeded);
        Assert.IsTrue(store.ReadPendingRecord()!.InstallAttempted);
    }

    [TestMethod]
    public async Task LockedInstallerDuringRecheckKeepsManualRetry_Bug123()
    {
        var store = new UpdatePackageStore(_directory);
        var pending = CreatePending(store);
        var asset = new UpdatePackageAsset("https://example.com/Melos-Setup-V91.exe", Package.Length, Digest);
        using (File.Open(pending.Path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var verified = await new UpdatePackageDownloader(store).VerifyAsync(
                pending.Path, asset, pending.Version, null, CancellationToken.None);
            Assert.IsFalse(verified.Succeeded);
        }
        Assert.AreEqual(pending, store.ReadPendingRecord());
        CollectionAssert.AreEqual(Package, File.ReadAllBytes(pending.Path));
    }

    [TestMethod]
    public async Task FailedRecordCommitKeepsPreviousPackageEvenWithAnIdenticalFileName_Bug123()
    {
        var store = new UpdatePackageStore(_directory);
        var pending = CreatePending(store);
        byte[] replacement = [8, 6, 4, 2];
        using var client = new HttpClient(new Handler(_ => Task.FromResult(
            new HttpResponseMessage { Content = new ByteArrayContent(replacement) })));
        var asset = new UpdatePackageAsset("https://example.com/Melos-Setup-V91.exe", replacement.Length,
            Convert.ToHexString(SHA256.HashData(replacement)));
        var source = new UpdateDownloadSource(asset.Url, "example.com", false);
        var downloader = new UpdatePackageDownloader(store, client, TimeSpan.FromSeconds(2));
        using (File.Open(store.PendingRecordPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = await downloader.DownloadAsync(source, asset, "92.0", null, CancellationToken.None);
            Assert.IsFalse(result.Succeeded);
        }
        Assert.AreEqual(pending, store.ReadPendingRecord());
        CollectionAssert.AreEqual(Package, File.ReadAllBytes(pending.Path));
        Assert.AreEqual(2, Directory.GetFiles(_directory).Length);
        var retry = await downloader.DownloadAsync(source, asset, "92.0", null, CancellationToken.None);
        Assert.IsTrue(retry.Succeeded);
        Assert.AreEqual("92.0", store.ReadPendingRecord()!.Version);
        Assert.IsFalse(store.ReadPendingRecord()!.InstallAttempted, "An unrelated package must have its own attempt state.");
        CollectionAssert.AreEqual(replacement, File.ReadAllBytes(retry.FilePath!));
    }

    [STATestMethod]
    public void Bug613_BadResponseEndsCheckingAndAllowsManualRetry()
    {
        var previousSettings = SettingsManager.Current.Update;
        try
        {
            var testEndpoint = "http://127.0.0.1/latest.json";
            var content = new StringContent("no manifest");
            content.Headers.ContentType!.CharSet = "bad-gateway-char-set";
            using var http = new HttpClient(new Handler(_ => Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = content })));
            var store = new UpdatePackageStore(_directory);
            using var mutex = new InstallCoordinatorMutex();
            using var service = new UpdateService(new UpdateManifestClient(() => testEndpoint, http), new UpdatePackageDownloader(store),
                store, new TestInstallation(_directory), mutex);
            var check = service.CheckAsync(manual: true);
            PumpUntil(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
            Assert.AreEqual(UpdatePhase.Failed, service.CurrentState.Phase);
            testEndpoint = WriteManifest();
            check = service.CheckAsync(manual: true);
            PumpUntil(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
            Assert.AreEqual(UpdatePhase.Available, service.CurrentState.Phase);
        }
        finally
        {
            SettingsManager.Current.Update = previousSettings;
        }
    }

    private string WriteManifest()
    {
        Directory.CreateDirectory(_directory);
        var manifestPath = Path.Combine(_directory, "latest.json");
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(new
        {
            product = "melos", version = "91.0", accelerators = Array.Empty<string>(),
            packages = new[] { new { url = "https://example.com/Melos-Setup-V91.exe", sha256 = Digest } }
        }));
        return manifestPath;
    }

    [STATestMethod]
    [DataRow("recheck")]
    [DataRow("corrupt-before-install")]
    [DataRow("missing-before-install")]
    public void RepairingTheSamePackageCannotRearmCancelledSetup_Bug123(string failure)
    {
        var store = new UpdatePackageStore(_directory);
        var pending = CreatePending(store);
        var previousSettings = SettingsManager.Current.Update;
        try
        {
            var testEndpoint = WriteManifest();
            SettingsManager.Current.Update = UpdateSettings.Default with { AutoCheckEnabled = false };
            var requests = 0;
            using var client = new HttpClient(new Handler(_ =>
            {
                Interlocked.Increment(ref requests);
                return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Package) });
            }));
            using var mutex = new InstallCoordinatorMutex();
            using var service = new UpdateService(new UpdateManifestClient(() => testEndpoint), new UpdatePackageDownloader(store, client,
                TimeSpan.FromSeconds(2)), store, new TestInstallation(_directory), mutex);

            if (failure == "recheck")
                File.WriteAllBytes(pending.Path, [9]);
            var check = service.CheckAsync(manual: true);
            PumpUntil(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
            if (failure != "recheck")
            {
                Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
                if (failure == "missing-before-install")
                    File.Delete(pending.Path);
                else
                    File.WriteAllBytes(pending.Path, [9]);
                service.RequestInstallAndExit();
                PumpUntil(() => !service.CurrentState.IsBusy);
                Assert.AreEqual(UpdatePhase.Failed, service.CurrentState.Phase);
                Assert.IsFalse(File.Exists(pending.Path));

                // A retained attempt is not a usable file. Starting again before the
                // redownload must neither offer it as Ready nor try to run it.
                var reopened = new UpdatePackageStore(_directory);
                using var restart = new UpdateService(new UpdateManifestClient(() => testEndpoint), new UpdatePackageDownloader(reopened),
                    reopened, new TestInstallation(_directory), mutex);
                Assert.IsFalse(restart.TryLaunchPendingInstallOnStartupAsync().GetAwaiter().GetResult());
                restart.Start();
                Assert.AreEqual(UpdatePhase.Idle, restart.CurrentState.Phase);
            }
            else
                Assert.AreEqual(UpdatePhase.Available, service.CurrentState.Phase);

            service.StartDownload();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
            Assert.AreEqual(1, requests);
            var repaired = new UpdatePackageStore(_directory).ReadPendingRecord()!;
            CollectionAssert.AreEqual(Package, File.ReadAllBytes(repaired.Path));
            Assert.IsTrue(repaired.InstallAttempted);
        }
        finally
        {
            SettingsManager.Current.Update = previousSettings;
        }
    }

    [STATestMethod]
    public void DelayedStartCannotDeleteAManualDownloadAtCommit_Bug123()
    {
        var previousSettings = SettingsManager.Current.Update;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var testEndpoint = WriteManifest();
            SettingsManager.Current.Update = UpdateSettings.Default with { AutoCheckEnabled = false };
            using var client = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage
            {
                Content = new StreamContent(new PauseAtCloseStream(closed, resume.Task))
            })));
            var store = new UpdatePackageStore(_directory);
            using var mutex = new InstallCoordinatorMutex();
            using var service = new UpdateService(new UpdateManifestClient(() => testEndpoint), new UpdatePackageDownloader(store, client,
                TimeSpan.FromSeconds(2)), store, new TestInstallation(_directory), mutex);
            var check = service.CheckAsync(manual: true);
            PumpUntil(() => check.IsCompleted);
            check.GetAwaiter().GetResult();
            service.StartDownload();
            PumpUntil(() => closed.Task.IsCompleted);
            // The real destination is closed and the .part is about to be published. Simulate
            // the settings retry which starts scheduling while this download is still in flight.
            var staged = Directory.GetFiles(_directory, "*.part").Single();
            CollectionAssert.AreEqual(Package, File.ReadAllBytes(staged));
            var leftover = Path.Combine(_directory, "Melos-Setup-orphan.exe");
            File.WriteAllBytes(leftover, [0]);
            service.Start();
            resume.TrySetResult();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
            var installer = store.ReadPendingRecord()!.Path;
            CollectionAssert.AreEqual(Package, File.ReadAllBytes(installer));
            Assert.IsTrue(File.Exists(leftover));

            service.Dispose();
            using var next = new UpdateService(new UpdateManifestClient(() => testEndpoint), new UpdatePackageDownloader(store),
                store, new TestInstallation(_directory), mutex);
            next.Start();
            Assert.IsFalse(File.Exists(leftover));
            Assert.IsTrue(File.Exists(installer));
            Assert.AreEqual(UpdatePhase.Ready, next.CurrentState.Phase);
        }
        finally
        {
            resume.TrySetResult();
            SettingsManager.Current.Update = previousSettings;
        }
    }

    private sealed class PauseAtCloseStream(TaskCompletionSource closed, Task resume) : MemoryStream(Package)
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing && closed.TrySetResult())
                resume.Wait(TimeSpan.FromSeconds(10));
            base.Dispose(disposing);
        }
    }

    private UpdatePendingFileRecord CreatePending(UpdatePackageStore store)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "Melos-Setup-V91.exe");
        File.WriteAllBytes(path, Package);
        var pending = new UpdatePendingFileRecord(path, "91.0", Digest, Package.Length, File.GetLastWriteTimeUtc(path))
            { InstallAttempted = true };
        store.WritePendingRecord(pending);
        return pending;
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug248_ManualCheckDuringLockedStartupWaitsAndNeverInstallsWhenTheProfileUnlocks(bool skipped)
    {
        var previous = SettingsManager.Current.Clone();
        try
        {
            var testEndpoint = WriteManifest();
            var store = new UpdatePackageStore(_directory);
            store.WritePendingRecord(CreatePending(store) with { InstallAttempted = false });
            using var prefs = new AFMediaBar.Classes.Services.SettingsPersistenceService(Path.Combine(_directory, "profile"));
            Directory.CreateDirectory(Path.GetDirectoryName(prefs.SettingsPath)!);
            File.WriteAllText(prefs.SettingsPath, JsonSerializer.Serialize(new
            {
                schemaVersion = AFMediaBar.Classes.Services.SettingsPersistenceService.CurrentSchemaVersion,
                settings = new { update = new { autoCheckEnabled = false, skippedVersion = skipped ? "v91" : null } }
            }));

            using var mutex = new InstallCoordinatorMutex();
            using var updates = new UpdateService(new UpdateManifestClient(() => testEndpoint), new UpdatePackageDownloader(store),
                store, new TestInstallation(_directory), mutex, prefs);
            using (File.Open(prefs.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                prefs.Initialize();
                Assert.IsTrue(prefs.IsStartupReadPending);
                Assert.IsFalse(updates.IsPortable, "A delayed Start must still recognize an installed copy.");
                var check = updates.CheckAsync(manual: true);
                PumpUntil(() => check.IsCompleted);
                check.GetAwaiter().GetResult();
                var waiting = updates.CurrentState;
                Assert.IsTrue(waiting.IsWaitingForSettings);
                Assert.IsFalse(waiting.IsInstallBlocked);
                Assert.AreEqual(UpdatePrimaryAction.None, UpdatePresentationPolicy.ResolvePrimaryAction(waiting));
                Assert.AreEqual(UpdateTrayAction.OpenUpdatePage, UpdatePresentationPolicy.ResolveTrayAction(waiting));
                updates.RequestInstallAndExit();
                Assert.AreSame(waiting, updates.CurrentState);
            }
            prefs.Flush();
            updates.Start();
            var ready = updates.CurrentState;
            Assert.IsTrue(ready.IsReady);
            Assert.IsFalse(ready.IsWaitingForSettings);
            Assert.AreEqual(skipped, ready.IsSkipped);
            Assert.AreEqual(!skipped, ready.CanInstallOnStartup);
            Assert.AreEqual(UpdatePrimaryAction.InstallAndRestart, UpdatePresentationPolicy.ResolvePrimaryAction(ready));
            Assert.IsNull(ready.FailureReason);
            Assert.IsFalse(store.ReadPendingRecord()!.InstallAttempted);
        }
        finally
        {
            SettingsManager.Replace(previous, SettingsResetScope.All);
        }
    }

    [STATestMethod]
    public void Bug148_AnUnsavedPreferenceBlocksAutomaticAndManualSetupUntilRetry()
    {
        var before = SettingsManager.Current.Clone();
        try
        {
            var store = new UpdatePackageStore(_directory);
            var ready = CreatePending(store) with { InstallAttempted = false };
            store.WritePendingRecord(ready);
            using var settings = new AFMediaBar.Classes.Services.SettingsPersistenceService(
                Path.Combine(_directory, "profile"), TimeSpan.FromMinutes(1));
            settings.Initialize();
            SettingsManager.Current.Update = UpdateSettings.Default with { AutoCheckEnabled = false };
            SettingsManager.Current.TaskbarBarEnabled = false;
            settings.Flush();
            using var mutex = new InstallCoordinatorMutex();
            using var service = new UpdateService(new UpdateManifestClient(), new UpdatePackageDownloader(store),
                store, new TestInstallation(_directory), mutex, settings);
            using (File.Open(settings.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                SettingsManager.Current.TaskbarBarEnabled = true;
                settings.Flush();
                Assert.IsTrue(settings.SaveFailed);

                var launch = service.TryLaunchPendingInstallOnStartupAsync();
                PumpUntil(() => launch.IsCompleted);
                Assert.IsFalse(launch.GetAwaiter().GetResult());
                Assert.IsFalse(store.ReadPendingRecord()!.InstallAttempted, "Unwritten settings must stop the handoff.");
                Assert.AreEqual(UpdatePhase.Ready, service.CurrentState.Phase);
                Assert.IsNotNull(service.CurrentState.FailureReason);
                service.RequestInstallAndExit();
                PumpUntil(() => !service.CurrentState.IsBusy);
                Assert.IsFalse(store.ReadPendingRecord()!.InstallAttempted);
                Assert.IsTrue(settings.SaveFailed);
            }

            service.RequestInstallAndExit();
            PumpUntil(() => !service.CurrentState.IsBusy);
            Assert.IsFalse(settings.SaveFailed);
            // The five-byte fixture cannot run. Attempted proves the handoff was reached only after the retry.
            Assert.IsTrue(store.ReadPendingRecord()!.InstallAttempted);
            CollectionAssert.AreEqual(Package, File.ReadAllBytes(ready.Path));
        }
        finally { SettingsManager.Replace(before, SettingsResetScope.All); }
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
