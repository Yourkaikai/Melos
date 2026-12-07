using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 覆盖高刷显示器帧率策略与 Win10/11 任务栏 GDI 输入区域安全兜底逻辑。
/// Unit tests for high-refresh display frame-rate resolution and Win10/11 taskbar input-region failure fallbacks.
/// </summary>
[TestClass]
public sealed class StabilityAndRefreshRateTests
{
    [TestMethod]
    public void DisplayRefreshRatePolicy_ClampsAndFallsBackSafely()
    {
        Assert.AreEqual(60, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(0));
        Assert.AreEqual(60, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(1));
        Assert.AreEqual(60, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(-60));
        Assert.AreEqual(60, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(30));
        Assert.AreEqual(60, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(60));
        Assert.AreEqual(120, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(120));
        Assert.AreEqual(144, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(144));
        Assert.AreEqual(165, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(165));
        Assert.AreEqual(240, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(240));
        Assert.AreEqual(240, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(360));
    }

    [TestMethod]
    public void DisplayRefreshRatePolicy_SelectsHighestActiveDisplayRate()
    {
        Assert.AreEqual(60, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(Array.Empty<int>()));
        Assert.AreEqual(165, DisplayRefreshRatePolicy.ResolveDesiredFrameRate([60, 165, 0]));
        Assert.AreEqual(240, DisplayRefreshRatePolicy.ResolveDesiredFrameRate([120, 360, 60]));
    }

    [TestMethod]
    public void TaskbarDockService_ApplyInputRegion_NeverPassesNullRegionOnCombineFailure()
    {
        var appliedRegions = new List<IntPtr>();
        var deletedRegions = new List<IntPtr>();
        int nextHandle = 100;

        bool ok = TaskbarDockService.ApplyInputRegionCore(
            windowHandle: new IntPtr(42),
            rects: [new RECT { Left = 10, Top = 0, Right = 320, Bottom = 48 }],
            createRectRgn: (_, _, _, _) => new IntPtr(++nextHandle),
            combineRgn: (_, _, _, _) => 0, // Simulate GDI CombineRgn failure
            setWindowRgn: (_, hRgn, _) =>
            {
                appliedRegions.Add(hRgn);
                return true;
            },
            deleteObject: h =>
            {
                deletedRegions.Add(h);
                return true;
            });

        Assert.IsFalse(ok);
        Assert.AreEqual(1, appliedRegions.Count, "Should apply an empty 0x0 fallback region on error.");
        Assert.AreNotEqual(IntPtr.Zero, appliedRegions[0], "Must NEVER pass IntPtr.Zero to SetWindowRgn on error (would block taskbar clicks).");
        Assert.IsTrue(deletedRegions.Count >= 2, "Failed intermediate regions must be destroyed.");
    }

    [TestMethod]
    public void TaskbarDockService_ApplyInputRegion_NeverPassesNullRegionWhenSetWindowRgnFails()
    {
        var appliedRegions = new List<IntPtr>();
        int nextHandle = 200;

        bool ok = TaskbarDockService.ApplyInputRegionCore(
            windowHandle: new IntPtr(77),
            rects: [new RECT { Left = 0, Top = 0, Right = 260, Bottom = 40 }],
            createRectRgn: (_, _, _, _) => new IntPtr(++nextHandle),
            combineRgn: (_, _, _, _) => 2, // SIMPLEREGION
            setWindowRgn: (_, hRgn, _) =>
            {
                appliedRegions.Add(hRgn);
                return false;
            },
            deleteObject: _ => true);

        Assert.IsFalse(ok);
        Assert.IsTrue(appliedRegions.All(h => h != IntPtr.Zero), "SetWindowRgn must never receive IntPtr.Zero.");
    }

    [TestMethod]
    public void TaskbarOccupiedAreaProbe_ConcurrencyCap_PreventsUnboundedThreadLeak()
    {
        int active = 0;
        for (int i = 0; i < TaskbarOccupiedAreaProbe.MaxConcurrentProbeThreads; i++)
        {
            Assert.IsTrue(TaskbarOccupiedAreaProbe.TryAcquireProbeSlot(ref active));
        }

        Assert.AreEqual(TaskbarOccupiedAreaProbe.MaxConcurrentProbeThreads, active);
        Assert.IsFalse(TaskbarOccupiedAreaProbe.TryAcquireProbeSlot(ref active), "Must reject probes once cap is saturated.");

        TaskbarOccupiedAreaProbe.ReleaseProbeSlot(ref active);
        Assert.AreEqual(TaskbarOccupiedAreaProbe.MaxConcurrentProbeThreads - 1, active);
        Assert.IsTrue(TaskbarOccupiedAreaProbe.TryAcquireProbeSlot(ref active), "Releasing a slot must allow probing again.");

        for (int i = 0; i < TaskbarOccupiedAreaProbe.MaxConcurrentProbeThreads + 3; i++)
        {
            TaskbarOccupiedAreaProbe.ReleaseProbeSlot(ref active);
        }
        Assert.AreEqual(0, active, "Release must never underflow below zero.");
    }
}
