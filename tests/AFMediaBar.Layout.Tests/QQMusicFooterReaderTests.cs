using System.Diagnostics;
using System.Windows.Interop;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QQMusicFooterReaderTests
{
    [TestMethod]
    public async Task Bug607_QuickReleaseTakesPriorityAndTheOldHoverCannotRestart()
    {
        var reader = new QQMusicFooterReader();
        var hover = reader.WaitForHoverAsync(reader.SeekGeneration);
        Assert.IsFalse(reader.IsBusy);
        reader.InvalidatePrewarm();
        int walks = 0;
        Assert.AreEqual(1, await reader.ReadAsync(_ => Interlocked.Increment(ref walks),
            () => true, QQMusicProgress.SeekLayoutBudget));
        Assert.IsFalse(await hover);
        Assert.AreEqual(1, walks);
        Assert.IsTrue(await reader.WaitForHoverAsync(reader.SeekGeneration));
    }

    [TestMethod]
    public async Task Bug607_ActiveSeekCancelsAnAlreadyStartedHoverAtTheNextBoundary()
    {
        var reader = new QQMusicFooterReader();
        int generation = reader.SeekGeneration;
        var read = reader.ReadAsync<int?>(keepReading =>
        {
            Assert.IsTrue(keepReading());
            reader.InvalidatePrewarm();
            Assert.IsFalse(keepReading());
            return 66;
        }, () => generation == reader.SeekGeneration, TimeSpan.FromSeconds(2));
        Assert.IsNull(await read);
        Assert.IsFalse(reader.IsBusy);
    }

    [TestMethod]
    public void Bug607_CachedBoundsSkipUnrelatedClockNamesAndAllowNegativeMonitorOrigins()
    {
        var first = new System.Windows.Rect(-947, 2510, 80, 63);
        Assert.IsTrue(QQMusicProgress.CanBracketSlider(first, new(-512, 2510, 88, 63), 976, 1618));
        Assert.IsFalse(QQMusicProgress.CanBracketSlider(first, new(-820, 2510, 88, 63), 976, 1618));
        Assert.IsFalse(QQMusicProgress.CanBracketSlider(first, new(-512, 2410, 88, 63), 976, 1618));
        Assert.IsFalse(QQMusicProgress.CanBracketSlider(first, System.Windows.Rect.Empty, 976, 1618));
        Assert.IsTrue(QQMusicProgress.CanBracketSlider(new(-490, -95, 46, 22), new(-344.2, -94, 40, 22), -850, 820));
    }

    [TestMethod]
    public void Bug680_WaitOutTheOldProviderBeforeProbingAndDoNotAbortOnAnOptionalClockFailure()
    {
        var seek = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Classes/Services/Media/QQMusicProgress.cs"));
        int start = seek.IndexOf("private static async Task<bool?> SeekAsync", StringComparison.Ordinal);
        int wait = seek.IndexOf("Footer.WaitForReleaseAsync", start, StringComparison.Ordinal);
        int probe = seek.IndexOf("!Responsive()", start, StringComparison.Ordinal);
        int wake = seek.IndexOf("TryOpen(window, processId)", start, StringComparison.Ordinal);
        Assert.IsTrue(wait > start && probe > wait && wake > probe);
        int read = seek.IndexOf("Task<Bar?> ReadClockAsync()", wake, StringComparison.Ordinal);
        int loop = seek.IndexOf("for (var attempt", read, StringComparison.Ordinal);
        var optional = seek[read..loop];
        StringAssert.Contains(optional, "if (!Responsive())");
        StringAssert.Contains(optional, "ElementNotAvailableException or COMException");
        Assert.IsFalse(optional.Contains("return Unconfirmed", StringComparison.Ordinal));
        Assert.IsFalse(seek[loop..].Contains("if (!Responsive()) return Unconfirmed", StringComparison.Ordinal));
        Assert.IsFalse(seek[loop..].Contains("Responsive() && await ReadClockAsync", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Bug607_StaleCoordinatesAloneCannotTriggerASecondClick()
    {
        var seek = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Classes/Services/Media/QQMusicProgress.cs"));
        var moved = seek.IndexOf("if (geometryMoved)", StringComparison.Ordinal);
        var confirm = seek.IndexOf("QQMusicSeekConfirmation.IsNativeClockConfirmed", moved, StringComparison.Ordinal);
        var retry = seek.IndexOf("QQMusicSeekConfirmation.ShouldRetryNativeClick", moved, StringComparison.Ordinal);
        var click = seek.IndexOf("DispatchSliderClick(window", moved, StringComparison.Ordinal);
        Assert.IsTrue(moved > 0 && confirm > moved && retry > confirm && click > retry);
        StringAssert.Contains(seek[confirm..retry], "!pauseRestored && currentStatus == playback");
        Assert.AreEqual(click, seek.LastIndexOf("DispatchSliderClick(window", StringComparison.Ordinal));
    }

    [STATestMethod]
    public void Bug604_OnlyReuseTheFooterInItsOriginalClientSizeAndDpi()
    {
        using var host = new HwndSource(new HwndSourceParameters("Footer layout")
        {
            WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080,
            PositionX = -20000, PositionY = -20000, Width = 640, Height = 360
        });
        var window = host.Handle;
        var layout = new QQMusicProgress.BarLayout(640, 360, NativeMethods.GetDpiForWindow(window));
        Assert.IsTrue(layout.IsCurrent(window));
        Assert.IsFalse((layout with { Dpi = layout.Dpi + 24 }).IsCurrent(window));
        Assert.IsFalse((layout with { Dpi = 0 }).IsCurrent(window));
        Assert.IsTrue(NativeMethods.SetWindowPos(window, 0, 0, 0, 640, 400, 0x16));
        Assert.IsFalse(layout.IsCurrent(window));
        Assert.IsTrue((layout with { Height = 400 }).IsCurrent(window));
        Assert.IsFalse(layout.IsCurrent(0));
    }

    [TestMethod]
    public async Task Bug568_ColdFooterCanOutliveHoverButMustLeaveTimeForPlayerConfirmation()
    {
        var reader = new QQMusicFooterReader();
        Assert.AreEqual(TimeSpan.FromMilliseconds(500), QQMusicProgress.OptionalFooterBudget);
        Assert.IsTrue(QQMusicProgress.SeekLayoutBudget + TimeSpan.FromSeconds(2) < PanelSeekConfirmation.ConfirmationTimeout);
        var cold = await reader.ReadAsync<int?>(current =>
        {
            // A cold QQ 22.93 provider took 842 ms to return the real time row.
            Thread.Sleep(842);
            return current() ? 299 : null;
        }, () => true, QQMusicProgress.SeekLayoutBudget);
        Assert.AreEqual(299, cold);
        Assert.IsFalse(reader.IsBusy);
    }

    [TestMethod]
    public async Task Bug560_QuickReleaseWaitsOnlyForTheLastCancelledHoverCall()
    {
        var reader = new QQMusicFooterReader();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int hover = 1;
        var read = reader.ReadAsync<int?>(_ =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(3));
            return 12;
        }, () => Volatile.Read(ref hover) == 1, TimeSpan.FromSeconds(3));
        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(2)));
        Volatile.Write(ref hover, 0);
        Assert.IsFalse(await reader.WaitForReleaseAsync(TimeSpan.FromMilliseconds(30)));
        Assert.IsTrue(reader.IsBusy);
        var ready = reader.WaitForReleaseAsync(TimeSpan.FromSeconds(1));
        release.Set();
        Assert.IsTrue(await ready);
        Assert.IsNull(await read);
        Assert.AreEqual(42, await reader.ReadAsync(_ => 42, () => true, TimeSpan.FromSeconds(1)));
    }

    [TestMethod]
    [DataRow("03:07", 187.72, true)]
    [DataRow("3:08", 187.72, true)]
    [DataRow("01:03:08", 3788.0, true)]
    [DataRow("03:09", 187.72, false)]
    [DataRow("03:08", 187.1, false)]
    [DataRow("03:60", 240.0, false)]
    [DataRow("3:8", 188.0, false)]
    [DataRow("03:08 / 04:02", 188.0, false)]
    public void Bug560_RequireMatchingFooterClock(string clock, double duration, bool expected) =>
        Assert.AreEqual(expected, QQMusicProgress.MatchesDuration(clock, duration));

    [STATestMethod]
    public void Bug580_OnlyANonactivatedRestoredWindowReceivesTheVisibilityNotification()
    {
        const int noActivate = 0x08000000;
        var options = new HwndSourceParameters("QQ layout notification")
        {
            WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = noActivate | 0x80,
            PositionX = -20000, PositionY = -20000, Width = 40, Height = 40
        };
        using var host = new HwndSource(options);
        int shown = 0;
        host.AddHook((nint hwnd, int message, nint word, nint param, ref bool handled) =>
        {
            if (message == 0x18 && word == 1 && param == 0) shown++;
            return 0;
        });
        Assert.IsNull(BackgroundPlayerWindow.TryOpen(host.Handle, -1));
        // WPF owns the layered style of HwndSource. Use a nonactivating test
        // lease to exercise notification and cleanup without changing that style.
        using (var lease = new BackgroundPlayerWindow(host.Handle, Environment.ProcessId, noActivate, 0))
        {
            Assert.IsFalse(lease.NotifyLayoutVisible());
            NativeMethods.ShowWindow(host.Handle, 4);
            int baseline = shown;
            Assert.IsTrue(lease.NotifyLayoutVisible());
            Assert.AreEqual(baseline + 1, shown);
            using var visible = BackgroundPlayerWindow.TryOpen(host.Handle, Environment.ProcessId);
            Assert.IsNotNull(visible);
            Assert.IsFalse(visible.NeedsLayout);
            Assert.IsFalse(visible.NotifyLayoutVisible());
            Assert.AreEqual(baseline + 1, shown);
        }
        Assert.IsFalse(NativeMethods.IsWindowVisible(host.Handle));
    }

    [TestMethod]
    public void Bug580_VisibilityNotificationBelongsToActiveSeekAndStillRequiresProof()
    {
        var seek = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Classes/Services/Media/QQMusicProgress.cs"));
        int active = seek.IndexOf("private static async Task<bool?> SeekAsync", StringComparison.Ordinal);
        int notified = seek.IndexOf("background.NotifyLayoutVisible()", StringComparison.Ordinal);
        int click = seek.IndexOf("DispatchSliderClick(window", StringComparison.Ordinal);
        Assert.IsTrue(active > 0 && notified > active && click > notified);
        Assert.AreEqual(notified, seek.LastIndexOf("background.NotifyLayoutVisible()", StringComparison.Ordinal));
        var snapshot = AFMediaBar.Classes.Models.MediaSnapshot.Disconnected;
        Assert.AreEqual("Panel.Feedback.SeekQQMusic", PanelSeekConfirmation.UnconfirmedFeedback(
            snapshot with { SourceId = QQMusicPlaybackMonitor.SourceId }));
        Assert.AreEqual("Panel.Feedback.SeekUnconfirmed", PanelSeekConfirmation.UnconfirmedFeedback(snapshot));
    }

    [TestMethod]
    public void Bug560_DirectSliderAndLegacyPaneAreTheOnlySupportedHosts()
    {
        Assert.IsTrue(QQMusicProgress.IsSliderHost(System.Windows.Automation.ControlType.Slider));
        Assert.IsTrue(QQMusicProgress.IsSliderHost(System.Windows.Automation.ControlType.Pane));
        Assert.IsFalse(QQMusicProgress.IsSliderHost(System.Windows.Automation.ControlType.Button));
    }

    [TestMethod]
    public async Task Bug526_HungProviderTimesOutWithoutASecondWalkOrLateResult()
    {
        var reader = new QQMusicFooterReader();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        int Read(Func<bool> current)
        {
            Interlocked.Increment(ref calls);
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(5));
            completed.SetResult(current());
            return 99;
        }

        try
        {
            var blocked = reader.ReadAsync(Read, () => true, TimeSpan.FromMilliseconds(300));
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(2)));
            var timeout = await Assert.ThrowsExceptionAsync<TimeoutException>(() => blocked);
            Assert.AreEqual("footer lookup expired", timeout.Message);
            await Assert.ThrowsExceptionAsync<TimeoutException>(() => reader.ReadAsync(Read, () => true, TimeSpan.FromSeconds(1)));
            Assert.AreEqual(1, calls);
        }
        finally { release.Set(); }
        Assert.IsFalse(await completed.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [TestMethod]
    public async Task Bug526_ChangedSelectionCannotPublishAndNextLookupStillWorks()
    {
        var reader = new QQMusicFooterReader();
        var selected = true;
        var budget = TimeSpan.FromSeconds(2);
        Assert.IsNull(await reader.ReadAsync<int?>(_ => { selected = false; return 99; }, () => selected, budget));
        Assert.AreEqual(7, await reader.ReadAsync(_ => 7, () => true, budget));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(Microsoft.Win32.SafeHandles.SafeWaitHandle handle, uint milliseconds);

    [TestMethod]
    public void Bug526_RealWindowThatDoesNotPumpMessagesIsRejected()
    {
        using var ready = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        nint handle = 0;
        var thread = new Thread(() =>
        {
            using var window = new HwndSource(new HwndSourceParameters("QQ footer reader test") { WindowStyle = 0 });
            handle = window.Handle;
            ready.Set();
            // A managed STA wait pumps sent messages, so block the test HWND in a native wait.
            WaitForSingleObject(release.WaitHandle.SafeWaitHandle, 5000);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            Assert.IsTrue(ready.Wait(TimeSpan.FromSeconds(3)));
            Assert.AreNotEqual(nint.Zero, handle);
            Assert.IsFalse(QQMusicFooterReader.Responsive(handle, -1));
            var watch = Stopwatch.StartNew();
            Assert.IsFalse(QQMusicFooterReader.Responsive(handle, Environment.ProcessId));
            Assert.IsFalse(SodaClientControls.Responsive((handle, handle, Environment.ProcessId)));
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(2));
        }
        finally
        {
            release.Set();
            Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(3)));
        }
    }

    [TestMethod]
    public void Bug560_HiddenMinimizedClientIsMinimizedBeforeTheTemporaryWindowIsHidden()
    {
        var code = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Classes/Services/Media/BackgroundPlayerWindow.cs")));
        StringAssert.Contains(code, "!visible && minimized");
        int start = code.IndexOf("if (wasHiddenMinimized", StringComparison.Ordinal);
        int minimize = code.IndexOf("ShowWindow(window, 7)", start, StringComparison.Ordinal);
        int hide = code.IndexOf("ShowWindow(window, restoreCommand)", start, StringComparison.Ordinal);
        Assert.IsTrue(start > 0 && minimize > start && hide > minimize);
    }

    [TestMethod]
    public void Bug526_OnlyTheWideBottomDockAndItsRowRemainEligible()
    {
        static bool Eligible(double width, double height, double y) =>
            QQMusicProgress.CanContainFooter(new System.Windows.Rect(0, y, width, height), 2031, 1890, 1496);
        Assert.IsTrue(Eligible(1890, 1496, 2031));
        Assert.IsTrue(Eligible(1463, 135, 3371));
        Assert.IsTrue(Eligible(523, 63, 3443));
        Assert.IsFalse(Eligible(406, 1496, 2031));
        Assert.IsFalse(Eligible(1463, 1186, 2164));
        Assert.IsFalse(Eligible(1445, 5, 3371));
        Assert.IsFalse(Eligible(1484, 133, 2031));
        Assert.IsTrue(QQMusicProgress.CanContainFooter(new(-1080, -95, 400, 45), -850, 1200, 820));
    }

    [TestMethod]
    public void Bug526_QqLookupDoesNotEnumerateTheWholePlayerOrWalkOnPassiveTicks()
    {
        var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Classes/Services/Media"));
        var seek = File.ReadAllText(Path.Combine(dir, "QQMusicProgress.cs"));
        var service = File.ReadAllText(Path.Combine(dir, "MediaSessionService.cs"));
        Assert.IsFalse(seek.Contains("TreeScope.Descendants", StringComparison.Ordinal));
        Assert.IsFalse(service.Contains("PrewarmBarCache(toPublish", StringComparison.Ordinal));
        StringAssert.Contains(service, "if (!SameQQTrack()) return SeekDispatchResult.Failed");
    }
}
