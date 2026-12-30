using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// RC5 用户真实反馈 4 大缺陷回归测试：悬停层叠层重影、Apple Music 长时泄漏/IPC 风暴、
/// 任务栏点不动与边框点击误切 Chrome、以及开游戏/大内存应用时 30Hz CPU 飙高。
/// Regression tests for the four RC5 user-reported bugs: hover-layer ghost overlay, Apple Music long-run leak/IPC storm,
/// unclickable taskbar + border click toggling Chrome, and 30Hz CPU spikes while gaming or running large-memory apps.
/// </summary>
[TestClass]
public sealed class Rc5UserReportsRegressionTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "AFMediaBar.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing src/AFMediaBar.slnx.");
    }

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
            throw new AssertFailedException($"STA test failed: {captured.Message}", captured);
    }

    private static void PumpDispatcher(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    // ==================== Issue 1: Hover Layer Ghost Overlay ====================

    [TestMethod]
    public void GlassControlMotion_CancelInvalidatesPendingAnimationAndPreventsOpacityResurrection()
    {
        RunOnSta(() =>
        {
            var border = new Border { Opacity = 0 };
            bool openCompleted = false;
            GlassControlMotion.Animate(
                border,
                UIElement.OpacityProperty,
                1.0,
                TimeSpan.FromMilliseconds(40),
                animate: true,
                completed: () => openCompleted = true);

            GlassControlMotion.Cancel(border, UIElement.OpacityProperty);
            border.Opacity = 0;

            PumpDispatcher(TimeSpan.FromMilliseconds(90));

            Assert.IsFalse(openCompleted, "Cancelled open animation must not invoke its Completed callback.");
            Assert.AreEqual(0.0, border.Opacity, 0.001, "Cancelled open animation must never resurrect Opacity back to 1.");
        });
    }

    [TestMethod]
    public void HoverLayer_RapidOpenHideAndFullscreenSuspension_NeverLeavesGhostOverlayOverLyrics()
    {
        RunOnSta(() =>
        {
            var control = new TaskBarMediaControl();
            control.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
            var snapshot = MediaSnapshot.Disconnected with
            {
                IsConnected = true,
                IsPlaying = true,
                CanPlayPause = true,
                CanSkipPrevious = true,
                CanSkipNext = true,
                Title = "最近好像少了些什么",
                Artist = "测试歌手",
                SourceId = "QQMusic.exe",
                SourceName = "QQ 音乐",
                Position = 12,
                Duration = 180,
                CanSeek = true,
                TimelineUpdatedAt = DateTimeOffset.UtcNow
            };
            control.UpdateSongInfo(snapshot);

            var openMethod = typeof(TaskBarMediaControl).GetMethod("AnimateTaskbarHoverLayerOpen", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var hideMethod = typeof(TaskBarMediaControl).GetMethod("HideTaskbarHoverLayer", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var finishMethod = typeof(TaskBarMediaControl).GetMethod("FinishTaskbarHoverLayerHide", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var applyGeometryMethod = typeof(TaskBarMediaControl).GetMethod("ApplyTaskbarSectionGeometry", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var hoverHostField = typeof(TaskBarMediaControl).GetField("HoverRevealHost", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var hoverVisibleField = typeof(TaskBarMediaControl).GetField("_isTaskbarHoverVisible", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var songInfoField = typeof(TaskBarMediaControl).GetField("SongInfoStackPanel", BindingFlags.Instance | BindingFlags.NonPublic)!;

            var hoverHost = (FrameworkElement)hoverHostField.GetValue(control)!;
            var songInfo = (FrameworkElement)songInfoField.GetValue(control)!;

            // 1. Rapid open -> hide -> finish must never leave HoverRevealHost visible or resurrected after 190ms.
            openMethod.Invoke(control, null);
            Assert.AreEqual(Visibility.Visible, hoverHost.Visibility);
            hideMethod.Invoke(control, [false]);
            finishMethod.Invoke(control, [true]);

            PumpDispatcher(TimeSpan.FromMilliseconds(220));
            Assert.AreEqual(Visibility.Collapsed, hoverHost.Visibility, "HoverRevealHost must remain collapsed after rapid open/hide.");
            Assert.AreEqual(0.0, hoverHost.Opacity, 0.001, "Stale open animation must not overwrite HoverRevealHost.Opacity to 1.");
            Assert.IsFalse(hoverHost.IsHitTestVisible);
            Assert.AreEqual(1.0, songInfo.Opacity, 0.05);

            // 2. Fullscreen game suspension must settle any open hover layer so progress bar and hover buttons never desync.
            openMethod.Invoke(control, null);
            Assert.AreEqual(Visibility.Visible, hoverHost.Visibility);
            control.SetFullscreenGameSuspension(true);
            Assert.AreEqual(Visibility.Collapsed, hoverHost.Visibility, "Fullscreen game suspension must collapse open HoverRevealHost.");
            Assert.AreEqual(0.0, hoverHost.Opacity, 0.001);
            control.SetFullscreenGameSuspension(false);

            // 3. Self-healing invariant: an orphaned Visible HoverRevealHost with _isTaskbarHoverVisible == false must collapse on geometry update.
            hoverVisibleField.SetValue(control, false);
            hoverHost.Visibility = Visibility.Visible;
            hoverHost.Opacity = 1.0;
            applyGeometryMethod.Invoke(control, [300.0]);
            Assert.AreEqual(Visibility.Collapsed, hoverHost.Visibility, "Geometry reconciliation must self-heal orphaned visible HoverRevealHost.");
            Assert.AreEqual(0.0, hoverHost.Opacity, 0.001);
        });
    }

    // ==================== Issue 2: Apple Music Long-Run Leak & IPC Storm ====================

    [TestMethod]
    public void AppleMusicWatchdog_SuppressesMetadataPollDuringHealthyFeedAndFiresOnlyOnTrueStall()
    {
        var playingInterval = MediaSessionService.ResolveAppleSnapshotPollInterval(
            isPlaying: true, MemoryPruneLevel.None, tierMultiplier: 1.0);
        var idleInterval = MediaSessionService.ResolveAppleSnapshotPollInterval(
            isPlaying: false, MemoryPruneLevel.Idle, tierMultiplier: 2.0);

        Assert.IsTrue(playingInterval >= TimeSpan.FromSeconds(12), $"Expected >=12s watchdog interval, got {playingInterval}.");
        Assert.AreEqual(TimeSpan.FromSeconds(40), idleInterval);

        var now = DateTimeOffset.UtcNow;
        Assert.IsFalse(
            MediaSessionService.ShouldRunAppleWatchdogRefresh(now, now - TimeSpan.FromSeconds(3), playingInterval),
            "Healthy Apple Music feed with recent SMTC activity must not trigger redundant cross-process metadata reads.");
        Assert.IsTrue(
            MediaSessionService.ShouldRunAppleWatchdogRefresh(now, now - TimeSpan.FromSeconds(15), playingInterval),
            "Stalled Apple Music feed past watchdog window must allow fallback refresh.");
        Assert.IsTrue(
            MediaSessionService.ShouldRunAppleWatchdogRefresh(now, default, playingInterval),
            "Initial state without recorded activity must allow initial watchdog check.");
    }

    [TestMethod]
    [DataRow(false, 5, 12)]
    [DataRow(true, 0, 10)]
    public void AppleMusicWatchdog_OnlyFreshMetadataSuppressesTheRecoveryRead(
        bool receivingMetadata, int expectedPolls, int expectedTitleChange)
    {
        var start = DateTimeOffset.UnixEpoch;
        var interval = MediaSessionService.ResolveAppleSnapshotPollInterval(
            isPlaying: true, MemoryPruneLevel.None, tierMultiplier: 1);
        var metadata = new SessionMetadataRead<string>();
        metadata.SeedFromExternalRead("A", start, metadata.Revision);
        var recoveredAt = 0;
        var polls = 0;
        for (var second = 1; second <= 60; second++)
        {
            var now = start.AddSeconds(second);
            var playerTitle = second < 10 ? "A" : "B";
            if (receivingMetadata)
                metadata.SeedFromExternalRead(playerTitle, now, metadata.Revision);

            // A timeline sample alone reuses the current metadata and does not make it newer.
            Assert.IsFalse(metadata.TryBeginRead(refresh: false, now, out _));
            if (second % interval.TotalSeconds == 0 &&
                MediaSessionService.ShouldRunAppleWatchdogRefresh(now, metadata.CompletedAt, interval))
            {
                polls++;
                metadata.SeedFromExternalRead(playerTitle, now, metadata.Revision);
            }

            if (metadata.Value == "B" && recoveredAt == 0)
                recoveredAt = second;
        }
        Assert.AreEqual(expectedPolls, polls);
        Assert.AreEqual(expectedTitleChange, recoveredAt);
    }

    [TestMethod]
    public async Task MediaSnapshotBuilder_SerializedThumbnailRead_PreventsConcurrentOverlapAndDisposesSafelyOnCancel()
    {
        using var gate = new SemaphoreSlim(1, 1);
        int concurrent = 0;
        int maxConcurrent = 0;
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var firstCts = new CancellationTokenSource();
        var firstTask = MediaSnapshotBuilder.RunSerializedThumbnailReadAsync(
            gate,
            firstCts,
            async _ =>
            {
                int active = Interlocked.Increment(ref concurrent);
                maxConcurrent = Math.Max(maxConcurrent, active);
                firstEntered.TrySetResult();
                await releaseFirst.Task.ConfigureAwait(false);
                Interlocked.Decrement(ref concurrent);
                return "first";
            });

        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Second request queued behind gate and cancelled BEFORE first finishes must never invoke its reader.
        bool secondReaderInvoked = false;
        var secondCts = new CancellationTokenSource();
        var secondTask = MediaSnapshotBuilder.RunSerializedThumbnailReadAsync(
            gate,
            secondCts,
            _ =>
            {
                secondReaderInvoked = true;
                return Task.FromResult("second");
            });

        secondCts.Cancel();
        bool secondCanceled = false;
        try
        {
            await secondTask.WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (OperationCanceledException)
        {
            secondCanceled = true;
        }
        Assert.IsTrue(secondCanceled, "Superseded queued thumbnail read must throw OperationCanceledException.");
        Assert.IsFalse(secondReaderInvoked, "Superseded queued thumbnail read must cancel before opening a WinRT stream.");

        // Cancel first while inner read is still blocked; gate must stay held until inner task completes, with zero ObjectDisposedException.
        firstCts.Cancel();
        bool firstCanceled = false;
        try
        {
            await firstTask.WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (OperationCanceledException)
        {
            firstCanceled = true;
        }
        Assert.IsTrue(firstCanceled, "Cancelling an in-flight thumbnail read must throw OperationCanceledException.");
        Assert.AreEqual(0, gate.CurrentCount, "Gate must stay held while inner WinRT read is still running.");

        releaseFirst.TrySetResult();
        // Wait briefly for continuation to release gate and dispose firstCts cleanly.
        var deadline = Stopwatch.StartNew();
        while (gate.CurrentCount == 0 && deadline.Elapsed < TimeSpan.FromSeconds(3))
            await Task.Delay(10);

        Assert.AreEqual(1, gate.CurrentCount, "Gate must be released once the cancelled inner read finishes.");
        Assert.AreEqual(1, maxConcurrent, "At most one SMTC thumbnail read may run concurrently.");
    }

    [TestMethod]
    public void MediaSessionCatalogAndService_SourceGuards_CacheUniqueNativeSessionAndCleanClosedMetadata()
    {
        var repoRoot = FindRepoRoot();
        var catalog = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Media", "MediaSessionCatalog.cs"));
        var service = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Media", "MediaSessionService.cs"));
        var metadata = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Media", "MediaSessionService.Metadata.cs"));

        Assert.IsTrue(catalog.Contains("_uniqueNativeSessionCache.TryGetValue(belongsToPlayer", StringComparison.Ordinal),
            "MediaSessionCatalog must cache GetUniqueNativeSession results instead of enumerating WindowsSessionManager.GetSessions() at 1 Hz.");
        Assert.IsTrue(catalog.Contains("InvalidateNativeSessionCache();", StringComparison.Ordinal),
            "MediaSessionCatalog must invalidate its cached session handle on session open/close/reconnect/dispose.");
        Assert.IsTrue(service.Contains("_sessionMetadata.Remove(session);", StringComparison.Ordinal),
            "MediaSessionService.OnAnySessionClosed must immediately drop cached WinRT MediaProperties RCWs.");
        var publish = service[service.IndexOf("private void Publish(MediaSnapshot", StringComparison.Ordinal)..
            service.IndexOf("private MediaSnapshot ResolveSnapshot(", StringComparison.Ordinal)];
        Assert.IsFalse(publish.Contains("_appleSnapshotTimer.Stop()", StringComparison.Ordinal),
            "BUG-114: stopping on each Apple timeline publish indefinitely defers the metadata watchdog.");
        Assert.IsTrue(metadata.Contains("ShouldRunAppleWatchdogRefresh(now, _lastAppleNativeEventAt, _appleSnapshotTimer.Interval)", StringComparison.Ordinal),
            "MediaSessionService.Metadata must gate Apple Music metadata re-reads behind the stalled-feed watchdog.");
    }

    // ==================== Issue 3: Unclickable Taskbar (P0) & Border Click Toggles Chrome (P2) ====================

    [TestMethod]
    public void TaskbarHostMessagePolicy_ReleasesPointerCaptureOnCancelModeCaptureChangedAndDeactivate()
    {
        Assert.IsTrue(TaskbarHostMessagePolicy.ShouldCancelDrag(TaskbarHostMessagePolicy.WmCancelMode));
        Assert.IsTrue(TaskbarHostMessagePolicy.ShouldCancelDrag(TaskbarHostMessagePolicy.WmCaptureChanged));
        Assert.IsFalse(TaskbarHostMessagePolicy.ShouldCancelDrag(NativeMethods.WM_LBUTTONDOWN));

        Assert.IsTrue(TaskbarHostMessagePolicy.ShouldReleasePointerCapture(TaskbarHostMessagePolicy.WmCancelMode, 0));
        Assert.IsTrue(TaskbarHostMessagePolicy.ShouldReleasePointerCapture(TaskbarHostMessagePolicy.WmCaptureChanged, 0));
        Assert.IsTrue(TaskbarHostMessagePolicy.ShouldReleasePointerCapture(TaskbarHostMessagePolicy.WmActivateApp, 0),
            "Switching away to another app (WM_ACTIVATEAPP with wParam == 0) must release any active taskbar pointer capture.");
        Assert.IsFalse(TaskbarHostMessagePolicy.ShouldReleasePointerCapture(TaskbarHostMessagePolicy.WmActivateApp, 1),
            "Activating the app (wParam != 0) must not spuriously cancel pointer capture.");
        Assert.IsFalse(TaskbarHostMessagePolicy.ShouldReleasePointerCapture(NativeMethods.WM_LBUTTONUP, 0));
    }

    [TestMethod]
    public void TaskbarWindowDockingAndBorderClick_SourceGuards_PreventCaptureFreezeAndChromeToggle()
    {
        var repoRoot = FindRepoRoot();
        var taskbarXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml"));
        var taskbarCode = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml.cs"));
        var capsuleMotion = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.CapsuleMotion.cs"));
        var dockService = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Classes", "Services", "Taskbar", "TaskbarDockService.cs"));
        var controlXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Components", "TaskBarMediaControl.xaml"));

        Assert.IsTrue(taskbarXaml.Contains("Focusable=\"False\"", StringComparison.Ordinal),
            "TaskbarWindow must disable focusability so clicks on the capsule border never focus/activate Shell_TrayWnd.");
        Assert.IsTrue(taskbarXaml.Contains("<Canvas Name=\"WidgetCanvas\" Background=\"{x:Null}\">", StringComparison.Ordinal),
            "WidgetCanvas must keep null background so transparent rounded corners outside MainBorder are not hit-testable.");
        Assert.IsTrue(dockService.Contains("WS_EX_NOPARENTNOTIFY | WS_EX_NOACTIVATE", StringComparison.Ordinal),
            "TaskbarDockService must set both WS_EX_NOPARENTNOTIFY and WS_EX_NOACTIVATE on docked taskbar child HWNDs.");
        Assert.IsTrue(controlXaml.Contains("MouseLeftButtonDown=\"MainBorder_MouseLeftButtonDown\"", StringComparison.Ordinal) &&
                      controlXaml.Contains("MouseLeftButtonUp=\"MainBorder_MouseLeftButtonUp\"", StringComparison.Ordinal),
            "MainBorder must absorb unhandled border/frame clicks inside the capsule.");
        Assert.IsTrue(capsuleMotion.Contains("MediaControl.NeedsExteriorRimLightRegion", StringComparison.Ordinal),
            "ApplyCapsulePaintRegion must tighten SetWindowRgn padding to 0 when exterior rim light is inactive.");
        Assert.IsTrue(taskbarCode.Contains("ReleaseAllTaskbarPointerCaptures()", StringComparison.Ordinal) &&
                      taskbarCode.Contains("NativeMethods.ReleaseCapture()", StringComparison.Ordinal),
            "TaskbarWindow must release both WPF and Win32 mouse captures on WM_CANCELMODE/WM_CAPTURECHANGED/WM_ACTIVATEAPP(0).");
        Assert.IsTrue(taskbarCode.Contains("ApplyCapsulePaintRegion(hwnd, default, 1.0);", StringComparison.Ordinal),
            "Collapsing TaskbarWindow must install an empty 0x0 SetWindowRgn so the full-taskbar child HWND never blocks clicks.");
    }

    // ==================== Issue 4: Gaming / Large-Memory App 30Hz CPU Spike ====================

    [TestMethod]
    public void TaskbarButtonsRefreshCooldown_SkipsUnchangedBandFlashesAndAllowsGeometryChanges()
    {
        var minimal = TaskbarWindow.ResolveTaskbarButtonsRefreshCooldown(HardwarePerformanceTier.Minimal);
        var efficiency = TaskbarWindow.ResolveTaskbarButtonsRefreshCooldown(HardwarePerformanceTier.Efficiency);
        var balanced = TaskbarWindow.ResolveTaskbarButtonsRefreshCooldown(HardwarePerformanceTier.Balanced);

        Assert.IsTrue(minimal > efficiency && efficiency > balanced,
            "Minimal/30Hz tier must enforce a longer cooldown against flashing game/app taskbar progress bars.");

        long lastTicks = Stopwatch.GetTimestamp();
        long soonTicks = lastTicks + (long)(Stopwatch.Frequency * 0.3);
        long laterTicks = lastTicks + (long)(Stopwatch.Frequency * 3.0);

        Assert.IsTrue(TaskbarWindow.ShouldSkipTaskbarButtonsRefresh(bandFingerprintMatched: true, lastTicks, soonTicks, minimal),
            "Unchanged taskbar band geometry within cooldown must skip Explorer UIA invalidation.");
        Assert.IsFalse(TaskbarWindow.ShouldSkipTaskbarButtonsRefresh(bandFingerprintMatched: false, lastTicks, soonTicks, minimal),
            "Genuine taskbar band geometry change must never be delayed by cooldown.");
        Assert.IsFalse(TaskbarWindow.ShouldSkipTaskbarButtonsRefresh(bandFingerprintMatched: true, lastTicks, laterTicks, minimal),
            "Refresh must run once cooldown elapses.");
    }

    [TestMethod]
    public void AudioMonitorService_MixFloatInterleavedToRing_Handles71SurroundAndSlicesBurstPackets()
    {
        // 7.1 surround (8 channels): verify accurate downmix across all 8 channels.
        var ring = new float[4];
        int write = 0;
        int count = 0;
        float[] surround71 =
        [
            0.8f, 0.8f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, // avg = 0.2
            0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f  // avg = 0.4
        ];

        bool audible = AudioMonitorService.MixFloatInterleavedToRing(surround71, 8, ring, ref write, ref count);
        Assert.IsTrue(audible);
        Assert.AreEqual(2, count);
        Assert.AreEqual(0.2f, ring[0], 0.0001f);
        Assert.AreEqual(0.4f, ring[1], 0.0001f);

        // Burst packet larger than ring capacity (10 stereo frames into a 4-sample ring): keep only trailing 4 frames [6, 7, 8, 9].
        var burstRing = new float[4];
        int burstWrite = 0;
        int burstCount = 0;
        var burstStereo = new float[10 * 2];
        for (int f = 0; f < 10; f++)
        {
            float value = f * 0.1f;
            burstStereo[f * 2] = value;
            burstStereo[f * 2 + 1] = value;
        }

        bool burstAudible = AudioMonitorService.MixFloatInterleavedToRing(burstStereo, 2, burstRing, ref burstWrite, ref burstCount);
        Assert.IsTrue(burstAudible);
        Assert.AreEqual(4, burstCount);
        Assert.AreEqual(0.6f, burstRing[0], 0.0001f);
        Assert.AreEqual(0.7f, burstRing[1], 0.0001f);
        Assert.AreEqual(0.8f, burstRing[2], 0.0001f);
        Assert.AreEqual(0.9f, burstRing[3], 0.0001f);
    }

    [TestMethod]
    public void FullscreenGameSuspension_PausesHiddenProgressTimerAndGatesAudioAndMetricsSampling()
    {
        var repoRoot = FindRepoRoot();
        var controlCode = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Components", "TaskBarMediaControl.xaml.cs"));
        var taskbarCode = File.ReadAllText(Path.Combine(repoRoot, "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml.cs"));

        Assert.IsTrue(controlCode.Contains("!_isFullscreenGameFocused && BelievedPlaying", StringComparison.Ordinal),
            "TaskBarMediaControl must pause hidden progress timer updates while a fullscreen game covers the taskbar.");
        Assert.IsTrue(taskbarCode.Contains("!IsTaskbarPresentationSuspended && !_fullscreenGameFocused && (presentLight || presentSpectrum)", StringComparison.Ordinal),
            "TaskbarWindow must pause spectrum/loopback audio sampling while a fullscreen game is focused.");
        Assert.IsTrue(taskbarCode.Contains("!IsTaskbarPresentationSuspended && !_fullscreenGameFocused && MediaControl.IsPerformanceComponentVisible", StringComparison.Ordinal),
            "TaskbarWindow must pause performance/GPU PDH metric subscriptions while a fullscreen game is focused.");
        Assert.IsTrue(taskbarCode.Contains("if (_fullscreenCoversTaskbar && _hasSafePlacement)", StringComparison.Ordinal),
            "Defer UIA for a covered taskbar only. A visible taskbar on another monitor still needs to avoid icons.");
    }
}
