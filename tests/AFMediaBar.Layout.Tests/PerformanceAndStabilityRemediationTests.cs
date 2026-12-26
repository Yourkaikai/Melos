using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 针对 Melos V1.3 性能与稳定性专项治理的回归测试，覆盖主色复合键缓存隔离、全屏样式与显示器交集判定、
/// 任务栏覆盖窗口日志降噪、WASAPI 回环重新激活回退、Lyricify 遗留任务异常观察、浏览器标题预过滤及专注模式前后端契约。
/// Regression tests for Melos V1.3 performance and stability remediations across dominant-color caching,
/// fullscreen detection, taskbar overlay filtering, WASAPI fallback, Lyricify task fault observation, and Focus Mode contracts.
/// </summary>
[TestClass]
public sealed class PerformanceAndStabilityRemediationTests
{
    [TestMethod]
    public void BitmapHelper_CompositeCacheKey_DoesNotPoisonMultiColorWithSingleColorWarmup()
    {
        ArtworkLoader.ClearCache();
        BitmapHelper.ClearCache();

        // Encode a 16x16 4-quadrant multi-color PNG so 1-color and 3-color queries have distinct valid results.
        var wb = new WriteableBitmap(16, 16, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[16 * 16 * 4];
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                int idx = (y * 16 + x) * 4;
                if (x < 8 && y < 8)
                {
                    pixels[idx] = 0x44; pixels[idx + 1] = 0x22; pixels[idx + 2] = 0xFF; pixels[idx + 3] = 0xFF;
                }
                else if (x >= 8 && y < 8)
                {
                    pixels[idx] = 0x88; pixels[idx + 1] = 0xCC; pixels[idx + 2] = 0x22; pixels[idx + 3] = 0xFF;
                }
                else if (x < 8)
                {
                    pixels[idx] = 0xFF; pixels[idx + 1] = 0x66; pixels[idx + 2] = 0x33; pixels[idx + 3] = 0xFF;
                }
                else
                {
                    pixels[idx] = 0x10; pixels[idx + 1] = 0xCC; pixels[idx + 2] = 0xFF; pixels[idx + 3] = 0xFF;
                }
            }
        }

        wb.WritePixels(new Int32Rect(0, 0, 16, 16), pixels, 16 * 4, 0);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(wb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        byte[] pngBytes = ms.ToArray();

        // Seed a sentinel active hash, then decode with updateCurrentHash: false (simulating background URL fetch).
        byte[] sentinelPng = CreateSolidPng(4, 4, 0x30, 0x50, 0x90);
        var (_, sentinelHash) = ArtworkLoader.DecodeThumbnailBytes(sentinelPng, 64, updateCurrentHash: true, CancellationToken.None);
        Assert.AreNotEqual(0, sentinelHash);

        var (quadImage, quadHash) = ArtworkLoader.DecodeThumbnailBytes(pngBytes, 64, updateCurrentHash: false, CancellationToken.None);
        Assert.IsNotNull(quadImage);
        Assert.AreNotEqual(0, quadHash);
        Assert.AreNotEqual(sentinelHash, quadHash);
        Assert.AreEqual(sentinelHash, ArtworkLoader.CurrentThumbnailHash, "Background decode must not clobber CurrentThumbnailHash.");

        // Warm single-color entry first (matching MediaSnapshotBuilder.LoadSmtcArtworkAsync warmup).
        var single = BitmapHelper.GetDominantColorsForHash(quadHash, 1);
        Assert.AreEqual(1, single.Count);
        Assert.IsTrue(single[0].IsFrozen);

        // Requesting 3 colors for the exact same image hash must NOT return the cached 1-color list.
        var multi = BitmapHelper.GetDominantColorsForHash(quadHash, 3);
        Assert.IsTrue(multi.Count >= 2, $"Expected multi-color palette for colorCount=3, got {multi.Count}.");
        Assert.IsTrue(multi.All(b => b.IsFrozen));
    }

