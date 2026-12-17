using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>固定展开卡片自由拖动交互。 / Free dragging of the pinned full panel card.</summary>
[TestClass]
public sealed class FullPanelDragTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    [TestMethod]
    public void DragPolicy_AllowsOnlyPinnedIdleVisiblePanel()
    {
        Assert.IsTrue(FullPanelDragPolicy.CanStartDrag(isVisible: true, isPinned: true, isClosing: false, isResizing: false, isSpringResetting: false, isGpuResizeActive: false));
        Assert.IsFalse(FullPanelDragPolicy.CanStartDrag(isVisible: false, isPinned: true, isClosing: false, isResizing: false, isSpringResetting: false, isGpuResizeActive: false), "Hidden panel must not start a drag.");
        Assert.IsFalse(FullPanelDragPolicy.CanStartDrag(isVisible: true, isPinned: false, isClosing: false, isResizing: false, isSpringResetting: false, isGpuResizeActive: false), "Unpinned panel must follow its taskbar anchor.");
        Assert.IsFalse(FullPanelDragPolicy.CanStartDrag(isVisible: true, isPinned: true, isClosing: true, isResizing: false, isSpringResetting: false, isGpuResizeActive: false), "Closing panel must not start a drag.");
        Assert.IsFalse(FullPanelDragPolicy.CanStartDrag(isVisible: true, isPinned: true, isClosing: false, isResizing: true, isSpringResetting: false, isGpuResizeActive: false), "Active resize owns the pointer.");
        Assert.IsFalse(FullPanelDragPolicy.CanStartDrag(isVisible: true, isPinned: true, isClosing: false, isResizing: false, isSpringResetting: true, isGpuResizeActive: false), "Spring reset owns the pointer.");
        Assert.IsFalse(FullPanelDragPolicy.CanStartDrag(isVisible: true, isPinned: true, isClosing: false, isResizing: false, isSpringResetting: false, isGpuResizeActive: true), "GPU resize owns the pointer.");
    }

    [STATestMethod]
    public void InteractiveControlsAndResizeOverlay_AreExcludedFromPanelDrag()
    {
        var root = new Grid();
        var background = new Border();
        var button = new Button();
        background.Child = button;
        root.Children.Add(background);
        var slider = new Slider();
        root.Children.Add(slider);
        var overlay = new Grid();
        var grip = new Border();
        overlay.Children.Add(grip);
        root.Children.Add(overlay);
        root.Measure(new Size(400, 300));
        root.Arrange(new Rect(0, 0, 400, 300));

        Assert.IsFalse(TaskbarFullPanelWindow.IsInteractivePanelDragSource(root, root, overlay));
        Assert.IsFalse(TaskbarFullPanelWindow.IsInteractivePanelDragSource(background, root, overlay));
        Assert.IsTrue(TaskbarFullPanelWindow.IsInteractivePanelDragSource(button, root, overlay));
        Assert.IsTrue(TaskbarFullPanelWindow.IsInteractivePanelDragSource(slider, root, overlay));
        Assert.IsTrue(TaskbarFullPanelWindow.IsInteractivePanelDragSource(grip, root, overlay));
        Assert.IsTrue(TaskbarFullPanelWindow.IsInteractivePanelDragSource(overlay, root, overlay));
    }

    [TestMethod]
    public void PanelRoot_IsWiredToDragHandler()
    {
        var doc = XDocument.Load(Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.xaml"));
        var root = doc.Descendants().Single(e => string.Equals((string?)e.Attribute(XamlNs + "Name"), "PanelRoot", StringComparison.Ordinal));
        Assert.AreEqual("PanelRoot_MouseLeftButtonDown", (string?)root.Attribute("MouseLeftButtonDown"));
    }

    [TestMethod]
    public void PinnedDrag_SuspendsAnchorSnappingAndRestoresAnchoredResize()
    {
        string dir = Path.Combine(ResolveRepoRoot(), "src", "AFMediaBar", "Views", "Windows");
        string panel = File.ReadAllText(Path.Combine(dir, "TaskbarFullPanelWindow.xaml.cs")).Replace("\r\n", "\n");
        string preferences = File.ReadAllText(Path.Combine(dir, "TaskbarFullPanelWindow.Preferences.cs")).Replace("\r\n", "\n");
        string resize = File.ReadAllText(Path.Combine(dir, "TaskbarFullPanelWindow.Resize.cs")).Replace("\r\n", "\n");
        string drag = File.ReadAllText(Path.Combine(dir, "TaskbarFullPanelWindow.Drag.cs")).Replace("\r\n", "\n");

        StringAssert.Contains(panel, "if (_gpuResizeActive)\n            return;\n        if (_isDraggingPanel)\n            return;\n        if (_hasCustomPanelPlacement)\n        {\n            ReapplyCustomPanelPlacement();");
        StringAssert.Contains(preferences, "if (pinChanged && !next.StayOpen)\n                ClearPanelCustomPlacement(reposition: true);");
        StringAssert.Contains(resize, "if (_hasCustomPanelPlacement)\n            return;");
        StringAssert.Contains(resize, "if (_gpuResizeActive || _hasCustomPanelPlacement ||");
        StringAssert.Contains(drag, "if (IsPanelPinned)\n                {\n                    EnterCustomPanelPlacement();");
        StringAssert.Contains(drag, "PanelResizeHandlesOverlay.Visibility = Visibility.Collapsed;");
        StringAssert.Contains(drag, "PanelResizeHandlesOverlay.Visibility = Visibility.Visible;");
        StringAssert.Contains(drag, "if (reposition)\n            InvalidateFixedPanelEnvelopeCache();");
        StringAssert.Contains(resize, "anchorEdgeOverride ?? _anchorEdge");
        StringAssert.Contains(resize, "private void InvalidateFixedPanelEnvelopeCache()");
        StringAssert.Contains(drag, "MonitorUtil.GetMonitorAt");
        StringAssert.Contains(drag, "FullPanelDragPolicy.EnsureVisible");
        StringAssert.Contains(drag, "HeroDeck.PointToScreen");
    }

    [TestMethod]
    public void EnsureVisible_KeepsVisibleCardsAndRecoversCardsOffEveryMonitor()
    {
        var primary = new Rect(0, 0, 1920, 1040);
        var secondary = new Rect(1920, 0, 1920, 1040);
        var workAreas = new[] { primary, secondary };

        var partiallyVisible = new Rect(1800, 500, 400, 200);
        Assert.AreEqual(partiallyVisible, FullPanelDragPolicy.EnsureVisible(partiallyVisible, primary, workAreas));

        var onSecondary = new Rect(2200, 500, 400, 200);
        Assert.AreEqual(onSecondary, FullPanelDragPolicy.EnsureVisible(onSecondary, secondary, workAreas));

        var offEveryMonitor = new Rect(4200, 500, 400, 200);
        var recoveredRight = FullPanelDragPolicy.EnsureVisible(offEveryMonitor, secondary, workAreas);
        Assert.AreEqual(secondary.Right - 400, recoveredRight.Left, 0.001, "A card off the right edge should return to the target work area.");
        Assert.AreEqual(500, recoveredRight.Top, 0.001);

        var belowEveryMonitor = new Rect(2200, 1300, 400, 200);
        var recoveredBottom = FullPanelDragPolicy.EnsureVisible(belowEveryMonitor, secondary, workAreas);
        Assert.AreEqual(secondary.Bottom - 200, recoveredBottom.Top, 0.001, "A card below every display should return to the target work area.");
    }

    private static string ResolveRepoRoot([CallerFilePath] string sourceFile = "")
    {
        var starts = new[] { sourceFile, AppContext.BaseDirectory, Environment.CurrentDirectory };
        foreach (var start in starts)
        {
            if (string.IsNullOrWhiteSpace(start))
                continue;
            var dir = new DirectoryInfo(File.Exists(start) ? Path.GetDirectoryName(start)! : start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "src", "AFMediaBar.slnx")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing src/AFMediaBar.slnx.");
    }
}
