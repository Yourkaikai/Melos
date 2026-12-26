using System.Runtime.InteropServices;
using System.Text;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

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
            next = MonitorUtil.GetMonitors()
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
            var foreground = NativeMethods.GetForegroundWindow();
            if (foreground == IntPtr.Zero || !NativeMethods.IsWindowVisible(foreground) || NativeMethods.IsIconic(foreground))
                return false;

            NativeMethods.GetWindowThreadProcessId(foreground, out var processId);
            if (processId == Environment.ProcessId || processId == 0)
                return false;

            var className = new StringBuilder(128);
            NativeMethods.GetClassName(foreground, className, className.Capacity);
            if (FullscreenSuspensionPolicy.IsShellClassName(className.ToString()))
                return false;

            var monitor = MonitorUtil.GetMonitor(foreground);
            if (!IsValid(monitor))
                return false;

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

            var windowBounds = new Rect(
                bounds.Left,
                bounds.Top,
                bounds.Right - bounds.Left,
                bounds.Bottom - bounds.Top);
            int style = NativeMethods.GetWindowLong(foreground, -16);
            int exStyle = NativeMethods.GetWindowLong(foreground, -20);
            return (exStyle & (0x80 | NativeMethods.WS_EX_TRANSPARENT)) == 0 &&
                CoversDisplay(foreground, style, windowBounds, monitor.monitorArea, monitor.workArea) &&
                !IsShellSurface(className.ToString(), processId);
        }
        catch (Exception exception)
        {
            ServiceFailureLog.Report("DisplayMonitorService", exception);
            return false;
        }
    }

    // Resolve only plausible fullscreen candidates. No UI Automation, title matching or persistent PID cache.
    [DllImport("user32.dll", EntryPoint = "GetClientRect")]
    private static extern bool ReadClient(nint hwnd, out NativeMethods.RECT client);

    [DllImport("user32.dll", EntryPoint = "MapWindowPoints", SetLastError = true)]
    private static extern int MapClient(nint from, nint to, ref NativeMethods.RECT rect, uint count);

    private static Rect Physical(NativeMethods.RECT bounds) => new(bounds.Left, bounds.Top,
        Math.Max(0, bounds.Right - bounds.Left), Math.Max(0, bounds.Bottom - bounds.Top));

    internal static bool CoversDisplay(nint hwnd, int style, NativeMethods.RECT window, NativeMethods.MONITORINFOEX info) =>
        CoversDisplay(hwnd, style, Physical(window), Physical(info.rcMonitor), Physical(info.rcWork));

    private static bool CoversDisplay(nint hwnd, int style, Rect frame, Rect monitor, Rect workArea)
    {
        bool caption = (style & 0x00C00000) == 0x00C00000;
        var client = Rect.Empty;
        if (caption && ForegroundFullscreenPolicy.IsFullscreen(frame, monitor) &&
            ReadClient(hwnd, out var area) && (MapClient(hwnd, 0, ref area, 2) != 0 || Marshal.GetLastPInvokeError() == 0))
            client = Physical(area);
        return FullscreenSuspensionPolicy.CoversDisplay(frame, client, monitor, workArea,
            caption, (style & 0x01000000) != 0);
    }

    internal static bool IsShellSurface(string windowClass, int processId) =>
        FullscreenSuspensionPolicy.IsShellSurface(windowClass,
            processId > 0 && processId != Environment.ProcessId ? TaskbarOccupiedAreaProbe.ReadProcessName(processId) : null);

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