    [TestMethod]
    public void MainWindow_FullscreenDetection_RequiresFullWsCaptionAndIntersectsMonitorBounds()
    {
        const int WsBorder = 0x0080_0000;
        const int WsDlgFrame = 0x0040_0000;
        const int WsCaption = WsBorder | WsDlgFrame; // 0x00C0_0000
        const int WsPopup = unchecked((int)0x8000_0000);

        Assert.IsTrue(MainWindow.HasWindowCaptionStyle(WsCaption));
        Assert.IsFalse(
            MainWindow.HasWindowCaptionStyle(WsPopup | WsBorder),
            "Borderless fullscreen windows carrying WS_BORDER alone must not be misclassified as captioned.");
        Assert.IsFalse(MainWindow.HasWindowCaptionStyle(WsDlgFrame));

        // Window entirely on secondary left monitor (-1920..0) has 0% intersection with primary monitor (0..1920).
        double disjoint = MainWindow.ComputeMonitorIntersectionCoverage(
            -1920, 0, 0, 1080,
            0, 0, 1920, 1080);
        Assert.AreEqual(0.0, disjoint, 1e-6);

        double halfOverlap = MainWindow.ComputeMonitorIntersectionCoverage(
            -960, 0, 960, 1080,
            0, 0, 1920, 1080);
        Assert.AreEqual(0.5, halfOverlap, 1e-6);

        double fullCover = MainWindow.ComputeMonitorIntersectionCoverage(
            0, 0, 3840, 2160,
            0, 0, 3840, 2160);
        Assert.AreEqual(1.0, fullCover, 1e-6);
    }

    [TestMethod]
    public void TaskbarOccupiedAreaProbe_OverlayLogFilter_ExcludesNormalDesktopWindows()
    {
        Assert.IsFalse(TaskbarOccupiedAreaProbe.ShouldLogRejectedOverlay(TaskbarOverlayRejection.None));
        Assert.IsFalse(TaskbarOccupiedAreaProbe.ShouldLogRejectedOverlay(TaskbarOverlayRejection.NotOverTaskbar));
        Assert.IsFalse(TaskbarOccupiedAreaProbe.ShouldLogRejectedOverlay(TaskbarOverlayRejection.TooTall));
        Assert.IsFalse(TaskbarOccupiedAreaProbe.ShouldLogRejectedOverlay(TaskbarOverlayRejection.TooWide));
        Assert.IsTrue(TaskbarOccupiedAreaProbe.ShouldLogRejectedOverlay(TaskbarOverlayRejection.NotShellOwned));
    }

    [TestMethod]
    public void AudioMonitorService_TryInitializeLoopback_RebuildsClientBeforeFallbackOnlyOnHiddenFlagFailure()
    {
        int fallbackRebuildCalls = 0;
        var seenFlags = new List<uint>();

        bool firstAttemptSucceeded = AudioMonitorService.TryInitializeLoopback(
            flags =>
            {
                seenFlags.Add(flags);
                return 0; // S_OK on hidden-session flags
            },
            () => fallbackRebuildCalls++);

        Assert.IsTrue(firstAttemptSucceeded);
        Assert.AreEqual(0, fallbackRebuildCalls);
        Assert.AreEqual(1, seenFlags.Count);
        Assert.AreEqual(AudioMonitorService.LoopbackHiddenSessionFlags, seenFlags[0]);

        seenFlags.Clear();
        bool fallbackSucceeded = AudioMonitorService.TryInitializeLoopback(
            flags =>
            {
                seenFlags.Add(flags);
                return flags == AudioMonitorService.LoopbackHiddenSessionFlags
                    ? unchecked((int)0x80070057) // E_INVALIDARG from exotic driver
                    : 0;
            },
            () => fallbackRebuildCalls++);

        Assert.IsTrue(fallbackSucceeded);
        Assert.AreEqual(1, fallbackRebuildCalls, "Must release and re-activate a fresh IAudioClient before retrying Initialize.");
        CollectionAssert.AreEqual(
            new[] { AudioMonitorService.LoopbackHiddenSessionFlags, AudioMonitorService.AudioClientStreamFlagsLoopback },
            seenFlags);
    }

