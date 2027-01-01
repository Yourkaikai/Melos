using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;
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
        private bool _sawForegroundHide, _sawFlyoutHide;
        private (string Kind, long At)? _pendingHide;
        internal bool Holds(Dock dock) => _held == dock;

        // A hide notification is evidence of a transition, never permission to
        // move. Prefer the known shell flyout if both arrive in one dispatch.
        internal void NoteHide(Dock dock, bool flyout, uint type, long observedAt)
        {
            if (!Holds(dock) || type is not (EVENT_OBJECT_HIDE or EVENT_OBJECT_CLOAKED) ||
                _sawFlyoutHide || (!flyout && _sawForegroundHide)) return;
            if (flyout) _sawFlyoutHide = true;
            else _sawForegroundHide = true;
            _pendingHide = (flyout
                ? type == EVENT_OBJECT_HIDE ? "flyoutHide" : "flyoutCloak"
                : type == EVENT_OBJECT_HIDE ? "foregroundHide" : "foregroundCloak", observedAt);
        }

        internal (string Kind, long At)? TakeHide(Dock dock)
        {
            if (!Holds(dock)) return null;
            var hint = _pendingHide;
            _pendingHide = null;
            return hint;
        }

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
            _sawForegroundHide = _sawFlyoutHide = false;
            _pendingHide = null;
        }
    }

    private readonly ShellBandWatch _shellBand = new();
    private bool HoldingShell => _independentDock is { } dock && _shellBand.Holds(dock);
    private DispatcherOperation? _foregroundWatchRefresh;
    private long _enteredShellAt;
    private int _waitingReport;
    private int _returnCount;

    internal enum ShellHit { Unknown, Capsule, Tray, Other }

    // The classic overflow popup is outside the taskbar and can close without
    // ever owning the foreground. It can request a check, never a higher band.
    internal static bool IsNotificationOverflow(Dock dock, nint window)
    {
        if (window == 0 || window == dock.Tray || window == dock.Child || dock.ProcessId <= 0 ||
            GetWindowThreadProcessId(window, out int pid) == 0 || pid != dock.ProcessId) return false;
        Span<char> name = stackalloc char[64];
        int length = ReadWindowClassName(window, name, name.Length);
        if (length <= 0 || !name[..length].SequenceEqual("NotifyIconOverflowWindow") || GetAncestor(window, GA_ROOT) != window ||
            GetWindowThreadProcessId(dock.Tray, out int trayPid) != dock.ThreadId || trayPid != pid)
            return false;
        var monitor = MonitorFromWindow(dock.Tray, MONITOR_DEFAULTTONEAREST);
        return monitor != 0 && monitor == MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST);
    }

    // Use the painted cover, not the larger rectangle reserved for expansion.
    // A transparent or absent cover is not evidence of missing content.
    private ShellHit ReadShellHit(Dock dock) => SampleShellHit(dock, MediaControl.GetQuickLaunchAnchor(),
        TaskBarMediaControl.GetScreenBounds(MediaControl), static point =>
        {
            var hit = WindowFromPoint(point);
            return hit == 0 ? 0 : GetAncestor(hit, GA_ROOT);
        });

    internal static ShellHit SampleShellHit(Dock dock, TrayIconBounds cover, TrayIconBounds body, Func<POINT, nint> root)
    {
        if (body.Right <= body.Left || body.Bottom <= body.Top) return ShellHit.Unknown;
        if (cover.Right > cover.Left && cover.Bottom > cover.Top)
        {
            var point = new POINT { X = cover.Left + (cover.Right - cover.Left) / 2,
                Y = cover.Top + (cover.Bottom - cover.Top) / 2 };
            if (body.Contains(point.X, point.Y))
            {
                nint h = root(point);
                if (h == dock.Child) return ShellHit.Capsule;
                if (h == dock.Tray) return ShellHit.Tray;
                if (h != 0) return ShellHit.Other;
            }
        }
        // Text-only layouts can have transparent pixels between glyphs. Do not
        // restart a repair solely because those points hit the taskbar.
        bool other = false;
        foreach (var point in TaskbarClickDiagnostic.Samples(body).Take(9))
        {
            nint h = root(point);
            if (h == dock.Child) return ShellHit.Capsule;
            other |= h != 0 && h != dock.Tray;
        }
        return other ? ShellHit.Other : ShellHit.Unknown;
    }

    private static string ForegroundRole(Dock dock)
    {
        var foreground = GetForegroundWindow();
        if (foreground == dock.Tray) return "Tray";
        if (foreground == 0 || GetWindowThreadProcessId(foreground, out int pid) == 0) return "Unknown";
        if (pid == Environment.ProcessId) return "Melos";
        Span<char> buffer = stackalloc char[256];
        int length = ReadWindowClassName(foreground, buffer, buffer.Length);
        if (length <= 0) return "Unknown";
        string name = new(buffer[..length]);
        if (name is "Progman" or "WorkerW") return "Desktop";
        return DisplayMonitorService.IsShellSurface(name, pid) ? "Shell" : "Other";
    }

    private void ReportShellSurface(Dock dock, string stage, bool ordered, bool clipped, ShellHit hit)
    {
        if (!_verifyAfterRecovery && stage == "check" && ordered && clipped && hit != ShellHit.Tray) return;
        long elapsed = Environment.TickCount64 - (stage == "waiting" ? _enteredShellAt : _shellCheckStartedAt);
        // Fixed vocabulary only. No window handles, coordinates, titles or process names.
        AppLogService.Current?.Info("Taskbar", $"Dock surface: {stage} band={TaskbarDockService.ObservedBand(dock.Tray)} " +
            $"ms={Math.Clamp(elapsed, 0, 99999)} cycles={_returnCount} order={ordered} clip={clipped} hit={hit} " +
            $"fg={ForegroundRole(dock)} trayTop={TaskbarDockService.IsTopmost(dock.Tray)} childTop={TaskbarDockService.IsTopmost(dock.Child)}");
    }

    // Called only by dispatched repairs or a real placement pass, never from
    // WinEvent, the size getter or CompositionTarget.Rendering.
    private bool HoldForSystemMenu(Dock dock)
    {
        if (_fullscreenCoversTaskbar || !dock.IsCurrent)
        {
            if (_menuFrame != null || _shellBand.Holds(dock)) ResetShellWatch();
            return false;
        }
        if (_shellBand.TakeHide(dock) is { } hint)
        {
            // Measure callback receipt separately from the first subsequent band read.
            AppLogService.Current?.Info("Taskbar", $"Dock hide: {hint.Kind} ms={Math.Clamp(hint.At - _enteredShellAt, 0, 99999)} " +
                $"checkMs={Math.Clamp(Environment.TickCount64 - hint.At, 0, 99999)} band={TaskbarDockService.ObservedBand(dock.Tray)}");
        }
        var change = _shellBand.Observe(dock, TaskbarDockService.IsTrayElevatedBand(dock.Tray, dock.Child));
        if (change == BandChange.None) return false;
        if (change == BandChange.Returned || change == BandChange.Entered)
        {
            if (change == BandChange.Returned && _coveredCrop is { } prior && _lastStableSafeRange != null &&
                TryReadFrame(dock, out var current) && current == prior &&
                TaskbarDockService.ObservedBand(dock.Tray) == 1 && TaskbarDockService.ObservedBand(dock.Child) == 1)
                _pendingRangeProbe.ExcludeCoveredInterval(_enteredShellAt, Environment.TickCount64);
            StopMenuPlayback();
            _delivery.Reset();
            _coveredCrop = null;
        }
        if (change == BandChange.Entered)
        {
            _menuOpening++;
            _enteredShellAt = Environment.TickCount64;
            _waitingReport = 0;
            AppLogService.Current?.Info("Taskbar", "Dock band: held");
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
        if (change != BandChange.Returned)
        {
            // BUG-1456/1457: the original stays put. An elevated tray may show
            // its exact crop, never an adjacent popup or a relocated input surface.
            TryShowMenuFrame(dock);
            if (change == BandChange.Entered)
            {
                var hit = IsVisible && _lastAppliedPaintRegion is { HasRect: true } active &&
                    active.WindowHandle == dock.Child ? ReadShellHit(dock) : ShellHit.Unknown;
                AppLogService.Current?.Info("Taskbar",
                    $"Dock menu: band={TaskbarDockService.ObservedBand(dock.Tray)} hit={hit} preview=InPlace");
            }
            // Use existing checks only. A long-open menu gets at most three
            // samples, even when the user keeps switching foreground windows.
            long held = Environment.TickCount64 - _enteredShellAt;
            int step = held switch { >= 6_000 => 3, >= 3_000 => 2, >= 1_000 => 1, _ => 0 };
            if (step > _waitingReport)
            {
                _waitingReport = step;
                bool clip = _lastAppliedPaintRegion is { HasRect: true } region && region.WindowHandle == dock.Child &&
                    MatchesNativePaintRegion(region);
                ReportShellSurface(dock, "waiting", false, clip, clip && IsVisible ? ReadShellHit(dock) : ShellHit.Unknown);
            }
            return true;
        }
        _returnCount = _returnCount % 999 + 1;
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        string stage = pid == Environment.ProcessId ? "returnedInMelos" : "returned";
        AppLogService.Current?.Info("Taskbar", $"Dock band: {stage} ms={Math.Clamp(Environment.TickCount64 - _enteredShellAt, 0, 99999)}");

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
