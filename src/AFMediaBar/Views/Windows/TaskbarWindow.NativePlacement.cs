using System.Diagnostics;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    // Keep the old 220 ms reveal verifier and the ordinary 1.5 s cadence; never add a high-rate shell poll.
    private const int PromptHostRechecks = 2;
    private static readonly long HostSettleSpacing = Math.Max(1, Stopwatch.Frequency * 120 / 1000);
    private TaskbarClientViewport? _confirmedTaskbarViewport;
    private bool _dockOrderDeferred;
    private readonly NativePlacement _nativePlacement = new();
    private int _promptHostRechecksRemaining = PromptHostRechecks;

    private void InvalidateNativeTaskbarPlacement()
    {
        _coldProbeCheck.Cancel();
        _shellProbeCheck.Cancel();
        _shellBand.Reset();
        _expansionConfirmTimer.Stop();
        _confirmedTaskbarViewport = null;
        _lostPaintLimit = null;
        _dockOrderDeferred = false;
        _nativePlacement.Invalidate();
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
        // BUG-1381: the first attempt after fullscreen starts collapsed. Keep
        // the same viewport eligible for a retry if the shell denies that attempt.
        // CanDeferOrder and the clip check below still require a visible popup.
        var previous = !_isDragging && CanPresentCapsule ? _confirmedTaskbarViewport : null;
        _confirmedTaskbarViewport = null;
        if (_independentDock is not { } binding || binding.Tray != parent || binding.Child != child)
            return false;
        if (!_nativePlacement.TryMeasure(_taskBarService, binding, outerBefore, dpiScale, previous, out var viewport, out bool orderDeferred))
        {
            if (previous.HasValue && _nativePlacement.AwaitingOrder == binding && _pressedDock != binding)
                BeginDockOrderChecks(binding);
            return false;
        }
        if (_independentDock != binding || HostUnavailable || IsTaskbarPresentationSuspended ||
            parent != _lastTaskbarHandle || child != _windowHandle)
            return false;

        var measured = new TaskbarClientViewport(child, parent, viewport, dpiScale);
        if (orderDeferred)
        {
            // A protected Shell neighbor can reject a reorder even with correct coordinates.
            // Only keep an existing safe surface. Never reveal or reuse stale input bounds here.
            if (!IsVisible || !_hasSafePlacement || _fullscreenCoversTaskbar || _isDragging ||
                _lastAppliedPaintRegion is not { HasRect: true } region || region.WindowHandle != child ||
                !MatchesNativePaintRegion(region))
                return false;
            // A persistent protected neighbor must not rearm the burst on every layout tick.
            if (!_dockOrderDeferred && _pressedDock != binding) BeginDockOrderChecks(binding);
        }
        _dockOrderDeferred = orderDeferred;
        _confirmedTaskbarViewport = measured;
        _promptHostRechecksRemaining = PromptHostRechecks;
        return true;
    }

    // SetWindowPos can synchronously re-enter the window procedure. A notification invalidating
    // placement during that call wins, even if the two outer rectangles happen to be identical.
    internal sealed class NativePlacement
    {
        private long _nextRequest;
        internal int Revision { get; private set; }
        private TaskbarDockService.DockBinding? _orderRetry;
        internal TaskbarDockService.DockBinding? AwaitingRegion { get; private set; }
        internal TaskbarDockService.DockBinding? AwaitingOrder => _orderRetry ?? AwaitingRegion;

        internal Func<TaskbarDockService.DockBinding, RECT, bool, bool> Align { private get; init; } =
            TaskbarDockService.AlignIndependent;

        private static bool CanDeferOrder(ITaskbarDockService service, TaskbarDockService.DockBinding binding,
            RECT outerBefore, RECT measured, double dpiScale, TaskbarClientViewport? previous) =>
            previous == new TaskbarClientViewport(binding.Child, binding.Tray, measured, dpiScale) &&
            IsWindowVisible(binding.Tray) && IsWindowVisible(binding.Child) && TaskbarDockService.SameDockBand(binding) &&
            TryReadTaskbarPlacement(service, binding, outerBefore, out var current, out var child) &&
            current.Equals(measured) && IsChildRectAlignedWithTaskbar(child, current);

        // Geometry can recover several probes before the clip. Preserve only
        // eligibility to remeasure, never stale coordinates or a hit target.
        internal void AwaitRegionRecovery(TaskbarDockService.DockBinding binding) => AwaitingRegion = binding;

        internal void EndRegionRecovery() => AwaitingRegion = null;

        internal void Invalidate()
        {
            _orderRetry = null;
            EndRegionRecovery();
            Revision++;
            _nextRequest = 0;
        }

        internal bool TryMeasure(ITaskbarDockService service, TaskbarDockService.DockBinding binding,
            RECT outerBefore, double dpiScale, TaskbarClientViewport? previous, out RECT viewport, out bool orderDeferred)
        {
            orderDeferred = false;
            viewport = default;
            bool retry = AwaitingOrder == binding;
            // A transient outer/inner mismatch during a flyout animation is not
            // a completed repair. Keep only the same binding eligible to remeasure.
            if (!retry)
            {
                _orderRetry = null;
                EndRegionRecovery();
            }
            var revision = Revision;
            if (!TryReadTaskbarPlacement(service, binding, outerBefore, out var area, out var childBounds) ||
                revision != Revision)
            {
                if (revision == Revision && previous is { } prior && prior.Child == binding.Child &&
                    prior.Parent == binding.Tray && prior.DpiScale == dpiScale && binding.IsCurrent)
                    _orderRetry = binding;
                return false;
            }

            bool move = !IsChildRectAlignedWithTaskbar(childBounds, area);
            bool defer = !move && !Align(binding, area, false);
            if (defer && (!CanDeferOrder(service, binding, outerBefore, area, dpiScale, previous) || revision != Revision))
            {
                // BUG-1377: the tray may switch bands mid-click. Only remember a
                // reason to remeasure, never authorize a reveal from the old proof.
                if (revision == Revision && (retry || previous == new TaskbarClientViewport(
                        binding.Child, binding.Tray, area, dpiScale)) && service.GetTaskbarDpiScale(binding.Tray) == dpiScale)
                    _orderRetry = binding;
                return false;
            }
            if (move)
            {
                // Keep the binding eligible through throttled, denied or
                // unapplied moves. Only a verified placement clears it.
                _orderRetry = binding;
                long now = Stopwatch.GetTimestamp();
                if (now < _nextRequest)
                    return false;

                _nextRequest = now + HostSettleSpacing;
                if (!Align(binding, area, true))
                    return false;

                if (revision != Revision ||
                    !TryReadTaskbarPlacement(service, binding, outerBefore, out area, out childBounds) ||
                    !IsChildRectAlignedWithTaskbar(childBounds, area) ||
                    !TaskbarDockService.HasConfirmedOrder(binding))
                    return false;
            }

            if (service.GetTaskbarDpiScale(binding.Tray) != dpiScale || revision != Revision)
                return false;

            _nextRequest = 0;
            // A deferred measurement can still fail the caller's clip check.
            // No coordinates or permission to display are retained here.
            _orderRetry = defer ? binding : null;
            viewport = area;
            orderDeferred = defer;
            return true;
        }
    }

    private static bool TryReadTaskbarPlacement(ITaskbarDockService service, TaskbarDockService.DockBinding binding,
        RECT outerBefore, out RECT viewport, out RECT childBounds)
    {
        viewport = default;
        childBounds = default;
        var parent = binding.Tray;
        if (!binding.IsCurrent || !ReadTaskbarClientRect(parent, out var area) ||
            area.Right <= area.Left || area.Bottom <= area.Top)
        {
            return false;
        }

        // Two points as a RECT also lets Windows account for a mirrored client area.
        // MapWindowPoints can legitimately return zero when no translation was required.
        int delta = MapDockedTaskbarClientRect(parent, IntPtr.Zero, ref area, 2);
        if ((delta == 0 && Marshal.GetLastPInvokeError() != 0) ||
            !GetWindowRect(binding.Child, out childBounds) ||
            !service.TryGetTaskbarRect(parent, out var outerAfter) ||
            !outerBefore.Equals(outerAfter) || !binding.IsCurrent)
        {
            return false;
        }

        viewport = area;
        return viewport.Right > viewport.Left && viewport.Bottom > viewport.Top;
    }

    private void RetryUnconfirmedTaskbarPlacement()
    {
        _confirmedTaskbarViewport = null;
        _lostPaintLimit = null;
        if (HostUnavailable)
            return;
        if (_independentDock is { } dock && dock.IsCurrent)
            _nativePlacement.AwaitRegionRecovery(dock);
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
    internal readonly record struct TaskbarClientViewport(IntPtr Child, IntPtr Parent, RECT ClientOnScreen, double DpiScale);

    [DllImport("user32.dll", EntryPoint = "GetClientRect")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadTaskbarClientRect(IntPtr hwnd, out RECT area);

    [DllImport("user32.dll", EntryPoint = "MapWindowPoints", SetLastError = true)]
    private static extern int MapDockedTaskbarClientRect(IntPtr from, IntPtr to, ref RECT area, uint points);
}
