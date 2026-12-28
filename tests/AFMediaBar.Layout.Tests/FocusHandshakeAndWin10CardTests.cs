using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 针对 V1.4.1 专注模式首开空白握手修复与 Windows 10 独立桌面卡片灰色外框修复的回归测试。
/// Regression tests for V1.4.1 Focus Mode first-open handshake/ACK replay and Windows 10 standalone desktop card borderless framing.
/// </summary>
[TestClass]
public sealed class FocusHandshakeAndWin10CardTests
{
    [TestMethod]
    public void FocusStateDeliveryCoordinator_InitialReadyAndAck_StopsRetryTimerImmediatelyOnceAcked()
    {
        var coordinator = new FocusLyricsWindow.FocusStateDeliveryCoordinator(maxRetries: 5);

        Assert.IsFalse(coordinator.IsPageReady);
        Assert.IsTrue(coordinator.ShouldForceFullState);
        Assert.AreEqual(FocusLyricsWindow.FocusRetryDecision.StopTimer, coordinator.OnRetryTimerTick());

        // JS reports ready while visible & unsuspended -> publish initial full state immediately
        Assert.IsTrue(coordinator.MarkPageReady());
        Assert.IsTrue(coordinator.IsPageReady);
        Assert.IsTrue(coordinator.ShouldForceFullState);

        var firstSend = coordinator.RecordStateSent(requiresAck: true);
        Assert.AreEqual(1L, firstSend.StateSeq);
        Assert.IsTrue(firstSend.ArmRetryTimer);
        Assert.IsTrue(coordinator.HasPendingAck);
        Assert.IsFalse(coordinator.ShouldForceFullState, "Only the retry timer may request a replay while waiting.");

        // JS ACKs stateSeq=1 -> retry timer stops immediately and zero background retries remain
        Assert.IsTrue(coordinator.RecordStateAck(1L));
        Assert.IsFalse(coordinator.HasPendingAck);
        Assert.IsFalse(coordinator.ShouldForceFullState);
        Assert.AreEqual(0, coordinator.RetryCount);
        Assert.AreEqual(FocusLyricsWindow.FocusRetryDecision.StopTimer, coordinator.OnRetryTimerTick());

        // Normal timeline drift update once ACKed does not re-arm the retry timer
        var steadySend = coordinator.RecordStateSent(requiresAck: false);
        Assert.AreEqual(2L, steadySend.StateSeq);
        Assert.IsFalse(steadySend.ArmRetryTimer);
        Assert.IsFalse(coordinator.HasPendingAck);
    }

    [TestMethod]
    public void SlowViewer_ClockAcksCannotReplaceThePendingDocument_BUG108()
    {
        var coordinator = new FocusLyricsWindow.FocusStateDeliveryCoordinator(1);
        coordinator.MarkPageReady();
        var initial = coordinator.RecordStateSent(true);
        for (int i = 0; i < 20; i++)
        {
            var clock = coordinator.RecordStateSent(false);
            Assert.IsFalse(clock.ArmRetryTimer);
            Assert.IsFalse(coordinator.RecordStateAck(clock.StateSeq));
            Assert.AreEqual(initial.StateSeq, coordinator.PendingAckStateSeq);
        }
        Assert.IsTrue(coordinator.RecordStateAck(initial.StateSeq));
        Assert.IsFalse(coordinator.RecordStateAck(long.MaxValue));
        Assert.IsFalse(coordinator.ShouldForceFullState);
        coordinator.RecordStateSent(true, newDocument: true);
        Assert.AreEqual(FocusLyricsWindow.FocusRetryDecision.RepublishFullState, coordinator.OnRetryTimerTick());
        var old = coordinator.RecordStateSent(true);
        var next = coordinator.RecordStateSent(true, newDocument: true);
        Assert.IsFalse(coordinator.RecordStateAck(old.StateSeq));
        Assert.AreEqual(FocusLyricsWindow.FocusRetryDecision.RepublishFullState, coordinator.OnRetryTimerTick());
        coordinator.OnSuspensionChanged(true);
        Assert.IsFalse(coordinator.RecordStateAck(next.StateSeq));
        Assert.IsTrue(coordinator.OnSuspensionChanged(false).PublishFullStateNow);
    }

    [TestMethod]
    public void FocusStateDeliveryCoordinator_DroppedInitialState_ReplaysBoundedRetriesThenStops()
    {
        var coordinator = new FocusLyricsWindow.FocusStateDeliveryCoordinator(maxRetries: 3);

        Assert.IsTrue(coordinator.MarkPageReady());
        var initial = coordinator.RecordStateSent(requiresAck: true);
        Assert.AreEqual(1L, initial.StateSeq);
        Assert.IsTrue(initial.ArmRetryTimer);

        // Simulate 3 dropped deliveries before JS responds
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            Assert.AreEqual(FocusLyricsWindow.FocusRetryDecision.RepublishFullState, coordinator.OnRetryTimerTick());
            Assert.AreEqual(attempt, coordinator.RetryCount);
            Assert.IsTrue(coordinator.ShouldForceFullState);

            var retrySend = coordinator.RecordStateSent(requiresAck: true);
            Assert.AreEqual(1L + attempt, retrySend.StateSeq);
            Assert.IsTrue(retrySend.ArmRetryTimer);
        }

        // Next tick exceeds bounded maxRetries -> must stop timer (no infinite timer leak)
        Assert.AreEqual(FocusLyricsWindow.FocusRetryDecision.StopTimer, coordinator.OnRetryTimerTick());

        // A stale earlier ACK (< PendingAckStateSeq=4) does not prematurely clear newer pending state
        Assert.IsFalse(coordinator.RecordStateAck(2L));
        Assert.IsTrue(coordinator.HasPendingAck);

