using System.Windows;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.Players;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 历史 Bug 永久防回归测试集：将 <c>docs/BUG_HISTORY.md</c> 中沉淀的 10 条架构红线（RULE-01 ~ RULE-10）
/// 及关键跨模块缺陷（BUG-001 ~ BUG-063）与新增社区功能全部固化为自动化守卫，防止后续迭代重犯。
/// Permanent historical-bug regression suite translating the 10 architecture red lines (RULE-01..RULE-10),
/// key historical defects (BUG-001..BUG-063) in <c>docs/BUG_HISTORY.md</c>, and newly added community features
/// into executable automated guards.
/// </summary>
[TestClass]
public sealed class HistoricalBugRegressionTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static string ReadRepoFile(params string[] relativeParts) =>
        File.ReadAllText(Path.Combine([RepoRoot, .. relativeParts]));

    // ---- RULE-01 & RULE-02 / BUG-012, BUG-013: QQ 音乐跳转零 UIA 卡顿 & SMTC-First 守卫 ----

    [TestMethod]
    public void Rule01And02_QQSeekUsesSmtcFirstNoEarlyUiaFindBarAndPrewarmDoesNotHoldSeekGate()
    {
        var qqProgress = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Media", "QQMusicProgress.cs");
        var qqTransport = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Media", "QQMusicTransport.cs");
        var qqMonitor = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Media", "QQMusicPlaybackMonitor.cs");
        var panelCode = ReadRepoFile("src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.xaml.cs");
        var panelInteractions = ReadRepoFile("src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.Interactions.cs");

        // RULE-01: Never reuse a stale long-lived SMTC manager for seek readback.
        Assert.IsFalse(qqProgress.Contains("_sharedManager", StringComparison.Ordinal),
            "BUG-012 regression: QQMusicProgress must never cache a stale _sharedManager for seek readback.");

        // RULE-02: Never hammer cross-process UIA FindBar at attempt == 10 or attempt == 14 (locks TXGui UI thread -> seek stutter).
        Assert.IsFalse(qqProgress.Contains("if (attempt == 10 && !retried)", StringComparison.Ordinal),
            "BUG-013 regression: QQMusicProgress must not run UIA FindBar at attempt == 10.");
        Assert.IsFalse(qqProgress.Contains("if (attempt == 14 && !retried", StringComparison.Ordinal),
            "BUG-013 regression: QQMusicProgress must not run UIA FindBar at attempt == 14.");
        Assert.IsTrue(qqProgress.Contains("_prewarmRunning", StringComparison.Ordinal),
            "BUG-013 regression: PrewarmBarCache must use its own _prewarmRunning guard instead of blocking the seek Gate.");
        Assert.IsTrue(qqProgress.Contains("attempt is 2 or 5 or 9 or 13 or 18", StringComparison.Ordinal),
            "BUG-013 regression: QQ seek must poll lightweight fresh SMTC first before any UIA fallback.");

        // BUG-014 / BUG-015: QQ paused seek supports >= v20 and exact confirmed-seek timestamp verification.
        Assert.IsFalse(qqTransport.Contains("FileMajorPart != 22", StringComparison.Ordinal),
            "BUG-014 regression: QQMusicTransport must accept MinimumSupportedMajorVersion (>= 20), not only v22.");
        Assert.IsTrue(qqMonitor.Contains("accepted.UpdatedAt != reading.UpdatedAt", StringComparison.Ordinal),
            "BUG-015 regression: QQMusicPlaybackMonitor.ApplyConfirmedSeek must reject earlier timestamps rather than snapping back.");

        // BUG-013 UI path: Timeline-only fast path & no duplicate full ApplySnapshot on verified seek.
        Assert.IsTrue(panelCode.Contains("IsTimelineOnlyUpdate", StringComparison.Ordinal),
            "BUG-013 regression: TaskbarFullPanelWindow.ApplySnapshot must keep its timeline-only fast path.");
        Assert.IsTrue(panelInteractions.Contains("ReferenceEquals(_snapshot, confirmed)", StringComparison.Ordinal),
            "BUG-013 regression: CommitSeekAsync must skip duplicate ApplySnapshot when confirmed snapshot is already active.");
    }

    // ---- RULE-03 & RULE-04 / BUG-042, BUG-043, BUG-044, BUG-045, BUG-051: 崩溃、死锁与 COM 泄漏 ----

    [TestMethod]
    public void Rule03And04_NoToolTipParentCrashNoUiThreadPowerGcWaitAndNoFoobarComLeak()
    {
        var interactions = ReadRepoFile("src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.Interactions.cs");
        var pruneCoord = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Diagnostics", "MemoryPruneCoordinator.cs");
        var foobarTimeline = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Media", "FoobarClientTimeline.cs");
        var updateService = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Updates", "UpdateService.cs");

        // RULE-03 / BUG-042: Never overwrite XAML <ToolTip> with a string.
        Assert.IsFalse(interactions.Contains("ProgressSlider.ToolTip =", StringComparison.Ordinal),
            "BUG-042 regression: must never assign a string to ProgressSlider.ToolTip.");

        // RULE-04 / BUG-044: Never call blocking _trimmer.Reclaim(level) synchronously on UI thread in Apply().
        Assert.IsFalse(pruneCoord.Contains("_trimmer.Reclaim(level);", StringComparison.Ordinal),
            "BUG-044 regression: MemoryPruneCoordinator.Apply must offload DisplayOff/Suspended Reclaim to the background trim worker.");

        // BUG-045: FoobarClientTimeline must register all COM IAccessible RCWs from buffer before ThrowIfCancellationRequested().
        int registerIdx = foobarTimeline.IndexOf("acquired.Add(", StringComparison.Ordinal);
        int cancelIdx = foobarTimeline.IndexOf("token.ThrowIfCancellationRequested()", registerIdx > 0 ? registerIdx : 0, StringComparison.Ordinal);
        Assert.IsTrue(registerIdx > 0 && cancelIdx > registerIdx,
            "BUG-045 regression: FoobarClientTimeline must register received IAccessible buffer items into acquired before cancellation check.");

        // BUG-051: UpdateService guards shutdown TaskCanceledException around Dispatcher.Invoke.
        Assert.IsTrue(updateService.Contains("catch (TaskCanceledException)", StringComparison.Ordinal),
            "BUG-051 regression: UpdateService.WriteUpdateSettings must catch TaskCanceledException on shutdown.");
    }

    // ---- RULE-05 / BUG-017, BUG-018, BUG-021: 酷狗与 foobar 时间轴保活 & 小步长防误判 ----

    [TestMethod]
    public void Rule05_KugouAndFoobarTimersSurviveIdleAndSmallDroppedClicksNeverConfirm()
    {
        var mediaService = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Media", "MediaSessionService.cs");
        var playbackMode = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Media", "MediaSessionService.PlaybackMode.cs");

        Assert.IsFalse(mediaService.Contains("kugou && isPlaying && _pruneLevel < MemoryPruneLevel.Idle", StringComparison.Ordinal),
            "BUG-017 regression: Kugou timeline timer must not stop at MemoryPruneLevel.Idle.");
        Assert.IsFalse(mediaService.Contains("foobarNeedsTimeline && isPlaying && _pruneLevel < MemoryPruneLevel.Idle", StringComparison.Ordinal),
            "BUG-017 regression: Foobar timeline timer must not stop at MemoryPruneLevel.Idle.");
        Assert.IsTrue(playbackMode.Contains("_kugouNullReads", StringComparison.Ordinal) &&
                      playbackMode.Contains("_foobarNullReads", StringComparison.Ordinal),
            "BUG-018 regression: Kugou/Foobar consecutive null-read invalidation counters must remain intact.");

        // RULE-09 / BUG-021: Dropped clicks within scaled pixel tolerance must be rejected.
        Assert.IsFalse(KugouClientControls.IsSeekClockConfirmed(
            initialPosition: 30, targetPosition: 32.5, duration: 240, isPlaying: true,
            elapsed: TimeSpan.FromMilliseconds(200), observedPosition: 30.2, barWidth: 300));
        Assert.IsFalse(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 100, targetPosition: 105, duration: 900, observedPosition: 100.1,
            isPaused: true, elapsed: TimeSpan.FromMilliseconds(100), barWidth: 400));
    }

    // ---- RULE-06 & RULE-07 / BUG-003, BUG-031: 白条伴生窗清理 & 任务栏跨进程探活 ----

    [TestMethod]
    public void Rule06And07_BackgroundPlayerCleansAuxiliaryPopupsAndTaskbarGuardsVisibility()
    {
        var bgWindow = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Media", "BackgroundPlayerWindow.cs");
        var qqProgress = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Media", "QQMusicProgress.cs");
        var taskbarWin = ReadRepoFile("src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml.cs");

        Assert.IsTrue(bgWindow.Contains("SWP_HIDEWINDOW", StringComparison.Ordinal),
            "BUG-031 regression: BackgroundPlayerWindow.Dispose must hide newly-surfaced auxiliary popups.");
        Assert.IsTrue(qqProgress.Contains("!NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window)", StringComparison.Ordinal),
            "BUG-031 regression: PrewarmBarCache must never wake hidden/minimized QQ Music on hover.");
        Assert.IsTrue(taskbarWin.Contains("await binding.GetResponseTickAsync(", StringComparison.Ordinal),
            "BUG-003 regression: TaskbarWindow.ApplyMediaBarVisibility must probe Shell_TrayWnd responsiveness before Visibility switch.");
    }

    // ---- RULE-08 & RULE-09 / BUG-011, BUG-034, BUG-038, BUG-048: 非消费 Peek、缩放与画刷卫生 ----

    [TestMethod]
    public void Rule08And09_PanelLyricsUseNonConsumingPeekAndResizeProtectsFixedEnvelopeAndVisualBrush()
    {
        var panelLyrics = ReadRepoFile("src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.Lyrics.cs");
        var panelResize = ReadRepoFile("src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.Resize.cs");
        var desktopStyles = ReadRepoFile("src", "AFMediaBar", "Views", "Windows", "DesktopMusicCardWindow.Styles.cs");
        var desktopStage = ReadRepoFile("src", "AFMediaBar", "Views", "Windows", "DesktopCardResizeStageWindow.cs");

        Assert.IsTrue(panelLyrics.Contains("_seekConfirmation.Peek(", StringComparison.Ordinal),
            "BUG-011 regression: ResolvePanelLyricPosition must use non-consuming Peek.");
        Assert.IsFalse(panelLyrics.Contains("_seekConfirmation.Read(", StringComparison.Ordinal),
            "BUG-011 regression: ResolvePanelLyricPosition must never call Read and swallow TimedOut feedback.");
        Assert.IsTrue(panelResize.Contains("ApplyGpuEnvelopeScaleTransform", StringComparison.Ordinal),
            "BUG-034 regression: Fixed-envelope scale cancel/reset must route through GPU envelope transform.");
        Assert.IsTrue(desktopStyles.Contains("visualBrush.Visual = null", StringComparison.Ordinal),
            "BUG-048 regression: CaptureCardSnapshotForStage must detach VisualBrush.Visual immediately after render.");
        Assert.IsTrue(desktopStage.Contains("OnClosed", StringComparison.Ordinal),
            "BUG-048 regression: DesktopCardResizeStageWindow must override OnClosed to guarantee cleanup.");
    }

    // ---- 新社区功能与防回归验收（Spotify LRCLIB / 网易云相似推荐 / 胶囊与桌面卡隐藏封面 / 副屏四角 / QQ旧版提示） ----

    [TestMethod]
    public void SpotifyAndAppleMusicElevateLrclibWhileLocalPlayersKeepDefaultOrder()
    {
        Assert.IsTrue(LyricsSourceCatalog.IsSpotifySource("Spotify.exe"));
        Assert.IsTrue(LyricsSourceCatalog.IsSpotifySource("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"));
        Assert.IsTrue(LyricsSourceCatalog.IsSpotifySource("open.spotify.com"));
        Assert.IsTrue(LyricsSourceCatalog.IsInternationalCatalogSource("Spotify.exe"));
        Assert.IsTrue(LyricsSourceCatalog.IsInternationalCatalogSource("music.apple.com"));
        Assert.IsFalse(LyricsSourceCatalog.IsInternationalCatalogSource("foobar2000.exe"));

        var spotifyCatalogOrder = LyricsSourceCatalog.GetPreferredOrderForSource("Spotify.exe");
        Assert.AreEqual(LyricsSourceCatalog.Lrclib, spotifyCatalogOrder[2],
            "Spotify default catalog order should place LRCLIB right after QQMusic (index 2 after NetEase, QQMusic).");

        var providers = new ILyricsProvider[]
        {
            new StubProvider(LyricsSourceCatalog.QQMusic),
            new StubProvider(LyricsSourceCatalog.NetEaseSearch),
            new StubProvider(LyricsSourceCatalog.Kugou),
            new StubProvider(LyricsSourceCatalog.SodaMusic),
            new StubProvider(LyricsSourceCatalog.Lrclib)
        };
        var spotifyResolved = LyricsSourcePolicy.ResolveActive(providers, LyricsSourceSettings.Default, "Spotify.exe")
            .Select(p => p.SourceName).ToArray();
        Assert.AreEqual(LyricsSourceCatalog.QQMusic, spotifyResolved[0]);
        Assert.AreEqual(LyricsSourceCatalog.Lrclib, spotifyResolved[1]);

        var foobarResolved = LyricsSourcePolicy.ResolveActive(providers, LyricsSourceSettings.Default, "foobar2000.exe")
            .Select(p => p.SourceName).ToArray();
        Assert.AreEqual(LyricsSourceCatalog.Lrclib, foobarResolved[^1]);
    }

    [TestMethod]
    public void NetEaseSmtcFallbackMetadataSupportsRecommendationAndHeartbeatQueues()
    {
        Assert.IsTrue(NetEaseTrackMetadataReader.TryCreateSmtcFallbackMetadata(
            "  一半一半  ", "  Top Barry / INDEcompany ", "  Album X ", out var meta));
        Assert.AreEqual("一半一半", meta.Title);
        Assert.AreEqual("Top Barry / INDEcompany", meta.Artists);
        Assert.AreEqual("Album X", meta.Album);
        Assert.AreEqual(string.Empty, meta.Cover, "Cover stays empty so SMTC/online artwork is preserved.");

        Assert.IsFalse(NetEaseTrackMetadataReader.TryCreateSmtcFallbackMetadata("   ", "Artist", "Album", out _));
        Assert.IsFalse(NetEaseTrackMetadataReader.TryCreateSmtcFallbackMetadata(null, "Artist", "Album", out _));
    }

    [TestMethod]
    public void TaskbarRestLayoutPolicyHidesConnectedArtworkWhenRequestedWhileKeepingIdleNoteIntact()
    {
        var connectedHidden = new TaskbarRestLayoutPolicy.Visibility(
            MediaConnected: true,
            IdleComponents: null,
            SpectrumEnabled: false,
            PerformanceEnabled: false,
            OutputDeviceEnabled: false,
            VolumeEnabled: false,
            MediaControlsEnabled: false,
            HideArtwork: true);
        Assert.IsFalse(TaskbarRestLayoutPolicy.IsVisible(TaskbarRestComponent.Artwork, connectedHidden));
        Assert.IsTrue(TaskbarRestLayoutPolicy.IsVisible(TaskbarRestComponent.MediaText, connectedHidden));

        var connectedShown = connectedHidden with { HideArtwork = false };
        Assert.IsTrue(TaskbarRestLayoutPolicy.IsVisible(TaskbarRestComponent.Artwork, connectedShown));

        // Disconnected quick-launch note remains governed by IdleComponents even if HideArtwork is enabled.
        var disconnected = connectedHidden with { MediaConnected = false };
        Assert.IsTrue(TaskbarRestLayoutPolicy.IsVisible(TaskbarRestComponent.Artwork, disconnected));
        Assert.IsFalse(TaskbarRestLayoutPolicy.IsVisible(TaskbarRestComponent.MediaText, disconnected));
    }

    [TestMethod]
    public void FullscreenSecondaryCardPolicyComputesAllFourCornersInDipAndPhysicalPixels()
    {
        var work = new Rect(1920, 0, 1920, 1040);
        const double w = 320, h = 200, inset = 24;

        Assert.AreEqual(new Point(1920 + 1920 - 320 - 24, 1040 - 200 - 24),
            FullscreenSecondaryCardPolicy.ComputeSecondaryCornerPosition(work, w, h, inset, SecondaryMonitorCorner.BottomRight));
        Assert.AreEqual(new Point(1920 + 24, 1040 - 200 - 24),
            FullscreenSecondaryCardPolicy.ComputeSecondaryCornerPosition(work, w, h, inset, SecondaryMonitorCorner.BottomLeft));
        Assert.AreEqual(new Point(1920 + 1920 - 320 - 24, 24),
            FullscreenSecondaryCardPolicy.ComputeSecondaryCornerPosition(work, w, h, inset, SecondaryMonitorCorner.TopRight));
        Assert.AreEqual(new Point(1920 + 24, 24),
            FullscreenSecondaryCardPolicy.ComputeSecondaryCornerPosition(work, w, h, inset, SecondaryMonitorCorner.TopLeft));

        // Physical HiDPI (150% = 144 DPI) bottom-left placement
        var monitor = new DisplayMonitorInfo(
            DeviceId: "DISPLAY2",
            DeviceName: "DISPLAY2",
            IsPrimary: false,
            MonitorArea: new Rect(2560, 0, 1920, 1080),
            WorkArea: new Rect(2560, 0, 1920, 1040),
            DpiX: 144,
            DpiY: 144);
        var physBottomLeft = FullscreenSecondaryCardPolicy.ComputePhysicalSecondaryCornerRect(
            monitor, w, h, inset, SecondaryMonitorCorner.BottomLeft);
        Assert.AreEqual(2560 + 24 * 1.5, physBottomLeft.Left, 1e-6);
        Assert.AreEqual(1040 - 200 * 1.5 - 24 * 1.5, physBottomLeft.Top, 1e-6);
        Assert.AreEqual(320 * 1.5, physBottomLeft.Width, 1e-6);
        Assert.AreEqual(200 * 1.5, physBottomLeft.Height, 1e-6);

        // DesktopCardSettings normalizes invalid enum values back to BottomRight and preserves HideArtwork.
        var normalized = new DesktopCardSettings
        {
            HideArtwork = true,
            AutoShowSecondaryCorner = (SecondaryMonitorCorner)99
        }.Normalize();
        Assert.IsTrue(normalized.HideArtwork);
        Assert.AreEqual(SecondaryMonitorCorner.BottomRight, normalized.AutoShowSecondaryCorner);
    }

    [TestMethod]
    public void QQMusicLegacyNoticeAndBugHistoryDocStayWiredAndComplete()
    {
        var panelXaml = ReadRepoFile("src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.xaml");
        var panelPrefs = ReadRepoFile("src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.Preferences.cs");
        var bugHistory = ReadRepoFile("docs", "BUG_HISTORY.md");

        Assert.IsTrue(panelXaml.Contains("QQMusicLegacyStrip", StringComparison.Ordinal),
            "TaskbarFullPanelWindow.xaml must contain the dismissible QQMusicLegacyStrip.");
        Assert.IsTrue(panelPrefs.Contains("QQMusicProgress.IsLegacyClientDetected", StringComparison.Ordinal),
            "TaskbarFullPanelWindow.Preferences.cs must wire QQMusicProgress.IsLegacyClientDetected to the in-app banner.");

        for (int rule = 1; rule <= 10; rule++)
        {
            Assert.IsTrue(bugHistory.Contains($"RULE-{rule:D2}", StringComparison.Ordinal),
                $"docs/BUG_HISTORY.md must preserve red-line rule RULE-{rule:D2}.");
        }
        for (int bug = 64; bug <= 77; bug++)
        {
            Assert.IsTrue(bugHistory.Contains($"BUG-{bug:D3}", StringComparison.Ordinal),
                $"docs/BUG_HISTORY.md must preserve BUG-{bug:D3}.");
        }
    }

    [TestMethod]
    public void NetEaseProgressMixedDpiAndRole57AndSimilarSongsStaleSmtcAreProtected()
    {
        // BUG-064: Real dual-monitor mixed-DPI NetEase 3.1.44 capture (origin=(-1920,363), doc=(-1920,207,1920x1032), bar=(-1920,1156,1920x3)).
        // Using ClientToScreen directly yielded y=794 (156px too high); doc-relative mapping lands at exact client y=950.
        Assert.IsTrue(NetEaseProgress.TryMapAccessibleBarToClient(
            barLeft: -1920, barTop: 1156, barWidth: 1920, barHeight: 3,
            originX: -1920, originY: 363, clientWidth: 1920, clientHeight: 1032,
            hasDocBounds: true, docLeft: -1920, docTop: 207, docWidth: 1920, docHeight: 1032,
            out var mappedX, out var mappedY, out var mappedWidth));
        Assert.AreEqual(0, mappedX);
        Assert.AreEqual(950, mappedY);
        Assert.AreEqual(1920, mappedWidth);

        // Also handles DPI scale ratio (e.g. logical 1097x590 doc vs physical 1920x1032 client).
        Assert.IsTrue(NetEaseProgress.TryMapAccessibleBarToClient(
            barLeft: 0, barTop: 542, barWidth: 1097, barHeight: 2,
            originX: 0, originY: 0, clientWidth: 1920, clientHeight: 1032,
            hasDocBounds: true, docLeft: 0, docTop: 0, docWidth: 1097, docHeight: 590,
            out var scaledX, out var scaledY, out var scaledW));
        Assert.AreEqual(0, scaledX);
        Assert.IsTrue(scaledY is >= 948 and <= 952, $"Expected ~950, got {scaledY}");
        Assert.AreEqual(1920, scaledW);

        // BUG-065: NetEase 3.1.44 bottom play/pause orb exposes ROLE_SYSTEM_BUTTONMENU (57) in addition to PUSHBUTTON (43).
        Assert.IsTrue(NetEaseTransport.IsTransportButtonRole(43));
        Assert.IsTrue(NetEaseTransport.IsTransportButtonRole(57));
        Assert.IsFalse(NetEaseTransport.IsTransportButtonRole(40));

        // BUG-066: When memory switches to a new Similar Songs ID (300055, 258.3s) while SMTC still reports
        // previous track ("自由的你", 296.9s), fallback must wait instead of stamping the stale title.
        Assert.IsTrue(AFMediaBar.Classes.Services.Players.NetEase.IsStalePreviousTrackSmtcFallback(
            previousIdentity: "3436855494",
            previousTitle: "自由的你",
            previousArtists: "G.E.M.邓紫棋",
            previousDuration: 296.9,
            nextIdentity: "300055",
            nextSmtcTitle: "自由的你",
            nextSmtcArtists: "G.E.M.邓紫棋",
            nextDuration: 258.3,
            elapsedMissMs: 2500));

        // Once SMTC flips to the real new song title, fallback accepts immediately.
        Assert.IsFalse(AFMediaBar.Classes.Services.Players.NetEase.IsStalePreviousTrackSmtcFallback(
            previousIdentity: "3436855494",
            previousTitle: "自由的你",
            previousArtists: "G.E.M.邓紫棋",
            previousDuration: 296.9,
            nextIdentity: "300055",
            nextSmtcTitle: "你快乐所以我快乐",
            nextSmtcArtists: "王菲",
            nextDuration: 258.3,
            elapsedMissMs: 600));

        // BUG-067: Live window caption rescues Similar Songs when SMTC is disabled OR lagging behind on the previous track.
        var smtcOff = NetEaseMediaProvider.ResolveExpectedTrackMetadata(
            MediaSnapshot.Disconnected, hasCaption: true, captionTitle: "遐想", captionArtist: "郑润泽", lastResolvedTitle: "你快乐所以我快乐");
        Assert.AreEqual(("遐想", "郑润泽"), smtcOff);

        var smtcLagging = NetEaseMediaProvider.ResolveExpectedTrackMetadata(
            MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "cloudmusic.exe", Title = "你快乐所以我快乐", Artist = "王菲" },
            hasCaption: true, captionTitle: "遐想", captionArtist: "郑润泽", lastResolvedTitle: "你快乐所以我快乐");
        Assert.AreEqual(("遐想", "郑润泽"), smtcLagging);

        var smtcFresh = NetEaseMediaProvider.ResolveExpectedTrackMetadata(
            MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "cloudmusic.exe", Title = "遐想", Artist = "郑润泽" },
            hasCaption: true, captionTitle: "遐想", captionArtist: "郑润泽", lastResolvedTitle: "你快乐所以我快乐");
        Assert.AreEqual(("遐想", "郑润泽"), smtcFresh);

        // BUG-067: Active SMTC metadata refresh on NetEase mismatch is rate-limited (1s cooldown, max 3 tries per mismatch key).
        string? lastKey = null;
        int attempts = 0;
        long lastTick = 0;
        Assert.IsTrue(MediaSessionService.ShouldRequestNetEaseSmtcMetadataRefresh("A\u001fB", ref lastKey, ref attempts, ref lastTick, 1000));
        Assert.IsFalse(MediaSessionService.ShouldRequestNetEaseSmtcMetadataRefresh("A\u001fB", ref lastKey, ref attempts, ref lastTick, 1500));
        Assert.IsTrue(MediaSessionService.ShouldRequestNetEaseSmtcMetadataRefresh("A\u001fB", ref lastKey, ref attempts, ref lastTick, 2000));
        Assert.IsTrue(MediaSessionService.ShouldRequestNetEaseSmtcMetadataRefresh("A\u001fB", ref lastKey, ref attempts, ref lastTick, 3000));
        Assert.IsFalse(MediaSessionService.ShouldRequestNetEaseSmtcMetadataRefresh("A\u001fB", ref lastKey, ref attempts, ref lastTick, 5000));
        Assert.IsTrue(MediaSessionService.ShouldRequestNetEaseSmtcMetadataRefresh("B\u001fC", ref lastKey, ref attempts, ref lastTick, 5050));

        // BUG-076 & BUG-077: KuWo resolves KwMusic first (window activation) + KwService (actual WASAPI audio engine),
        // hides dead repeat button, and prefers TME QQMusic syllable lyrics.
        var kuwoProcesses = new AFMediaBar.Classes.Services.Audio.MediaSourceProcessResolver().ResolveProcessNames("KwMusic.exe");
        CollectionAssert.AreEqual(new[] { "KwMusic", "KwService" }, kuwoProcesses.ToArray());
        Assert.IsTrue(MediaRepeatAvailability.ShouldHideWhenUnavailable("KwMusic.exe"));
        Assert.AreEqual(LyricsSourceCatalog.QQMusic, LyricsSourcePolicy.ResolvePreferredSourceName("KwMusic.exe"));
    }

    [TestMethod]
    public void Bug568_OnlyDispatchMayUseTheLongFooterBudget()
    {
        var code = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Media", "QQMusicProgress.cs");
        StringAssert.Contains(code, "ShouldContinuePrewarm, OptionalFooterBudget)");
        int start = code.IndexOf("long layoutStarted =", StringComparison.Ordinal);
        int click = code.IndexOf("DispatchSliderClick(window, point, bar.Y)", start, StringComparison.Ordinal);
        StringAssert.Contains(code[start..click], "WaitForReleaseAsync(RemainingLayoutBudget())");
        // BUG-905: only the first lookup accepts an index path. After revealing
        // the footer, rescan without it. Both use the same dispatch deadline.
        var dispatch = string.Join(" ", code[start..click].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.AreEqual(1, dispatch.Split("stillSelected, RemainingLayoutBudget(), hint)").Length - 1);
        Assert.AreEqual(1, dispatch.Split("stillSelected, RemainingLayoutBudget())").Length - 1);
        Assert.AreEqual(2, dispatch.Split("await ReadFooterAsync(").Length - 1);
        int verify = code.IndexOf("if (attempt >= 19", click, StringComparison.Ordinal);
        StringAssert.Contains(code[click..verify], "catch (TimeoutException)");
        StringAssert.Contains(code[click..verify], "if (clockTimedOut) return null;");
        StringAssert.Contains(code[click..verify], "stillSelected, OptionalFooterBudget)");
        Assert.IsFalse(code[verify..].Contains("await ReadFooterAsync(", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Bug570_RestartResourcesKeepHistoricalAndCurrentMeasurementsSeparate()
    {
        var script = ReadRepoFile("tools", "read-restart-evidence.ps1");
        var historic = script.IndexOf("Get-Content -LiteralPath $logPath", StringComparison.Ordinal);
        var live = script.IndexOf("if (-not $PSBoundParameters.ContainsKey('At'))", StringComparison.Ordinal);
        StringAssert.Contains(script[historic..live], "$time -ge $filter.StartTime -and $time -le $At");
        StringAssert.Contains(script[historic..live], "-Tail 5000");
        StringAssert.Contains(script[live..], "pid_$($process.Id)_*");
        StringAssert.Contains(script[live..], "$process.HasExited");
        Assert.IsFalse(script.Contains("Get-Process |", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(script.Contains("Write-Output $_", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void Bug592_StartVersionIsTimeBoundedAndSoftwareRenderingPrecedesTheProbe()
    {
        var script = ReadRepoFile("tools", "read-restart-evidence.ps1");
        var limit = script.IndexOf("$time -ge $filter.StartTime -and $time -le $At", StringComparison.Ordinal);
        Assert.IsTrue(limit >= 0);
        StringAssert.Contains(script[limit..], "$time -gt $lastStart");
        StringAssert.Contains(script[limit..], "$lastVersion = $Matches[1]");
        StringAssert.Contains(script[limit..], "$body -cmatch $startPattern");
        StringAssert.Contains(script, "session start: Melos ");
        var policy = ReadRepoFile("src", "AFMediaBar", "Classes", "Services", "Diagnostics", "HardwarePerformanceTierPolicy.cs");
        var init = policy.IndexOf("public static PerformanceTierBudget Initialize(", StringComparison.Ordinal);
        var probe = policy.IndexOf("HardwareCapabilityProbe.Probe()", init, StringComparison.Ordinal);
        StringAssert.Contains(policy[init..probe], "if (SettingsManager.Current.UseSoftwareRendering)");
        StringAssert.Contains(policy[init..probe], "RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly");
        Assert.IsFalse(policy[probe..].Contains("RenderOptions.ProcessRenderMode =", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Bug565_RestartEvidenceDoesNotExportMessagesOrChangeTheSystem()
    {
        var script = ReadRepoFile("tools", "read-restart-evidence.ps1");
        foreach (var expected in new[] { "Get-WinEvent", "Kernel-Power/41", "User32/1074", "BugCheck/1001",
            "Display/4101", "WHEA-Logger/[0-9]+", "Exhaustion-Detector/2004" })
            StringAssert.Contains(script, expected);
        foreach (var forbidden in new[] { ".Message", "FormatDescription", "Invoke-WebRequest", "Invoke-RestMethod",
            "Set-ItemProperty", "wevtutil", "Restart-Computer", "Stop-Computer", "shutdown.exe" })
            Assert.IsFalse(script.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class StubProvider(string sourceName) : ILyricsProvider
    {
        public string SourceName => sourceName;
        public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<LyricsResult?>(null);
    }
}
