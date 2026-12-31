using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

/// <summary>菜单只读投影的边界、实绘与原生窗口验证。 / Verifies the passive menu preview.</summary>
[TestClass, DoNotParallelize]
public sealed class ShellCapsulePreviewTests
{
    [TestMethod]
    public void Bug1451_NonActivatingControlCenterStillNeedsAnIdentifiablePanel()
    {
        foreach (var name in new[] { "ShellHost.exe", "explorer", "ShellExperienceHost" })
        {
            Assert.IsTrue(ShellMenuScene.IsMenuOwner(name, "ControlCenterWindow", raised: false));
            Assert.IsTrue(ShellMenuScene.IsMenuOwner(name, "Windows.UI.Core.CoreWindow", raised: false));
            Assert.IsFalse(ShellMenuScene.IsMenuOwner(name, "tooltips_class32"));
            Assert.IsFalse(ShellMenuScene.IsMenuOwner(name, "UnrelatedHost", raised: false));
        }
        Assert.IsFalse(ShellMenuScene.IsMenuOwner("GameBar", "ControlCenterWindow", raised: false));
        Assert.IsFalse(ShellMenuScene.IsMenuOwner("Other", "Windows.UI.Core.CoreWindow"));
        Assert.IsFalse(ShellMenuScene.IsMenuOwner("explorer", "CabinetWClass", raised: false));
        ShellMenuScene scene = new(new(0, 0, 1920, 1080), new(0, 0, 1920, 1032));
        Assert.IsTrue(scene.Include(new(712, 105, 1250, 1023), true));
        Assert.IsFalse(scene.Include(new(-440, 80, -6, 600), true));
        Assert.IsFalse(scene.Include(new(28, 80, 28, 630), true));
    }

    [TestMethod]
    public void Bug1451_ClosingMenuMayKeepOnlyThePreviousClearSlotWhileTheTrayStillCoversTheDock()
    {
        ShellMenuScene scene = new(new(0, 0, 1920, 1080), new(0, 30, 1920, 1032));
        TrayIconBounds old = new(120, 980, 400, 1016);
        Assert.IsFalse(scene.CanKeep(default, 8));
        Assert.IsFalse(scene.CanKeep(new(-20, 980, 320, 1016), 8));
        Assert.IsFalse(scene.CanKeep(new(200, 980, 530, 1040), 8));
        Assert.IsTrue(scene.CanKeep(old, 8));
        Assert.IsNull(scene.Locate(new(0, 1032, 1920, 1080), new(12, 1038, 292, 1074),
            TaskbarEdge.Bottom, 8));
        scene.Include(new(408, 960, 580, 1018), false);
        Assert.IsTrue(scene.CanKeep(old, 8));
        scene.Include(new(407, 960, 580, 1018), false);
        Assert.IsFalse(scene.CanKeep(old, 8));
        scene.Include(new(800, 100, 1280, 1032), true);
        Assert.IsFalse(scene.CanKeep(new(20, 60, 380, 96), 8));
    }

    [TestMethod]
    public void Bug1451_RequiresAnActualPanelInsteadOfTrustingAnArbitraryForegroundApp()
    {
        foreach (var name in new[] { "StartMenuExperienceHost.exe", "SearchHost", "ShellExperienceHost", "ShellHost.exe", "SearchApp" })
            Assert.IsTrue(ShellMenuScene.IsMenuOwner(name, "Windows.UI.Core.CoreWindow"), name);
        Assert.IsTrue(ShellMenuScene.IsMenuOwner("explorer.exe", "XamlExplorerHostIslandWindow"));
        Assert.IsFalse(ShellMenuScene.IsMenuOwner("explorer", "CabinetWClass"));
        Assert.IsFalse(ShellMenuScene.IsMenuOwner("explorer", "Progman"));
        foreach (var name in new[] { null, "LockApp.exe", "SnippingTool", "GameBar", "ScreenClippingHost",
                     "AFMediaBar.exe", "WidgetService", "Widgets", "CloudMusic", "OtherSearchHost" })
            Assert.IsFalse(ShellMenuScene.IsMenuOwner(name, "Windows.UI.Core.CoreWindow"), name);
    }

    [TestMethod]
    public void Bug1451_TopmostToolsAloneAndMenusOnAnotherDisplayCannotMoveTheCapsule()
    {
        ShellMenuScene scene = new(new(0, 0, 1920, 1080), new(0, 0, 1920, 1032));
        TrayIconBounds? Locate() => scene.Locate(new(0, 1032, 1920, 1080), new(12, 1038, 292, 1074),
            TaskbarEdge.Bottom, 6);
        scene.Include(new(-900, 300, 0, 1070), true);
        scene.Include(new(0, 987, 220, 1030), false);
        Assert.IsFalse(scene.HasMenu);
        Assert.IsNull(Locate());
        scene.Include(new(620, 273, 1300, 1025), true);
        Assert.AreEqual(new TrayIconBounds(226, 990, 506, 1026), Locate());
        scene.Include(new(0, 0, 1920, 1032), true);
        Assert.IsNull(Locate());
    }

    [TestMethod]
    public void Bug1451_ProjectionUsesOnlyExistingApprovedPixelsAtMixedDpi()
    {
        TrayIconBounds body = new(-1090, 1578, -390, 1648);
        Assert.IsTrue(TaskbarWindow.TryMenuCrop(body, new(-1055, 1578, -565, 1648),
            new Size(400, 40), out var pixels, out var crop));
        Assert.AreEqual(new TrayIconBounds(-1055, 1578, -565, 1648), pixels);
        Assert.AreEqual(new Rect(20, 0, 280, 40), crop);
        Assert.IsFalse(TaskbarWindow.TryMenuCrop(body, default, new Size(400, 40), out _, out _));
        Assert.IsFalse(TaskbarWindow.TryMenuCrop(body, body, Size.Empty, out _, out _));
        Assert.IsFalse(TaskbarWindow.TryMenuCrop(body, body, new Size(double.NaN, 40), out _, out _));
    }

