using System.IO;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

/// <summary>原位显示及输入隔离回归。 / Verify exact in-tray placement and input isolation.</summary>
[TestClass]
public sealed class MenuFrameHostTests
{
    [TestMethod]
    [DataRow(0, 2076, 3840, 84, 21, 11, 539, 63)]
    [DataRow(-3840, 2076, 3840, 84, 10, 10, 863, 63)]
    [DataRow(-64, -1600, 64, 1600, 0, 140, 64, 685)]
    [DataRow(600, -1080, 1920, 46, 0, 0, 301, 46)]
    public void Bug1457_OnlyAnExactApprovedScreenCropCanBeDisplayed(int left, int top, int width, int height,
        int x, int y, int w, int h)
    {
        var host = new RECT { Left = left, Top = top, Right = left + width, Bottom = top + height };
        var clip = new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
        var screen = new RECT { Left = left + x, Top = top + y, Right = left + x + w, Bottom = top + y + h };
        Assert.IsTrue(MenuFrameHost.MatchesCrop(host, clip, screen));
        Assert.IsFalse(MenuFrameHost.MatchesCrop(host, clip, screen with { Top = screen.Top - height, Bottom = screen.Bottom - height }));
        Assert.IsFalse(MenuFrameHost.MatchesCrop(host, clip, screen with { Left = screen.Left + 1 }));
        Assert.IsFalse(MenuFrameHost.MatchesCrop(host, clip with { Right = clip.Right + 1 }, screen));
        Assert.IsFalse(MenuFrameHost.MatchesCrop(host with { Bottom = screen.Bottom - 1 }, clip, screen));
        Assert.IsFalse(MenuFrameHost.MatchesCrop(host, default, default));
    }

    [TestMethod]
    public void Bug1457_RejectOverflowAndUnboundSurfaces()
    {
        var host = new RECT { Left = int.MaxValue - 1, Right = int.MaxValue, Bottom = 50 };
        var clip = new RECT { Left = 2, Right = 40, Bottom = 50 };
        var wrap = new RECT { Left = int.MinValue, Right = int.MinValue + 38, Bottom = 50 };
        Assert.IsFalse(MenuFrameHost.MatchesCrop(host, clip, wrap));
        Assert.IsFalse(MenuFrameHost.StillCovered(default));
    }

    [TestMethod]
    public void Bug1457_OnlyTheDisposableWorkerCanPaintInsideTheTray()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar");
        string Taskbar(string name) => File.ReadAllText(Path.Combine(root, "Classes/Services/Taskbar", name + ".cs"));
        var entry = File.ReadAllText(Path.Combine(root, "Program.cs"));
        var app = File.ReadAllText(Path.Combine(root, "Views/Windows/TaskbarWindow.MenuFrame.cs"));
        var host = Taskbar("MenuFrameHost");
        var surface = Taskbar("MenuFrameSurface");
        int dispatch = entry.IndexOf("if (args is [\"--menu-frame\"]) return MenuFrameHost.Run();", StringComparison.Ordinal);
        Assert.IsTrue(dispatch >= 0 && dispatch < entry.IndexOf("SingleInstanceActivation.StartOrNotify", StringComparison.Ordinal));
        StringAssert.Contains(host, "GetNamedPipeServerProcessId(input");
        StringAssert.Contains(host, "parent == frame.OwnerProcess");
        StringAssert.Contains(host, "TaskbarDockService.IsTrayElevatedBand(");
        StringAssert.Contains(host, "GetAncestor(WindowFromPoint(center), GA_ROOT) == frame.Tray");
        StringAssert.Contains(host, "SmtoBlock | SmtoAbortIfHung, 120");
        StringAssert.Contains(host, "!inbox.Closed && surface.IsAt(frame) && StillCurrent(frame)");
        StringAssert.Contains(surface, "WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOPARENTNOTIFY | WS_EX_NOACTIVATE");
        StringAssert.Contains(surface, "WS_CHILD | WS_DISABLED");
        StringAssert.Contains(surface, "if (message == WM_MOUSEACTIVATE) return MA_NOACTIVATE");
        StringAssert.Contains(surface, "if (message == WM_NCHITTEST) return HTTRANSPARENT");
        StringAssert.Contains(surface, "SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOSENDCHANGING | SWP_NOMOVE | SWP_NOSIZE");
        StringAssert.Contains(surface, "bounds.Equals(frame.Paint)");
        StringAssert.Contains(app, "RenderMenuFrame(WidgetCanvas, frame)");
        StringAssert.Contains(app, "brush.Visual = null");
        foreach (var forbidden in new[] { "SetParent(", "AttachThreadInput(", "CreateWindowInBand(", "SetWindowBand(",
                     "WS_POPUP", "ShowWindow(", "SetForegroundWindow(", "BitBlt(", "CopyFromScreen(", "SendInput(" })
            Assert.IsFalse((host + surface + app).Contains(forbidden, StringComparison.Ordinal), forbidden);
        foreach (var forbidden in new[] { "CreateWindowExW(", "MenuFrameSurface", "Environment.Exit(", "WaitForExit(", ".Wait(" })
            Assert.IsFalse(app.Contains(forbidden, StringComparison.Ordinal), forbidden);
    }
}
