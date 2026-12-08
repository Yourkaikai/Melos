using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services;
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
        Assert.IsTrue(coordinator.ShouldForceFullState, "Unacked initial state must continue forcing full state replay.");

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
    public void FocusFrontendHandshake_RegistersListenerBeforeChooseStageAndAcksVisibleState()
    {
        string focusDir = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Assets", "Focus");
        string viewerJs = File.ReadAllText(Path.Combine(focusDir, "viewer.js"));
        string focusHtml = File.ReadAllText(Path.Combine(focusDir, "focus.html"));

        int listenerIdx = viewerJs.IndexOf("host?.addEventListener('message', receiveMediaState);", StringComparison.Ordinal);
        int chooseStageIdx = viewerJs.IndexOf("chooseStage(location.hash.slice(1) || initialStage, true);", StringComparison.Ordinal);
        int postReadyIdx = viewerJs.LastIndexOf("postHostReady();", StringComparison.Ordinal);

        Assert.IsTrue(listenerIdx >= 0, "viewer.js must register WebView2 message listener.");
        Assert.IsTrue(chooseStageIdx > listenerIdx,
            "viewer.js must register its message listener BEFORE chooseStage so early host messages are never dropped.");
        Assert.IsTrue(postReadyIdx > chooseStageIdx,
            "viewer.js must post ready after initial stage setup completes.");

        StringAssert.Contains(viewerJs, "type: 'ready'");
        StringAssert.Contains(viewerJs, "type: 'stateAck'");
        StringAssert.Contains(viewerJs, "type: 'requestState'");
        StringAssert.Contains(viewerJs, "stopReadyRetry()");
        StringAssert.Contains(focusHtml, "handshake-v2");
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
}
