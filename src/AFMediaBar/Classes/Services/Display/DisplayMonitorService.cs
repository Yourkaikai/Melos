using System.Runtime.InteropServices;
using System.Text;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 基于 Win32 的显示器目录和前台窗口目标解析器。
/// Win32-backed display catalog and foreground-window target resolver.
/// </summary>
public sealed class DisplayMonitorService : IDisplayMonitorService
{
    private readonly object _gate = new();
    private IReadOnlyList<DisplayMonitorInfo> _monitors = Array.Empty<DisplayMonitorInfo>();

    /// <inheritdoc />
    public event EventHandler? MonitorsChanged;

    /// <inheritdoc />
    public IReadOnlyList<DisplayMonitorInfo> GetMonitors()
    {
        lock (_gate)
        {
            if (_monitors.Count > 0)
                return _monitors;
        }

        Refresh();
        lock (_gate)
        {
            return _monitors;
        }
    }

    /// <inheritdoc />
    public void Refresh()
    {
        DisplayMonitorInfo[] next;
        try
        {
            next = MonitorUtil.GetMonitors(includeDisplayNames: true)
                .Where(IsValid)
                .Select(ToSnapshot)
                .ToArray();
        }
        catch (Exception exception)
        {
            ServiceFailureLog.Report("DisplayMonitorService", exception);
            return;
        }

        var changed = false;
        lock (_gate)
        {
            if (!_monitors.SequenceEqual(next))
            {
                _monitors = next;
                changed = true;
            }
        }

        if (changed)
            MonitorsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public DisplayMonitorInfo? ResolveFixedMonitor(string? deviceId) =>
        DisplayTargetPolicy.ResolveFixed(GetMonitors(), deviceId);

    /// <inheritdoc />
    public DisplayMonitorInfo? ResolveNotificationMonitor(NotificationTargetMode mode, string? fixedDeviceId)
    {
        string? foregroundDeviceId = null;
        if (mode == NotificationTargetMode.ForegroundWindow)
        {
            try
            {
                var foreground = NativeMethods.GetForegroundWindow();
                if (foreground != IntPtr.Zero)
                {
                    var monitor = MonitorUtil.GetMonitor(foreground);
                    if (IsValid(monitor))
                        foregroundDeviceId = monitor.deviceId;
                }
            }
            catch (Exception exception)
            {
                ServiceFailureLog.Report("DisplayMonitorService", exception);
            }
        }

        return DisplayTargetPolicy.ResolveNotification(
            GetMonitors(),
            mode,
            fixedDeviceId,
            foregroundDeviceId);
    }

    /// <inheritdoc />
    public bool IsForegroundWindowFullscreen()
    {
        try
        {
            bool exclusive = NativeMethods.SHQueryUserNotificationState(out var state) == 0 &&
                state == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN;
            var foreground = NativeMethods.GetForegroundWindow();
            if (foreground == IntPtr.Zero) return exclusive;
            if (!IsVisibleOnDesktop(foreground) || NativeMethods.IsIconic(foreground))
                return false;

            NativeMethods.GetWindowThreadProcessId(foreground, out var processId);
            if (processId == Environment.ProcessId || processId == 0)
                return false;

            var className = new StringBuilder(128);
            NativeMethods.GetClassName(foreground, className, className.Capacity);
            if (FullscreenSuspensionPolicy.IsShellClassName(className.ToString()))
                return false;

            if (exclusive) return !IsShellSurface(className.ToString(), processId);
            var monitor = MonitorFromWindow(foreground, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (monitor == 0 || !GetMonitorInfo(monitor, ref info)) return false;

            NativeMethods.RECT bounds;
            if (NativeMethods.DwmGetWindowAttribute(
                    foreground,
                    NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                    out bounds,
                    Marshal.SizeOf<NativeMethods.RECT>()) != NativeMethods.S_OK &&
                !NativeMethods.GetWindowRect(foreground, out bounds))
            {
                return false;
            }

            int style = NativeMethods.GetWindowLong(foreground, GWL_STYLE);
            int exStyle = NativeMethods.GetWindowLong(foreground, GWL_EXSTYLE);
            return (exStyle & WS_EX_TRANSPARENT) == 0 &&
                ((exStyle & 0x80) == 0 && CoversDisplay(foreground, style, bounds, info) ||
                 (style & WS_POPUP) != 0 && TryGetFullscreenOwner(foreground, processId, monitor, info, out _, out _)) &&
                !IsShellSurface(className.ToString(), processId);
        }
        catch (Exception exception)
        {
            ServiceFailureLog.Report("DisplayMonitorService", exception);
            return false;
        }
    }

    // A cloaked window keeps WS_VISIBLE and its old fullscreen bounds.
    internal static bool IsVisibleOnDesktop(nint hwnd) =>
        hwnd != 0 && IsWindowVisible(hwnd) && !TaskbarOccupiedAreaProbe.IsWindowCloaked(hwnd);

    internal static bool TryGetFullscreenOwner(nint popup, int processId, nint monitor, MONITORINFOEX info,
        out nint owner, out uint thread) =>
        TryGetFullscreenOwner(popup, processId, monitor, info, out owner, out thread, out _);

    internal static bool TryGetFullscreenOwner(nint popup, int processId, nint monitor, MONITORINFOEX info,
        out nint owner, out uint thread, out Rect ownerContent)
    {
        ownerContent = Rect.Empty;
        const uint rootOwner = 3; // GA_ROOTOWNER
        owner = GetAncestor(popup, rootOwner);
        thread = 0;
        if (owner == 0 || owner == popup) return false;
        thread = GetWindowThreadProcessId(owner, out int ownerPid);
        if (thread == 0 || !FullscreenSuspensionPolicy.CanUseFullscreenOwner(processId, ownerPid,
            GetWindowLong(owner, GWL_EXSTYLE), IsVisibleOnDesktop(owner), IsIconic(owner),
            MonitorFromWindow(owner, MONITOR_DEFAULTTONEAREST) == monitor) ||
            !GetWindowRect(owner, out var bounds) ||
            !DisplayMonitorService.CoversDisplay(owner, GetWindowLong(owner, GWL_STYLE), bounds, info, out var client))
            return false;
        var name = new System.Text.StringBuilder(256);
        if (GetClassName(owner, name, name.Capacity) <= 0 || DisplayMonitorService.IsShellSurface(name.ToString(), ownerPid))
            return false;
        ownerContent = FullscreenSuspensionPolicy.ContentBounds(Physical(bounds), client);
        return true;
    }

    // Resolve only plausible fullscreen candidates. No UI Automation, title matching or persistent PID cache.
    [DllImport("user32.dll", EntryPoint = "GetClientRect")]
    private static extern bool ReadClient(nint hwnd, out NativeMethods.RECT client);

    [DllImport("user32.dll", EntryPoint = "MapWindowPoints", SetLastError = true)]
    private static extern int MapClient(nint from, nint to, ref NativeMethods.RECT rect, uint count);

    private static Rect Physical(NativeMethods.RECT bounds) => new(bounds.Left, bounds.Top,
        Math.Max(0, bounds.Right - bounds.Left), Math.Max(0, bounds.Bottom - bounds.Top));

    internal static bool CoversDisplay(nint hwnd, int style, NativeMethods.RECT window, NativeMethods.MONITORINFOEX info) =>
        CoversDisplay(hwnd, style, window, info, out _);

    internal static bool CoversDisplay(nint hwnd, int style, NativeMethods.RECT window, NativeMethods.MONITORINFOEX info,
        out Rect client)
    {
        var frame = Physical(window);
        var monitor = Physical(info.rcMonitor);
        var workArea = Physical(info.rcWork);
        bool caption = (style & 0x00C00000) == 0x00C00000;
        client = Rect.Empty;
        if (caption && ForegroundFullscreenPolicy.IsFullscreen(frame, monitor) &&
            ReadClient(hwnd, out var area) && (MapClient(hwnd, 0, ref area, 2) != 0 || Marshal.GetLastPInvokeError() == 0))
            client = Physical(area);
        if (!FullscreenSuspensionPolicy.CoversDisplay(frame, client, monitor, workArea,
            caption, (style & 0x01000000) != 0)) return false;

        // BUG-1381: only a stable, explicit clip entirely inside the work area
        // disproves coverage. DWM frame bounds need not be the region's origin.
        return ForegroundFullscreenPolicy.IsFullscreen(workArea, monitor) ||
            !GetWindowRect(hwnd, out var outer) ||
            !TryReadWindowClip(hwnd, outer, out var clip, out _) ||
            !workArea.Contains(Physical(clip));
    }

    // Regions use window-local pixels. A changing, empty or mirrored region
    // must never authorize crossing a foreground surface.
    internal static bool TryReadWindowClip(nint hwnd, NativeMethods.RECT outer, out NativeMethods.RECT clip,
        out bool hasRegion)
    {
        clip = default;
        const int layoutRtl = 0x00400000;
        int shape = GetWindowRgnBox(hwnd, out var box);
        hasRegion = shape != 0;
        if (shape is not (2 or 3) || (GetWindowLong(hwnd, GWL_EXSTYLE) & layoutRtl) != 0 ||
            box.Left < 0 || box.Top < 0 || box.Right <= box.Left || box.Bottom <= box.Top ||
            box.Right > (long)outer.Right - outer.Left || box.Bottom > (long)outer.Bottom - outer.Top ||
            GetWindowRgnBox(hwnd, out var check) != shape || !box.Equals(check) ||
            !GetWindowRect(hwnd, out var current) || !outer.Equals(current))
            return false;
        clip = new NativeMethods.RECT { Left = outer.Left + box.Left, Right = outer.Left + box.Right,
            Top = outer.Top + box.Top, Bottom = outer.Top + box.Bottom };
        return true;
    }

    internal static bool IsShellSurface(string windowClass, int processId) =>
        IsShellSurface(windowClass, processId, out _);

    internal static bool IsShellSurface(string windowClass, int processId, out string? processName)
    {
        processName = processId > 0 && processId != Environment.ProcessId
            ? TaskbarOccupiedAreaProbe.ReadProcessName(processId) : null;
        return FullscreenSuspensionPolicy.IsShellSurface(windowClass, processName);
    }

    private static bool IsValid(MonitorUtil.MonitorInfo monitor) =>
        !string.IsNullOrWhiteSpace(monitor.deviceId) &&
        monitor.monitorArea.Width > 0 && monitor.monitorArea.Height > 0;

    private static DisplayMonitorInfo ToSnapshot(MonitorUtil.MonitorInfo monitor) => new(
        monitor.deviceId,
        string.IsNullOrWhiteSpace(monitor.deviceName) ? monitor.deviceId : monitor.deviceName,
        monitor.isPrimary,
        monitor.monitorArea,
        monitor.workArea,
        monitor.dpiX == 0 ? 96u : monitor.dpiX,
        monitor.dpiY == 0 ? 96u : monitor.dpiY);
}
