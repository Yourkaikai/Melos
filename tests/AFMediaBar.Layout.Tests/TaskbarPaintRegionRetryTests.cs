using System.Runtime.InteropServices;
using System.Windows.Interop;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class TaskbarPaintRegionRetryTests
{
    private static readonly IntPtr Window = new(41);
    private static readonly IntPtr ReplacementWindow = new(42);
    private static RECT Capsule(int left = 10) => new() { Left = left, Top = 2, Right = left + 200, Bottom = 47 };

    [TestMethod]
    public void SameRectangleRetriesAfterFailureAndThenStopsCallingNativeAgain()
    {
        var native = new RegionBackend(failNonempty: 1);
        var policy = new TaskbarPaintRegionRetry(native.Apply);

        Assert.IsFalse(policy.TryApply(Window, Capsule(), nowMilliseconds: 0));
        Assert.AreEqual(1, native.NonemptyAttempts);
        Assert.AreEqual(1, native.AcceptedEmptyRegions, "Keep the zero-sized protective region on failure.");

        Assert.IsTrue(policy.TryApply(Window, Capsule(), nowMilliseconds: 250));
        Assert.AreEqual(2, native.NonemptyAttempts,
            "A failed attempt must not mark this exact rectangle applied: retry the real region even when geometry did not change.");
        Assert.IsTrue(policy.HasConfirmedVisibleRegion(Window));
        Assert.AreEqual(1, native.AcceptedNonemptyRegions);

        Assert.IsTrue(policy.TryApply(Window, Capsule(), nowMilliseconds: 251));
        Assert.IsTrue(policy.TryApply(Window, Capsule(), nowMilliseconds: 5000));
        Assert.AreEqual(2, native.NonemptyAttempts, "Do not call Win32 again for an already accepted region.");

        Assert.IsTrue(policy.TryApply(Window, Capsule(40), nowMilliseconds: 5001));
        Assert.AreEqual(3, native.NonemptyAttempts, "New geometry must be applied promptly once recovered.");
        Assert.AreEqual(40, native.LastAcceptedRectangle?.Left);
        Assert.AreEqual(3, native.InvalidationCount, "Invalidate only successful installs, including the protective empty region.");
    }

    [TestMethod]
    public void FrameChurnAndInvalidationDoNotBypassTheFailureBackoff()
    {
        var native = new RegionBackend(failNonempty: 3);
        var policy = new TaskbarPaintRegionRetry(native.Apply);
        Assert.IsFalse(policy.TryApply(Window, Capsule(0), nowMilliseconds: 0));
        Assert.IsFalse(policy.HasConfirmedVisibleRegion(Window), "Empty fallback is not the requested visible geometry.");
        for (int ms = 1; ms < 250; ms += 4)
        {
            policy.Invalidate();
            Assert.IsFalse(policy.TryApply(Window, Capsule(ms), nowMilliseconds: ms));
        }
        Assert.AreEqual(1, native.NonemptyAttempts);

        Assert.IsFalse(policy.TryApply(Window, Capsule(250), nowMilliseconds: 250));
        Assert.IsFalse(policy.TryApply(Window, Capsule(999), nowMilliseconds: 999));
        Assert.IsFalse(policy.TryApply(Window, Capsule(1000), nowMilliseconds: 1000));
        Assert.IsFalse(policy.TryApply(Window, Capsule(2499), nowMilliseconds: 2499));
        Assert.AreEqual(3, native.NonemptyAttempts);
        Assert.IsTrue(policy.TryApply(Window, Capsule(2500), nowMilliseconds: 2500));
        Assert.AreEqual(4, native.NonemptyAttempts);
        Assert.AreEqual(2500, native.LastAcceptedRectangle?.Left, "Recovery uses the newest geometry, not a failed rectangle.");
    }

    [TestMethod]
    public void FailedReplacementInvalidatesAnOlderRegionAndANewWindowHasItsOwnRetryState()
    {
        var native = new RegionBackend();
        var policy = new TaskbarPaintRegionRetry(native.Apply);
        Assert.IsTrue(policy.TryApply(Window, Capsule(10), nowMilliseconds: 0));

        native.FailNonempty = 1;
        Assert.IsFalse(policy.TryApply(Window, Capsule(20), nowMilliseconds: 1));
        Assert.IsFalse(policy.HasConfirmedVisibleRegion(Window), "The previous region may have been replaced by the safety region.");
        Assert.IsFalse(policy.TryApply(Window, Capsule(10), nowMilliseconds: 2));
        Assert.AreEqual(2, native.NonemptyAttempts, "Do not reuse a region no longer confirmed after failure.");
        Assert.IsTrue(policy.TryApply(ReplacementWindow, Capsule(10), nowMilliseconds: 3));
        Assert.IsFalse(policy.HasConfirmedVisibleRegion(Window), "A recreated host cannot borrow the previous HWND's success.");
        Assert.IsTrue(policy.HasConfirmedVisibleRegion(ReplacementWindow));

        Assert.IsTrue(policy.TryApply(ReplacementWindow, default, nowMilliseconds: 4));
        Assert.IsFalse(policy.HasConfirmedVisibleRegion(ReplacementWindow), "A deliberately empty requested region must never reveal the host.");
        Assert.AreEqual(2, native.AcceptedEmptyRegions);
        Assert.IsTrue(policy.TryApply(ReplacementWindow, default, nowMilliseconds: 5));
        Assert.AreEqual(2, native.AcceptedEmptyRegions, "An accepted empty request is also deduplicated.");
    }

    [TestMethod]
    public void ReentrantInvalidationDuringNativeMessagesCannotCreditAnOlderApply()
    {
        var native = new RegionBackend();
        TaskbarPaintRegionRetry? policy = null;
        int attempts = 0;
        policy = new TaskbarPaintRegionRetry((window, rects) =>
        {
            var accepted = native.Apply(window, rects);
            if (++attempts == 1)
            {
                policy!.Invalidate();
                Assert.IsFalse(policy.TryApply(window, Capsule(40), nowMilliseconds: 0),
                    "Synchronous window messages cannot reenter the region adapter.");
            }
            return accepted;
        });

        Assert.IsFalse(policy.TryApply(Window, Capsule(), nowMilliseconds: 0));
        Assert.IsFalse(policy.HasConfirmedVisibleRegion(Window));
        Assert.IsTrue(policy.TryApply(Window, Capsule(40), nowMilliseconds: 1));
        Assert.IsTrue(policy.HasConfirmedVisibleRegion(Window));
        Assert.AreEqual(2, native.NonemptyAttempts);
        Assert.AreEqual(40, native.LastAcceptedRectangle?.Left);
    }

    [STATestMethod]
    public void OwnHiddenWindowHasAnEmptyClipThenRecoversTheIdenticalPhysicalRectangle()
    {
        using var host = new HwndSource(new HwndSourceParameters("Melos region recovery fixture")
        {
            Width = 640, Height = 48,
            WindowStyle = WS_POPUP,
            ExtendedWindowStyle = WS_EX_NOACTIVATE | 0x80 // WS_EX_TOOLWINDOW
        });
        Assert.AreNotEqual(IntPtr.Zero, host.Handle);
        Assert.IsFalse(IsWindowVisible(host.Handle));
        var service = new TaskbarDockService(new DisplayMonitorService());
        int attempts = 0;
        var policy = new TaskbarPaintRegionRetry((window, rects) =>
        {
            if (++attempts == 1)
            {
                // Install a real zero-area clip on this HWND only, modeling the protective
                // fallback. The deterministic fixture separately forces native rejection.
                Assert.IsTrue(service.ApplyInputRegion(window, []));
                return false;
            }
            return service.ApplyInputRegion(window, rects);
        });

        RECT desired = Capsule();
        Assert.IsFalse(policy.TryApply(host.Handle, desired, nowMilliseconds: 0));
        Assert.AreEqual(1, GetWindowRgnBox(host.Handle, out _), "NULLREGION is a live zero-area clip.");
        Assert.IsTrue(policy.TryApply(host.Handle, desired, nowMilliseconds: 250));
        Assert.AreEqual(2, GetWindowRgnBox(host.Handle, out var installed), "A single rectangle is SIMPLEREGION.");
        Assert.AreEqual((desired.Left, desired.Top, desired.Right, desired.Bottom),
            (installed.Left, installed.Top, installed.Right, installed.Bottom));
        Assert.IsTrue(policy.TryApply(host.Handle, desired, nowMilliseconds: 251));
        Assert.AreEqual(2, attempts);
        Assert.IsFalse(IsWindowVisible(host.Handle), "This fixture must stay hidden and never touch Explorer.");
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowRgnBox(IntPtr window, out RECT rect);

    // Models only the native GDI adapter. Both the shipping region-core and the host retry
    // policy run normally, including empty-region fallback, ownership and redraw flags.
    private sealed class RegionBackend(int failNonempty = 0)
    {
        private readonly Dictionary<IntPtr, RECT?> _regions = [];
        private int _nextHandle = 20;
        internal int FailNonempty { get; set; } = failNonempty;
        internal int NonemptyAttempts { get; private set; }
        internal int AcceptedNonemptyRegions { get; private set; }
        internal int AcceptedEmptyRegions { get; private set; }
        internal int InvalidationCount { get; private set; }
        internal RECT? LastAcceptedRectangle { get; private set; }

        internal bool Apply(IntPtr window, IReadOnlyList<RECT> rects)
        {
            var result = TaskbarDockService.ApplyInputRegionCore(
                window, rects, Create, Combine, Set,
                handle => _regions.Remove(handle),
                _ => InvalidationCount++);
            Assert.AreEqual(0, _regions.Count, "All temporary regions must be freed or transferred.");
            return result;
        }

        private IntPtr Create(int left, int top, int right, int bottom)
        {
            IntPtr handle = new(++_nextHandle);
            _regions[handle] = right > left && bottom > top
                ? new RECT { Left = left, Top = top, Right = right, Bottom = bottom }
                : null;
            return handle;
        }

        private int Combine(IntPtr destination, IntPtr prior, IntPtr addition, int mode)
        {
            _regions[destination] = _regions[addition];
            return 2;
        }

        private bool Set(IntPtr window, IntPtr region, bool redraw)
        {
            Assert.AreNotEqual(IntPtr.Zero, region, "Never remove clipping and expose the whole taskbar-sized child.");
            Assert.IsFalse(redraw, "Keep SetWindowRgn synchronous repaint disabled in both paths.");
            if (_regions[region] is { } rect)
            {
                NonemptyAttempts++;
                if (FailNonempty > 0)
                {
                    FailNonempty--;
                    return false;
                }

                LastAcceptedRectangle = rect;
                AcceptedNonemptyRegions++;
            }
            else
            {
                AcceptedEmptyRegions++;
            }

            _regions.Remove(region); // Win32, not the caller, now owns the accepted region.
            return true;
        }
    }
}
