using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>跨模块回归与发行边界。Regression tests for cross-surface and delivery boundaries.</summary>
[TestClass, DoNotParallelize]
public sealed class MaintenanceBoundaryTests
{
    private static string Read(string path)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "src/AFMediaBar.slnx")))
                return File.ReadAllText(Path.Combine(dir.FullName, path));
        throw new DirectoryNotFoundException();
    }

    [STATestMethod]
    public void Bug900_ExplicitSuspendRegistrationIsReleasedWithHiddenWindow()
    {
        var field = typeof(PowerStateMonitor).GetField("_suspendNotification",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        using var monitor = new PowerStateMonitor();
        monitor.Start();
        Assert.AreNotEqual(IntPtr.Zero, (IntPtr)field.GetValue(monitor)!);
        monitor.Dispose();
        Assert.AreEqual(IntPtr.Zero, (IntPtr)field.GetValue(monitor)!);
    }

    [TestMethod]
    public void Bug902_PrereleaseOrderingAndEquivalentVersions()
    {
        var test = UpdateVersionPolicy.RunningVersion("V2.0.21-test.8+abc", new Version(2, 0, 21, 0));
        Assert.AreEqual("2.0.21-test.8", test);
        Assert.IsTrue(UpdateVersionPolicy.IsUpdateAvailable(test, "2.0.21"));
        Assert.IsTrue(UpdateVersionPolicy.IsUpdateAvailable(test, "2.0.21-test.10"));
        Assert.IsTrue(UpdateVersionPolicy.IsMandatory(test,
            UpdateVersionPolicyTests.CreateManifest("2.0.22", minimumSupportedVersion: "2.0.21")));
        Assert.IsFalse(UpdateVersionPolicy.IsUpdateAvailable("2.0.21", test));
        Assert.IsTrue(UpdateVersionPolicy.IsSameVersion("v2.1", "2.1.0.0+hash"));
        Assert.IsTrue(UpdateVersionPolicy.IsSameVersion("2.1-test.4", "2.1.0-test.4+hash"));
        Assert.IsFalse(UpdateVersionPolicy.IsSameVersion("2.1.0", "2.1-test.4"));
        foreach (var invalid in new[] { "1.2 note", "1.2-test 2", "1+", "1.2--a..2", "1.2+build+3" })
            Assert.IsFalse(UpdateVersionPolicy.TryParse(invalid, out _));
    }

    [TestMethod]
    public void Bug903_AccentSelectionReflectsLivePreferenceAndExplicitMaterialsRemainSeparate()
    {
        var settings = SettingsManager.Current;
        var before = settings.Appearance;
        try
        {
            foreach (var mode in new[] { AccentColorMode.System, AccentColorMode.Custom, AccentColorMode.FollowArtwork })
            {
                settings.Appearance = before with { AccentColorMode = mode };
                Assert.AreEqual(mode == AccentColorMode.FollowArtwork, BitmapHelper.UseAlbumArtAsAccentColor);
            }
        }
        finally { settings.Appearance = before; }
        StringAssert.Contains(Read("src/AFMediaBar/App.xaml.cs"), "appearance.LatinFont == AppearanceSettings.Default.LatinFont");
        foreach (var window in new[] { "SettingsWindow", "AudioControlFlyoutWindow", "TrackChangeNotificationWindow",
            "TaskbarCompactFlyoutWindow", "FullPanelPreferencesWindow", "FloatingCapsuleSettingsWindow" })
        {
            var root = System.Xml.Linq.XElement.Parse(Read($"src/AFMediaBar/Views/Windows/{window}.xaml"));
            Assert.AreEqual("{DynamicResource AfSettingsTypeface}", (string?)root.Attribute("FontFamily"), window);
            Assert.AreEqual("{DynamicResource AppTextFontWeight}", (string?)root.Attribute("FontWeight"), window);
        }
    }

    [STATestMethod]
    public void Bug903_PopupAccentChangeDoesNotRequireChangingAlbumOrReplaceItsSurface()
    {
        var settings = SettingsManager.Current;
        var before = settings.Appearance;
        var panel = settings.FullPanelPresentation;
        try
        {
            settings.FullPanelPresentation = FullPanelPresentationSettings.Default;
            settings.Appearance = before with { AccentColorMode = AccentColorMode.Custom, AccentColor = "#2365EE" };
            var first = SettingsGlassPalette.ResolvePopupColors(null);
            settings.Appearance = settings.Appearance with { AccentColor = "#CC3425" };
            var next = SettingsGlassPalette.ResolvePopupColors(null);
            Assert.AreEqual(first.Surface, next.Surface);
            Assert.AreNotEqual(first.Accent, next.Accent);
        }
        finally { settings.Appearance = before; settings.FullPanelPresentation = panel; }
    }

    [TestMethod]
    public void Bug904_CaptureRestartsBackOffAndDiagnosticsExcludePayloads()
    {
        CollectionAssert.AreEqual(new[] { 100, 500, 1000, 3000, 6000, 10000, 10000, 10000, 10000, 10000 },
            Enumerable.Range(1, 10).Select(AudioMonitorService.RetryDelay).ToArray());
        string message = ServiceFailureLog.Describe("Download", new IOException("secret/path?token=private"), null);
        StringAssert.Contains(message, "IOException");
        Assert.IsFalse(message.Contains("secret", StringComparison.Ordinal));
        StringAssert.Contains(ServiceFailureLog.Describe("Spotify", null, 429), "429");
    }

    [TestMethod]
    public void Bug905_TrayAndShutdownGuards()
    {
        Assert.IsFalse(ITunesAutomation.CanActivate("#32770", true, false));
        Assert.IsFalse(ITunesAutomation.CanActivate("iTunes", false, false));
        Assert.IsFalse(ITunesAutomation.CanActivate("iTunes", true, true));
        Assert.IsTrue(ITunesAutomation.CanActivate("iTunes", true, false));
        Assert.IsTrue(QQMusicProgress.SameSlider(231, 700, 410, 231, 700, 410));
        Assert.IsFalse(QQMusicProgress.SameSlider(231, 700, 410, 231, 675, 410));
        Assert.IsFalse(QQMusicProgress.SameSlider(231, 700, 410, 220, 700, 421));
        Assert.IsTrue(QQMusicTrackTimeline.IsDifferentEdition("Live", 1, "Studio", 1));
        Assert.IsTrue(QQMusicTrackTimeline.IsDifferentEdition(null, 1, "Album", 2));
        Assert.IsFalse(QQMusicTrackTimeline.IsDifferentEdition(" Album", 1, "album", 0));
        var expected = QQMusicTrackPreview.Track.From("one - two", "three");
        Assert.AreEqual(expected, QQMusicTrackPreviewWindow.ResolveCaption("one - two - three", expected));
        Assert.IsNull(QQMusicTrackPreviewWindow.ResolveCaption("one - two - three", null));
        Assert.IsNull(SpatialAudioService.ActiveFormat(Guid.Empty.ToString("B")));
    }

    [TestMethod]
    public void Bug906_RestrictedCheckoutAndFiniteCompilerDiscovery()
    {
        var workflow = Read(".github/workflows/release.yml");
        Assert.AreEqual(3, workflow.Split("persist-credentials: false").Length - 1);
        Assert.IsFalse(workflow.Contains("token: $", StringComparison.Ordinal));
        StringAssert.Contains(workflow[..workflow.IndexOf("jobs:", StringComparison.Ordinal)], "contents: read");
        var installer = Read("installer/build-installer.ps1");
        Assert.IsFalse(installer.Contains("return Resolve-Iscc", StringComparison.Ordinal));
        StringAssert.Contains(installer, @"Inno Setup 7\ISCC.exe");
        StringAssert.Contains(installer, "--version 6.6.1 --source winget");
        StringAssert.Contains(Read("installer/publish-update-manifest.ps1"), "credential.https://github.com.helper=!gh auth git-credential");
    }

    [TestMethod]
    public void Bug907_EmbeddedBrowsersOfferLinksAndOldEnginesCanRender()
    {
        var download = Read("website/src/components/DownloadSection.tsx");
        StringAssert.Contains(download, "MicroMessenger");
        StringAssert.Contains(download, "file.download && !copyOnly");
        Assert.IsFalse(download.Contains("mode !== 'bridge'", StringComparison.Ordinal));
        var canvas = Read("website/src/components/WaterOpticsVolume.tsx");
        Assert.AreEqual(1, canvas.Split("ctx.roundRect(").Length - 1);
        StringAssert.Contains(canvas, "ctx.arcTo(");
        StringAssert.Contains(Read("website/index.html"), "viewport-fit=cover");
        StringAssert.Contains(Read("website/src/styles/tokens.css"), "safe-area-inset-bottom");
        StringAssert.Contains(Read("website/vite.config.ts"), "safari13");
    }
}

