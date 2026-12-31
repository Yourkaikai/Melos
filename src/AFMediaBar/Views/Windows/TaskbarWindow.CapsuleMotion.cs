using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    private readonly CapsuleResizeCoordinator _capsuleResize = new();
    private readonly DispatcherTimer _capsuleResizeDelayTimer = new(DispatcherPriority.Background);
    private readonly Stopwatch _sizeAnimationStopwatch = new();
    private bool _sizeAnimationFrameCallbackActive;
    private bool _sizeDeferredForSafeRange;
    private const double ReadingDwellMilliseconds = 680;
    private double? _readingOpensAt;
    private bool _readingExpanded;

    private static double CapsuleMotionNow => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
    private bool CanAnimateCapsule => !HoldingShell && !_isClosing && !_isEnvironmentSuspended && !_fullscreenGameFocused &&
        !IsBackgroundPruned && !IsTaskbarPresentationSuspended && MediaControl.IsVisible && MotionPolicy.ResolveCurrent().UseContinuousMotion;

    private bool IsContentSizedHorizontalCapsule => _appliedOrientation == LayoutOrientation.Horizontal &&
        SettingsManager.Current.TaskbarExperience.LengthMode == TaskbarLengthMode.FollowContent;

    private bool IsCapsuleInteractionActive => MediaControl.IsMouseCaptureWithin || PlayerMenu.IsOpen ||
        _compactFlyout?.IsVisible == true || MediaControl.IsMouseOver &&
        (MediaControl.HasSurfacePress && Mouse.LeftButton == MouseButtonState.Pressed ||
         MediaControl.IsTaskbarResizeTarget(Mouse.GetPosition(MediaControl)));

    private double CurrentCapsuleLength => MediaControl.CurrentLayout is { } layout
        ? _appliedOrientation == LayoutOrientation.Vertical ? layout.Canvas.Height : layout.Canvas.Width
        : 1;

    private void InitializeCapsuleMotion()
    {
        _capsuleResizeDelayTimer.Tick += CapsuleResizeDelay_Tick;
        MediaControl.MouseEnter += CapsulePointerStateChanged;
        MediaControl.MouseLeave += CapsulePointerStateChanged;
        MediaControl.PreviewMouseMove += CapsulePointerStateChanged;
        MediaControl.PreviewMouseLeftButtonDown += CapsulePointerStateChanged;
        MediaControl.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(CapsulePointerStateChanged), true);
        MediaControl.IsMouseCaptureWithinChanged += CapsuleInteractionPropertyChanged;
        PlayerMenu.Opened += CapsuleMenuStateChanged;
        PlayerMenu.Closed += CapsuleMenuStateChanged;
    }

    private void DisposeCapsuleMotion()
    {
        StopSizeAnimation();
        _capsuleResizeDelayTimer.Tick -= CapsuleResizeDelay_Tick;
        MediaControl.MouseEnter -= CapsulePointerStateChanged;
        MediaControl.MouseLeave -= CapsulePointerStateChanged;
        MediaControl.PreviewMouseMove -= CapsulePointerStateChanged;
        MediaControl.PreviewMouseLeftButtonDown -= CapsulePointerStateChanged;
        MediaControl.RemoveHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(CapsulePointerStateChanged));
        MediaControl.IsMouseCaptureWithinChanged -= CapsuleInteractionPropertyChanged;
        PlayerMenu.Opened -= CapsuleMenuStateChanged;
        PlayerMenu.Closed -= CapsuleMenuStateChanged;
        if (_compactFlyout is not null) _compactFlyout.IsVisibleChanged -= CapsuleInteractionPropertyChanged;
    }

    private void CapsulePointerStateChanged(object sender, MouseEventArgs e) => UpdateCapsuleInteraction();
    private void CapsuleMenuStateChanged(object sender, RoutedEventArgs e) => UpdateCapsuleInteraction();
    private void CapsuleInteractionPropertyChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateCapsuleInteraction();

    private void UpdateCapsuleInteraction()
    {
        using var operation = new UiFreezeWatchdog.Operation("Taskbar.Pointer");
        if (_isClosing || _isEnvironmentSuspended || _isDragging || IsTaskbarPresentationSuspended || !_capsuleResize.IsInitialized) return;
        bool inside = MediaControl.IsMouseOver;
        bool interacting = IsCapsuleInteractionActive;
        bool reading = inside && !interacting && MediaControl.IsTaskbarReadingTarget(Mouse.GetPosition(MediaControl));
        UpdateCapsulePointerState(inside, reading, interacting, CapsuleMotionNow);
    }

    private void UpdateCapsulePointerState(bool inside, bool overReadingSurface, bool interacting, double now)
    {
        bool wasHeld = _capsuleResize.IsInteracting;
        bool wasExpanded = _readingExpanded;
        double? oldDeadline = _readingOpensAt;
        _capsuleResize.SetInteraction(interacting, now);
        if (!IsContentSizedHorizontalCapsule || !CanAnimateCapsule || (!inside && !interacting))
        {
            _readingExpanded = false;
            _readingOpensAt = null;
        }
        else if (!_readingExpanded && inside && overReadingSurface && !interacting)
        {
            // If the shell is already moving away from the pointer, let it turn back promptly.
            bool retracting = _capsuleResize.IsAnimating && _capsuleResize.Target < _capsuleResize.Value;
            _readingOpensAt ??= now + (retracting ? 35 : ReadingDwellMilliseconds);
            if (now >= _readingOpensAt.Value)
            {
                _readingExpanded = true;
                _readingOpensAt = null;
            }
        }
        else
            _readingOpensAt = null;

        if (wasExpanded != _readingExpanded && _lastDesiredSizeRequest is { } content && _appliedOrientation is { } orientation)
        {
            // An explicit pointer departure can retract immediately. Text-only changes still debounce.
            ApplyDesiredSizeRequest(content with { IsForcedRefresh = !interacting }, orientation);
            return;
        }
        if (wasHeld == interacting && oldDeadline == _readingOpensAt) return;
        ScheduleCapsuleMotion();
    }

    private void ApplyDesiredSizeRequest(MediaBarSizeRequest request, LayoutOrientation orientation)
    {
        if (HoldingShell)
        {
            _sizeDeferredForSafeRange = true;
            return;
        }
        double maximum = GetAvailablePrimaryLengthDip(orientation);
        if (maximum <= 0)
        {
            _sizeDeferredForSafeRange = true;
            if (_sizeAnimationFrameCallbackActive || _capsuleResizeDelayTimer.IsEnabled)
                StopSizeAnimation();
            return;
        }
        SetCapsuleSizeTarget(request, orientation, maximum);
        if (Math.Abs(CurrentCapsuleLength - _capsuleResize.Value) > 0.01)
        {
            ApplyAnimatedBarFrame(_capsuleResize.Value);
            UpdatePosition();
        }
        ScheduleCapsuleMotion();
    }

    private double RequestedCapsuleLength(MediaBarSizeRequest request, LayoutOrientation orientation)
    {
        double minimum = orientation == LayoutOrientation.Horizontal ? MediaControl.MinimumPrimaryLength : 1;
        double target = TaskbarExperiencePolicy.ResolvePrimaryLength(request.PrimaryLength, minimum,
            double.PositiveInfinity, TaskbarLengthMode.FollowContent, request.PrimaryLength);
        return _readingExpanded && IsContentSizedHorizontalCapsule
            ? target + Math.Clamp(target * 0.07, 10, 24)
            : target;
    }

    private void SetCapsuleSizeTarget(MediaBarSizeRequest request, LayoutOrientation orientation, double maximum)
    {
        _sizeDeferredForSafeRange = false;
        bool animate = CanAnimateCapsule;
        if (!IsContentSizedHorizontalCapsule || !animate)
        {
            _readingExpanded = false;
            _readingOpensAt = null;
        }
        double current = CurrentCapsuleLength;
        if (!_capsuleResize.IsInitialized || Math.Abs(current - _capsuleResize.Value) > 0.1)
            _capsuleResize.Reset(current);
        _capsuleResize.RestrictMaximum(maximum);
        double target = Math.Min(maximum, RequestedCapsuleLength(request, orientation));
        _capsuleResize.Request(target, CapsuleMotionNow, IsCapsuleInteractionActive,
            force: request.IsForcedRefresh, animate: animate);
    }

    private void CapsuleResizeDelay_Tick(object? sender, EventArgs e)
    {
        _capsuleResizeDelayTimer.Stop();
        if (_isClosing || _isDragging || _isEnvironmentSuspended || IsBackgroundPruned || IsTaskbarPresentationSuspended)
        {
            StopSizeAnimation();
            return;
        }
        double now = CapsuleMotionNow;
        UpdateCapsuleInteraction();
        if (_appliedOrientation is { } orientation)
        {
            double maximum = GetAvailablePrimaryLengthDip(orientation);
            if (maximum <= 0)
            {
                _sizeDeferredForSafeRange = true;
                StopSizeAnimation();
                return;
            }
            _capsuleResize.RestrictMaximum(maximum);
        }
        _capsuleResize.CommitPending(now);
        if (Math.Abs(CurrentCapsuleLength - _capsuleResize.Value) > 0.01)
            ApplyAnimatedBarFrame(_capsuleResize.Value);
        ScheduleCapsuleMotion();
    }

    private void ScheduleCapsuleMotion()
    {
        _capsuleResizeDelayTimer.Stop();
        if (_capsuleResize.IsAnimating)
            StartSizeAnimation();
        else
        {
            bool interrupted = _sizeAnimationFrameCallbackActive;
            DetachSizeAnimationFrames();
            if (interrupted) UpdatePosition();
        }

        // Hover intent and stabilizing text share one wake-up. A parked pointer needs none.
        double now = CapsuleMotionNow;
        double? delay = _capsuleResize.PendingDelayMilliseconds(now);
        if (_readingOpensAt is { } opensAt)
            delay = Math.Min(delay ?? double.PositiveInfinity, opensAt - now);
        if (delay is { } remaining)
        {
            _capsuleResizeDelayTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, remaining));
            _capsuleResizeDelayTimer.Start();
        }
    }

    private void StartSizeAnimation()
    {
        // Retargeting keeps the elapsed interval as well as velocity. Repeated snapshots cannot slow time down.
        if (_sizeAnimationFrameCallbackActive) return;
        _sizeAnimationStopwatch.Restart();
        _nextAdvanceSizeAnimationTick = 0;
        CompositionTarget.Rendering += AdvanceSizeAnimation;
        _sizeAnimationFrameCallbackActive = true;
    }

    private void DetachSizeAnimationFrames()
    {
        MediaControl.ApplyResizeExpression(0);
        _sizeAnimationStopwatch.Reset();
        if (!_sizeAnimationFrameCallbackActive) return;
        CompositionTarget.Rendering -= AdvanceSizeAnimation;
        _sizeAnimationFrameCallbackActive = false;
    }

    private void StopSizeAnimation()
    {
        if (!_isClosing && (_readingExpanded || _capsuleResize.IsAnimating || _capsuleResize.HasPending))
            _pendingSizeRequest ??= _lastDesiredSizeRequest;
        _readingOpensAt = null;
        _readingExpanded = false;
        _capsuleResizeDelayTimer.Stop();
        DetachSizeAnimationFrames();
        _capsuleResize.Reset(CurrentCapsuleLength);
    }

    private long _nextAdvanceSizeAnimationTick;

    private void AdvanceSizeAnimation(object? sender, EventArgs e)
    {
        if (_isClosing || _isDragging || _isEnvironmentSuspended || IsBackgroundPruned || IsTaskbarPresentationSuspended)
        {
            StopSizeAnimation();
            return;
        }
        if (!CanAnimateCapsule && _lastDesiredSizeRequest is { } content && _appliedOrientation is { } orientation)
        {
            ApplyDesiredSizeRequest(content, orientation);
            return;
        }

        if (!AFMediaBar.Classes.Services.DisplayRefreshRatePolicy.AcceptAnimationFrame(ref _nextAdvanceSizeAnimationTick, Stopwatch.GetTimestamp())) return;
        double elapsed = _sizeAnimationStopwatch.Elapsed.TotalMilliseconds;
        _sizeAnimationStopwatch.Restart();
        _capsuleResize.Advance(elapsed);
        ApplyAnimatedBarFrame(_capsuleResize.Value);
        if (!_capsuleResize.IsAnimating)
            ScheduleCapsuleMotion();
    }

    private void ApplyAnimatedBarFrame(double primaryLength)
    {
        if (_isClosing || _isEnvironmentSuspended || HoldingShell || IsTaskbarPresentationSuspended ||
            !TryGetConfirmedTaskbarViewport(out var viewport))
            return;

        var binding = _independentDock;
        // A lyric can start resizing one frame before the posted shell event.
        // The dispatched repair owns the transition, never the render callback.
        if (binding is { } active && TaskbarDockService.IsTrayElevatedBand(active.Tray, active.Child))
        {
            QueueDockOrderRepair(active);
            return;
        }
        bool hadSurface = IsVisible && CanPresentCapsule;
        ApplyPrimaryLength(primaryLength);
        MediaControl.ApplyResizeExpression(_capsuleResize.Velocity);
        var rect = PositionBar(animationFrame: true);
        // SetWindowRgn clips painting as well as input. Updating only WPF geometry leaves the
        // animation cut off by the old region until the next media/position polling tick.
        if (_windowHandle != IntPtr.Zero)
            ApplyCapsulePaintRegion(_windowHandle, rect, viewport.DpiScale);
        if (binding is { } dock)
            UpdateRegionRecovery(dock, hadSurface, _nativePlacement.AwaitingOrder == dock);
        ApplyMediaBarVisibility();
    }

    internal static NativeMethods.RECT ResolveCapsulePaintBounds(
        NativeMethods.RECT rect, bool canPresent, bool needsRim, double dpiScale)
    {
        if (!canPresent || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            return default;
        // Non-zero halo alpha is interactive across process boundaries even after
        // HTTRANSPARENT. The independent popup must never own the neighbouring slot.
        return rect;
    }

    // Expansion reserves its final rectangle from the very first frame. Explorer can
    // replace the native clip while the managed key remains unchanged. Check once on settle.
    internal static bool CanReuseCapsuleRegion(
        (IntPtr WindowHandle, bool HasRect, int Left, int Top, int Right, int Bottom)? cached,
        (IntPtr WindowHandle, bool HasRect, int Left, int Top, int Right, int Bottom) expected,
        bool settling) => cached == expected && (!settling || MatchesNativePaintRegion(expected));

    private void ApplyCapsulePaintRegion(IntPtr handle, NativeMethods.RECT rect, double dpiScale)
    {
        if (handle != _windowHandle || handle == IntPtr.Zero)
            return;
        _lostPaintLimit = null;
        bool canPresent = rect.Right > rect.Left && rect.Bottom > rect.Top && CanPresentCapsule;
        rect = ResolveCapsulePaintBounds(rect, canPresent, canPresent && MediaControl.NeedsExteriorRimLightRegion, dpiScale);
        if (!canPresent)
        {
            var emptyKey = (handle, false, 0, 0, 0, 0);
            if (_lastAppliedPaintRegion == emptyKey)
                return;
            // Cache only a confirmed region. A failure may have installed the empty fallback.
            _lastAppliedPaintRegion = _taskBarService.ApplyInputRegion(handle, [])
                ? emptyKey
                : null;
            return;
        }
        var regionKey = (handle, true, rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (CanReuseCapsuleRegion(_lastAppliedPaintRegion, regionKey,
            (_sizeAnimationFrameCallbackActive && !_capsuleResize.IsAnimating) ||
            (_nativePlacement.AwaitingRegion is not null && !_sizeAnimationFrameCallbackActive)))
            return;
        // Cache only a confirmed region. A failure may have installed the empty fallback.
        _lastAppliedPaintRegion = _taskBarService.ApplyInputRegion(handle, [rect])
            ? regionKey
            : null;
    }
}
