using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AFMediaBar;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class SingleInstanceActivationTests
{
    [TestMethod]
    public async Task ConcurrentBackgroundLaunchesClaimOneHostAndReleaseItOnExit()
    {
        var name = $"Melos.Tests.{Guid.NewGuid():N}";
        var claims = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => Task.Run(() => SingleInstanceActivation.StartOrNotify(name, false))));
        try
        {
            Assert.AreEqual(1, claims.Count(claim => claim is not null));
        }
        finally
        {
            foreach (var claim in claims)
                claim?.Dispose();
        }

        using var next = SingleInstanceActivation.StartOrNotify(name, false);
        Assert.IsNotNull(next);
    }

    [TestMethod]
    public async Task ManualActivationSurvivesColdStartupAndBackgroundLaunchesStayQuiet()
    {
        var name = $"Melos.Tests.{Guid.NewGuid():N}";
        using var host = SingleInstanceActivation.StartOrNotify(name, false);
        Assert.IsNotNull(host);
        using var notifications = new SemaphoreSlim(0);
        Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, true));
        host.Listen(() => notifications.Release());
        Assert.IsTrue(await notifications.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, false));
        Assert.IsFalse(await notifications.WaitAsync(TimeSpan.FromMilliseconds(150)));
        Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, true));
        Assert.IsTrue(await notifications.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task Bug148_LocalRelaunchTargetsTheHostWithoutOpeningSettingsAndReleasesItsSignal()
    {
        var name = $"Melos.Tests.{Guid.NewGuid():N}";
        var signal = SingleInstanceActivation.UpdateExitName(Environment.ProcessId);
        using var requests = new SemaphoreSlim(0);
        int activations = 0;
        using (var host = SingleInstanceActivation.StartOrNotify(name, false))
        {
            Assert.IsNotNull(host);
            host.Listen(() => Interlocked.Increment(ref activations), () => requests.Release());
            using var request = EventWaitHandle.OpenExisting(signal);
            // A locked settings file may veto the first attempt. A later retry must still reach the host.
            for (int attempt = 0; attempt < 2; ++attempt)
            {
                request.Set();
                Assert.IsTrue(await requests.WaitAsync(TimeSpan.FromSeconds(3)));
            }
            Assert.AreEqual(0, Volatile.Read(ref activations));
        }
        Assert.IsFalse(EventWaitHandle.TryOpenExisting(signal, out var leaked));
        leaked?.Dispose();
    }

    [TestMethod]
    public async Task NormalHandoffWritesNoStartupDiagnosticForInteractiveOrBackgroundLaunches()
    {
        var root = CreateTempDirectory();
        var sessionDir = Path.Combine(root, "Sessions");
        var dataDir = Path.Combine(root, "Data");
        var name = $"Melos.Tests.{Guid.NewGuid():N}";
        try
        {
            using var host = SingleInstanceActivation.StartOrNotify(name, interactive: false, sessionDir, dataDir);
            Assert.IsNotNull(host);
            Assert.IsNull(host.FallbackDiagnostic);

            using var notifications = new SemaphoreSlim(0);
            host.Listen(() => notifications.Release());

            Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, interactive: true, sessionDir, dataDir));
            Assert.IsTrue(await notifications.WaitAsync(TimeSpan.FromSeconds(5)));

            Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, interactive: false, sessionDir, dataDir));
            Assert.IsFalse(await notifications.WaitAsync(TimeSpan.FromMilliseconds(150)));

            Assert.IsFalse(File.Exists(StartupCrashLogWriter.ResolveCrashLogPath(dataDir)));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [DataTestMethod]
    [DataRow(true, 0, true, "EndOfStreamException")]
    [DataRow(false, 0, true, "EndOfStreamException")]
    [DataRow(true, 20, true, "OpenActivationChannel.NotFound")]
    [DataRow(false, 20, true, "OpenActivationChannel.NotFound")]
    [DataRow(true, 20, false, "OpenSessionLease")]
    public void HotLockRetryExhaustionWritesSanitizedStartupDiagnosticWithoutLeakingPaths(
        bool interactive,
        int payloadLength,
        bool shareRead,
        string expectedProbeMarker)
    {
        var root = CreateTempDirectory();
        var secretFolder = Path.Combine(root, "SecretUserFolder-056");
        var sessionDir = Path.Combine(secretFolder, "Sessions");
        var dataDir = Path.Combine(root, "Data");
        var name = $"Melos.Tests.PrivateName.{Guid.NewGuid():N}";
        Directory.CreateDirectory(sessionDir);

        var lockPath = ResolveLockPath(sessionDir, name);
        try
        {
            using (var blocker = new FileStream(
                lockPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                shareRead ? FileShare.Read : FileShare.None))
            {
                if (payloadLength > 0)
                {
                    blocker.Write(Guid.NewGuid().ToByteArray());
                    blocker.Write(BitConverter.GetBytes(Environment.ProcessId));
                    blocker.Flush();
                }

                var result = SingleInstanceActivation.StartOrNotify(
                    name,
                    interactive,
                    sessionDir,
                    dataDir,
                    maxAttempts: 3,
                    retryDelayMs: 5);
                Assert.IsNull(result);
            }

            var crashLogPath = StartupCrashLogWriter.ResolveCrashLogPath(dataDir);
            Assert.IsTrue(File.Exists(crashLogPath));
            var content = File.ReadAllText(crashLogPath);

            StringAssert.Contains(content, "[STARTUP] Source=SingleInstanceActivation | Stage=LockRetryExhausted | Outcome=Aborted");
            StringAssert.Contains(content, $"Interactive={interactive}; Attempts=3;");
            StringAssert.Contains(content, "CreateSessionLease");
            StringAssert.Contains(content, "IOException (0x");
            StringAssert.Contains(content, expectedProbeMarker);

            Assert.IsFalse(content.Contains(secretFolder, StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(content.Contains(Path.GetFileName(lockPath), StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(content.Contains(name, StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(content.Contains("SecretUserFolder-056", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [TestMethod]
    public void PrimaryAndFallbackFailureWritesSanitizedStartupDiagnosticWithoutLeakingPathsOrSecrets()
    {
        var root = CreateTempDirectory();
        var blockedSessionPath = Path.Combine(root, "BlockedSessionsFile-056");
        var dataDir = Path.Combine(root, "Data");
        var name = $"Local\\Melos.PrivateSid.{Guid.NewGuid():N}";
        File.WriteAllText(blockedSessionPath, "not-a-directory");
        try
        {
            var result = SingleInstanceActivation.StartOrNotify(
                name,
                interactive: true,
                blockedSessionPath,
                dataDir,
                openFallbackEvent: _ => throw new UnauthorizedAccessException(@"Denied access to D:\SecretOwner\Melos?token=supersecret"));
            Assert.IsNull(result);

            var crashLogPath = StartupCrashLogWriter.ResolveCrashLogPath(dataDir);
            Assert.IsTrue(File.Exists(crashLogPath));
            var content = File.ReadAllText(crashLogPath);

            StringAssert.Contains(content, "[STARTUP] Source=SingleInstanceActivation | Stage=FallbackEventFailed | Outcome=Aborted");
            StringAssert.Contains(content, "Primary=PrepareSessionDirectory");
            StringAssert.Contains(content, "IOException (0x");
            StringAssert.Contains(content, "Fallback=FallbackEvent");
            StringAssert.Contains(content, "UnauthorizedAccessException (0x80070005)");

            Assert.IsFalse(content.Contains("BlockedSessionsFile-056", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(content.Contains("SecretOwner", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(content.Contains("supersecret", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(content.Contains(name, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [TestMethod]
    public async Task PrimaryFailureWithWorkingFallbackClaimsHostHandsOffAndDisposesHandleWithoutCrashLogNoise()
    {
        var root = CreateTempDirectory();
        var blockedSessionPath = Path.Combine(root, "BlockedSessionsFallback-056");
        var dataDir = Path.Combine(root, "Data");
        var name = $"Local\\Melos.FallbackTest.{Guid.NewGuid():N}";
        File.WriteAllText(blockedSessionPath, "not-a-directory");
        try
        {
            using var notifications = new SemaphoreSlim(0);
            using (var host = SingleInstanceActivation.StartOrNotify(name, interactive: true, blockedSessionPath, dataDir))
            {
                Assert.IsNotNull(host);
                Assert.IsNotNull(host.FallbackDiagnostic);
                StringAssert.Contains(host.FallbackDiagnostic, "PrimaryLockFallback");
                StringAssert.Contains(host.FallbackDiagnostic, "PrepareSessionDirectory");
                StringAssert.Contains(host.FallbackDiagnostic, "IOException (0x");
                Assert.IsFalse(host.FallbackDiagnostic.Contains("BlockedSessionsFallback-056", StringComparison.OrdinalIgnoreCase));

                host.Listen(() => notifications.Release());
                Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, interactive: true, blockedSessionPath, dataDir));
                Assert.IsTrue(await notifications.WaitAsync(TimeSpan.FromSeconds(5)));

                Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, interactive: false, blockedSessionPath, dataDir));
                Assert.IsFalse(await notifications.WaitAsync(TimeSpan.FromMilliseconds(150)));
            }

            Assert.IsFalse(EventWaitHandle.TryOpenExisting(name, out var leaked));
            leaked?.Dispose();
            Assert.IsFalse(File.Exists(StartupCrashLogWriter.ResolveCrashLogPath(dataDir)));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Bug1452_ReclaimAtLastAttemptStillElectsAnOwnerWithoutFalseCrash(bool interactive)
    {
        var root = CreateTempDirectory();
        var name = $"Melos.Tests.Abandoned.{Guid.NewGuid():N}";
        var lease = ResolveLockPath(root, name);
        var log = StartupCrashLogWriter.ResolveCrashLogPath(root);
        try
        {
            File.WriteAllBytes(lease, new byte[20]);
            using (var host = SingleInstanceActivation.StartOrNotify(name, interactive, root, root,
                       maxAttempts: 1, retryDelayMs: 0))
            {
                Assert.IsNotNull(host);
                Assert.AreEqual(20L, new FileInfo(lease).Length);
                Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, false, root, root,
                    maxAttempts: 1, retryDelayMs: 0));
                Assert.IsFalse(File.Exists(log));
            }
            Assert.IsFalse(File.Exists(lease));
        }
        finally { TryDeleteDirectory(root); }
    }

    [TestMethod]
    public async Task BackgroundLaunchRecoversOwnershipWhenRetiringHostReleasesLease()
    {
        var root = CreateTempDirectory();
        var sessionDir = Path.Combine(root, "Sessions");
        var dataDir = Path.Combine(root, "Data");
        var name = $"Melos.Tests.Retiring.{Guid.NewGuid():N}";
        try
        {
            var retiring = SingleInstanceActivation.StartOrNotify(name, interactive: false, sessionDir, dataDir);
            Assert.IsNotNull(retiring);
            retiring.BeginExit();

            var releaseTask = Task.Run(async () =>
            {
                await Task.Delay(40);
                retiring.Dispose();
            });

            using var replacement = SingleInstanceActivation.StartOrNotify(
                name,
                interactive: false,
                sessionDir,
                dataDir,
                maxAttempts: 25,
                retryDelayMs: 20);
            await releaseTask;

            Assert.IsNotNull(replacement);
            Assert.IsFalse(File.Exists(StartupCrashLogWriter.ResolveCrashLogPath(dataDir)));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [TestMethod]
    public void StartupDiagnosticRotatesSanitizesControlCharactersAndSwallowsUnwritablePaths()
    {
        var root = CreateTempDirectory();
        var blockedRoot = Path.Combine(root, "blocked-parent");
        try
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Assert.IsTrue(StartupCrashLogWriter.WriteStartupDiagnostic(
                source: "SingleInstanceActivation",
                stage: "LockRetryExhausted",
                outcome: "Aborted",
                detail: $"first-entry\rforged-line\n{profile}\\secret token=abc123",
                dataDirectoryOverride: root,
                maxFileBytes: 512));

            var logPath = StartupCrashLogWriter.ResolveCrashLogPath(root);
            var firstText = File.ReadAllText(logPath);
            Assert.IsFalse(File.ReadAllLines(logPath).Any(line => line.StartsWith("forged-line", StringComparison.Ordinal)));
            Assert.IsFalse(firstText.Contains("abc123", StringComparison.Ordinal));
            if (!string.IsNullOrEmpty(profile))
                Assert.IsFalse(firstText.Contains(profile, StringComparison.OrdinalIgnoreCase));

            Assert.IsTrue(StartupCrashLogWriter.WriteStartupDiagnostic(
                source: "SingleInstanceActivation",
                stage: "FallbackEventFailed",
                outcome: "Aborted",
                detail: "second-entry",
                dataDirectoryOverride: root,
                maxFileBytes: 512));

            var prevPath = logPath + ".prev";
            Assert.IsTrue(File.Exists(prevPath));
            StringAssert.Contains(File.ReadAllText(prevPath), "first-entry");
            StringAssert.Contains(File.ReadAllText(logPath), "second-entry");

            File.WriteAllText(blockedRoot, "not-a-directory");
            Assert.IsFalse(StartupCrashLogWriter.WriteStartupDiagnostic(
                source: "SingleInstanceActivation",
                stage: "FallbackEventFailed",
                outcome: "Aborted",
                detail: "ignored",
                dataDirectoryOverride: blockedRoot));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    private static string ResolveLockPath(string sessionDirectory, string name)
    {
        using var process = Process.GetCurrentProcess();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
        return Path.Combine(sessionDirectory, $"{process.SessionId}-{key}.lock");
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"melos-singleinstance-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception)
        {
            // Ignore temp cleanup races on Windows.
        }
    }
}
