using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