    [TestMethod]
    public void LyricifyHttpTimeoutConfig_ObserveFault_MarksAbandonedFaultedTaskExceptionObserved()
    {
        var unobservedExceptions = new List<Exception>();
        void Handler(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            unobservedExceptions.Add(e.Exception);
            e.SetObserved();
        }

        TaskScheduler.UnobservedTaskException += Handler;
        try
        {
            CreateAndAbandonObservedFaultedTask("melos-lyricify-timeout-sentinel");
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            bool leakedSentinel = unobservedExceptions.Any(ex =>
                ex.ToString().Contains("melos-lyricify-timeout-sentinel", StringComparison.Ordinal));
            Assert.IsFalse(leakedSentinel, "ObserveFault must observe late exceptions on abandoned Lyricify tasks.");
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Handler;
        }
    }

    [TestMethod]
    public void YouTubeMusicFavorite_BrowserCaptionPreFilter_SkipsIrrelevantElectronAndBrowserWindows()
    {
        Assert.IsFalse(YouTubeMusicFavorite.IsCandidateBrowserCaption(null, null));
        Assert.IsFalse(YouTubeMusicFavorite.IsCandidateBrowserCaption("   ", null));
        Assert.IsFalse(YouTubeMusicFavorite.IsCandidateBrowserCaption("Antigravity - Melos-Release", null));
        Assert.IsFalse(YouTubeMusicFavorite.IsCandidateBrowserCaption("GitHub - Google Chrome", null));
        Assert.IsTrue(YouTubeMusicFavorite.IsCandidateBrowserCaption("YouTube Music - Google Chrome", null));

        var expected = MediaSnapshot.Disconnected with { Title = "还是会寂寞", Artist = "陈绮贞", IsConnected = true };
        Assert.IsTrue(YouTubeMusicFavorite.IsCandidateBrowserCaption("还是会寂寞 - 陈绮贞 - Microsoft Edge", expected));
        Assert.IsFalse(YouTubeMusicFavorite.IsCandidateBrowserCaption("Settings - Microsoft Edge", expected));
    }

    [TestMethod]
    public void FocusLyricsWindow_OcclusionAndTimelineSyncPolicy_DetectsCoveredFullscreenAndWidensJitterThreshold()
    {
        Assert.IsTrue(
            FocusLyricsWindow.PlayingPositionSyncThresholdSeconds >= 0.08,
            "Playing timeline sync threshold must tolerate normal SMTC poll jitter without 120 Hz IPC floods.");

        var monitorRect = new NativeMethods.RECT { Left = 0, Top = 0, Right = 3840, Bottom = 2160 };
        var workRect = new NativeMethods.RECT { Left = 0, Top = 0, Right = 3840, Bottom = 2112 };

        // Fullscreen game completely covering borderless fullscreen Focus window.
        Assert.IsTrue(FocusLyricsWindow.IsRectOccludingTarget(
            monitorRect, monitorRect, workRect, isTargetFullScreen: true, isForegroundMaximized: false));

        // Maximized desktop app covering work area while Focus is borderless fullscreen on the same monitor.
        Assert.IsTrue(FocusLyricsWindow.IsRectOccludingTarget(
            workRect, monitorRect, workRect, isTargetFullScreen: true, isForegroundMaximized: true));

        // Floating normal window partially overlapping Focus must NOT suspend Focus rendering.
        var smallWindow = new NativeMethods.RECT { Left = 300, Top = 200, Right = 1500, Bottom = 1000 };
        Assert.IsFalse(FocusLyricsWindow.IsRectOccludingTarget(
            smallWindow, monitorRect, workRect, isTargetFullScreen: true, isForegroundMaximized: false));
    }