    [STATestMethod]
    public void Bug1451_OffscreenProjectionIsLivePassiveAndReleasesItsWindowAndVisual()
    {
        // Test-owned windows only. Never open a real menu or activate a desktop window.
        using var tray = TestTrayDocking.VisibleTray("Preview test", 520, 48);
        var bar = new Border { Width = 280, Height = 36, Background = Brushes.Crimson };
        var root = new Canvas();
        Canvas.SetLeft(bar, 120);
        Canvas.SetTop(bar, 6);
        root.Children.Add(bar);
        tray.RootVisual = root;
        root.Measure(new Size(520, 48));
        root.Arrange(new Rect(0, 0, 520, 48));
        root.UpdateLayout();
        var original = bar.RenderSize;
        TrayIconBounds first = new(-23750, -24044, -23470, -24008);
        var crop = new Rect(new Point(), original);
        using var preview = new ShellCapsulePreview();
        Assert.IsTrue(preview.Show(bar, crop, first, null));
        Assert.AreEqual(first, preview.VisibleBounds);
        var handle = preview.Handle;
        Assert.AreNotEqual(0, handle);
        Assert.AreNotEqual(handle, GetForegroundWindow());
        Assert.AreEqual((nint)0, GetParent(handle));
        int flags = GetWindowLong(handle, GWL_EXSTYLE);
        const int passive = WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | 0x80 | 0x80000;
        Assert.AreEqual(passive, flags & passive);
        var projected = (DrawingVisual)HwndSource.FromHwnd(handle)!.RootVisual!;
        var drawing = projected.Drawing.Children.OfType<GeometryDrawing>().Single();
        var brush = (VisualBrush)drawing.Brush!;
        Assert.AreSame(bar, brush.Visual);
        Assert.AreEqual(new Rect(120, 6, 280, 36), brush.Viewbox);
        Assert.AreEqual(Colors.Crimson, ReadCenter(projected));
        Assert.AreEqual(Colors.Crimson, ReadCenter(projected, sampleNearCorner: true));
        bar.Background = Brushes.MediumBlue;
        // Let the source render its changed Background before sampling the next frame.
        bar.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
        Assert.AreEqual(Colors.MediumBlue, ReadCenter(projected));
        Assert.IsTrue(preview.Show(bar, crop, new(-23890, -24054, -23666, -24025), Colors.White));
        Assert.AreEqual(handle, preview.Handle);
        Assert.AreEqual(original, bar.RenderSize);
        Assert.AreSame(tray, PresentationSource.FromVisual(bar));
        preview.Dispose();
        Assert.IsNull(preview.VisibleBounds);
        Assert.IsFalse(IsWindowVisible(handle));
        Assert.IsNull(HwndSource.FromHwnd(handle));
        Assert.IsNull(brush.Visual);
    }

    [TestMethod]
    public void Bug1451_MenuChangesKeepOneTrailingCheckAndInvalidationReleasesIt()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows");
        string host = File.ReadAllText(Path.Combine(dir, "TaskbarWindow.xaml.cs"));
        string view = File.ReadAllText(Path.Combine(dir, "TaskbarWindow.MenuPreview.cs"));
        string shell = File.ReadAllText(Path.Combine(dir, "TaskbarWindow.ShellElevation.cs"));
        string native = File.ReadAllText(Path.Combine(dir, "TaskbarWindow.NativePlacement.cs"));
        StringAssert.Contains(shell, "if (change is BandChange.None or BandChange.Returned) ResetMenuPreview()");
        StringAssert.Contains(host, "if (_shellBand.Holds(dock)) _nextMenuCheck = 0");
        StringAssert.Contains(native, "ResetShellWatch()");
        StringAssert.Contains(view, "if (_menuRetry == null)");
        StringAssert.Contains(view, "_menuRetry.Tick += ResumeMenuCheck");
        StringAssert.Contains(view, "retry.Tick -= ResumeMenuCheck");
        StringAssert.Contains(view, "DisplayMonitorService.IsVisibleOnDesktop(dock.Child)");
        StringAssert.Contains(view, "DisplayMonitorService.IsVisibleOnDesktop(dock.Tray)");
        string resume = view[view.IndexOf("private void ResumeMenuCheck(", StringComparison.Ordinal)..
            view.IndexOf("private void ResetMenuPreview(", StringComparison.Ordinal)];
        StringAssert.Contains(resume, "CancelMenuRetry()");
        StringAssert.Contains(resume, "CanPreviewMenu(dock)");
        StringAssert.Contains(resume, "QueueDockOrderRepair(dock)");
        Assert.IsFalse(resume.Contains(".Start()", StringComparison.Ordinal));
        Assert.IsFalse(view.Contains("SetWinEventHook(", StringComparison.Ordinal));
    }

    private static Color ReadCenter(DrawingVisual visual, bool sampleNearCorner = false)
    {
        var bounds = visual.ContentBounds;
        Assert.IsTrue(bounds.Width > 0 && bounds.Height > 0);
        var image = new RenderTargetBitmap((int)Math.Ceiling(2 * bounds.Width),
            (int)Math.Ceiling(2 * bounds.Height), 192, 192, PixelFormats.Pbgra32);
        image.Render(visual);
        var pixel = new byte[4];
        image.CopyPixels(new Int32Rect(sampleNearCorner ? 4 : image.PixelWidth / 2, sampleNearCorner ? 4 : image.PixelHeight / 2, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }
}
