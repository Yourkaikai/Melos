// Monitor enumeration, ported from FluentFlyout
// (https://github.com/ManualDinosaur/FluentFlyout, GPL-3.0-or-later).
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Interop;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Utils;

/// <summary>
/// 枚举显示器、工作区和有效 DPI 信息。
/// Enumerates displays, work areas, and effective DPI information.
/// </summary>
public static class MonitorUtil
{
    /// <summary>
    /// 表示单个显示器的屏幕、工作区和设备信息。
    /// Describes one display's screen, work-area, and device information.
    /// </summary>
    public struct MonitorInfo
    {
        public Rect monitorArea;
        public Rect workArea;
        public bool isPrimary;
        public uint dpiX;
        public uint dpiY;
        public string deviceId;
        public string deviceName;
    }

    public static MonitorInfo GetSelectedMonitor(int index = 0)
    {
        var monitors = GetMonitors();
        if (monitors.Count == 0)
            return default;
        return monitors[Math.Clamp(index, 0, monitors.Count - 1)];
    }

    private static MonitorInfo GetMonitorInfoInternal(IntPtr hMonitor)
    {
        var info = new MONITORINFOEX();
        info.cbSize = Marshal.SizeOf<MONITORINFOEX>();

        if (GetMonitorInfo(hMonitor, ref info))
        {
            var newInfo = new MonitorInfo
            {
                monitorArea = new Rect(info.rcMonitor.Left, info.rcMonitor.Top,
                    info.rcMonitor.Right - info.rcMonitor.Left, info.rcMonitor.Bottom - info.rcMonitor.Top),
                workArea = new Rect(info.rcWork.Left, info.rcWork.Top,
                    info.rcWork.Right - info.rcWork.Left, info.rcWork.Bottom - info.rcWork.Top),
                isPrimary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                deviceId = info.szDevice,
                deviceName = GetMonitorFriendlyName(info.szDevice)
            };

            if (GetDpiForMonitor(hMonitor, MonitorDpiType.MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == S_OK)
            {
                newInfo.dpiX = dpiX;
                newInfo.dpiY = dpiY;
            }
            else
            {
                newInfo.dpiX = 96;
                newInfo.dpiY = 96;
            }

            return newInfo;
        }

        return new MonitorInfo(); // defaults: empty rects/strings
    }

    public static MonitorInfo GetMonitor(IntPtr hwnd, MonitorFromWindowFlags flag = MonitorFromWindowFlags.DEFAULTTONEAREST)
    {
        var hMonitor = MonitorFromWindow(hwnd, (int)flag);
        return GetMonitorInfoInternal(hMonitor);
    }

    internal static MonitorInfo GetMonitorAt(POINT point) =>
        GetMonitorInfoInternal(MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST));

    public static IReadOnlyList<MonitorInfo> GetMonitors() => GetMonitors(includeDisplayNames: false);

    // The settings snapshot needs CCD names. Drag and layout paths only need geometry.
    internal static IReadOnlyList<MonitorInfo> GetMonitors(bool includeDisplayNames)
    {
        List<MonitorInfo> result = [];

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (hMonitor, _, ref _, _) =>
            {
                var found = GetMonitorInfoInternal(hMonitor);
                if (!string.IsNullOrWhiteSpace(found.deviceId) && found.monitorArea.Width > 0 && found.monitorArea.Height > 0 &&
                    found.workArea.Width > 0 && found.workArea.Height > 0 && found.dpiX > 0 && found.dpiY > 0)
                    result.Add(found);
                return true;
            },
            IntPtr.Zero);

        if (includeDisplayNames && result.Count > 0)
        {
            var names = ActiveDisplayNames();
            for (int i = 0; i < result.Count; i++)
            {
                var monitor = result[i];
                if (names.TryGetValue(monitor.deviceId, out var name))
                {
                    monitor.deviceName = name;
                    result[i] = monitor;
                }
            }
        }
        return result
            .OrderByDescending(m => m.isPrimary)
            .ThenBy(m => m.monitorArea.Left)
            .ToList();
    }

    private static string GetMonitorFriendlyName(string deviceId)
    {
        var displayDevice = new DISPLAY_DEVICE
        {
            cb = Marshal.SizeOf<DISPLAY_DEVICE>()
        };

        for (uint i = 0; EnumDisplayDevices(deviceId, i, ref displayDevice, 0); i++)
        {
            if ((displayDevice.StateFlags & DisplayDeviceStateFlags.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0) continue;
            string label = displayDevice.DeviceString.Trim();
            if (label.Length > 0 && !label.Contains("Generic", StringComparison.OrdinalIgnoreCase)) return label;
        }
        return deviceId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterId { public uint Low; public int High; }

    // DISPLAYCONFIG_PATH_INFO contains a 20 byte source and a 48 byte target.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct DisplayPath
    {
        [FieldOffset(0)] public AdapterId SourceAdapter;
        [FieldOffset(8)] public uint Source;
        [FieldOffset(20)] public AdapterId TargetAdapter;
        [FieldOffset(28)] public uint Target;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DisplayMode { public uint Type; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayHeader { public uint Type, Size; public AdapterId Adapter; public uint Id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public DisplayHeader Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public DisplayHeader Header;
        public uint Flags, Technology;
        public ushort Manufacturer, Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? Path;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DisplayPath[] paths,
        ref uint modeCount, [Out] DisplayMode[] modes, nint topology);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int GetSourceName(ref SourceName source);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int GetTargetName(ref TargetName target);

    internal static Dictionary<string, string> ActiveDisplayNames()
    {
        const uint activePaths = 2;
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (GetDisplayConfigBufferSizes(activePaths, out var pathCount, out var modeCount) != 0) return names;
        var paths = new DisplayPath[pathCount];
        if (QueryDisplayConfig(activePaths, ref pathCount, paths, ref modeCount, new DisplayMode[modeCount], 0) != 0) return names;
        for (int i = 0; i < pathCount; i++)
        {
            var path = paths[i];
            var source = new SourceName { Header = new() { Type = 1, Size = (uint)Marshal.SizeOf<SourceName>(),
                Adapter = path.SourceAdapter, Id = path.Source } };
            var target = new TargetName { Header = new() { Type = 2, Size = (uint)Marshal.SizeOf<TargetName>(),
                Adapter = path.TargetAdapter, Id = path.Target } };
            if (GetSourceName(ref source) == 0 && GetTargetName(ref target) == 0 &&
                !string.IsNullOrWhiteSpace(source.Device) && !string.IsNullOrWhiteSpace(target.FriendlyName))
                names.TryAdd(source.Device, target.FriendlyName.Trim());
        }
        return names;
    }
}
