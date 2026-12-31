using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// V1.4.3 任务栏小胶囊垂直居中、高频性能治理、Apple Music/NPSMSvc 节流与社区 PR #12/#15 回归测试。
/// Regression tests for V1.4.3 collapsed capsule vertical alignment, high-frequency performance governance,
/// Apple Music/NPSMSvc throttling, and community PR #12/#15 integrations.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PerfAlignmentAndCommunityPrTests
{
    [TestCleanup]
    public void TearDown()
    {
        SettingsManager.ResetAll();
    }

    // ==================== Task 1: Collapsed Small Capsule Vertical Alignment ====================

    [TestMethod]
    public void TaskbarHorizontalLayoutUsesSymmetricBorder()
    {
        var layout = LayoutPresets.GetLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
        Assert.IsNotNull(layout.Canvas.Border);
        Assert.AreEqual(1.0, layout.Canvas.Border.Thickness, 0.001);
        Assert.IsFalse(layout.Canvas.Border.TopOnly, "Asymmetric TopOnly border shifts collapsed taskbar content downward/upward relative to outer geometry.");
    }

    [TestMethod]
    [DataRow(48, 36, 1.0, 6)]   // even slack 12 -> 6px top / 6px bottom
    [DataRow(60, 45, 1.25, 8)]  // odd slack 15 -> 8px top / 7px bottom (no upward bias)
    [DataRow(72, 54, 1.5, 9)]   // even slack 18 -> 9px top / 9px bottom
    [DataRow(84, 63, 1.75, 11)] // odd slack 21 -> 11px top / 10px bottom
    [DataRow(40, 48, 1.0, 0)]   // negative overflow clamps safely to 0
    public void PlacementCalculatorBalancesOddCrossAxisSlackWithoutUpwardBias(
        int crossLength,
        int crossSize,
        double dpiScale,
        int expectedCross)
    {
        var range = new TaskbarPrimaryRange(0, 1200);
        var placement = TaskbarBarPlacementCalculator.Calculate(
            primaryLength: 1920,
            primarySize: 300,
            crossLength: crossLength,
            crossSize: crossSize,
            preferredRange: range,
            position: TaskbarBarPosition.Start,
            manualPadding: 0,
            crossAxisOffsetDip: 0,
            dpiScale: dpiScale,
            edgePadding: 0);

        Assert.AreEqual(expectedCross, placement.Cross);
    }

    [STATestMethod]
    public void IdleCollapsedCapsuleHasZeroBorderAndRestWidgetsCenterWithoutFixedHeightClipping()
    {
        var control = new TaskBarMediaControl();
        control.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
        control.ApplyTaskbarExperienceSettings();

        var mainBorder = (Border)control.FindName("MainBorder");
        Assert.AreEqual(new Thickness(0), mainBorder.BorderThickness,
            "Disconnected idle capsule must zero MainBorder.BorderThickness so the 32 DIP idle disc stays concentric inside the 36 DIP canvas.");

        var connected = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            IsPlaying = true,
            SourceId = "Test.Player",
            SourceName = "Test",
            Title = "测试曲目",
            Artist = "测试歌手",
            Duration = 180,
            Position = 12,
            TimelineUpdatedAt = DateTimeOffset.UtcNow
        };
        SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with
        {
            SpectrumVisible = true
        };
        control.UpdateSongInfo(connected);
        Assert.AreEqual(new Thickness(1), mainBorder.BorderThickness,
            "Connected capsule must immediately sync MainBorder.BorderThickness to 1 DIP on first connect.");

        var restSpectrum = (Border)control.FindName("TaskbarSpectrumHoverSurface");
        Assert.AreEqual(VerticalAlignment.Center, restSpectrum.VerticalAlignment);
        Assert.IsTrue(double.IsNaN(restSpectrum.Height), "Rest widgets should center naturally with MaxHeight instead of pinning Height + Top alignment.");
        Assert.IsTrue(double.IsFinite(restSpectrum.MaxHeight) && restSpectrum.MaxHeight > 0);
    }

    // ==================== Task 2: High-Frequency Performance Governance ====================

    [TestMethod]
    public void ProgressTimerIntervalScalesWithTierAndStaysFastDuringInteraction()
    {
        Assert.AreEqual(TimeSpan.FromMilliseconds(200),
            TaskBarMediaControl.ResolveProgressTimerInterval(HardwarePerformanceTier.Minimal, isScrubbing: false, transportConfirmPending: false));
        Assert.AreEqual(TimeSpan.FromMilliseconds(100),
            TaskBarMediaControl.ResolveProgressTimerInterval(HardwarePerformanceTier.Efficiency, isScrubbing: false, transportConfirmPending: false));
        Assert.AreEqual(TimeSpan.FromMilliseconds(50),
            TaskBarMediaControl.ResolveProgressTimerInterval(HardwarePerformanceTier.Balanced, isScrubbing: false, transportConfirmPending: false));
        Assert.AreEqual(TimeSpan.FromMilliseconds(50),
            TaskBarMediaControl.ResolveProgressTimerInterval(HardwarePerformanceTier.High, isScrubbing: false, transportConfirmPending: false));

        // Interactive scrub or pending transport confirmation always stays at 50 ms even in Minimal tier.
        Assert.AreEqual(TimeSpan.FromMilliseconds(50),
            TaskBarMediaControl.ResolveProgressTimerInterval(HardwarePerformanceTier.Minimal, isScrubbing: true, transportConfirmPending: false));
        Assert.AreEqual(TimeSpan.FromMilliseconds(50),
            TaskBarMediaControl.ResolveProgressTimerInterval(HardwarePerformanceTier.Minimal, isScrubbing: false, transportConfirmPending: true));
    }

    [TestMethod]
    public void ProgressBarQuantizationSkipsSubPixelNoiseButAllowsVisibleStepsAndBoundaries()
    {
        // 240s track on a 240 DIP rail at 1.0 DPI -> 1 pixel = 1.0 second.
        Assert.IsFalse(TaskBarMediaControl.ShouldUpdateProgressBarValue(
            currentValue: 10.0, nextValue: 10.2, maximum: 240.0, actualWidthDip: 240.0, dpiScale: 1.0, HardwarePerformanceTier.Minimal));
        Assert.IsTrue(TaskBarMediaControl.ShouldUpdateProgressBarValue(
            currentValue: 10.0, nextValue: 11.0, maximum: 240.0, actualWidthDip: 240.0, dpiScale: 1.0, HardwarePerformanceTier.Minimal));

        // Efficiency/High uses 0.5px threshold -> 0.2s skipped, 0.5s applied.
        Assert.IsFalse(TaskBarMediaControl.ShouldUpdateProgressBarValue(
            currentValue: 10.0, nextValue: 10.2, maximum: 240.0, actualWidthDip: 240.0, dpiScale: 1.0, HardwarePerformanceTier.Efficiency));
        Assert.IsTrue(TaskBarMediaControl.ShouldUpdateProgressBarValue(
            currentValue: 10.0, nextValue: 10.5, maximum: 240.0, actualWidthDip: 240.0, dpiScale: 1.0, HardwarePerformanceTier.Efficiency));

        // Boundaries (0 and max) and forced sync always update.
        Assert.IsTrue(TaskBarMediaControl.ShouldUpdateProgressBarValue(
            currentValue: 0.2, nextValue: 0.0, maximum: 240.0, actualWidthDip: 240.0, dpiScale: 1.0, HardwarePerformanceTier.Minimal));
        Assert.IsTrue(TaskBarMediaControl.ShouldUpdateProgressBarValue(
            currentValue: 239.8, nextValue: 240.0, maximum: 240.0, actualWidthDip: 240.0, dpiScale: 1.0, HardwarePerformanceTier.Minimal));
        Assert.IsTrue(TaskBarMediaControl.ShouldUpdateProgressBarValue(
            currentValue: 10.0, nextValue: 10.01, maximum: 240.0, actualWidthDip: 240.0, dpiScale: 1.0, HardwarePerformanceTier.Minimal, force: true));
    }

    [TestMethod]
    public void TierAwareMusicLightSpectrumAndTaskbarPositionIntervalsAreBounded()
    {
        Assert.AreEqual(20, TaskBarMediaControl.ResolveCapsuleMusicLightCapHz(HardwarePerformanceTier.Minimal, 30));
        Assert.AreEqual(30, TaskBarMediaControl.ResolveCapsuleMusicLightCapHz(HardwarePerformanceTier.Efficiency, 60));
        Assert.AreEqual(45, TaskBarMediaControl.ResolveCapsuleMusicLightCapHz(HardwarePerformanceTier.Balanced, 90));
        Assert.AreEqual(60, TaskBarMediaControl.ResolveCapsuleMusicLightCapHz(HardwarePerformanceTier.High, 144));

        Assert.AreEqual(TimeSpan.FromMilliseconds(33), TaskBarMediaControl.ResolveSpectrumFrameInterval(HardwarePerformanceTier.Minimal));
        Assert.AreEqual(TimeSpan.FromMilliseconds(33), TaskBarMediaControl.ResolveSpectrumFrameInterval(HardwarePerformanceTier.Efficiency));
        Assert.AreEqual(TimeSpan.FromMilliseconds(16), TaskBarMediaControl.ResolveSpectrumFrameInterval(HardwarePerformanceTier.High));

        Assert.AreEqual(TimeSpan.FromMilliseconds(3000), TaskbarWindow.ResolvePositionTimerInterval(HardwarePerformanceTier.Minimal));
        Assert.AreEqual(TimeSpan.FromMilliseconds(2500), TaskbarWindow.ResolvePositionTimerInterval(HardwarePerformanceTier.Efficiency));
        Assert.AreEqual(TimeSpan.FromMilliseconds(1500), TaskbarWindow.ResolvePositionTimerInterval(HardwarePerformanceTier.High));

        Assert.AreEqual(TimeSpan.FromSeconds(8), TaskbarWindow.ResolveSteadyOccupiedProbeCacheDuration(HardwarePerformanceTier.Minimal));
        Assert.AreEqual(TimeSpan.FromSeconds(6), TaskbarWindow.ResolveSteadyOccupiedProbeCacheDuration(HardwarePerformanceTier.Efficiency));
        Assert.AreEqual(TimeSpan.FromSeconds(4), TaskbarWindow.ResolveSteadyOccupiedProbeCacheDuration(HardwarePerformanceTier.Balanced));
        Assert.AreEqual(TimeSpan.FromSeconds(3), TaskbarWindow.ResolveSteadyOccupiedProbeCacheDuration(HardwarePerformanceTier.High));
    }

    [TestMethod]
    public void OccupiedAreaServiceSteadyCacheSuppressesRedundantProbesAndUnchangedEvents()
    {
        var probe = new FakeOccupiedProbe();
        var service = new TaskbarOccupiedAreaService(probe);
        int updatedEvents = 0;
        service.SafeRangesUpdated += (_, _) => updatedEvents++;

        var handle = new IntPtr(42);
        var rect = new NativeMethods.RECT { Left = 0, Top = 1032, Right = 1920, Bottom = 1080 };
        var steadyRange = new[] { new TaskbarPrimaryRange(120, 1500) };

        // Initial probe misses cache and raises SafeRangesUpdated once completed.
        Assert.IsFalse(service.TryGetSafePrimaryRanges(handle, rect, LayoutOrientation.Horizontal, 1.0, 20, out _));
        Assert.AreEqual(1, probe.StartCount);
        probe.SucceedNext(steadyRange);
        Assert.AreEqual(1, updatedEvents);

        // Steady-state calls with an extended cache age hit cache without starting another background UIA probe.
        for (int i = 0; i < 4; i++)
        {
            Assert.IsTrue(service.TryGetSafePrimaryRanges(
                handle, rect, LayoutOrientation.Horizontal, 1.0, 20, out var cached, maxCacheAge: TimeSpan.FromSeconds(8)));
            CollectionAssert.AreEqual(steadyRange, cached.ToArray());
        }
        Assert.AreEqual(1, probe.StartCount);
        Assert.AreEqual(1, updatedEvents);

        // BUG-138: only completion changes the token, even if the geometry stays the same.
        Assert.IsTrue(service.TryGetSafePrimaryRanges(handle, rect, LayoutOrientation.Horizontal, 1.0, 20, out _, out long initial));
        Assert.IsTrue(initial > 0);
        Thread.Sleep(380);
        Assert.IsTrue(service.TryGetSafePrimaryRanges(handle, rect, LayoutOrientation.Horizontal, 1.0, 20, out _, out long pending));
        Assert.AreEqual(initial, pending);
        Assert.AreEqual(2, probe.StartCount);
        probe.SucceedNext(steadyRange);
        Assert.AreEqual(1, updatedEvents, "Identical steady-state probe ranges must not trigger redundant SafeRangesUpdated UI passes.");

        Assert.IsTrue(service.TryGetSafePrimaryRanges(handle, rect, LayoutOrientation.Horizontal, 1.0, 20, out _, out long renewed));
        Assert.IsTrue(renewed > pending);

        // When a real taskbar icon change alters the range, SafeRangesUpdated fires immediately.
        var shiftedRange = new[] { new TaskbarPrimaryRange(180, 1500) };
        Thread.Sleep(380);
        Assert.IsTrue(service.TryGetSafePrimaryRanges(handle, rect, LayoutOrientation.Horizontal, 1.0, 20, out _));
        probe.SucceedNext(shiftedRange);
        Assert.AreEqual(2, updatedEvents);

        // InvalidateCache(handle) forces immediate re-probe and fresh initial broadcast even if ranges match.
        service.InvalidateCache(handle);
        Assert.IsFalse(service.TryGetSafePrimaryRanges(
            handle, rect, LayoutOrientation.Horizontal, 1.0, 20, out _, maxCacheAge: TimeSpan.FromSeconds(8)));
        probe.SucceedNext(shiftedRange);
        Assert.AreEqual(3, updatedEvents);
    }

    [TestMethod]
    public void QQAndApplePollIntervalsScaleByTierAndKeepCommandWindowFast()
    {
        // Command window always stays at 120 ms for instant QQ transport confirmation.
        Assert.AreEqual(TimeSpan.FromMilliseconds(120),
            MediaSessionService.ResolveQQPollInterval(inCommandWindow: true, idleOrPaused: false, tierMultiplier: 2.0));
        Assert.AreEqual(TimeSpan.FromMilliseconds(2000),
            MediaSessionService.ResolveQQPollInterval(inCommandWindow: false, idleOrPaused: false, tierMultiplier: 2.0));
        Assert.AreEqual(TimeSpan.FromMilliseconds(1500),
            MediaSessionService.ResolveQQPollInterval(inCommandWindow: false, idleOrPaused: false, tierMultiplier: 1.5));
        Assert.AreEqual(TimeSpan.FromMilliseconds(5000),
            MediaSessionService.ResolveQQPollInterval(inCommandWindow: false, idleOrPaused: true, tierMultiplier: 2.0));

        Assert.AreEqual(TimeSpan.FromMilliseconds(12000),
            MediaSessionService.ResolveAppleSnapshotPollInterval(isPlaying: true, MemoryPruneLevel.None, tierMultiplier: 1.0));
        Assert.AreEqual(TimeSpan.FromMilliseconds(24000),
            MediaSessionService.ResolveAppleSnapshotPollInterval(isPlaying: true, MemoryPruneLevel.None, tierMultiplier: 2.0));
        Assert.AreEqual(TimeSpan.FromMilliseconds(40000),
            MediaSessionService.ResolveAppleSnapshotPollInterval(isPlaying: false, MemoryPruneLevel.Idle, tierMultiplier: 2.0));
    }

    // ==================== Task 3: Apple Music/NPSMSvc Invariants & Draft PR #12 ====================

    [TestMethod]
    public void MediaSessionServiceObeysRule01AndBoundingGuardsInPassiveNativeRefresh()
    {
        var repoRoot = FindRepoRoot();
        var mediaService = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Media", "MediaSessionService.cs"));
        var controlCode = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Components", "TaskBarMediaControl.xaml.cs"));

        // Extract RefreshNativeSnapshotAsync method body and assert zero RequestAsync() / FindCurrentAsync() calls (RULE-01).
        int start = mediaService.IndexOf("private async Task RefreshNativeSnapshotAsync(", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, "RefreshNativeSnapshotAsync must exist.");
        int end = mediaService.IndexOf("private async Task PublishNetEaseReadbackAsync(", start, StringComparison.Ordinal);
        Assert.IsTrue(end > start);
        string refreshBody = string.Join('\n',
            mediaService[start..end]
                .Split('\n')
                .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        Assert.IsFalse(refreshBody.Contains("FindCurrentAsync(", StringComparison.Ordinal),
            "RULE-01 violation: passive RefreshNativeSnapshotAsync must never call NativeMediaTransport.FindCurrentAsync / RequestAsync().");
        Assert.IsFalse(refreshBody.Contains("RequestAsync(", StringComparison.Ordinal),
            "RULE-01 violation: passive RefreshNativeSnapshotAsync must never call RequestAsync().");
        Assert.IsTrue(refreshBody.Contains("GetCurrentControlSession(selected)", StringComparison.Ordinal),
            "Passive native refresh must reuse the catalog's long-lived control session.");

        // Non-sticky command window & play/pause must not force artwork reload.
        Assert.IsTrue(mediaService.Contains("_nativeCommandSessionUntilUtc", StringComparison.Ordinal),
            "_nativeCommandSession must expire after a bounded readback window.");
        Assert.IsTrue(mediaService.Contains("ScheduleSessionsRefresh(refreshArtwork: false)", StringComparison.Ordinal),
            "Playback state flips (play/pause) must not force cross-process SMTC thumbnail reloads.");

        // RULE-08: UpdateProgressScrubVisualPolarity must not allocate unfrozen SolidColorBrush instances.
        int polarityStart = controlCode.IndexOf("private void UpdateProgressScrubVisualPolarity()", StringComparison.Ordinal);
        Assert.IsTrue(polarityStart >= 0);
        int polarityEnd = controlCode.IndexOf("private void AnimateProgressRailHoverState(", polarityStart, StringComparison.Ordinal);
        Assert.IsTrue(polarityEnd > polarityStart);
        string polarityBody = controlCode[polarityStart..polarityEnd];
        Assert.IsFalse(polarityBody.Contains("new SolidColorBrush(", StringComparison.Ordinal),
            "RULE-08 violation: UpdateProgressScrubVisualPolarity must reuse pre-frozen static brushes.");
    }

    [STATestMethod]
    public void ArtworkLoaderReleasesBackingEncodedBufferAfterDecodingThumbnail()
    {
        ArtworkLoader.ClearCache();
        try
        {
            byte[] encoded = CreateSyntheticPngBytes();
            var (image, hash) = ArtworkLoader.DecodeThumbnailBytes(encoded, maxThumbnailSize: 64, updateCurrentHash: true, CancellationToken.None);
            Assert.IsNotNull(image);
            Assert.AreNotEqual(0, hash);
            Assert.IsTrue(image.IsFrozen);
            Assert.AreEqual(64, image.PixelWidth);
            Assert.AreEqual(64, image.PixelHeight);

            // PR #12 invariant: frozen BitmapImage must not retain MemoryStream or any live Stream/byte[] backing buffer.
            Assert.IsNotNull(image.StreamSource);
            Assert.IsNotInstanceOfType(image.StreamSource, typeof(MemoryStream),
                "Frozen BitmapImage must not retain the backing MemoryStream after EndInit().");
            Assert.IsFalse(image.StreamSource.CanRead,
                "ThumbnailDecodeStream must detach its inner stream immediately after Freeze().");
            Assert.IsFalse(image.StreamSource.CanSeek);
            foreach (var field in image.StreamSource.GetType().GetFields(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
            {
                var value = field.GetValue(image.StreamSource);
                Assert.IsFalse(value is Stream or byte[],
                    $"Detached StreamSource must not retain backing Stream/byte[] in field '{field.Name}'.");
            }

            // Decoded pixels remain intact and cloneable after the decode stream is detached.
            var clone = image.CloneCurrentValue();
            Assert.AreEqual(64, clone.PixelWidth);
            Assert.AreEqual(64, clone.PixelHeight);
            int stride = image.PixelWidth * 4;
            var originalPixels = new byte[stride * image.PixelHeight];
            var clonedPixels = new byte[stride * clone.PixelHeight];
            image.CopyPixels(originalPixels, stride, 0);
            clone.CopyPixels(clonedPixels, stride, 0);
            CollectionAssert.AreEqual(originalPixels, clonedPixels);

            // Active cache entry stays valid through TrimCacheToActive and clears cleanly.
            ArtworkLoader.TrimCacheToActive();
            Assert.IsTrue(ArtworkLoader.TryGetCachedThumbnail(hash, out var cached));
            Assert.AreSame(image, cached);
        }
        finally
        {
            ArtworkLoader.ClearCache();
        }
    }

    [STATestMethod]
    public void Pr12_FrozenCacheKeepsTheDecodedPixelsButNotTheEncodedArray()
    {
        ArtworkLoader.ClearCache();
        try
        {
            var (original, expected, hash) = DecodeWithoutRetainingInput();
            GC.Collect();
            Assert.IsFalse(original.IsAlive);
            Assert.IsTrue(ArtworkLoader.TryGetCachedThumbnail(hash, out var image));
            byte[] result = new byte[expected.Length];
            image!.CopyPixels(result, 64 * 4, 0);
            CollectionAssert.AreEqual(expected, result);
        }
        finally { ArtworkLoader.ClearCache(); }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference, byte[], int) DecodeWithoutRetainingInput()
        {
            var png = CreateSyntheticPngBytes();
            var baseline = new BitmapImage();
            baseline.BeginInit();
            baseline.CacheOption = BitmapCacheOption.OnLoad;
            baseline.DecodePixelWidth = 64;
            using var input = new MemoryStream(png, writable: false);
            baseline.StreamSource = input;
            baseline.EndInit();
            baseline.Freeze();
            var pixels = new byte[64 * 64 * 4];
            baseline.CopyPixels(pixels, 64 * 4, 0);
            var encoded = png.ToArray();
            var (image, hash) = ArtworkLoader.DecodeThumbnailBytes(encoded, 64, true, CancellationToken.None);
            Assert.IsNotNull(image);
            return (new WeakReference(encoded), pixels, hash);
        }
    }

    private static byte[] CreateSyntheticPngBytes()
    {
        var wb = new WriteableBitmap(256, 256, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[256 * 256 * 4];
        var rng = new Random(12345);
        rng.NextBytes(pixels);
        for (int i = 3; i < pixels.Length; i += 4)
            pixels[i] = 255;
        wb.WritePixels(new Int32Rect(0, 0, 256, 256), pixels, 256 * 4, 0);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(wb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    // ==================== Task 4: Community PR #15 (BtcTaskbar Containment Policy) ====================

    [TestMethod]
    public void Bug597_TrafficMonitorReservesOnlyItsContainedSlot()
    {
        var tray = new NativeMethods.RECT { Left = -1920, Top = 1032, Right = 0, Bottom = 1080 };
        var slot = new NativeMethods.RECT { Left = -1830, Top = 1034, Right = -1560, Bottom = 1079 };
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner("TrafficMonitor.exe", slot, tray));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner("TrafficMonitorHelper", slot, tray));
        slot.Top = 921;
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner("TrafficMonitor", slot, tray));
    }

    [TestMethod]
    public void Pr15_TickerReservationKeepsTheCapsuleOutOfTheReportedLeftHandSlot()
    {
        var tray = new NativeMethods.RECT { Top = 2088, Bottom = 2160, Right = 3840 };
        var ticker = tray;
        ticker.Left = 9;
        ticker.Right = 279;
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner("BtcTaskbar.exe", ticker, tray));
        Assert.IsTrue(TaskbarOverlayRangePolicy.TryResolve(ticker, tray, LayoutOrientation.Horizontal, out var area));
        Assert.AreEqual(new TaskbarPrimaryRange(9, 279), area);
        var gaps = TaskbarFreeRangeCalculator.Calculate(3840, [area, new(1340, 2500), new(3100, 3840)], 9, 6);
        var side = TaskbarAutoPositionPolicy.Resolve(TaskbarEdge.Bottom, true, gaps, 450, 3840, 1.5);
        var selected = TaskbarFreeRangeCalculator.Select(gaps, side, 450);
        Assert.AreEqual(TaskbarBarPosition.Start, side);
        Assert.IsTrue(selected.Start >= area.End && selected.End <= 1340);
        Assert.IsFalse(TaskbarWindow.FreeCorner(selected, 1.5, 54));
        ticker.Top--;
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner("BtcTaskbar.exe", ticker, tray));
    }

    [TestMethod]
    public void OverlayOwnerPolicyAllowsContainedBtcTaskbarSlotsAndRejectsPopupsOrUnrelatedApps()
    {
        var horizontalTaskbar = new NativeMethods.RECT { Left = 0, Top = 1032, Right = 1920, Bottom = 1080 };
        var verticalTaskbar = new NativeMethods.RECT { Left = 0, Top = 0, Right = 60, Bottom = 1080 };

        // Contained BtcTaskbar widget slots (horizontal & vertical, with/without .exe, any case) -> allowed.
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner(
            "BtcTaskbar",
            new NativeMethods.RECT { Left = 1480, Top = 1036, Right = 1620, Bottom = 1076 },
            horizontalTaskbar));
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner(
            "btctaskbar.exe",
            new NativeMethods.RECT { Left = 1480, Top = 1032, Right = 1620, Bottom = 1080 },
            horizontalTaskbar));
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner(
            "BtcTaskbar",
            new NativeMethods.RECT { Left = 4, Top = 400, Right = 56, Bottom = 520 },
            verticalTaskbar));

        // BtcTaskbar popup / settings window extending outside taskbar -> rejected.
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner(
            "BtcTaskbar",
            new NativeMethods.RECT { Left = 1400, Top = 820, Right = 1720, Bottom = 1030 },
            horizontalTaskbar));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner(
            "BtcTaskbar",
            new NativeMethods.RECT { Left = 1400, Top = 1020, Right = 1620, Bottom = 1076 },
            horizontalTaskbar));

        // Zero or inverted rects -> rejected.
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner(
            "BtcTaskbar",
            new NativeMethods.RECT { Left = 1500, Top = 1040, Right = 1500, Bottom = 1070 },
            horizontalTaskbar));

        // Unrelated third-party apps remain rejected even when geometrically inside the taskbar.
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner(
            "Weixin",
            new NativeMethods.RECT { Left = 400, Top = 1036, Right = 600, Bottom = 1076 },
            horizontalTaskbar));
        Assert.IsFalse(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner(
            "PixPin",
            new NativeMethods.RECT { Left = 400, Top = 1036, Right = 600, Bottom = 1076 },
            horizontalTaskbar));

        // Built-in Windows Shell processes remain allowed via existing Shell allowlist.
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner(
            "explorer",
            new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
            horizontalTaskbar));
        Assert.IsTrue(TaskbarOverlayOwnerPolicy.IsAllowedOverlayOwner(
            "SearchHost.exe",
            new NativeMethods.RECT { Left = 48, Top = 1032, Right = 248, Bottom = 1080 },
            horizontalTaskbar));
    }

    [TestMethod]
    public void Bug1429_DockedSpectrumNeverReadsTheEndpointOrResetsUnrelatedVisuals()
    {
        var windows = Path.Combine(FindRepoRoot(), "src", "AFMediaBar", "Views", "Windows");
        var code = File.ReadAllText(Path.Combine(windows, "TaskbarWindow.xaml.cs"));
        string sample = code[code.IndexOf("private void SampleTaskbarAudio", StringComparison.Ordinal)..
                             code.IndexOf("private static bool TakeAudioSampleSlot", StringComparison.Ordinal)];
        StringAssert.Contains(sample, "GetTaskbarSpectrum(");
        StringAssert.Contains(sample, "_audioMonitorService.GetSpectrum(");
        StringAssert.Contains(sample, "_audioMonitorService.GetMusicBands(");
        StringAssert.Contains(sample, "_audioMonitorService.GetMelodyBands(");
        StringAssert.Contains(code, "MediaControl.ResetSpectrumPresentation()");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "AFMediaBar.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate AFMediaBar.slnx from test base directory.");
    }

    private sealed class FakeOccupiedProbe : ITaskbarOccupiedAreaProbe
    {
        private readonly Queue<Action<IReadOnlyList<TaskbarPrimaryRange>>> _pending = new();

        public int StartCount { get; private set; }

        public void Start(
            IntPtr taskbarHandle,
            NativeMethods.RECT taskbarRect,
            LayoutOrientation orientation,
            double dpiScale,
            int edgePaddingPixels,
            Action<IReadOnlyList<TaskbarPrimaryRange>> onCompleted,
            Action onFailed)
        {
            StartCount++;
            _pending.Enqueue(onCompleted);
        }

        public void SucceedNext(IReadOnlyList<TaskbarPrimaryRange> ranges)
        {
            var callback = _pending.Dequeue();
            callback(ranges);
        }
    }
}
