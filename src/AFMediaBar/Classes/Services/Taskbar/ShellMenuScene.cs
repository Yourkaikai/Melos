using System.IO;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Models;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>仅在系统菜单挡住任务栏时取本屏边界。 / Reads same-monitor geometry for a covered dock.</summary>
internal sealed class ShellMenuScene(TrayIconBounds monitor, TrayIconBounds work)
{
    private readonly List<TrayIconBounds> _obstacles = [];
    private bool _hasMenu;

    internal TrayIconBounds? Locate(TrayIconBounds tray, TrayIconBounds painted, TaskbarEdge edge, int gap) =>
        _hasMenu ? ShellCapsulePlacement.Find(monitor, work, tray, painted, edge, gap, _obstacles) : null;

    internal bool HasMenu => _hasMenu;

    // The panel can disappear before the tray goes back to the desktop band.
    // Never invent a position without a panel. Only an existing unobstructed view can stay.
    internal bool CanKeep(TrayIconBounds slot, int gap)
    {
        if (_hasMenu || slot.Left >= slot.Right || slot.Top >= slot.Bottom ||
            slot.Left < Math.Max(work.Left, monitor.Left) || slot.Right > Math.Min(work.Right, monitor.Right) ||
            slot.Top < Math.Max(work.Top, monitor.Top) || slot.Bottom > Math.Min(work.Bottom, monitor.Bottom)) return false;
        foreach (var item in _obstacles)
        {
            if ((long)item.Right + gap > slot.Left && (long)item.Left - gap < slot.Right &&
                (long)item.Bottom + gap > slot.Top && (long)item.Top - gap < slot.Bottom) return false;
        }
        return true;
    }

    private static readonly string[] PanelClasses =
        ["XamlExplorerHostIslandWindow", "ControlCenterWindow", "Windows.UI.Core.CoreWindow"];

    internal static bool IsMenuOwner(string? process, string windowClass, bool raised = true)
    {
        if (!TaskbarOverlayOwnerPolicy.IsShellOwned(process) ||
            windowClass is "" or "tooltips_class32" or "#32768" or "WorkerW" or "Progman") return false;
        // Explorer also owns ordinary folders, full-screen file browsers and the desktop.
        return (raised && !string.Equals(Path.GetFileNameWithoutExtension(process), "explorer", StringComparison.OrdinalIgnoreCase)) ||
            Array.IndexOf(PanelClasses, windowClass) >= 0;
    }

    internal bool Include(TrayIconBounds bounds, bool menu)
    {
        if (bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top ||
            bounds.Left >= monitor.Right || bounds.Right <= monitor.Left ||
            bounds.Top >= monitor.Bottom || bounds.Bottom <= monitor.Top) return false;
        _hasMenu |= menu;
        _obstacles.Add(bounds);
        return true;
    }

    internal static TrayIconBounds Bounds(RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    internal static ShellMenuScene? Read(TaskbarDockService.DockBinding dock, nint preview, nint covering = 0)
    {
        var screen = MonitorFromWindow(dock.Tray, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (screen == 0 || !GetMonitorInfo(screen, ref info)) return null;
        var scene = new ShellMenuScene(Bounds(info.rcMonitor), Bounds(info.rcWork));
        var foreground = GetForegroundWindow();
        var owners = new Dictionary<int, string?>();
        bool confirmed = covering == 0;
        var inspected = new HashSet<nint>();
        void Inspect(nint window)
        {
            if (window == 0 || window == dock.Tray || window == dock.Child || window == preview ||
                !IsWindowVisible(window) || IsIconic(window) || !inspected.Add(window) || !GetWindowRect(window, out var bounds) ||
                bounds.Right <= info.rcMonitor.Left || bounds.Left >= info.rcMonitor.Right ||
                bounds.Bottom <= info.rcMonitor.Top || bounds.Top >= info.rcMonitor.Bottom) return;

            // The control centre need not take focus. A tray band alone is not proof of
            // a menu: also require a visible Start, Search or Shell panel on this screen.
            bool above = TaskbarDockService.ObservedBand(window) is not (0 or 1);
            bool floating = TaskbarDockService.IsTopmost(window);
            bool raised = above || floating || window == foreground;
            Span<char> type = stackalloc char[96];
            int length = ReadWindowClassName(window, type, type.Length);
            string nameOfClass = length > 0 ? new string(type[..length]) : "";
            if ((!raised && Array.IndexOf(PanelClasses, nameOfClass) < 0) || !DisplayMonitorService.IsVisibleOnDesktop(window) ||
                GetWindowThreadProcessId(window, out int pid) == 0) return;

            bool menu = false;
            if (pid != Environment.ProcessId)
            {
                if (!owners.TryGetValue(pid, out var name))
                    owners[pid] = name = TaskbarOccupiedAreaProbe.ReadProcessName(pid);
                menu = IsMenuOwner(name, nameOfClass, raised) && MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST) == screen;
            }
            if (!menu && !above && !floating) return;
            if (!menu && (GetWindowLong(window, GWL_EXSTYLE) & WS_EX_TRANSPARENT) != 0) return;
            if (DisplayMonitorService.TryReadWindowClip(window, bounds, out var clip, out bool hasClip))
                bounds = clip;
            else if (hasClip && GetWindowRgnBox(window, out _) == 1)
                return; // fully clipped animation frame
            else if (!hasClip && DwmGetWindowAttribute(window, DWMWA_EXTENDED_FRAME_BOUNDS,
                         out var visible, Marshal.SizeOf<RECT>()) == 0 &&
                     visible.Right > visible.Left && visible.Bottom > visible.Top)
                bounds = visible;
            if (scene.Include(Bounds(bounds), menu) && menu && window == covering) confirmed = true;
        }

        // The foreground can be a packaged window omitted from desktop enumeration.
        Inspect(foreground);
        Inspect(covering);
        if (!EnumWindows((window, _) =>
        {
            if (window != foreground) Inspect(window);
            return true;
        }, 0)) return null;
        if (!confirmed) return null;
        // The outgoing panel can still be visible when a non-activating one
        // opens. EnumWindows can omit the new packaged window in that case.
        foreach (string panelClass in PanelClasses)
        {
            nint previous = 0;
            for (int i = 0; i < 32; i++)
            {
                nint next = FindWindowEx(0, previous, panelClass, null);
                if (next == 0 || next == previous) break;
                Inspect(next);
                previous = next;
            }
        }
        return scene;
    }
}