    [TestMethod]
    public void FocusFrontendAssets_EnforcePausedCompileWakeupInitialTierAndZeroCopySeaVideo()
    {
        string repoRoot = ResolveRepoRoot();
        string focusDir = Path.Combine(repoRoot, "src", "AFMediaBar", "Assets", "Focus");
        Assert.IsTrue(Directory.Exists(focusDir), $"Missing Focus assets directory: {focusDir}");

        string viewerJs = File.ReadAllText(Path.Combine(focusDir, "viewer.js"));
        string gradflowJs = File.ReadAllText(Path.Combine(focusDir, "gradflow-engine.js"));
        string mistJs = File.ReadAllText(Path.Combine(focusDir, "mist.js"));
        string seaJs = File.ReadAllText(Path.Combine(focusDir, "sea-background.js"));
        string stageCss = File.ReadAllText(Path.Combine(focusDir, "stage.css"));

        // Cold-start ?tier= query param parsed before initial chooseStage
        StringAssert.Contains(viewerJs, "URLSearchParams(location.search).get('tier')");
        // Paused async background readiness must repaint without requiring prefers-reduced-motion
        Assert.IsFalse(
            viewerJs.Contains("event.detail === activeStage.id && motionQuery.matches", StringComparison.Ordinal),
            "focusbackgroundready must not block paused cold-open repaints behind motionQuery.matches.");
        StringAssert.Contains(viewerJs, "isTransitioning");

        // Async shader compile readiness watched while paused as well as reduced-motion
        StringAssert.Contains(gradflowJs, "reduced || paused");
        StringAssert.Contains(mistJs, "frame.reduced || frame.paused");

        // 4K video reserved for >2880x1620 on high tier only; .sea-stage-layer keeps zero-copy NV12 (no CSS blur filter)
        StringAssert.Contains(seaJs, "2880");
        StringAssert.Contains(seaJs, "1620");
        Assert.IsFalse(
            stageCss.Contains("body[data-bg-blur=\"on\"] .sea-stage-layer {\n  filter: blur", StringComparison.Ordinal) ||
            stageCss.Contains("body[data-bg-blur=\"on\"] .sea-stage-layer {\r\n  filter: blur", StringComparison.Ordinal) ||
            stageCss.Contains("#bg-canvas,\nbody[data-bg-blur=\"on\"] .sea-stage-layer", StringComparison.Ordinal) ||
            stageCss.Contains("#bg-canvas,\r\nbody[data-bg-blur=\"on\"] .sea-stage-layer", StringComparison.Ordinal),
            ".sea-stage-layer must not carry CSS filter: blur(), which breaks DirectComposition NV12 hardware video promotion.");
    }

    [TestMethod]
    public void Bug900_MissedDisplayMessageRequiresAnAwakeUnlockedSession()
    {
        using var power = new PowerStateMonitor();
        using var catalog = new MediaSessionCatalog();
        using var trimmer = new ProcessMemoryTrimmer();
        using var coordinator = new MemoryPruneCoordinator(power, catalog, trimmer, []);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        typeof(MemoryPruneCoordinator).GetField("_level", flags)!.SetValue(coordinator, MemoryPruneLevel.DisplayOff);
        foreach (var name in new[] { "_isSessionLocked", "_isSuspended", "_isDisplayOff" })
        {
            var value = typeof(PowerStateMonitor).GetField(name, flags)!;
            value.SetValue(power, true);
            coordinator.RecoverMissedDisplayOn();
            Assert.AreEqual(MemoryPruneLevel.DisplayOff, coordinator.CurrentLevel);
            value.SetValue(power, false);
        }
        coordinator.RecoverMissedDisplayOn();
        Assert.AreEqual(MemoryPruneLevel.None, coordinator.CurrentLevel);
    }

