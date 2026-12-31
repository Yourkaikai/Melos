using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>联动启动只属于用户选择的桌面播放器。 / Only the selected desktop player may start Melos.</summary>
[TestClass]
public sealed class PlayerLinkTests
{
    private const string Exe = @"D:\我的音乐 Apps\AFMediaBar.exe";

    [TestMethod]
    public void SupportedPlayersMatchDiagnosticTargetsAndNeverUseBrowserHosts()
    {
        foreach (var (id, processes) in PlayerLink.Players)
        {
            var known = RunningPlayerDiagnosticPolicy.GuideProcesses(id);
            Assert.IsTrue(processes.Length > 0, id);
            foreach (var process in processes)
            {
                Assert.IsTrue(known.Contains(process, StringComparer.OrdinalIgnoreCase), process);
                Assert.IsFalse(MediaSourceKindPolicy.IsBrowser(process + ".exe"), process);
            }
            Assert.IsFalse(string.IsNullOrWhiteSpace(RunningPlayerDiagnosticPolicy.PlayerLinkLabel(id)));
            string entry = PlayerLink.Command(Exe, id);
            Assert.AreEqual(id, PlayerLink.ReadPlayer(entry, Exe));
            Assert.AreEqual(StartupRegistrationState.LinkedPlayer, StartupRegistrationPolicy.Classify(entry, Exe, true));
            Assert.AreEqual(string.Empty, PlayerLink.ReadPlayer(entry, @"D:\Other\AFMediaBar.exe"));
            Assert.AreEqual(string.Empty, PlayerLink.ReadPlayer(entry + " --extra", Exe));
        }
        foreach (string id in new[] { "chrome", "cmd", "Spotify.exe", "..", "qqmusic --extra", "", "msedge" })
            Assert.ThrowsException<ArgumentException>(() => PlayerLink.Command(Exe, id));
        Assert.AreEqual(string.Empty, PlayerLink.ReadPlayer("\"D:\\我的音乐 Apps\\Melos.PlayerLink.exe\" --wait unknown", Exe));
        Assert.IsFalse(StartupRegistrationPolicy.CanRestore(StartupRegistrationState.LinkedPlayer));
        Assert.IsFalse(StartupRegistrationPolicy.RecoveredPreference(StartupRegistrationState.LinkedPlayer));
    }

    [TestMethod]
    public void ChangingLaunchModeReplacesOneEntryAndNeverTakesOverAnotherInstall()
    {
        string? entry = StartupRegistrationPolicy.BuildCommandLine(Exe);
        string? Select(string id, string previous, bool present = true, bool race = false) =>
            StartupRegistrationService.ChangePlayer(Exe, id, previous, _ => present, () => entry, (expected, command) =>
            {
                if (race) entry = "different command";
                if (entry == expected) entry = command;
            });

        Assert.IsNotNull(Select("spotify", "", present: false));
        Assert.AreEqual(StartupRegistrationPolicy.BuildCommandLine(Exe), entry);
        Assert.IsNull(Select("spotify", ""));
        Assert.AreEqual("\"D:\\我的音乐 Apps\\Melos.PlayerLink.exe\" --wait spotify", entry);
        // A stale preference from JSON must not replace the Windows choice.
        foreach (var enable in new[] { true, false })
            Assert.IsNull(StartupRegistrationService.ApplyVerified(enable, true, Exe, () => true,
                () => entry, (expected, updated) => Assert.Fail("automatic startup overwrote the link")));
        Assert.IsNull(Select("qqmusic", "spotify"));
        Assert.IsNotNull(Select("", "spotify"));
        Assert.AreEqual(PlayerLink.Command(Exe, "qqmusic"), entry);
        Assert.IsNull(Select("", "qqmusic", present: false));
        Assert.IsNull(entry);
        Assert.IsNotNull(Select("netease", "", race: true));
        Assert.AreEqual("different command", entry);
        Assert.IsNotNull(Select("qqmusic", ""));
        Assert.AreEqual("different command", entry);
        Assert.IsNotNull(StartupRegistrationService.ChangePlayer(@"C:\" + new string('a', 244) + @"\AFMediaBar.exe",
            "spotify", string.Empty, _ => true, () => null, (_, _) => Assert.Fail("oversized startup entry")));
    }

    [TestMethod]
    public void OnlyOneLaunchPerPlayerStartIncludingMultiplayerProcessesAndFailedRead()
    {
        var startup = new PlayerLaunchGate([]);
        Assert.IsFalse(startup.Observe([]));
        Assert.IsTrue(startup.Observe([12, 15]));
        Assert.IsFalse(startup.Observe([12]));
        Assert.IsFalse(startup.Observe([43]));
        var quit = new PlayerLaunchGate([12, 15]);
        Assert.IsFalse(quit.Observe(null));
        Assert.IsFalse(quit.Observe([12, 15]));
        Assert.IsFalse(quit.Observe([12, 16]));
        Assert.IsFalse(quit.Observe([]));
        Assert.IsTrue(quit.Observe([30]));
        Assert.IsFalse(quit.Observe([31]));
        Assert.IsTrue(new PlayerLaunchGate([12, 15]).Observe([22, 32]));
    }

    [TestMethod]
    public void Bug1437_TheReleaseBuildCarriesTheListenerCheckedBeforeClosingTheInstalledApp()
    {
        string output = Path.Combine(AppContext.BaseDirectory, PlayerLink.FileName);
        Assert.AreEqual("Melos.PlayerLink", System.Reflection.AssemblyName.GetAssemblyName(output).Name);
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        var relaunch = File.ReadAllText(Path.Combine(root, "tools/relaunch-app.ps1"));
        StringAssert.Contains(relaunch, PlayerLink.FileName);
        StringAssert.Contains(relaunch, PlayerLink.StopEvent);
        var check = relaunch.IndexOf("Test-MelosPayload $staging", StringComparison.Ordinal);
        var stop = relaunch.IndexOf(PlayerLink.StopEvent, StringComparison.Ordinal);
        Assert.IsTrue(check >= 0 && stop > check);
    }

    [TestMethod]
    public void InstallerIncludesAndReleasesTheSameListenerAndStartupEntry()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        var setup = File.ReadAllText(Path.Combine(root, "installer/AFMediaBar.iss"));
        StringAssert.Contains(setup, @"{#PublishDir}\" + PlayerLink.FileName);
        StringAssert.Contains(setup, PlayerLink.StopEvent);
        StringAssert.Contains(setup, @"StartupTargetsInstall(Command, ExpandConstant('{app}\" + PlayerLink.FileName + "'))");
        StringAssert.Contains(setup, "if CurUninstallStep = usUninstall then ReleasePlayerListener;");
        Assert.AreEqual(StartupRegistrationService.ValueName, PlayerLink.ValueName);
        StringAssert.Contains(File.ReadAllText(Path.Combine(root, "tools/relaunch-app.ps1")), PlayerLink.FileName);
        StringAssert.Contains(File.ReadAllText(Path.Combine(root, "installer/build-installer.ps1")), PlayerLink.FileName);
    }
}