public sealed partial class UpdatePackageRecoveryTests
{
    [STATestMethod]
    public void Bug900_AutoUpdateTimersStopOnLockAndResumeWithGracePeriod()
    {
        var store = new UpdatePackageStore(_directory);
        using var mutex = new InstallCoordinatorMutex();
        using var service = new UpdateService(new UpdateManifestClient(), new UpdatePackageDownloader(store),
            store, new TestInstallation(_directory), mutex);
        service.Start();
        bool Enabled(string name) => ((System.Windows.Threading.DispatcherTimer)typeof(UpdateService)
            .GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(service)!).IsEnabled;
        foreach (var level in new[] { MemoryPruneLevel.DisplayOff, MemoryPruneLevel.Suspended, MemoryPruneLevel.DisplayOff, MemoryPruneLevel.None })
        {
            service.Prune(level);
            Assert.AreEqual(level == MemoryPruneLevel.None, Enabled("_firstCheck"));
            Assert.AreEqual(level == MemoryPruneLevel.None, Enabled("_scheduleTimer"));
        }
    }

    [TestMethod]
    public void Bug902_PreviousPackageRetiresOnlyAfterReplacementOrUnlock()
    {
        var store = new UpdatePackageStore(_directory);
        var record = CreatePending(store);
        using (File.Open(record.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            store.Retire(record);
            Assert.AreEqual(record, store.ReadPendingRecord());
        }
        store.Retire(record);
        Assert.IsNull(store.ReadPendingRecord());
        Assert.IsFalse(File.Exists(record.Path));
        record = CreatePending(store);
        var asset = new UpdatePackageAsset("https://example.com/other.exe", Package.Length, Digest);
        var target = store.ResolveInstallerPath(asset.Url, "92");
        var temp = target + ".part";
        File.WriteAllBytes(temp, Package);
        store.CommitDownload(temp, target, "92", asset, Package.Length);
        Assert.IsFalse(File.Exists(record.Path));
        Assert.IsTrue(File.Exists(target));
        StringAssert.StartsWith(Path.GetFileName(target), "Melos-Setup-");
    }
}