    [TestMethod]
    public void Bug569_PanelInputResumesIdleOnceWithoutPollingOrWakingLockedSessions()
    {
        using var power = new PowerStateMonitor();
        using var catalog = new MediaSessionCatalog();
        using var trimmer = new ProcessMemoryTrimmer();
        using var coordinator = new MemoryPruneCoordinator(power, catalog, trimmer, []);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var level = typeof(MemoryPruneCoordinator).GetField("_level", flags)!;
        int probes = 0, changes = 0;
        coordinator.SetPlaybackActivityProvider(() => { probes++; return false; });
        coordinator.LevelChanged += (_, _) => changes++;
        foreach (var state in new[] { MemoryPruneLevel.Suspended, MemoryPruneLevel.DisplayOff, MemoryPruneLevel.None })
        {
            level.SetValue(coordinator, state);
            coordinator.ResumeOnPanelInput();
            Assert.AreEqual(state, coordinator.CurrentLevel);
        }
        level.SetValue(coordinator, MemoryPruneLevel.Idle);
        foreach (string field in new[] { "_isSuspended", "_isSessionLocked", "_isDisplayOff" })
        {
            var signal = typeof(PowerStateMonitor).GetField(field, flags)!;
            signal.SetValue(power, true);
            coordinator.ResumeOnPanelInput();
            Assert.AreEqual(MemoryPruneLevel.Idle, coordinator.CurrentLevel);
            signal.SetValue(power, false);
        }
        Assert.AreEqual(0, changes);
        coordinator.ResumeOnPanelInput();
        coordinator.ResumeOnPanelInput();
        Assert.AreEqual(MemoryPruneLevel.None, coordinator.CurrentLevel);
        Assert.AreEqual(1, changes);
        Assert.AreEqual(0, probes);

        var host = File.ReadAllText(Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml.cs"));
        int queued = host.IndexOf("private void ScheduleOpenFullPanelRequested(", StringComparison.Ordinal);
        int posted = host.IndexOf("Dispatcher.BeginInvoke(", queued, StringComparison.Ordinal);
        int resume = host.IndexOf("_memoryPruneCoordinator.ResumeOnPanelInput()", posted, StringComparison.Ordinal);
        int check = host.IndexOf("await CanDispatchPanelAsync(", resume, StringComparison.Ordinal);
        int end = host.IndexOf("internal Task<bool> CheckPanelHostAsync", check, StringComparison.Ordinal);
        StringAssert.Contains(host[posted..resume], "version != _panelRequestVersion");
        StringAssert.Contains(host[check..end], "DispatcherPriority.Normal");
        int controls = host.IndexOf("MediaControl.ApplyBackgroundPruneLevel(level)", StringComparison.Ordinal);
        int timers = host.IndexOf("ResumeOperationalTimers();", controls, StringComparison.Ordinal);
        StringAssert.Contains(host[controls..timers], "if (!wasSuspended && !IsBackgroundPruned)");
    }

    [TestMethod]
    public void Bug559_PanelIdleAndCloseKeepTheWorkingSetForTheNextClick()
    {
        Assert.AreEqual(7, (int)MemoryTrimTrigger.PanelIdleExpired);
        Assert.AreEqual(MemoryTrimStrength.Gentle, MemoryTrimPolicy.ResolveStrength(MemoryTrimTrigger.PanelIdleExpired));
        Assert.AreEqual(MemoryTrimStrength.Gentle, MemoryTrimPolicy.ResolveStrength(MemoryTrimTrigger.PanelClosed));
        Assert.IsFalse(MemoryTrimPolicy.IsManual(MemoryTrimTrigger.PanelIdleExpired));
    }

    [TestMethod]
    public void MemoryPruneCoordinator_PruneAfterPanelIdle_NotifiesIdleParticipantsAndIsolatesFailures()
    {
        var throwingParticipant = new RecordingIdlePrunable("throwing", shouldThrow: true);
        var healthyParticipant = new RecordingIdlePrunable("healthy", shouldThrow: false);

        using var power = new PowerStateMonitor();
        using var catalog = new MediaSessionCatalog();
        using var trimmer = new ProcessMemoryTrimmer();
        using var coordinator = new MemoryPruneCoordinator(
            power,
            catalog,
            trimmer,
            new IMemoryPrunable[] { throwingParticipant, healthyParticipant });

        coordinator.PruneAfterPanelIdle();

        Assert.AreEqual(1, throwingParticipant.IdlePruneCount);
        Assert.AreEqual(1, healthyParticipant.IdlePruneCount, "Healthy participant must still prune after an earlier participant throws.");
    }

    [TestMethod]
    public void ArtworkLoaderAndCaches_DownscaleOversizedWithoutUpscalingSmallAndTrimToActiveTrack()
    {
        ArtworkLoader.ClearCache();
        BitmapHelper.ClearCache();
        Assert.AreEqual(0, ArtworkLoader.CachedThumbnailCount, "Thumbnail cache must be lazy (0 entries when cleared).");
        Assert.AreEqual(0, BitmapHelper.CachedPaletteCount, "Dominant-color cache must be lazy (0 entries when cleared).");

        // 1. Oversized 800x400 cover decoded with cap=256 downscales preserving 2:1 aspect ratio.
        byte[] largeWidePng = CreateSolidPng(800, 400, 0x20, 0x80, 0xE0);
        var (downscaled, largeHash) = ArtworkLoader.DecodeThumbnailBytes(largeWidePng, maxThumbnailSize: 256, updateCurrentHash: true, CancellationToken.None);
        Assert.IsNotNull(downscaled);
        Assert.IsTrue(downscaled.IsFrozen);
        Assert.AreEqual(256, downscaled.PixelWidth);
        Assert.AreEqual(128, downscaled.PixelHeight);

        // 2. Small 48x48 thumbnail decoded with cap=256 is NEVER upscaled (so resolution upgrade policy still detects blurry covers).
        byte[] tinyPng = CreateSolidPng(48, 48, 0x60, 0xA0, 0x30);
        var (tinyDecoded, tinyHash) = ArtworkLoader.DecodeThumbnailBytes(tinyPng, maxThumbnailSize: 256, updateCurrentHash: true, CancellationToken.None);
        Assert.IsNotNull(tinyDecoded);
        Assert.IsTrue(tinyDecoded.IsFrozen);
        Assert.AreEqual(48, tinyDecoded.PixelWidth);
        Assert.AreEqual(48, tinyDecoded.PixelHeight);

        // 3. Populate a 3rd active track, extract palettes for all 3, then trim both caches to only the active track.
        byte[] activePng = CreateSolidPng(64, 64, 0xD0, 0x40, 0x90);
        var (activeDecoded, activeHash) = ArtworkLoader.DecodeThumbnailBytes(activePng, maxThumbnailSize: 256, updateCurrentHash: true, CancellationToken.None);
        Assert.IsNotNull(activeDecoded);
        Assert.AreEqual(3, ArtworkLoader.CachedThumbnailCount);

        _ = BitmapHelper.GetDominantColorsForHash(largeHash, 2);
        _ = BitmapHelper.GetDominantColorsForHash(tinyHash, 2);
        _ = BitmapHelper.GetDominantColorsForHash(activeHash, 1);
        _ = BitmapHelper.GetDominantColorsForHash(activeHash, 3);
        Assert.AreEqual(4, BitmapHelper.CachedPaletteCount);

        ArtworkLoader.TrimCacheToActive();
        BitmapHelper.TrimCacheToActive(activeHash);

        Assert.AreEqual(1, ArtworkLoader.CachedThumbnailCount, "Only the single active track thumbnail should survive idle trim.");
        Assert.IsTrue(ArtworkLoader.TryGetCachedThumbnail(activeHash, out var retainedThumb) && retainedThumb is not null);
        Assert.IsFalse(ArtworkLoader.TryGetCachedThumbnail(largeHash, out _));
        Assert.AreEqual(2, BitmapHelper.CachedPaletteCount, "Only the active track's palette entries should survive idle trim.");

        // 4. NetEase studio-master cover URL normalization prevents multi-MB 3000x3000 LOH downloads.
        var rawNetEase = new Uri("https://p1.music.126.net/abcDEF123==/109951169999.jpg");
        Assert.AreEqual("https://p1.music.126.net/abcDEF123==/109951169999.jpg?param=300y300", ArtworkLoader.NormalizeArtworkUri(rawNetEase).AbsoluteUri);

        var alreadySized = new Uri("https://p2.music.126.net/abcDEF123==/109951169999.jpg?param=500y500");
        Assert.AreEqual(alreadySized.AbsoluteUri, ArtworkLoader.NormalizeArtworkUri(alreadySized).AbsoluteUri);

        var qqCover = new Uri("https://y.gtimg.cn/music/photo_new/T002R300x300M000001.jpg");
        Assert.AreEqual(qqCover.AbsoluteUri, ArtworkLoader.NormalizeArtworkUri(qqCover).AbsoluteUri);

        // 5. LruCache.TrimToCount evicts oldest entries and updates CurrentCost accurately.
        var costCache = new LruCache<string, int>(8, costSelector: static v => v, maximumCost: 10_000);
        costCache.Set("old", 100);
        costCache.Set("mid", 200);
        costCache.Set("new", 300);
        costCache.TrimToCount(1);
        Assert.AreEqual(1, costCache.Count);
        Assert.AreEqual(300, costCache.CurrentCost);
        Assert.IsTrue(costCache.TryGetValue("new", out _));
        Assert.IsFalse(costCache.TryGetValue("old", out _));
    }

    [TestMethod]
    public void MainWindow_AuxiliarySurfaceIdleReclaim_Enforces15SecondTimeoutAndBlocksWhenAnySurfaceOpen()
    {
        // Tightened from 60s to 15s so closed auxiliary panels/flyouts tear down hidden HWNDs and reclaim Working Set promptly.
        Assert.AreEqual(TimeSpan.FromSeconds(15), MainWindow.AuxiliarySurfaceIdleTimeout);

        Assert.IsTrue(MainWindow.CanReclaimIdleAuxiliarySurfaces(
            isHostClosing: false,
            activeFullPanelCount: 0,
            isSettingsWindowOpen: false,
            isFocusWindowOpen: false,
            isAudioFlyoutVisible: false,
            isCompactFlyoutVisible: false,
            isNotificationVisible: false));

        Assert.IsFalse(MainWindow.CanReclaimIdleAuxiliarySurfaces(true, 0, false, false, false, false, false));
        Assert.IsFalse(MainWindow.CanReclaimIdleAuxiliarySurfaces(false, 1, false, false, false, false, false));
        Assert.IsFalse(MainWindow.CanReclaimIdleAuxiliarySurfaces(false, 0, true, false, false, false, false));
        Assert.IsFalse(MainWindow.CanReclaimIdleAuxiliarySurfaces(false, 0, false, true, false, false, false));
        Assert.IsFalse(MainWindow.CanReclaimIdleAuxiliarySurfaces(false, 0, false, false, true, false, false));
        Assert.IsFalse(MainWindow.CanReclaimIdleAuxiliarySurfaces(false, 0, false, false, false, true, false));
        Assert.IsFalse(MainWindow.CanReclaimIdleAuxiliarySurfaces(false, 0, false, false, false, false, true));
    }

    private sealed class RecordingIdlePrunable(string name, bool shouldThrow) : IMemoryPrunable, IPanelIdleMemoryPrunable
    {
        public string PruneParticipantName => name;
        public int IdlePruneCount { get; private set; }

        public void Prune(MemoryPruneLevel level)
        {
        }

        public void PruneAfterPanelIdle()
        {
            IdlePruneCount++;
            if (shouldThrow)
                throw new InvalidOperationException("Simulated idle-prune participant error.");
        }
    }

    private static void CreateAndAbandonObservedFaultedTask(string marker)
    {
        var tcs = new TaskCompletionSource<string>();
        LyricifyHttpTimeoutConfig.ObserveFault(tcs.Task);
        tcs.SetException(new HttpRequestException(marker));
    }

    private static byte[] CreateSolidPng(int width, int height, byte b, byte g, byte r)
    {
        var wb = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 0xFF;
        }
        wb.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(wb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static string ResolveRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "AFMediaBar", "AFMediaBar.csproj")))
                return current.FullName;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Melos-Release repository root.");
    }
}
