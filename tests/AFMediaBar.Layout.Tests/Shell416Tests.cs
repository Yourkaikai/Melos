using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

/// <summary>双屏停靠及交互恢复回归。/ Docking geometry and interaction recovery tests.</summary>
[TestClass, DoNotParallelize]
public sealed class Shell416Tests
{
    private static string Source(string name) => File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "../../../../../src/AFMediaBar", name));
    private static string Window(string name) => Source($"Views/Windows/{name}.cs");

    [TestMethod]
    public void Bug838_WaterKeepsDedicatedWheelAndButtonIdentity()
    {
        string control = Source("Components/TaskBarMediaControl.xaml.cs");
        Assert.IsFalse(control.Contains("e.Delta, false, false, false"));
        StringAssert.Contains(control, "_volumeWheelArea.Contains(e.GetPosition(this))");
        var host = Window("TaskbarWindow.xaml");
        Assert.AreEqual(3, host.Split("ConsumeDedicatedWheelPress(e);").Length - 1);
    }

    [TestMethod]
    public void Bug839_CornerUsesUpdateRestoreAndTargetDpi()
    {
        var window = Window("TaskbarWindow.xaml");
        var click = window.Split("void CornerTarget_Click(")[1].Split("internal bool HasNoTaskbarSpace")[0];
        StringAssert.Contains(click, "MediaControl.IsUpdateOverlayActive");
        Assert.IsTrue(click.IndexOf("UpdateOverlayRestoreRequested", StringComparison.Ordinal) <
            click.IndexOf("ScheduleOpenFullPanelRequested", StringComparison.Ordinal));
        StringAssert.Contains(window, "CornerTarget.Width = 12 * dpiScale / canvasDpiX");
        StringAssert.Contains(window, "MediaControl.DispatchCornerWheel(e.Delta)");
    }

    [STATestMethod]
    public void Bug840_TrayUsesLimitedAnimationAndStableStatusAt192Dpi()
    {
        var control = new TrayPreviewContent();
        VisualTreeHelper.SetRootDpi(control, new DpiScale(2, 2));
        foreach (bool playing in new[] { true, false })
        {
            control.Update(MediaSnapshot.Disconnected with
            {
                IsPlaying = playing, IsConnected = true, Title = "海边的清晨", Artist = "Early Morning"
            }, null);
            var bounds = new Size(control.Width, control.Height);
            control.Measure(bounds);
            control.Arrange(new Rect(bounds));
            control.UpdateLayout();
            Assert.AreEqual(playing, control.Playing.Visibility == Visibility.Visible);
            Assert.AreEqual(!playing, control.Paused.Visibility == Visibility.Visible);
            Assert.IsTrue(control.Track.ActualWidth > 0);
            if (Environment.GetEnvironmentVariable("MELOS_SHELL_PREVIEW") is { Length: > 0 } dir)
            {
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(2 * bounds.Width),
                    (int)Math.Ceiling(2 * bounds.Height), 192, 192, PixelFormats.Pbgra32);
                bitmap.Render(control);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(dir, $"tray-{playing}.png"));
                encoder.Save(stream);
            }
        }
        string preview = Window("TrayPreviewContent.xaml");
        Assert.AreEqual(4, preview.Split("ApplyDesiredFrameRate(").Length - 1);
        string guide = Window("TaskbarWindow.CapsuleGuide");
        Assert.IsTrue(guide.Split("window.Show();")[0].Contains("if (window != _capsuleGuide) return;"));
    }

    [STATestMethod]
    public void Bug841_AncestorTransformAndDetachedScreenBounds()
    {
        var element = new Border { Width = 128, Height = 24 };
        Assert.AreEqual(default, TaskBarMediaControl.GetScreenBounds(element));
        using var host = new HwndSource(new HwndSourceParameters("bounds", 960, 200) { WindowStyle = WS_POPUP });
        var parent = new Grid { LayoutTransform = new ScaleTransform(1.5, 2) };
        parent.Children.Add(element);
        host.RootVisual = parent;
        parent.Measure(new Size(480, 96));
        parent.Arrange(new Rect(0, 0, 480, 96));
        parent.UpdateLayout();
        var actual = TaskBarMediaControl.GetScreenBounds(element);
        var dpi = VisualTreeHelper.GetDpi(parent);
        Assert.AreEqual(128 * 1.5 * dpi.DpiScaleX, actual.Right - actual.Left, 1);
        Assert.AreEqual(24 * 2 * dpi.DpiScaleY, actual.Bottom - actual.Top, 1);
        host.RootVisual = null;
        Assert.AreEqual(default, TaskBarMediaControl.GetScreenBounds(element));
    }

    [TestMethod]
    public void Bug842_SeedInsideTargetAvoidsSharedEdges()
    {
        foreach (var monitor in new[] { new Rect(-1600, -700, 1600, 2560), new Rect(0,0,1920,1080),
                                       new Rect(1920, 0, 2560, 1440) })
        foreach (double scale in new[] { 1, 1.5, 2 })
        {
            var seed = TaskbarMonitorPolicy.InitialOrigin(new RECT
                { Left = (int)monitor.Left, Top = (int)monitor.Bottom - 2 },
                monitor, new Size(320, 40), 1, scale);
            Rect inset = monitor;
            inset.Inflate(-1, -1);
            Assert.IsTrue(inset.Contains(new Rect(seed.X * scale, seed.Y * scale, 320 * scale, 40 * scale)));
        }
    }

    [TestMethod]
    public void Bug843_PerMonitorDockUsesDipAndResetKeepsLegacyFallback()
    {
        var settings = new AppSettings { TaskbarBarManualPadding = 37 };
        settings.RememberDock("A", 2, TaskbarBarPosition.End, -80, null);
        settings.RememberDock("B", 1.5, TaskbarBarPosition.Center, 36, .3);
        var copy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
            System.Text.Json.JsonSerializer.Serialize(settings))!.Normalize();
        Assert.AreEqual((TaskbarBarPosition.End, -60, (double?)null), copy.DockFor("a", 1.5));
        Assert.AreEqual((TaskbarBarPosition.Center, 48, (double?).3), copy.DockFor("B", 2));
        Assert.AreEqual(37, copy.DockFor("unknown", 1.75).ManualPadding);
        copy.TaskbarDock = (TaskbarBarPosition.Auto, 0, null);
        Assert.AreEqual(0, copy.MonitorDocks.Count);
        Assert.AreEqual(2, settings.MonitorDocks.Count);
    }

    private sealed class Probe : ITaskbarOccupiedAreaProbe
    {
        public int Calls;
        public Action Fail = null!;
        public Action<IReadOnlyList<TaskbarPrimaryRange>> Publish = null!;
        public void Start(IntPtr taskbarHandle, RECT taskbarRect, LayoutOrientation orientation,
            double dpiScale, int edgePaddingPixels, Action<IReadOnlyList<TaskbarPrimaryRange>> succeeded, Action failed)
        {
            Calls++;
            Publish = succeeded;
            Fail = failed;
        }
    }

    [TestMethod]
    public void Bug844_CooldownIsBoundedAndSecondIdenticalExpansionWakesHost()
    {
        var probe = new Probe();
        var service = new TaskbarOccupiedAreaService(probe);
        int calls = 0;
        service.SafeRangesUpdated += (_, _) => calls++;
        void Read(bool expanding = false) => service.TryGetSafePrimaryRanges(1, new RECT { Right = 1920, Bottom = 48 },
            LayoutOrientation.Horizontal, 1, 10, out _, out _, confirmExpansion: expanding);
        Read();
        probe.Fail();
        Read();
        probe.Fail();
        for (int i = 0; i < 10; i++) Read();
        Assert.AreEqual(2, probe.Calls);
        service.InvalidateCache(1);
        Read();
        Assert.AreEqual(3, probe.Calls);
        probe.Publish([new(48, 600)]);
        Thread.Sleep(390);
        Read(expanding: true);
        probe.Publish([new(48, 600)]);
        Assert.AreEqual(2, calls);
        StringAssert.Contains(Source("Classes/Services/Taskbar/TaskbarOccupiedAreaProbe.cs"), "LastOverlaySignatures.Count >= 16");
    }

    [TestMethod]
    public void Bug845_DragAndSnapshotCanFailIndependently()
    {
        StringAssert.Contains(Window("FullPanelPreferencesWindow.xaml"), "try { DragMove(); }");
        var code = Window("DesktopMusicCardWindow.Styles").Split("private RenderTargetBitmap? CaptureCardSnapshotForStage()")[1];
        StringAssert.Contains(code, "visualBrush.Visual = null");
        StringAssert.Contains(code, "ex is OutOfMemoryException");
        StringAssert.Contains(code, "ResizeActiveRimGlow.Opacity = prevRim");
    }

    [TestMethod]
    public void Bug846_LostCaptureNeverCommitsAndEscapeCancelsBeforeDismissal()
    {
        var control = Source("Components/TaskBarMediaControl.xaml.cs");
        StringAssert.Contains(control, "if (!surface.CaptureMouse() || !surface.IsMouseCaptured)");
        StringAssert.Contains(Window("TaskbarFullPanelWindow.Resize").Split("private void PanelResizeGrip_LostMouseCapture")[1]
            .Split("private void CancelActivePanelResize")[0], "CancelActivePanelResize()");
        StringAssert.Contains(Window("DesktopMusicCardWindow.Styles").Split("private void ResizeGrip_LostMouseCapture")[1]
            .Split("private void CancelActiveResize")[0], "CancelActiveResize()");
        StringAssert.Contains(Window("TaskbarFullPanelWindow.xaml"), "(_isSeeking || _isKeyboardSeeking) && e.Key == Key.Escape");
        StringAssert.Contains(Window("DesktopMusicCardWindow.xaml"), "_isSeeking && e.Key == Key.Escape");
    }

    [STATestMethod]
    public void Bug847_SymbolFamiliesDoNotReplaceLyrics()
    {
        InstalledPlayerFonts.Invalidate();
        Assert.IsTrue(InstalledPlayerFonts.IsSymbolFamily("Wingdings 2"));
        Assert.IsTrue(InstalledPlayerFonts.IsSymbolFamily("Segoe Fluent Icons"));
        Assert.IsFalse(InstalledPlayerFonts.IsSymbolFamily("Segoe UI"));
        Assert.AreEqual(string.Empty, InstalledPlayerFonts.Resolve("Wingdings"));
        Assert.AreEqual("Georgia", InstalledPlayerFonts.Resolve("Georgia"));
        StringAssert.Contains(Window("DesktopMusicCardWindow.Turntable"), "appearance.ActivePlayerFont");
    }

    [TestMethod]
    public void Bug848_DetachedCapsulesReceiveCurrentSettingsAndFavorites()
    {
        string host = Window("TaskbarWindow.xaml");
        foreach (string target in new[] { "_gameCapsule", "_floating" })
        {
            StringAssert.Contains(host, target + "?.Controls.ApplyFavoriteState(state)");
            StringAssert.Contains(host, target + "?.Controls.ApplyQuickLaunchEntries");
            StringAssert.Contains(host, target + "?.RefreshPresentation()");
        }
        StringAssert.Contains(Window("TaskbarWindow.GameCapsule"), "ApplyFavoriteState(_favorites.CurrentState)");
    }

    [TestMethod]
    public void Bug849_OnlyAbsentDesktopWithNoForegroundKeepsState()
    {
        Assert.IsTrue(IsDesktopUnavailable(0, QUERY_USER_NOTIFICATION_STATE.QUNS_NOT_PRESENT));
        Assert.IsFalse(IsDesktopUnavailable(1, QUERY_USER_NOTIFICATION_STATE.QUNS_NOT_PRESENT));
        Assert.IsFalse(IsDesktopUnavailable(0, QUERY_USER_NOTIFICATION_STATE.QUNS_ACCEPTS_NOTIFICATIONS));
        StringAssert.Contains(Window("GameCapsuleWindow"), "DesktopUnavailable(active)");
        StringAssert.Contains(Window("TaskbarWindow.xaml"), "DesktopUnavailable(hwnd)");
        StringAssert.Contains(Window("MainWindow.xaml"), "DesktopUnavailable(GetForegroundWindow())");
    }

    [TestMethod]
    public void Bug850_ClosingForegroundCanRepairHiddenNativeDockWithoutPositionPolling()
    {
        var host = Window("TaskbarWindow.xaml");
        StringAssert.Contains(host, "SetWinEventHook(EVENT_OBJECT_HIDE, EVENT_OBJECT_HIDE,");
        StringAssert.Contains(host, "UnhookWinEvent(_foregroundHideHook)");
        var repair = host.Split("private void QueueDockOrderRepair(")[1].Split("private static bool IsTaskbarLayoutChild(")[0];
        StringAssert.Contains(repair, "if (!IsWindowVisible(dock.Child))");
        StringAssert.Contains(repair, "ApplyMediaBarVisibility(verifyNative: true)");
    }
}
