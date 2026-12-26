using System.Windows.Threading;
using AFMediaBar.Classes.Services;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    // BUG-719. Mouse-down order checks can expire before the user releases the rail or
    // the player responds. Watch the confirmed dock briefly, without probing the player.
    private readonly DispatcherTimer _seekRecoveryTimer = new(DispatcherPriority.Input)
        { Interval = TimeSpan.FromMilliseconds(100) };
    private TaskbarRecoveryPolicy.SeekWatch _seekWatch;
    private bool _seekPreviewOnly;
    private bool _seekAnomalyLogged;

    private bool CanCheckSeekDock => !HostUnavailable && !IsBackgroundPruned && !_isDragging &&
        !IsTaskbarPresentationSuspended && !_hostActions.IsEnvironmentRecovering && CanPresentCapsule;

    private void BeginSeekRecovery(long at, bool preview)
    {
        if (!CanCheckSeekDock || _independentDock is not { } dock) return;
        _seekWatch.Begin(dock, at);
        _seekPreviewOnly = preview;
        _seekAnomalyLogged = false;
        _seekRecoveryTimer.Start();
    }

    private void OnSeekDispatchChanged(bool active)
    {
        if (Dispatcher.HasShutdownStarted) return;
        long at = Environment.TickCount64;
        Dispatcher.BeginInvoke(() =>
        {
            if (active)
                BeginSeekRecovery(at, preview: false);
            else if (!_seekPreviewOnly)
                _seekWatch.Finish(at);
        }, DispatcherPriority.Input);
    }

    private void RecheckDockDuringSeek(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        if (_independentDock is not { } dock || !_seekWatch.Matches(dock, now) ||
            dock.Tray != _lastTaskbarHandle || dock.Child != _windowHandle || !CanCheckSeekDock)
        {
            StopSeekRecovery();
            return;
        }

        // A cancelled drag has no command to finish it. Keep the short tail for lost capture.
        if (_seekPreviewOnly && !MediaControl.IsProgressScrubbing)
        {
            _seekPreviewOnly = false;
            _seekWatch.Finish(now);
        }

        // Skip the full placement pass (monitor enumeration, occupied-area lookup) on healthy ticks.
        // A moved tray is no longer eligible for repair using the previous slot.
        if (!dock.IsCurrent || !IsWindowVisible(dock.Tray) || !_taskBarService.TryGetTaskbarRect(dock.Tray, out var rect) ||
            !_taskbarMotionState.HasObservation || !_taskbarMotionState.LastRect.Equals(rect))
        {
            StopSeekRecovery();
            ObserveTaskbarMotion();
            return;
        }

        if (_lastAppliedPaintRegion is not { HasRect: true } region ||
            region.WindowHandle != dock.Child || !MatchesNativePaintRegion(region))
        {
            LogSeekAnomaly("region");
            _lastAppliedPaintRegion = null;
            // UpdatePosition queues the placement. Only judge the result on the next tick,
            // after the dispatcher has had a chance to publish the new paint region.
            UpdatePosition();
        }
        else if (!IsVisible || !IsWindowVisible(dock.Child))
        {
            LogSeekAnomaly("visibility");
            ApplyMediaBarVisibility(verifyNative: true);
        }
        else
        {
            TaskbarDockService.AlignIndependent(dock, default, move: false, out bool mismatch);
            if (mismatch)
                LogSeekAnomaly("order");
        }
    }

    private void LogSeekAnomaly(string reason)
    {
        if (_seekAnomalyLogged) return;
        _seekAnomalyLogged = true;
        AppLogService.Current?.Info("Taskbar", $"Seek dock check: {reason}.");
    }

    private void StopSeekRecovery()
    {
        _seekRecoveryTimer.Stop();
        _seekWatch = default;
    }
}
