using System.Diagnostics;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Interop;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    // Keep the old 220 ms reveal verifier and the ordinary 1.5 s cadence; never add a high-rate shell poll.
    private const int PromptHostRechecks = 2;
    private static readonly long HostSettleSpacing = Math.Max(1, Stopwatch.Frequency * 120 / 1000);
    private TaskbarClientViewport? _confirmedTaskbarViewport;
    private long _nextHostPositionRequest;
    private int _promptHostRechecksRemaining = PromptHostRechecks;

    private void InvalidateNativeTaskbarPlacement()
    {
        _confirmedTaskbarViewport = null;
        _nextHostPositionRequest = 0;
        _promptHostRechecksRemaining = PromptHostRechecks;
    }

    private bool TryGetConfirmedTaskbarViewport(out TaskbarClientViewport viewport)
    {
        viewport = default;
        if (_confirmedTaskbarViewport is not { } proof || proof.Child != _windowHandle ||
            proof.Parent != _lastTaskbarHandle)
        {
            return false;
        }

        viewport = proof;
        return true;
    }

    private bool ConfirmNativeTaskbarPlacement(IntPtr parent, IntPtr child, RECT outerBefore, double dpiScale)
    {
        // The child covers the parent's client area, not its screen-space outer frame (which may include
        // non-client borders). Sample the actual HWND; an accepted SetWindowPos is not a placement receipt.
        _confirmedTaskbarViewport = null;
        if (!TryReadTaskbarPlacement(parent, child, outerBefore, out var viewport, out var childBounds))
            return false;

        if (!IsChildRectAlignedWithTaskbar(childBounds, viewport))
        {
            long now = Stopwatch.GetTimestamp();
            if (now < _nextHostPositionRequest)
                return false;

            _nextHostPositionRequest = now + HostSettleSpacing;
            _taskBarService.SetWindowPosition(child, parent, outerBefore,
                viewport.Right - viewport.Left, viewport.Bottom - viewport.Top);

            // SWP_ASYNCWINDOWPOS and re-entrant layout mean the coordinates might not have landed yet.
            // Never expose the previous WPF capsule while waiting for a separately measured native result.
            if (!TryReadTaskbarPlacement(parent, child, outerBefore, out viewport, out childBounds) ||
                !IsChildRectAlignedWithTaskbar(childBounds, viewport))
            {
                return false;
            }
        }

        _confirmedTaskbarViewport = new TaskbarClientViewport(child, parent, viewport, dpiScale);
        _nextHostPositionRequest = 0;
        _promptHostRechecksRemaining = PromptHostRechecks;
        return true;
    }

    private bool TryReadTaskbarPlacement(IntPtr parent, IntPtr child, RECT outerBefore, out RECT viewport, out RECT childBounds)
    {
        viewport = default;
        childBounds = default;
        if (GetParent(child) != parent || !ReadTaskbarClientRect(parent, out var area) ||
            area.Right <= area.Left || area.Bottom <= area.Top)
        {
            return false;
        }

        // Two points as a RECT also lets Windows account for a mirrored client area.
        // MapWindowPoints can legitimately return zero when no translation was required.
        int delta = MapDockedTaskbarClientRect(parent, IntPtr.Zero, ref area, 2);
        if ((delta == 0 && Marshal.GetLastPInvokeError() != 0) ||
            !GetWindowRect(child, out childBounds) ||
            !_taskBarService.TryGetTaskbarRect(parent, out var outerAfter) ||
            !outerBefore.Equals(outerAfter) || GetParent(child) != parent)
        {
            return false;
        }

        viewport = area;
        return viewport.Right > viewport.Left && viewport.Bottom > viewport.Top;
    }

    private void RetryUnconfirmedTaskbarPlacement()
    {
        _confirmedTaskbarViewport = null;
        SetSafePlacement(false);
        ApplyMediaBarVisibility();
        if (IsTaskbarPresentationSuspended || _taskbarPostRevealVerifyTimer.IsEnabled ||
            _promptHostRechecksRemaining == 0)
        {
            return;
        }

        _promptHostRechecksRemaining--;
        _taskbarPostRevealVerifyTimer.Start();
    }

    // A single measured coordinate space for placement, animation, occupancy queries and dragging.
    private readonly record struct TaskbarClientViewport(IntPtr Child, IntPtr Parent, RECT ClientOnScreen, double DpiScale);

    [DllImport("user32.dll", EntryPoint = "GetClientRect")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadTaskbarClientRect(IntPtr hwnd, out RECT area);

    [DllImport("user32.dll", EntryPoint = "MapWindowPoints", SetLastError = true)]
    private static extern int MapDockedTaskbarClientRect(IntPtr from, IntPtr to, ref RECT area, uint points);
}
