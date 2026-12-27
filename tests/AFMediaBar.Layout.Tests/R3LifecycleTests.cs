using System.Reflection;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class R3LifecycleTests
{
    [STATestMethod]
    public void Bug956_EarlyWindowCanSubscribeAndLockDisarmsTheWatchdogUntilResume()
    {
        using var power = new PowerStateMonitor();
        using var catalog = new MediaSessionCatalog();
        using var trimmer = new ProcessMemoryTrimmer();
        using var coordinator = new MemoryPruneCoordinator(power, catalog, trimmer, []);
        coordinator.AttachForWindowCreation();
        Assert.AreSame(coordinator, MemoryPruneCoordinator.Current);
        using var watch = new UiFreezeWatchdog(null!, trimmer);
        watch.Start(Dispatcher.CurrentDispatcher);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        void Level(MemoryPruneLevel level) => typeof(MemoryPruneCoordinator).GetMethod("RaiseLevelChanged", flags)!
            .Invoke(coordinator, [level, "test"]);
        object Read(string name) => typeof(UiFreezeWatchdog).GetField(name, flags)!.GetValue(watch)!;
        var oldProbe = (Action)Read("_heartbeat");
        Level(MemoryPruneLevel.DisplayOff);
        Assert.IsTrue((bool)Read("_suspended"));
        Level(MemoryPruneLevel.None);
        Assert.IsFalse((bool)Read("_suspended"));
        typeof(UiFreezeWatchdog).GetMethod("OnProbeTick", flags)!.Invoke(watch, [null]);
        oldProbe();
        Assert.AreNotEqual(0L, (long)Read("_pendingSinceTicks"));
        ((Action)Read("_heartbeat"))();
        Assert.AreEqual(0L, (long)Read("_pendingSinceTicks"));
        coordinator.BeginExit();
        Assert.IsFalse(coordinator.RequestTrim(MemoryTrimTrigger.ManualRequest));
    }

    [TestMethod]
    [DataRow("# 12ABC")]
    [DataRow("12 456")]
    [DataRow("12ABC\0")]
    public void Bug958_InvalidMaterialNeverReachesColorConverter(string input)
    {
        Assert.AreEqual("#808080", GradFlowMaterialSettings.NormalizeHex(input, "#808080"));
        Assert.AreEqual(GradFlowMaterialSettings.ParseColor("#808080"), GradFlowMaterialSettings.ParseColor(input));
    }

    [TestMethod]
    [DataRow("relative")]
    [DataRow("C:\\bad?name")]
    [DataRow("C:\\NUL\\folder")]
    [DataRow("C:\\path\\bad\"name")]
    [DataRow("\\\\remote\\folder")]
    public void Bug959_IsolationAndStorageAgreeEvenForInvalidOverrides(string path)
    {
        var name = SettingsPersistenceService.DataDirectoryEnvironmentVariable;
        var previous = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, path);
            Assert.IsFalse(SettingsPersistenceService.HasIsolatedDataDirectoryOverride);
            Assert.AreEqual(SettingsPersistenceService.ResolveDefaultDataDirectory(""),
                SettingsPersistenceService.ResolveDefaultDataDirectory());
        }
        finally { Environment.SetEnvironmentVariable(name, previous); }
    }

    [TestMethod]
    public void Bug968_UserMetadataCannotForgeLogRowsOrLeakCredentialValues()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("melos-log-");
        try
        {
            using var log = new AppLogService(dir.FullName);
            log.Info("test\r\nsong", "one\nfake\u2028third");
            log.Flush(TimeSpan.FromSeconds(3));
            var lines = System.IO.File.ReadAllLines(log.FilePath);
            Assert.AreEqual(1, lines.Length);
            StringAssert.Contains(lines[0], "[test song] one fake third");
            foreach (string secret in new[] { "refresh_token=private", "\"access_token\":\"private\"",
                "Bearer private", "https://foo:private@localhost/path", "client_secret=private" })
                Assert.IsFalse(AppLogService.Sanitize(secret).Contains("private"));
        }
        finally { dir.Delete(true); }
    }
}
