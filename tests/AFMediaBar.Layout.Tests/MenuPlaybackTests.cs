using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

/// <summary>菜单中的播放刷新与单击边界。 / Exercise refresh timing and click ownership during a shell menu.</summary>
[TestClass]
public sealed class MenuPlaybackTests
{
    [TestMethod]
    [DataRow(0, 0.0, 125)]
    [DataRow(10, 0.0, 100)]
    [DataRow(20, 12.5, 50)]
    [DataRow(60, 0.0, 50)]
    [DataRow(20, 18.1, 73)]
    [DataRow(10, 700.0, 200)]
    public void Bug1465_ReduceWorkOnSlowFrames(int budget, double renderMs, int expected) =>
        Assert.AreEqual(expected, TaskbarWindow.MenuIntervalMs(budget, renderMs));

    [TestMethod]
    public void Bug1465_AnUpdateThatWokeTheMenuLoopIsDrainedBeforeParking()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar");
        var host = File.ReadAllText(Path.Combine(root, "Classes/Services/Taskbar/MenuFrameHost.cs"));
        var start = host.IndexOf("internal bool Wait()", StringComparison.Ordinal);
        Assert.IsTrue(start > 0);
        int check = host.IndexOf("Volatile.Read(ref _item)", start, StringComparison.Ordinal);
        int wait = host.IndexOf("WaitForRequest(", start, StringComparison.Ordinal);
        Assert.IsTrue(check > start && check < wait);
        StringAssert.Contains(host, "if (request != null) status.WriteByte(Refreshed);");
        StringAssert.Contains(host, "!update.Frame.SamePlacement(frame)");
        var playback = File.ReadAllText(Path.Combine(root, "Views/Windows/TaskbarWindow.MenuPlayback.cs"));
        StringAssert.Contains(playback, "!session.CanRefresh");
        StringAssert.Contains(playback, "if (settled) StopMenuPlayback();");
        StringAssert.Contains(playback, "timer.Tick -= RefreshMenuPlayback;");
        StringAssert.Contains(playback, "_menuPixels = null;");
    }

    [TestMethod]
    [DataRow(96, 3, 349, true)]
    [DataRow(96, -4, 1, false)]
    [DataRow(168, -6, 50, true)]
    [DataRow(168, 7, 50, false)]
    [DataRow(192, 7, 10, true)]
    [DataRow(192, 8, 10, false)]
    [DataRow(192, 0, 350, false)]
    [DataRow(192, 0, -1, false)]
    [DataRow(0, 0, 1, false)]
    [DataRow(481, 0, 1, false)]
    public void Bug1466_ClickHonoursPhysicalDpiAndExcludesDragsAndHolds(int dpi, int delta, int ms, bool expected)
    {
        var down = new POINT { X = -950, Y = 700 };
        foreach (var up in new[] { down with { X = down.X + delta }, down with { Y = down.Y + delta } })
            Assert.AreEqual(expected, TaskbarWindow.IsMenuClick(8, 8, 7, 6, ms, down, up, (uint)dpi));
    }

    [TestMethod]
    public void Bug1466_RejectDuplicateNativeOrObsoletePress()
    {
        Assert.IsFalse(TaskbarWindow.IsMenuClick(0, 0, -1, -1, 10, default, default, 168));
        Assert.IsFalse(TaskbarWindow.IsMenuClick(8, 9, 0, 0, 10, default, default, 168));
        Assert.IsFalse(TaskbarWindow.IsMenuClick(8, 8, 8, 0, 10, default, default, 168));
        Assert.IsFalse(TaskbarWindow.IsMenuClick(8, 8, 0, 8, 10, default, default, 168));
        Assert.IsFalse(TaskbarWindow.IsMenuClick(8, 8, 0, 0, 10,
            new POINT { X = int.MaxValue }, new POINT { X = int.MinValue }, 168));
    }
}
