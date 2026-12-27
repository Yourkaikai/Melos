using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.ViewModels.Windows;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Classes.Services.Credits;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Windows;
using System.Windows.Input;

namespace AFMediaBar.Layout.Tests;

/// <summary>跨模块故障与恢复边界。 / Cross-module failure and recovery boundaries.</summary>
[TestClass]
public sealed class AuditRecoveryTests
{
    private static string Source(string relative) => File.ReadAllText(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../", relative)));

    [TestMethod]
    public void Bug727_SearchAndGroupingRespectViewportAndInput()
    {
        var normal = new Size(720, 496);
        Assert.AreEqual(1.0, SettingsWindow.ContentScale(new Size(840, 640), normal));
        Assert.AreEqual(382d / 496, SettingsWindow.ContentScale(new Size(800, 382), normal), 1e-6);
        Assert.AreEqual(0.5, SettingsWindow.ContentScale(new Size(360, 480), normal));
        Assert.AreEqual(SliderInputBehavior.DirectionFor(Key.Left), SliderInputBehavior.DirectionFor(Key.Down));
        Assert.AreEqual(SliderInputBehavior.DirectionFor(Key.Right), SliderInputBehavior.DirectionFor(Key.Up));
        var window = Source("src/AFMediaBar/Views/Windows/SettingsWindow.xaml.cs");
        var dismiss = window[window.IndexOf("private void DismissSearchFromPointer", StringComparison.Ordinal)..];
        Assert.IsTrue(dismiss.IndexOf("_focusBeforeSearch = null", StringComparison.Ordinal) < dismiss.IndexOf("CancelSearch();", StringComparison.Ordinal));
        StringAssert.Contains(window, "host is { Content: null, IsVisible: true }");
        StringAssert.Contains(Source("src/AFMediaBar/Components/SettingsGroupStrip.cs"), "jump.Completed +=");
    }
    [TestMethod]
    public void Bug729_UnreadableLoginIsNotReportedAsSignedIn()
    {
        string credential = WindowsDataProtector.Prefix + "AQID";
        Assert.IsFalse(AFMediaBar.ViewModels.Pages.ExtraFeaturesViewModel.ReadableQQMusicCredential(credential));
        Assert.IsFalse(AFMediaBar.ViewModels.Pages.ExtraFeaturesViewModel.ReadableNetEaseCredential(credential));
    }
    [TestMethod]
    public void Bug730_FailedSuffixKeepsOnlyCompletePrimaryDownloads()
    {
        Assert.IsTrue(UpdateRangeDownload.HasCompletePrefix(5000, long.MaxValue, 5000));
        Assert.IsFalse(UpdateRangeDownload.HasCompletePrefix(4999, long.MaxValue, 5000));
        Assert.IsTrue(UpdateRangeDownload.HasCompletePrefix(3000, 3000, 5000));
        Assert.IsFalse(UpdateRangeDownload.HasCompletePrefix(4999, 3000, 5000));
        StringAssert.Contains(Source("src/AFMediaBar/Classes/Services/Updates/UpdateManifestClient.cs"), "UpdateVersionPolicy.FormatDisplay(manifest.Version)");
        StringAssert.Contains(Source("src/AFMediaBar/Classes/Services/Updates/UpdateService.cs"), "!ReferenceEquals(expected, _state)");
    }
    [TestMethod]
    public void Bug732_OwnerMapUnavailableStillAllowsActivation()
    {
        string name = @"Local\Melos.Regression." + Guid.NewGuid().ToString("N");
        using var collision = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Owner");
        using var first = SingleInstanceActivation.StartOrNotify(name, false);
        Assert.IsNotNull(first);
        Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, true));
        first.Dispose();
        first.Dispose();
    }
    [TestMethod]
    public void Bug733_OffScreenWakeRequiresInputAfterTheBroadcast()
    {
        Assert.IsFalse(PowerStateMonitor.HasWakeInput(4000, 4100));
        Assert.IsFalse(PowerStateMonitor.HasWakeInput(400, 0));
        Assert.IsTrue(PowerStateMonitor.HasWakeInput(4000, 200));
        Assert.IsTrue(UiFreezeWatchdogPolicy.ProbeIntervalMilliseconds <= 500);
        StringAssert.Contains(Source("src/AFMediaBar/Classes/Services/Input/NativeMouseInputMonitor.cs"), "WM_MOUSEHWHEEL when IsShiftDown");
    }

    [TestMethod]
    public async Task Bug733_MenuCanShareAnInFlightTrayRead()
    {
        int count = 0;
        using var gate = new ManualResetEventSlim();
        var cache = new TrayIconBoundsCache(() =>
        {
            Interlocked.Increment(ref count);
            gate.Wait(1000);
            return new AFMediaBar.Classes.Models.TrayIconBounds(17, 1, 40, 60);
        });
        var click = cache.ReadAsync(0, Environment.TickCount64 + 2000);
        var menu = cache.ReadForMenuAsync();
        gate.Set();
        Assert.AreEqual(17, (await click)?.Left);
        Assert.AreEqual(17, (await menu)?.Left);
        Assert.AreEqual(1, count);
    }
    [TestMethod]
    public void Bug734_DamagedXmlAndLocalizedCreditsKeepTheirContent()
    {
        const string broken = "<QrcInfos><Lyric_1 LyricContent=\"[100,400]A & B(100,400)\"/></QrcInfos>";
        var raw = LyricsFormatDetector.TryUnwrap(broken, Lyricify.Lyrics.Models.LyricsRawTypes.QrcFull);
        Assert.AreEqual("[100,400]A & B(100,400)", raw);
        Assert.AreEqual("«\u00a0Été\u00a0»", LyricTextEncoding.Repair("«\u00a0Été\u00a0»"));
        Assert.AreEqual("É\u00a0", LyricTextEncoding.Repair("É\u00a0"));
        CollectionAssert.AreEqual(new[] { "甲", "乙", "丙" }, ArtistSeparatorPolicy.Split("甲，乙／丙", [",", "/"]));
        Assert.IsTrue(QQMusicDesktopCatalog.MatchArtists(["甲", "乙"], new[] { "乙", "甲" }, (a,b) => a == b));
        Assert.IsFalse(QQMusicDesktopCatalog.MatchArtists(["甲", "甲"], new[] { "乙", "甲" }, (a,b) => a == b));
        Assert.IsTrue(QQMusicDesktopCatalog.SameArtist("華’語", "华'语", false));
        var song = LyricsTextParser.Parse("[00:01.00]A\n[00:01.00]B\n[00:04.00]C",
            "[00:01.00]甲\n[00:01.00]乙\n[00:04.00]丙", filterInfoLines: false);
        CollectionAssert.AreEqual(new[] { "甲", "乙", "丙" }, song.Lines.Select(l => l.Translation).ToArray());
    }

    [TestMethod]
    public void Bug735_ShareAndAccountRequestsHaveLimits()
    {
        Assert.IsTrue(LyricsHttpClients.Catalog.MaxResponseContentBufferSize <= 4 * 1024 * 1024);
        Assert.IsTrue(AvatarImageLoader.IsAvatarSource("https://avatars.githubusercontent.com/u/123?v=4"));
        Assert.IsFalse(AvatarImageLoader.IsAvatarSource("http://127.0.0.1/a.png"));
        Assert.IsFalse(AvatarImageLoader.IsAvatarSource("https://avatars.githubusercontent.com.example.org/u/123"));
        Assert.IsFalse(AvatarImageLoader.IsAvatarSource("https://other@avatars.githubusercontent.com/u/123"));
        StringAssert.Contains(Source("src/AFMediaBar/Classes/Services/Credits/CreditsService.cs"), "if (entered) _fetchGate.Release()");
    }

    [TestMethod]
    public async Task AudioDeadlineLeavesNativeWorkerBoundedAndAllowsRecovery()
    {
        using var slots = new SemaphoreSlim(2, 2);
        using var release = new ManualResetEventSlim();
        try
        {
            await Assert.ThrowsExceptionAsync<TimeoutException>(() => AudioDeviceService.ReadBoundedAsync(
                slots, () => { release.Wait(TimeSpan.FromSeconds(3)); return "old"; }, TimeSpan.FromMilliseconds(20)));
            Assert.AreEqual(1, slots.CurrentCount);
            Assert.AreEqual("new", await AudioDeviceService.ReadBoundedAsync(slots, () => "new", TimeSpan.FromSeconds(1)));
        }
        finally { release.Set(); }
        Assert.IsTrue(SpinWait.SpinUntil(() => slots.CurrentCount == 2, 2000));
        Assert.IsNull(SpatialAudioService.ActiveFormat(Guid.Empty.ToString("B")));
        Assert.IsNull(SpatialAudioService.ActiveFormat(null));
        Assert.IsNull(ApplicationIconService.NormalizeIconPath("test.dll,-1"));
    }

    [TestMethod]
    public void VolumePreservesNewMuteAndChangesRouteOnHotPlug()
    {
        var before = new ApplicationVolumeSnapshot("app", "app", 50, true, true, null) { SourceId = "a" };
        var row = new ApplicationVolumeItemViewModel(before, (_, _, _) => { });
        row.ConfirmVolume(before, 60);
        Assert.IsFalse(row.Snapshot.IsMuted);
        Assert.IsTrue(PanelAudioConfirmationPolicy.VolumeConfirmed(true, "app", 60,
            before with { VolumePercent = 60 }, preserveExternalMute: !row.Snapshot.IsMuted));
        row.SetApplyImmediately(true);
        row.Synchronize(before with { OutputVersion = 3 }, false);
        Assert.AreEqual(3, row.Snapshot.OutputVersion);
        Assert.AreEqual(50, row.VolumePercent);
    }

    [TestMethod]
    public void SpectrumTracksSlowReadersAndDeviceChanges()
    {
        Assert.IsTrue(AudioCapturePump.IsFresh(AudioCapturePump.Melody, 220));
        Assert.AreEqual(.92f, SpectrumAutoGainPolicy.NextPeakHold(0, 1, .05), .00001);
        Assert.AreEqual(Math.Pow(.92, 10), SpectrumAutoGainPolicy.NextPeakHold(0, 1, .5), .00001);
        Assert.AreEqual(1f, SpectrumAutoGainPolicy.NextPeakHold(0, 1, double.NaN));
        Assert.IsTrue(AudioCapturePump.IsFresh(9, 220));
        Assert.IsFalse(AudioCapturePump.IsFresh(9, 320));
        Assert.IsFalse(AudioCapturePump.IsFresh(AudioCapturePump.Music, 220));
        Assert.AreEqual(0f, SpectrumAutoGainPolicy.ComputeGain(float.NaN));
        Assert.AreEqual(0f, SpectrumAutoGainPolicy.NextPeakHold(float.NaN, float.PositiveInfinity));
        Assert.AreEqual(0.42f, SpectrumAutoGainPolicy.NextPeakHold(0, 0.42f, 0));
        Assert.AreEqual(4, AudioMonitorService.SpectrumStride(192000));
        Assert.AreEqual(8, AudioMonitorService.SpectrumStride(384000));
        Assert.AreEqual(512, AudioMonitorService.MelodyWindow(8000));
        Assert.AreEqual(600, AudioMonitorService.ProcessRetryDelay(unchecked((int)0x88890004)));
    }


    [TestMethod]
    public void CpuAndGpuRejectInvalidSnapshots()
    {
        Assert.AreEqual(0, SystemMetricsService.CpuPercent(90, 91));
        Assert.AreEqual(20, SystemMetricsService.CpuPercent(100, 80));
        var pointer = System.Runtime.InteropServices.Marshal.StringToHGlobalUni("pid_2_luid_a");
        try
        {
            Assert.IsFalse(SystemMetricsService.GpuUsageSampler.TryGetEngineKey(pointer, 26, 0, 0, out _));
            Assert.IsFalse(SystemMetricsService.GpuUsageSampler.TryGetEngineKey(pointer, 26, 0, pointer + 26, out _));
            Assert.IsFalse(SystemMetricsService.GpuUsageSampler.TryGetEngineKey(pointer, 24, 0, pointer, out _));
            Assert.IsTrue(SystemMetricsService.GpuUsageSampler.TryGetEngineKey(pointer, 26, 0, pointer, out var key));
            Assert.AreEqual(6, key.Length);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(pointer); }
    }

    [TestMethod]
    public void CachedFontAndLaunchTargetsAreValidated()
    {
        using var resource = new MemoryStream([1, 2, 3, 4]);
        using var cached = new MemoryStream(new byte[4]);
        Assert.IsFalse(App.SameFontContent(resource, cached));
        Assert.AreEqual(0L, resource.Position);
        Assert.IsTrue(QuickLaunchSettings.IsAppId("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"));
        Assert.IsFalse(QuickLaunchSettings.IsAppId("App!Id extra"));
        Assert.IsFalse(QuickLaunchSettings.IsAppId("!"));
        Assert.IsFalse(ExternalLinkLauncher.IsOpenable("https://example.org/\\\"next"));
        Assert.IsTrue(ExternalLinkLauncher.IsOpenable("https://example.org/a b"));
    }


    [STATestMethod]
    public void UpdateCardAdaptsWithoutChangingSystemSettings()
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var card = (UpdateCeremonyCardWindow)Activator.CreateInstance(typeof(UpdateCeremonyCardWindow),
            flags, null, [null, null, true, "2.0.21", false], null)!;
        try
        {
            card.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
            card.GetType().GetMethod("RevealChangelogRowsInstant", flags)!.Invoke(card, null);
            var root = (FrameworkElement)card.FindName("CardRoot");
            var area = new Rect(0, 0, 512, 268);
            void Render(bool contrast)
            {
                card.GetType().GetMethod("ApplyContrast", flags)!.Invoke(card, [contrast]);
                card.GetType().GetMethod("FitCard", flags)!.Invoke(card, [area]);
                root.Measure(new Size(card.Width, double.PositiveInfinity));
                root.Arrange(new Rect(0, 0, card.Width, root.DesiredSize.Height));
                root.UpdateLayout();
                Assert.IsTrue(card.Width <= area.Width - 15);
                Assert.IsTrue(root.DesiredSize.Height <= area.Height - 14, root.DesiredSize.ToString());
                if (contrast)
                {
                    Assert.AreSame(SystemColors.WindowBrush, card.Resources["UpdatePaper"]);
                    Assert.AreSame(SystemColors.HighlightTextBrush, card.Resources["UpdatePrimaryText"]);
                }
                var image = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)Math.Ceiling(root.ActualWidth * 2), (int)Math.Ceiling(root.ActualHeight * 2), 192, 192,
                    System.Windows.Media.PixelFormats.Pbgra32);
                image.Render(root);
                if (Environment.GetEnvironmentVariable("MELOS_AUDIT_VISUALS") is { } output)
                {
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                    using var stream = File.Create(Path.Combine(output, $"update-192-{contrast}.png"));
                    encoder.Save(stream);
                }
            }
            Render(false);
            var paper = card.Resources["UpdatePaper"];
            Render(true);
            Render(false);
            Assert.AreSame(paper, card.Resources["UpdatePaper"]);
            var palette = new ResourceDictionary();
            SettingsGlassPalette.ApplyWorkspace(palette, System.Windows.Media.Colors.Black, System.Windows.Media.Colors.Blue, false, true);
            foreach (var key in new[] { "PopupControlHover", "PopupPressed", "PopupButtonHover" })
                Assert.AreSame(SystemColors.HighlightBrush, palette[$"AfSettings{key}Brush"]);
            Assert.AreSame(SystemColors.HighlightTextBrush, palette["AfSettingsPopupHoverTextBrush"]);
        }
        finally { card.Close(); }
    }

    [TestMethod]
    public void MachineInstallUsesMachineRuntimeAndRetainsCrossSessionGuard()
    {
        string setup = Source("installer/AFMediaBar.iss");
        StringAssert.Contains(setup, "while InstalledImageInUse do");
        StringAssert.Contains(setup, "RmGetList@rstrtmgr.dll");
        StringAssert.Contains(setup, "RegisterUsagePath(Session, 1, Address");
        Assert.IsFalse(setup.Contains("CheckForMutexes(", StringComparison.Ordinal));
        StringAssert.Contains(setup, "if IsAdminInstallMode then Exit;");
        StringAssert.Contains(setup, "Result := LastError = 87");
        StringAssert.Contains(setup, "LastError = 5");
        StringAssert.Contains(Source("src/AFMediaBar/App.xaml.cs"), "if (!_updates.IsPortable)");
    }

}