        // ACK matching latest sent sequence clears pending state completely
        Assert.IsTrue(coordinator.RecordStateAck(4L));
        Assert.IsFalse(coordinator.HasPendingAck);
        Assert.IsFalse(coordinator.ShouldForceFullState);
    }

    [TestMethod]
    public void FocusStateDeliveryCoordinator_ReadyWhileSuspendedOrOccluded_DefersAndReplaysOnResume()
    {
        var coordinator = new FocusLyricsWindow.FocusStateDeliveryCoordinator(maxRetries: 5);

        // Window temporarily occluded / display pruned before JS ready arrives
        var suspendTransition = coordinator.OnSuspensionChanged(shouldSuspend: true);
        Assert.IsTrue(suspendTransition.StopRetryTimer);
        Assert.IsFalse(suspendTransition.PublishFullStateNow);

        // JS ready arrives while suspended -> record ready, but do NOT publish into suspended WebView2
        Assert.IsFalse(coordinator.MarkPageReady());
        Assert.IsTrue(coordinator.IsPageReady);
        Assert.AreEqual(FocusLyricsWindow.FocusRetryDecision.StopTimer, coordinator.OnRetryTimerTick());

        // Window resumes -> must immediately trigger full state replay and arm ACK tracking
        var resumeTransition = coordinator.OnSuspensionChanged(shouldSuspend: false);
        Assert.IsFalse(resumeTransition.StopRetryTimer);
        Assert.IsTrue(resumeTransition.PublishFullStateNow);
        Assert.IsTrue(coordinator.ShouldForceFullState);

        var resumedSend = coordinator.RecordStateSent(requiresAck: true);
        Assert.AreEqual(1L, resumedSend.StateSeq);
        Assert.IsTrue(resumedSend.ArmRetryTimer);

        // Re-suspending before ACK stops retry timer cleanly while preserving replay requirement for next resume
        var reSuspend = coordinator.OnSuspensionChanged(shouldSuspend: true);
        Assert.IsTrue(reSuspend.StopRetryTimer);
        Assert.AreEqual(FocusLyricsWindow.FocusRetryDecision.StopTimer, coordinator.OnRetryTimerTick());
        Assert.IsTrue(coordinator.ShouldForceFullState);

        // Second resume + ACK completes cleanly
        var secondResume = coordinator.OnSuspensionChanged(shouldSuspend: false);
        Assert.IsTrue(secondResume.PublishFullStateNow);
        var secondSend = coordinator.RecordStateSent(requiresAck: true);
        Assert.AreEqual(2L, secondSend.StateSeq);
        Assert.IsTrue(coordinator.RecordStateAck(2L));
        Assert.IsFalse(coordinator.HasPendingAck);

        // Explicit JS requestState (e.g. visibilitychange wakeup) forces a fresh full state publish
        Assert.IsTrue(coordinator.MarkStateRequested());
        Assert.IsTrue(coordinator.ShouldForceFullState);
    }

    [TestMethod]
    public void FocusLyricsWindow_OcclusionPolicy_RequiresForegroundWindowAboveTargetInZOrder()
    {
        var monitorRect = new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        var workRect = new NativeMethods.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };

        // Genuine occlusion: foreground maximized window IS above Focus in Z-order
        Assert.IsTrue(FocusLyricsWindow.IsOccludedByForeground(
            isForegroundAboveTarget: true,
            foregroundRect: workRect,
            targetRect: monitorRect,
            workAreaRect: workRect,
            isTargetFullScreen: true,
            isForegroundMaximized: true));

        // False positive during cold open / foreground lock: maximized app holds Win32 foreground
        // but sits BEHIND Focus in Z-order -> must NEVER suspend Focus or drop initial state
        Assert.IsFalse(FocusLyricsWindow.IsOccludedByForeground(
            isForegroundAboveTarget: false,
            foregroundRect: monitorRect,
            targetRect: monitorRect,
            workAreaRect: workRect,
            isTargetFullScreen: true,
            isForegroundMaximized: true));

        Assert.IsFalse(FocusLyricsWindow.IsOccludedByForeground(
            isForegroundAboveTarget: false,
            foregroundRect: workRect,
            targetRect: monitorRect,
            workAreaRect: workRect,
            isTargetFullScreen: true,
            isForegroundMaximized: true));
    }

    [TestMethod]
    public void Bug646_FocusEntryLoadsRememberedMoodBeforeResolvingScenes()
    {
        var assets = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        var viewer = File.ReadAllText(Path.Combine(assets, "viewer.js"));
        var restore = viewer.IndexOf("localStorage.getItem(studioKey)", StringComparison.Ordinal);
        var scene = viewer.IndexOf("semanticMode = semanticChoice || next.semanticMode", StringComparison.Ordinal);
        Assert.IsTrue(restore >= 0 && scene > restore);
        StringAssert.Contains(viewer, "fx: semanticChoice");
        StringAssert.Contains(viewer, "semanticChoice = semanticMode = saved.fx");
        StringAssert.Contains(File.ReadAllText(Path.Combine(assets, "focus.html")), "'viewer.js'");
    }

    [TestMethod]
    public void FocusGallery_ShortWindowsReserveScrollableRowsAndRevealSelectionAfterResize()
    {
        // BUG-152. At 420×280 the stacked controls used to leave only 6px for all scenes.
        string focusDir = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        string css = File.ReadAllText(Path.Combine(focusDir, "stage.css"));
        string viewer = File.ReadAllText(Path.Combine(focusDir, "viewer.js"));
        int start = css.IndexOf("@media (max-height: 450px)", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0);
        int end = css.IndexOf("@media (max-height: 320px)", start, StringComparison.Ordinal);
        Assert.IsTrue(end > start);
        string shortLayout = css[start..end];
        // The local picture picker stays outside the last, scrollable row (BUG-596).
        StringAssert.Contains(shortLayout, "grid-template-rows: auto auto auto minmax(0, 1fr)");
        StringAssert.Contains(shortLayout, ".gallery-libraries, .gallery-scroll { grid-column: 1 / -1; }");
        StringAssert.Contains(viewer, "measure(); tick(); revealGalleryTile();");
        StringAssert.Contains(viewer, "tile?.scrollIntoView({ block: 'nearest'");
    }

    [TestMethod]
    public void Bug150_FocusLocaleTravelsWithInitialNavigationAndLaterState()
    {
        string app = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar");
        string host = File.ReadAllText(Path.Combine(app, "Views", "Windows", "FocusLyricsWindow.cs"));
        string focusDir = Path.Combine(app, "Assets", "Focus");
        string html = File.ReadAllText(Path.Combine(focusDir, "focus.html"));
        string viewer = File.ReadAllText(Path.Combine(focusDir, "viewer.js"));
        string text = File.ReadAllText(Path.Combine(focusDir, "interface-text.js"));
        int module = html.IndexOf("'interface-text.js'", StringComparison.Ordinal);
        Assert.IsTrue(module >= 0 && module < html.IndexOf("'viewer.js'", StringComparison.Ordinal));

        StringAssert.Contains(host, "ToCultureName(Translations.ActiveLanguage)");
        StringAssert.Contains(host, "&lang={FocusLocale}");
        StringAssert.Contains(host, "Locale = FocusLocale");
        StringAssert.Contains(viewer, "ui.setLanguage(state.locale)");
        foreach (var language in Enum.GetValues<LocalizationLanguage>())
            StringAssert.Contains(text, "'" + InterfaceLanguagePolicy.ToCultureName(language) + "'");
    }

    [TestMethod]
    public void Bug151_FocusTrialButtonsShareTheRendererMotifAndSampleCatalogs()
    {
        string focusDir = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        string viewer = File.ReadAllText(Path.Combine(focusDir, "viewer.js"));
        string catalog = File.ReadAllText(Path.Combine(focusDir, "emoji-catalog.js"));
        string text = File.ReadAllText(Path.Combine(focusDir, "interface-text.js"));
        // The Node suite runs the real matcher for each language, including multi-word phrases.
        var samples = System.Text.RegularExpressions.Regex.Matches(catalog,
            """\{ id: '([\w-]+)', group: '[\w-]+', label:""");
        Assert.IsTrue(samples.Count > 0);
        foreach (System.Text.RegularExpressions.Match sample in samples)
            StringAssert.Contains(text, "\n    " + sample.Groups[1].Value + ": [");
        StringAssert.Contains(viewer, "ui.motif(source)");
        StringAssert.Contains(viewer, "ui.sample(source)");
        StringAssert.Contains(viewer, ".map(ui.sample)");
        StringAssert.Contains(viewer, "emojiLibrary.select(text)");
    }

    [TestMethod]
    public void Bug152_MinimumFocusWindowKeepsTheGalleryScrollableAndUsesOneTrialScroller()
    {
        string focusDir = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        string html = File.ReadAllText(Path.Combine(focusDir, "focus.html"));
        string css = File.ReadAllText(Path.Combine(focusDir, "stage.css"));
        string viewer = File.ReadAllText(Path.Combine(focusDir, "viewer.js"));
        int disclosure = html.IndexOf("id=\"advanced-toggle\"", StringComparison.Ordinal);
        Assert.IsTrue(disclosure >= 0 && disclosure < html.IndexOf("class=\"mood-cards\"", StringComparison.Ordinal));
        StringAssert.Contains(css, ".lab-presets { max-height: none; overflow: visible; }");
        StringAssert.Contains(css, "grid-template-rows: auto auto auto minmax(0, 1fr)");
        int picker = html.IndexOf("id=\"picture-pick\"", StringComparison.Ordinal);
        Assert.IsTrue(picker >= 0 && picker < html.IndexOf("class=\"gallery-scroll\"", StringComparison.Ordinal));
        StringAssert.Contains(css, ".gallery-scroll { max-height: none; }");
        StringAssert.Contains(viewer, "labPopover.scrollTop = 0");
        StringAssert.Contains(viewer, "studioPopover.scrollTop = 0");
    }

    [TestMethod]
    public void Bug697_StudioPreviewsKeepTheInkAndVerseGlideInLocalCoordinates()
    {
        string focusDir = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        string type = File.ReadAllText(Path.Combine(focusDir, "gray-lyrics.js"));
        string verses = File.ReadAllText(Path.Combine(focusDir, "multiline.js"));
        // Range bounds contain the whole page's preview scale, not just the row transform.
        StringAssert.Contains(type, "box.width / parseFloat(getComputedStyle(row).width)");
        StringAssert.Contains(type, "advance: r.width / scale");
        StringAssert.Contains(verses, "stack.getBoundingClientRect().height / stack.clientHeight");
        StringAssert.Contains(verses, "(from.y - to.y + (center - to.y) * (ratio - 1)) / pageScale");
    }

    [TestMethod]
    public void Bug311_ContrastLyricsHaveTheirOwnScrollableAreaAndOneEmptyMessage()
    {
        string focusDir = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        string css = File.ReadAllText(Path.Combine(focusDir, "stage.css"));
        string viewer = File.ReadAllText(Path.Combine(focusDir, "viewer.js"));
        int start = css.LastIndexOf("@media (forced-colors: active)", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0);
        string contrast = css[start..];
        // The WebView2 matrix also measures actual text rectangles against both toolbars.
        StringAssert.Contains(contrast, ".focus-empty { visibility: hidden; }");
        StringAssert.Contains(contrast, "inset: var(--chrome-top, 12px) 0 var(--panel-bottom)");
        StringAssert.Contains(contrast, "align-content: safe center");
        StringAssert.Contains(contrast, "overflow: hidden auto");
        StringAssert.Contains(contrast, "vmin,");
        StringAssert.Contains(contrast, "white-space: pre-line");
        StringAssert.Contains(viewer, "if (forcedColors.matches) lyricLive.scrollTop = 0;");
        StringAssert.Contains(viewer, "forcedColors.matches && !isAnyPopoverOpen()");
    }

    [TestMethod]
    public void Bug520_FocusSeeksMatchTheDisplayedTrackAndSeparateStaleReadbackFromFailure()
    {
        string src = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar");
        string viewer = File.ReadAllText(Path.Combine(src, "Assets", "Focus", "viewer.js"));
        string host = File.ReadAllText(Path.Combine(src, "Views", "Windows", "FocusLyricsWindow.cs"));
        StringAssert.Contains(viewer, "trackSeek.setPointerCapture(e.pointerId)");
        StringAssert.Contains(viewer, "trackSeek.addEventListener('pointermove', moveScrub)");
        StringAssert.Contains(viewer, "pendingSeek?.position ?? timeline.positionAt");
        StringAssert.Contains(viewer, "state.sequence !== pendingSeek.sequence || state.trackId !== media.trackId");
        StringAssert.Contains(host, "PublishState(forceFullState: false, syncClock: true)");
        StringAssert.Contains(host, "type = \"seekResult\", trackId = track, sequence, error");
    }

    [TestMethod]
    public void Bug536_FocusTransportChecksCurrentRecordingAndPlayerCapabilityBeforeSkipping()
    {
        var app = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar");
        string host = File.ReadAllText(Path.Combine(app, "Views", "Windows", "FocusLyricsWindow.cs"));
        foreach (var direction in new[] { "Next", "Previous" })
        {
            StringAssert.Contains(host, $"CanSkip{direction} = snapshot.CanSkip{direction}");
            int start = host.IndexOf($"case \"skip{direction}\" when", StringComparison.Ordinal);
            Assert.IsTrue(start >= 0);
            string command = host[start..host.IndexOf("break;", start, StringComparison.Ordinal)];
            StringAssert.Contains(command, $"IsConnected: true, CanSkip{direction}: true");
            StringAssert.Contains(command, "MatchesDisplayedTrack(message, snapshot)");
            StringAssert.Contains(command, $"await _media.Skip{direction}Async();");
            Assert.IsFalse(command.Contains("Seek", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public void Bug687_FocusSingleLineReleasesTheCanvasAndTranslationDuringShortGaps()
    {
        var folder = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        string viewer = File.ReadAllText(Path.Combine(folder, "viewer.js"));
        StringAssert.Contains(viewer, "timeline.presentationAt(lyrics, position, media.duration, multiEnabled && lyrics.length > 1)");
        StringAssert.Contains(viewer, "if (!line) lyricDissolve = releaseDissolve(lyricDissolve);");
        StringAssert.Contains(viewer, "timeline.translationOpacity(offset)");
        StringAssert.Contains(viewer, "updateBilingualOverlay(line ? phrase : null, frame, activePlan)");
    }

    [TestMethod]
    public void Bug701_OnlyTheStackPreservesUpcomingWordsAsContext()
    {
        var folder = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        string ink = File.ReadAllText(Path.Combine(folder, "kinetic-stage.js"));
        StringAssert.Contains(ink, "if (frame.verse) drawReadingGuide(ctx, plan, effectiveStage, timing);");
        StringAssert.Contains(ink, "if (hasWords && (!direct || !motifs.length)) shadeSustain(ctx, frame, plan, timing);");
        StringAssert.Contains(File.ReadAllText(Path.Combine(folder, "multiline.js")), "verse: geometry");
    }

    [TestMethod]
    public void Bug541_FocusArtistWidthDependsOnTheViewportNotShortTitleLength()
    {
        var folder = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        var css = File.ReadAllText(Path.Combine(folder, "stage.css"));
        int start = css.IndexOf("#focus-now {", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0);
        string row = css[start..css.IndexOf('}', start)];
        StringAssert.Contains(row, "  width: 76%;");
        StringAssert.Contains(row, "justify-content: center;");
        StringAssert.Contains(css, "#focus-now > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }");
    }

    [TestMethod]
    public void Bug521_LiveMultilineLyricsUseTheStageKeywordCatalogAndSelectedPreset()
    {
        string folder = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        var viewer = File.ReadAllText(Path.Combine(folder, "viewer.js"));
        var verses = File.ReadAllText(Path.Combine(folder, "multiline.js"));
        StringAssert.Contains(viewer, "media.playbackRate, context, semanticMode)");
        StringAssert.Contains(verses, "i === active && semanticMode === 'cute'");
        StringAssert.Contains(verses, "window.focusEmojiCatalog.select(line.text)");
        StringAssert.Contains(verses, "window.focusEmojiStickers.draw(");
        StringAssert.Contains(verses, "previous.semanticMode !== semanticMode");
    }

    [TestMethod]
    public void FocusFrontendHandshake_RegistersListenerBeforeChooseStageAndAcksVisibleState()
    {
        string focusDir = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        string viewerJs = File.ReadAllText(Path.Combine(focusDir, "viewer.js"));
        string focusHtml = File.ReadAllText(Path.Combine(focusDir, "focus.html"));

        int listenerIdx = viewerJs.IndexOf("host?.addEventListener('message', receiveMediaState);", StringComparison.Ordinal);
        int chooseStageIdx = viewerJs.IndexOf("chooseStage(initialStage, true);", StringComparison.Ordinal);
        int postReadyIdx = viewerJs.LastIndexOf("postHostReady();", StringComparison.Ordinal);

        Assert.IsTrue(listenerIdx >= 0, "viewer.js must register WebView2 message listener.");
        Assert.IsTrue(chooseStageIdx > listenerIdx,
            "viewer.js must register its message listener BEFORE chooseStage so early host messages are never dropped.");
        int restorePersonal = viewerJs.IndexOf("if (initialStage === pictureStage.id)", StringComparison.Ordinal);
        Assert.IsTrue(restorePersonal > listenerIdx && restorePersonal < chooseStageIdx);
        Assert.IsTrue(postReadyIdx > chooseStageIdx,
            "viewer.js must post ready after initial stage setup completes.");

        StringAssert.Contains(viewerJs, "type: 'ready'");
        StringAssert.Contains(viewerJs, "type: 'stateAck'");
        StringAssert.Contains(viewerJs, "type: 'requestState'");
        StringAssert.Contains(viewerJs, "stopReadyRetry()");
        // Keep the viewer and stylesheet on the same revision when the host caches assets.
        const string revision = "?v=20261228-mode";
        StringAssert.Contains(focusHtml, "script.src = name + '" + revision + "'");
        StringAssert.Contains(focusHtml, "stage.css" + revision);
        StringAssert.Contains(focusHtml, "studio.css" + revision);
        StringAssert.Contains(focusHtml, "verse-art.css" + revision);
        StringAssert.Contains(focusHtml, "'brush-swatches.js'");
    }

    [TestMethod]
    public void Bug724_FocusHostPublishesWindowActiveStateOnActivationAndDeactivation()
    {
        string repo = ResolveRepoRoot();
        string host = File.ReadAllText(Path.Combine(repo, "src", "AFMediaBar", "Views", "Windows", "FocusLyricsWindow.cs"));
        string css = File.ReadAllText(Path.Combine(repo, "src", "AFMediaBar", "Assets", "Focus", "stage.css"));
        string viewer = File.ReadAllText(Path.Combine(repo, "src", "AFMediaBar", "Assets", "Focus", "viewer.js"));

        StringAssert.Contains(host, "public bool IsWindowActive { get; init; }");
        StringAssert.Contains(host, "IsWindowActive = IsActive");

        int deactivatedStart = host.IndexOf("private void OnWindowDeactivated(", StringComparison.Ordinal);
        Assert.IsTrue(deactivatedStart >= 0);
        string deactivatedBody = host[deactivatedStart..host.IndexOf("private void OnStateAckRetryTick(", deactivatedStart, StringComparison.Ordinal)];
        StringAssert.Contains(deactivatedBody, "PublishState();");

        StringAssert.Contains(css, "body.is-fullscreen.is-window-active.is-quiet {");
        StringAssert.Contains(css, "body.is-fullscreen.is-window-active.is-quiet .verse:not(:disabled) { cursor: none; }");
        StringAssert.Contains(css, "body.is-fullscreen.is-window-active #photo { cursor: none; }");
        string verseArtCss = File.ReadAllText(Path.Combine(repo, "src", "AFMediaBar", "Assets", "Focus", "verse-art.css"));
        Assert.IsFalse(verseArtCss.Contains("body:not(.is-quiet) .verse", StringComparison.Ordinal));
        StringAssert.Contains(viewer, "function syncWindowActive()");
        StringAssert.Contains(viewer, "document.body.classList.toggle('is-window-active', active);");
    }

    [TestMethod]
    public void DesktopCardWindowFramePolicy_Win10StripsNativeFrameAndDisablesDwmNc_WhileWin11PreservesNativePath()
    {
        var win10 = DesktopCardWindowFramePolicy.Resolve(isWindows11OrNewer: false);
        var win11 = DesktopCardWindowFramePolicy.Resolve(isWindows11OrNewer: true);

        // Both platforms bypass FluentWindow's ClientAreaBorder template and clear Window border/chrome
        Assert.IsFalse(win10.UseClientAreaBorderTemplate);
        Assert.IsFalse(win11.UseClientAreaBorderTemplate);
        Assert.IsTrue(win10.ClearWindowBorderBrushAndThickness);
        Assert.IsTrue(win11.ClearWindowBorderBrushAndThickness);
        Assert.IsTrue(win10.ClearWindowChrome);
        Assert.IsTrue(win11.ClearWindowChrome);
        Assert.IsTrue(win10.PreservePerPixelTransparency);
        Assert.IsTrue(win11.PreservePerPixelTransparency);

        // Win10 explicitly strips native frame bits & disables DWM NC rendering; Win11 keeps its crisp path untouched
        Assert.IsTrue(win10.DisableDwmNonClientRendering);
        Assert.IsTrue(win10.StripNativeBorderStyles);
        Assert.IsFalse(win11.DisableDwmNonClientRendering);
        Assert.IsFalse(win11.StripNativeBorderStyles);

        const int WsVisible = 0x1000_0000;
        const int WsBorder = 0x0080_0000;
        const int WsDlgFrame = 0x0040_0000;
        const int WsThickFrame = 0x0004_0000;
        int pollutedStyle = NativeMethods.WS_POPUP | WsVisible | WsBorder | WsDlgFrame | WsThickFrame;

        int win10Sanitized = DesktopCardWindowFramePolicy.SanitizeWindowStyle(pollutedStyle, isWindows11OrNewer: false);
        Assert.AreEqual(NativeMethods.WS_POPUP | WsVisible, win10Sanitized);
        Assert.AreEqual(0, win10Sanitized & DesktopCardWindowFramePolicy.NativeFrameStyleMask);

        int win11Untouched = DesktopCardWindowFramePolicy.SanitizeWindowStyle(pollutedStyle, isWindows11OrNewer: true);
        Assert.AreEqual(pollutedStyle, win11Untouched);
    }

    [TestMethod]
    public void DesktopMusicCardWindow_XamlBypassesClientAreaBorderAndKeepsZeroDropShadows()
    {
        string xamlPath = Path.Combine(
            ResolveRepoRoot(), "src", "AFMediaBar", "Views", "Windows", "DesktopMusicCardWindow.xaml");
        var doc = XDocument.Load(xamlPath);
        var root = doc.Root;
        Assert.IsNotNull(root);

        Assert.AreEqual("True", (string?)root.Attribute("AllowsTransparency"));
        Assert.AreEqual("None", (string?)root.Attribute("WindowStyle"));
        Assert.AreEqual("Transparent", (string?)root.Attribute("Background"));
        Assert.AreEqual("Transparent", (string?)root.Attribute("BorderBrush"));
        Assert.AreEqual("0", (string?)root.Attribute("BorderThickness"));

        var windowTemplate = root.Elements()
            .FirstOrDefault(e => e.Name.LocalName == "LayeredGlassWindow.Template");
        Assert.IsNotNull(windowTemplate,
            "DesktopMusicCardWindow.xaml must declare an explicit borderless Window Template so WPF-UI ClientAreaBorder cannot paint a grey Win10 outer box.");

        var controlTemplates = windowTemplate.Descendants()
            .Where(e => e.Name.LocalName == "ControlTemplate")
            .ToList();
        Assert.AreEqual(1, controlTemplates.Count);
        Assert.IsTrue(controlTemplates[0].Descendants().Any(e => e.Name.LocalName == "ContentPresenter"));
        Assert.IsFalse(doc.Descendants().Any(e => e.Name.LocalName == "ClientAreaBorder"),
            "DesktopMusicCardWindow.xaml must not instantiate WPF-UI ClientAreaBorder.");
        Assert.IsFalse(doc.Descendants().Any(e => e.Name.LocalName == "DropShadowEffect"),
            "DesktopMusicCardWindow.xaml must not introduce GPU DropShadowEffect passes.");
    }

    [TestMethod]
    public void WindowAppearanceService_ClearPerPixelWindowBorder_RemovesInjectedWin10GreyFrame()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new Window
                {
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(255, 122, 122, 122))
                };

                WindowAppearanceService.ClearPerPixelWindowBorder(window);

                Assert.AreEqual(new Thickness(0), window.BorderThickness);
                Assert.AreSame(Brushes.Transparent, window.BorderBrush);

                // Dark-theme Win10 grey border (#3A3A3A) is also cleared cleanly
                window.SetCurrentValue(Window.BorderThicknessProperty, new Thickness(1));
                window.SetCurrentValue(Window.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(255, 58, 58, 58)));

                WindowAppearanceService.ClearPerPixelWindowBorder(window);

                Assert.AreEqual(new Thickness(0), window.BorderThickness);
                Assert.AreSame(Brushes.Transparent, window.BorderBrush);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
            throw new AssertFailedException($"STA test failed: {failure.Message}", failure);
    }

    [TestMethod]
    public void Bug813_VisibleResizeDoesNotRestartDocumentDeliveryOrLoseOutstandingAck()
    {
        var delivery = new FocusLyricsWindow.FocusStateDeliveryCoordinator();
        Assert.IsTrue(delivery.MarkPageReady());
        var first = delivery.RecordStateSent(true, newDocument: true);
        Assert.IsFalse(delivery.OnSuspensionChanged(false).PublishFullStateNow);
        Assert.IsFalse(delivery.ShouldForceFullState);
        Assert.IsTrue(delivery.RecordStateAck(first.StateSeq));
        delivery.OnSuspensionChanged(true);
        Assert.IsTrue(delivery.OnSuspensionChanged(false).PublishFullStateNow);
        delivery.RecordStateSent(true);
        Assert.IsFalse(delivery.OnSuspensionChanged(false).PublishFullStateNow);
    }

    [TestMethod]
    public void Bug814_LandingRejectsRemovedMonitorAndAdoptsItsLiveBounds()
    {
        var old = new AFMediaBar.Classes.Utils.MonitorUtil.MonitorInfo
            { deviceId = "secondary", monitorArea = new Rect(-1920, 0, 1920, 1080) };
        var moved = old;
        moved.monitorArea = new Rect(1920, 0, 2560, 1440);
        Assert.IsNull(FocusLyricsWindow.ResolveLiveTarget(old, []));
        Assert.AreEqual(moved.monitorArea, FocusLyricsWindow.ResolveLiveTarget(old, [moved])?.monitorArea);
        moved.deviceId = "other";
        Assert.IsNull(FocusLyricsWindow.ResolveLiveTarget(old, [moved]));
    }

    [TestMethod]
    public void Bug812_Bug813_Bug814_FocusOwnsHostRecoveryAndFlightCleanup()
    {
        var dir = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Views", "Windows");
        var host = File.ReadAllText(Path.Combine(dir, "FocusLyricsWindow.cs"));
        StringAssert.Contains(host, "CoreWebView2ProcessFailedKind.RenderProcessUnresponsive");
        StringAssert.Contains(host, "CoreWebView2ProcessFailedKind.GpuProcessExited");
        StringAssert.Contains(host, "ReleaseBrowserResource(_browser.Dispose)");
        StringAssert.Contains(host, "finally { window.ReleaseWindow(); }");
        StringAssert.Contains(host, "Directory.CreateTempSubdirectory");
        StringAssert.Contains(host, "_browserDisposed || _backgroundPruned || IsActive");
        StringAssert.Contains(host, "CoversStage(candidate, focusRect, workRect)");
        StringAssert.Contains(host, "!ShouldSuspendBrowser || version != _suspendVersion");
        var main = File.ReadAllText(Path.Combine(dir, "MainWindow.xaml.cs"));
        Assert.IsTrue(main.IndexOf("CancelActiveFlight();", StringComparison.Ordinal) >= 0);
        StringAssert.Contains(main, "FocusLyricsWindow.CloseCurrent();");
        StringAssert.Contains(main, "!_isClosing && !FocusFlightTransitionWindow.IsFlightActive");
    }

    [TestMethod]
    public void Bug948_FocusSendsAudioCapabilityAndRejectsStalePulseRequests()
    {
        var root = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar");
        var code = File.ReadAllText(Path.Combine(root, "Views", "Windows", "FocusLyricsWindow.cs"));
        var view = File.ReadAllText(Path.Combine(root, "Assets", "Focus", "viewer.js"));
        StringAssert.Contains(code, "CanFollowAudio = canFollowAudio");
        StringAssert.Contains(code, "!snapshot.IsPlaying || !canFollowAudio");
        StringAssert.Contains(view, "canFollowAudio: state.canFollowAudio === true");
        StringAssert.Contains(view, "type: 'focusPulseStop'");
        StringAssert.Contains(code, "_audio = AudioMonitorService.CreatePlayerOnly(");
        int stop = code.IndexOf("case \"focusPulseStop\":", StringComparison.Ordinal);
        int request = code.IndexOf("case \"focusPulse\":", StringComparison.Ordinal);
        Assert.IsTrue(stop > 0 && stop < request);
        StringAssert.Contains(code[stop..request], "_audio.StopPlayer();");
        int guard = code.IndexOf("if (!AudioMonitorService.CanFollowPlayer(snapshot.SourceId)) break;", StringComparison.Ordinal);
        int read = code.IndexOf("_focusMeter.Read(", StringComparison.Ordinal);
        Assert.IsTrue(request > 0 && guard > request && read > guard);
    }

    [TestMethod]
    public void Bug818_DynamicFocusAssetsUseThePageRevision()
    {
        var root = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar");
        var focus = Path.Combine(root, "Assets", "Focus");
        const string revision = "?v=20261228-mode";
        StringAssert.Contains(File.ReadAllText(Path.Combine(root, "Views", "Windows", "FocusLyricsWindow.cs")), "{PageUrl}" + revision);
        foreach (var (file, asset) in new[] {
            ("stage-catalog.js", "gold.webp"), ("stage-catalog.js", "sea/water.webp"),
            ("focus.html", "scene-previews.webp"), ("stage.css", "scene-previews.webp"),
            ("viewer.js", "scene-previews.webp"), ("mist.js", "mist-loop.mp4"),
            ("mist.js", "first-frame.jpg"), ("gray-lyrics.js", "lyric-flags.woff2"),
            ("album-background.js", "'amll/' + name + '") })
            StringAssert.Contains(File.ReadAllText(Path.Combine(focus, file)), asset + revision);
        string sea = File.ReadAllText(Path.Combine(focus, "sea-background.js"));
        StringAssert.Contains(sea, "const VERSION = '" + revision[3..] + "'");
        foreach (string path in new[] { "water.mp4", "water-4k.webp", "water-4k.mp4" })
            StringAssert.Contains(sea, path + "?v=${VERSION}");
    }

    [TestMethod]
    public void Bug810_Bug811_Bug815_Bug816_Bug817_Bug819_Bug820_RenderAndInputBoundaries()
    {
        var dir = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        string Source(string file) => File.ReadAllText(Path.Combine(dir, file));
        StringAssert.Contains(Source("kinetic-stage.js"), "prepareNext(ctx, frame, line");
        StringAssert.Contains(Source("kinetic-stage.js"), "airTheme, plan, timing, mods, withGlyphMod");
        StringAssert.Contains(Source("semantic-fx.js"), "softPlate(ctx, m,");
        StringAssert.Contains(Source("viewer.js"), "photo.active) return photo.handleKey(e)");
        StringAssert.Contains(Source("viewer.js"), "if (scrub || e.repeat) return;");
        StringAssert.Contains(Source("viewer.js"), "media.canSeek && !lyrics[0]?.unsynced");
        StringAssert.Contains(Source("viewer.js"), "stageStatus.showPopover()");
        StringAssert.Contains(Source("studio.css"), "body.is-fullscreen.is-window-active #studio-popover.is-peeking");
        StringAssert.Contains(Source("gradflow-engine.js"), "programs.get(state.type)?.status !== 'compiling'");
        StringAssert.Contains(Source("mist.js"), "!videoFailed && !video?.error");
        StringAssert.Contains(Source("sea-background.js"), "!awaitingSource && pendingTime === null");
    }

    [TestMethod]
    public void Bug821_Bug822_Bug823_Bug824_Bug825_Bug826_WebsiteLifecycleAndRecovery()
    {
        string Read(string path) => File.ReadAllText(Path.Combine(ResolveRepoRoot(), "website", "src", path));
        StringAssert.Contains(Read("components/usePreviewPlayer.ts"), "audio.current.muted = value === 0");
        StringAssert.Contains(Read("components/LyricsSection.tsx"), "context.suspend()");
        StringAssert.Contains(Read("motion/GradFlowCanvas.tsx"), "webglcontextrestored");
        StringAssert.Contains(Read("motion/GradFlowCanvas.tsx"), "WEBGL_lose_context");
        StringAssert.Contains(Read("components/WaterOpticsVolume.tsx"), "onLostPointerCapture={endGesture}");
        StringAssert.Contains(Read("components/WaterOpticsVolume.tsx"), "kernelRef.current?.settled");
        StringAssert.Contains(Read("components/PackageActions.tsx"), "await session.finishing");
        StringAssert.Contains(Read("components/DownloadSection.tsx"), "input.setSelectionRange(0, input.value.length)");
        Assert.IsFalse(Read("components/ArchitectureSection.tsx").Contains("通过 GSMTC", StringComparison.Ordinal));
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
        throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    [TestMethod]
    public void Bug1261_DisplayedTrackOwnsSeekAndFlightCleanup()
    {
        string WindowCode(string file) => File.ReadAllText(Path.Combine(ResolveRepoRoot(), "src/AFMediaBar/Views/Windows", file));
        var host = WindowCode("FocusLyricsWindow.cs");
        var start = host.IndexOf("case \"seek\":", StringComparison.Ordinal);
        Assert.IsTrue(host.IndexOf("!MatchesDisplayedTrack(message, snapshot)", start, StringComparison.Ordinal) <
            host.IndexOf("Interlocked.Increment(ref _seekVersion)", start, StringComparison.Ordinal));
        StringAssert.Contains(host, "if (sendLyrics) _lastFullSentAt = now;");
        StringAssert.Contains(host, "last.Duration > 0 ? last.Duration : double.PositiveInfinity");
        StringAssert.Contains(host, "SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged");
        StringAssert.Contains(host, "ApplicationThemeManager.Changed -= OnThemeChanged");
        var flight = WindowCode("FocusFlightTransitionWindow.cs");
        StringAssert.Contains(flight, "finally { overlay.ReleaseFlight(); }");
        StringAssert.Contains(flight, "_startRect.Width / scaleX");
        StringAssert.Contains(flight, "(int)Math.Ceiling(popupW)");
        foreach (var file in new[] { "DynamicIslandWindow.xaml.cs", "TaskbarFullPanelWindow.xaml.cs",
            "TrackChangeNotificationWindow.xaml.cs", "UpdateCeremonyCardWindow.xaml.cs" })
            StringAssert.Contains(WindowCode(file), "FocusLyricsWindow.FollowPresentation(this)");
    }

    [STATestMethod]
    public void Bug1262_ArabicPrefixBoundsAndLocalizedOffsets()
    {
        var ft = new FormattedText("مرحبا بالعالم", System.Globalization.CultureInfo.GetCultureInfo("ar-SA"),
            FlowDirection.RightToLeft, new Typeface("Segoe UI"), 24, Brushes.White, 2);
        double prior = 0;
        for (int i = 1; i < "مرحبا بالعالم".Length; i++)
        {
            var bounds = ft.BuildHighlightGeometry(new Point(), 0, i).Bounds;
            var edge = AFMediaBar.Components.KineticLyricPresenter.PrefixAdvance(bounds, ft.WidthIncludingTrailingWhitespace, true);
            Assert.IsTrue(edge >= prior && edge <= ft.WidthIncludingTrailingWhitespace);
            prior = edge;
        }
        Assert.IsTrue(prior > 1);
        foreach (var word in new[] { "ệ", "क", "อ", "Σ", "Я" })
            Assert.IsTrue(AFMediaBar.Components.KineticLyricPresenter.IsLatinWordElement(word, false));
        foreach (var cultureName in new[] { "fa-IR", "ar-EG", "fr-FR" })
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(cultureName);
            foreach (var sample in new[] { (-1.5m).ToString(culture), "-1" + culture.NumberFormat.NumberDecimalSeparator + "5" })
            {
                Assert.IsTrue(AFMediaBar.Components.PanelLyricTimingControl.TryParseSeconds(sample, culture, out decimal value));
                Assert.AreEqual(-1.5m, value);
            }
        }
    }

    [TestMethod]
    public void Bug1263_AnimationAndPaletteUseTheCurrentBudgetAndExposure()
    {
        var animation = DisplayRefreshRatePolicy.AtCurrentRate(new System.Windows.Media.Animation.DoubleAnimation());
        Assert.AreEqual(DisplayRefreshRatePolicy.CurrentDesiredFrameRate,
            System.Windows.Media.Animation.Timeline.GetDesiredFrameRate(animation));
        foreach (var (color, dark) in new[] { (Colors.Blue, true), (Colors.Yellow, false), (Colors.Lime, false) })
        {
            var accent = AccentColorPolicy.Build(color, dark, false).Accent;
            var surface = dark ? Color.FromRgb(32, 32, 32) : Color.FromRgb(243, 243, 243);
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(accent, surface) >= 3);
        }
        Assert.AreEqual((1000, 1000), AFMediaBar.Components.GradFlowReferenceRenderer.FitSize(2400, 2400));
        var field = AFMediaBar.Components.GradFlowSurface.ResolveMaterialField(
            AFMediaBar.Classes.Settings.PlayerVisualTheme.Aurora, AFMediaBar.Classes.Settings.GradFlowMaterialSettings.Aurora, null);
        foreach (var palette in new[] { field, PanelColorFieldPolicy.Soften(field) })
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricUnsung, Color.FromRgb(118,118,118)) >= 3);
    }
}
