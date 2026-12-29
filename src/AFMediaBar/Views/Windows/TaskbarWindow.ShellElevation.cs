using AFMediaBar.Classes.Services;
using System.Windows.Threading;
using static AFMediaBar.Classes.Interop.NativeMethods;
using Dock = AFMediaBar.Classes.Services.TaskbarDockService.DockBinding;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    // Observed only on the UI thread. A foreground notification starts a check;
    // it is not proof that the taskbar has left the system menu's layer.
    internal enum BandChange { None, Entered, Held, Returned }

    internal sealed class ShellBandWatch
    {
        private Dock? _held;
        private int _tail;
        internal bool Holds(Dock dock) => _held == dock;

        internal BandChange Observe(Dock dock, bool elevated)
        {
            bool held = Holds(dock);
            if (!held || !elevated) Reset();
            if (!elevated) return held ? BandChange.Returned : BandChange.None;
            _held = dock;
            return held ? BandChange.Held : BandChange.Entered;
        }

        internal void RestartTail() => _tail = 0;
        internal int NextDelay(Dock dock) => !Holds(dock) || _tail >= 3 ? 0 :
            _tail++ switch { 0 => 200, 1 => 300, _ => 450 };

        internal void Reset()
        {
            _held = null;
            _tail = 0;
        }
    }

    private readonly ShellBandWatch _shellBand = new();
    private bool HoldingShell => _independentDock is { } dock && _shellBand.Holds(dock);
    private DispatcherOperation? _foregroundWatchRefresh;
    private long _nextBandReport;
    private bool _reportBandReturn;

    // Called only by dispatched repairs or a real placement pass, never from
    // WinEvent, the size getter or CompositionTarget.Rendering.
    private bool HoldForSystemMenu(Dock dock)
    {
        if (_fullscreenCoversTaskbar || !dock.IsCurrent) return false;
        var change = _shellBand.Observe(dock, TaskbarDockService.IsTrayElevatedBand(dock.Tray, dock.Child));
        if (change == BandChange.None) return false;
        if (change == BandChange.Entered)
        {
            long now = Environment.TickCount64;
            _reportBandReturn = now >= _nextBandReport;
            if (_reportBandReturn)
            {
                _nextBandReport = now + 5_000;
                AppLogService.Current?.Info("Taskbar", "Dock band: held");
            }
            _wakeAfterShellChange = null;
            _shellExitCheck.Stop();
            _verifyShellDock = null;
            _expansionConfirmTimer.Stop();
            _expansionProbe = null;
            _coldProbeCheck.Cancel();
            _shellProbeCheck.Cancel();
            StopSizeAnimation();
            if (_pressedDock != dock) BeginDockOrderChecks(dock);
        }
        if (change != BandChange.Returned) return true;

        if (_reportBandReturn)
        {
            _reportBandReturn = false;
            GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
            AppLogService.Current?.Info("Taskbar", pid == Environment.ProcessId
                ? "Dock band: returnedInMelos" : "Dock band: returned");
        }

        // A new Start position can predate the next accessible tree. Do not
        // expose extra pixels, replay only the latest size (including shrink).
        _wakeAfterShellChange = null;
        _sizeDeferredForSafeRange = _lastDesiredSizeRequest is not null;
        _pendingSizeRequest = null;
        _nativePlacement.AwaitRegionRecovery(dock);
        RestrictMovingStart(dock.Tray);
        _taskbarButtonsMoved = AvoidTaskbarIcons;
        _occupiedAreaService.ResumeAfterShellElevation(dock.Tray);
        ScheduleShellExitCheck(dock, restored: true);
        return false;
    }

    private void RefreshForegroundWatch()
    {
        if (_foregroundWatchRefresh is { Status: DispatcherOperationStatus.Pending }) return;
        _foregroundWatchRefresh = Dispatcher.BeginInvoke(() =>
        {
            _foregroundWatchRefresh = null;
            if (HostUnavailable || IsBackgroundPruned || _taskbarLocationHook == 0 || _capsuleDisabled) return;
            var hwnd = GetForegroundWindow();
            if (hwnd == 0 || !DisplayMonitorService.IsVisibleOnDesktop(hwnd) || IsIconic(hwnd))
            {
                WatchForegroundBounds(0, 0);
                return;
            }
            uint thread = GetWindowThreadProcessId(hwnd, out int pid);
            if (thread == 0 || pid == Environment.ProcessId) WatchForegroundBounds(0, 0);
            else WatchForegroundBounds(hwnd, thread);
        }, DispatcherPriority.Input);
    }
}
