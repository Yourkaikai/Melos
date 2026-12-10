// Taskbar docking engine, ported from FluentFlyout
// (https://github.com/ManualDinosaur/FluentFlyout, GPL-3.0-or-later).
using System.Runtime.InteropServices;
using System.Text;
using AFMediaBar.Classes.Utils;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 任务栏停靠服务：将媒体栏窗口嵌入到 Windows Explorer 任务栏中。
/// Taskbar docking service: embeds the media bar window into the Windows Explorer taskbar.
///
/// 职责 Responsibilities:
/// 1. 定位指定监视器的任务栏窗口（主任务栏或副任务栏）
///    Locate taskbar window on specified monitor (main or secondary)
/// 2. 将媒体栏窗口设置为任务栏的子窗口（停靠）
///    Set media bar window as child of taskbar (docking)
/// 3. 计算并应用媒体栏在任务栏中的位置和大小
///    Calculate and apply media bar position and size within taskbar
/// 4. 应用输入区域（点击穿透），使任务栏其他部分仍可交互
///    Apply input region (click-through) so rest of taskbar remains interactive
///
/// 算法 Algorithm:
/// 1. GetSelectedTaskbarHandle: 根据显示器设备标识查找对应的任务栏 HWND
///    Find taskbar HWND for the specified monitor device identifier
/// 2. DockWindow: 修改窗口样式为 WS_CHILD，并设置父窗口为任务栏
///    Change window style to WS_CHILD and set parent to taskbar
/// 3. SetWindowPosition: 计算物理像素位置并调用 SetWindowPos
///    Calculate physical pixel position and call SetWindowPos
/// 4. ApplyInputRegion: 创建 GDI 区域并通过 SetWindowRgn 限制输入区域
///    Create GDI region and restrict input area via SetWindowRgn
///
/// ⚠️ 注意 Note:
/// 此服务移植自 FluentFlyout (GPL-3.0-or-later)，包含复杂的 Win32 API 调用和多监视器处理。
/// This service is ported from FluentFlyout (GPL-3.0-or-later), contains complex Win32 API calls and multi-monitor handling.
/// </summary>
public class TaskbarDockService : ITaskbarDockService
{
    private const uint WM_NULL = 0x0000;
    private const uint SMTO_BLOCK = 0x0001;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint ExplorerResponsiveTimeoutMs = 120;
    private const int WS_EX_NOPARENTNOTIFY = 0x00000004;

    private readonly IDisplayMonitorService _displayMonitorService;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, [MarshalAs(UnmanagedType.Bool)] bool bErase);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        IntPtr lParam,
        uint flags,
        uint timeout,
        out UIntPtr result);

    private static bool IsTargetWindowResponsive(IntPtr handle) =>
        handle != IntPtr.Zero &&
        IsWindow(handle) &&
        SendMessageTimeout(
            handle,
            WM_NULL,
            UIntPtr.Zero,
            IntPtr.Zero,
            SMTO_ABORTIFHUNG | SMTO_BLOCK,
            ExplorerResponsiveTimeoutMs,
            out _) != IntPtr.Zero;

    /// <summary>创建使用共享显示器目录的任务栏停靠服务。 / Creates a taskbar docking service using the shared display catalog.</summary>
    public TaskbarDockService(IDisplayMonitorService displayMonitorService)
    {
        _displayMonitorService = displayMonitorService;
    }

    /// <summary>
    /// 获取选定监视器上的任务栏句柄（主任务栏或副任务栏）。
    /// Get taskbar handle on selected monitor (main or secondary taskbar).
    ///
    /// 算法 Algorithm:
    /// 1. 获取监视器列表，按设备标识匹配并应用回退
    ///    Get the monitor list, match by device identifier, and apply fallback
    /// 2. 检查主任务栏是否在目标监视器上
    ///    Check if main taskbar is on target monitor
    /// 3. 单监视器：直接返回主任务栏
    ///    Single monitor: return main taskbar directly
    /// 4. 双监视器：查找 Shell_SecondaryTrayWnd
    ///    Dual monitor: find Shell_SecondaryTrayWnd
    /// 5. 多监视器：枚举所有窗口查找匹配的副任务栏
    ///    Multi-monitor: enumerate all windows to find matching secondary taskbar
    /// </summary>
    public IntPtr GetSelectedTaskbarHandle(string? selectedMonitorDeviceId, out bool isMainTaskbarSelected)
    {
        var monitors = _displayMonitorService.GetMonitors();
        var selectedMonitor = DisplayTargetPolicy.ResolveFixed(monitors, selectedMonitorDeviceId);
        isMainTaskbarSelected = true;

        // 获取主任务栏并检查是否在选定的监视器上
        // Get the main taskbar and check if it is on the selected monitor.
        var mainHwnd = FindWindow("Shell_TrayWnd", null);
        if (selectedMonitor is null)
            return mainHwnd;

        if (mainHwnd != IntPtr.Zero && string.Equals(
                MonitorUtil.GetMonitor(mainHwnd).deviceId,
                selectedMonitor.DeviceId,
                StringComparison.OrdinalIgnoreCase))
            return mainHwnd;

        if (monitors.Count == 1)
            return mainHwnd;

        isMainTaskbarSelected = false;
        if (monitors.Count == 2)
        {
            var hwnd = FindWindow("Shell_SecondaryTrayWnd", null);
            if (hwnd != IntPtr.Zero && string.Equals(
                    MonitorUtil.GetMonitor(hwnd).deviceId,
                    selectedMonitor.DeviceId,
                    StringComparison.OrdinalIgnoreCase))
                return hwnd;

            isMainTaskbarSelected = true;
            return mainHwnd;
        }

        // 多于两个监视器：枚举所有窗口以查找属于选定监视器的 Shell_SecondaryTrayWnd
        // More than two monitors: enumerate all windows to find the Shell_SecondaryTrayWnd
        // that belongs to the selected monitor.

        IntPtr secondHwnd = IntPtr.Zero;
        StringBuilder className = new(256); // 256 是最大类名长度 256 is the maximum class name length
        IntPtr CheckWindowClass(IntPtr wnd)
        {
            GetClassName(wnd, className, className.Capacity);
            if (className.ToString() == "Shell_SecondaryTrayWnd" &&
                string.Equals(
                    MonitorUtil.GetMonitor(wnd).deviceId,
                    selectedMonitor.DeviceId,
                    StringComparison.OrdinalIgnoreCase))
            {
                return wnd;
            }
            return IntPtr.Zero;
        }

        // 在主任务栏线程中创建的窗口是常见情况且查找速度很快
        // Windows created in the main taskbar's thread are the common case and very fast to find.
        // 在罕见情况下 Shell_TrayWnd 和 Shell_SecondaryTrayWnd 位于不同线程
        // In rare cases Shell_TrayWnd and Shell_SecondaryTrayWnd live on different threads.
        if (mainHwnd != IntPtr.Zero)
        {
            uint threadId = GetWindowThreadProcessId(mainHwnd, IntPtr.Zero);
            EnumThreadWindows(threadId, (wnd, param) =>
            {
                secondHwnd = CheckWindowClass(wnd);
                return secondHwnd == IntPtr.Zero; // false 停止枚举 false stops the enumeration
            }, IntPtr.Zero);

            if (secondHwnd != IntPtr.Zero)
                return secondHwnd;
        }

        // 回退：搜索所有窗口 Fallback: search all windows.
        EnumWindows((wnd, param) =>
        {
            secondHwnd = CheckWindowClass(wnd);
            return secondHwnd == IntPtr.Zero;
        }, IntPtr.Zero);

        if (secondHwnd != IntPtr.Zero)
            return secondHwnd;

        // 在选定的监视器上未找到任务栏；回退到主任务栏
        // No taskbar found on the selected monitor; fall back to the main taskbar.
        isMainTaskbarSelected = true;
        return mainHwnd;
    }

    /// <summary>
    /// 获取任务栏的 DPI 缩放比例。
    /// Get taskbar DPI scaling factor.
    /// </summary>
    public double GetTaskbarDpiScale(IntPtr taskbarHandle)
    {
        if (taskbarHandle == IntPtr.Zero)
            return 0;
        return GetDpiForWindow(taskbarHandle) / 96.0;
    }

    /// <summary>
    /// 读取任务栏的物理像素矩形；句柄无效或 Win32 查询失败时返回 <see langword="false"/>。
    /// Reads the taskbar rectangle in physical pixels; returns <see langword="false"/> for an invalid handle or failed Win32 query.
    /// </summary>
    public bool TryGetTaskbarRect(IntPtr taskbarHandle, out RECT rect)
    {
        rect = default;
        return taskbarHandle != IntPtr.Zero && GetWindowRect(taskbarHandle, out rect);
    }

    /// <summary>
    /// 获取任务栏停靠的屏幕边缘；优先按任务栏矩形与所在显示器边界计算，缺失时回退到系统 AppBar 查询。
    /// Gets the screen edge to which the taskbar is docked, preferring taskbar-vs-monitor geometry with an AppBar query fallback.
    /// </summary>
    public TaskbarEdge GetTaskbarEdge(IntPtr taskbarHandle)
    {
        if (taskbarHandle == IntPtr.Zero)
            return TaskbarEdge.Bottom;

        if (!TryGetTaskbarRect(taskbarHandle, out var rect))
            return TryQueryPrimaryAppBarEdge() ?? TaskbarEdge.Bottom;

        var monitor = MonitorUtil.GetMonitor(taskbarHandle);
        TaskbarEdge? appBarFallback = monitor.monitorArea.IsEmpty || monitor.monitorArea.Width <= 0 || monitor.monitorArea.Height <= 0
            ? TryQueryPrimaryAppBarEdge()
            : null;
        return ResolveEdge(rect, monitor.monitorArea, appBarFallback);
    }

    /// <summary>
    /// 根据任务栏物理像素矩形与显示器物理边界解析停靠边缘，同时兼容自动隐藏与第三方竖向/顶部任务栏工具。
    /// Resolves the docked edge from the taskbar's physical rectangle and its monitor bounds, handling auto-hide and third-party side/top taskbar tools.
    /// </summary>
    public static TaskbarEdge ResolveEdge(RECT taskbarRect, Rect monitorBounds, TaskbarEdge? appBarFallback = null)
    {
        var width = taskbarRect.Right - taskbarRect.Left;
        var height = taskbarRect.Bottom - taskbarRect.Top;
        if (width <= 0 || height <= 0)
            return appBarFallback ?? TaskbarEdge.Bottom;

        var hasMonitorBounds = !monitorBounds.IsEmpty && monitorBounds.Width > 0 && monitorBounds.Height > 0;
        if (height > width)
        {
            if (hasMonitorBounds)
            {
                var centerX = (taskbarRect.Left + taskbarRect.Right) / 2.0;
                var distanceToLeft = centerX - monitorBounds.Left;
                var distanceToRight = monitorBounds.Right - centerX;
                return distanceToLeft <= distanceToRight ? TaskbarEdge.Left : TaskbarEdge.Right;
            }

            return appBarFallback is TaskbarEdge.Left or TaskbarEdge.Right
                ? appBarFallback.Value
                : TaskbarEdge.Left;
        }

        if (hasMonitorBounds)
        {
            var centerY = (taskbarRect.Top + taskbarRect.Bottom) / 2.0;
            var distanceToTop = centerY - monitorBounds.Top;
            var distanceToBottom = monitorBounds.Bottom - centerY;
            return distanceToTop < distanceToBottom ? TaskbarEdge.Top : TaskbarEdge.Bottom;
        }

        return appBarFallback is TaskbarEdge.Top or TaskbarEdge.Bottom
            ? appBarFallback.Value
            : TaskbarEdge.Bottom;
    }

    private static TaskbarEdge? TryQueryPrimaryAppBarEdge()
    {
        var mainTaskbar = FindWindow("Shell_TrayWnd", null);
        if (!IsTargetWindowResponsive(mainTaskbar))
            return null;

        var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        if (SHAppBarMessage(ABM_GETTASKBARPOS, ref data) == IntPtr.Zero)
            return null;

        return data.uEdge switch
        {
            ABE_LEFT => TaskbarEdge.Left,
            ABE_TOP => TaskbarEdge.Top,
            ABE_RIGHT => TaskbarEdge.Right,
            ABE_BOTTOM => TaskbarEdge.Bottom,
            _ => null
        };
    }

    /// <summary>
    /// 根据任务栏停靠边缘判断其是否为左右侧竖向任务栏。
    /// Determines whether the taskbar is docked vertically from its resolved screen edge.
    /// </summary>
    public bool IsTaskbarVertical(IntPtr taskbarHandle) =>
        GetTaskbarEdge(taskbarHandle) is TaskbarEdge.Left or TaskbarEdge.Right;

    /// <summary>
    /// 将顶层媒体窗口转换为 Explorer 任务栏子窗口；跨进程挂靠前校验目标任务栏句柄有效且在超时内响应，调用方仍负责关闭前执行解挂。
    /// Converts the top-level media window into an Explorer taskbar child after verifying the taskbar handle is valid and responsive within the timeout; the caller remains responsible for undocking before close.
    /// </summary>
    public bool DockWindow(IntPtr windowHandle, IntPtr taskbarHandle)
    {
        if (windowHandle == IntPtr.Zero || !IsWindow(windowHandle) || !IsTargetWindowResponsive(taskbarHandle))
            return false;

        // The host spans the whole taskbar; never attach an unconfirmed input region.
        // If the initial empty region cannot be installed, leave Explorer untouched and retry later.
        if (!ApplyInputRegion(windowHandle, []))
            return false;

        int style = GetWindowLong(windowHandle, GWL_STYLE);
        int exStyle = GetWindowLong(windowHandle, GWL_EXSTYLE);
        SetWindowLong(windowHandle, GWL_STYLE, (style & ~WS_POPUP) | WS_CHILD);
        SetWindowLong(windowHandle, GWL_EXSTYLE, exStyle | WS_EX_NOPARENTNOTIFY);
        SetParent(windowHandle, taskbarHandle);
        // SetParent can return NULL on success when the previous parent was the desktop.
        if (GetParent(windowHandle) == taskbarHandle)
            return true;

        SetWindowLong(windowHandle, GWL_EXSTYLE, exStyle);
        SetWindowLong(windowHandle, GWL_STYLE, style);
        return false;
    }

    /// <summary>
    /// 异步隐藏并在任务栏响应时解除父子关系，再恢复顶层窗口样式，避免卡死的 Explorer 阻塞 UI 线程。
    /// Asynchronously hides and detaches the taskbar child while Explorer is responsive, then restores top-level styles without blocking the UI thread on a hung Explorer.
    /// </summary>
    public void UndockWindow(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !IsWindow(windowHandle))
            return;

        SetWindowPos(windowHandle, 0, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_HIDEWINDOW | SWP_ASYNCWINDOWPOS);

        IntPtr taskbarHandle = GetParent(windowHandle);
        if (taskbarHandle != IntPtr.Zero)
        {
            if (!IsTargetWindowResponsive(taskbarHandle))
                return;

            SetParent(windowHandle, IntPtr.Zero);
        }

        var style = GetWindowLong(windowHandle, GWL_STYLE);
        style = (style & ~WS_CHILD) | WS_POPUP;
        SetWindowLong(windowHandle, GWL_STYLE, style);

        var exStyle = GetWindowLong(windowHandle, GWL_EXSTYLE);
        if ((exStyle & WS_EX_NOPARENTNOTIFY) != 0)
            SetWindowLong(windowHandle, GWL_EXSTYLE, exStyle & ~WS_EX_NOPARENTNOTIFY);
    }

    /// <summary>
    /// 将停靠子窗口直接锚定在任务栏客户区原点 (0, 0) 并以 <c>SWP_ASYNCWINDOWPOS</c> 应用尺寸，
    /// 避免在自动隐藏动画期间通过 <c>ScreenToClient</c> 换算过期 <c>GetWindowRect</c> 造成负 Y 上移，
    /// 同时避免跨进程同步等待卡死的 Explorer 线程，并保持“先落地稳定几何，再恢复显示”的顺序。
    /// Anchors the docked child directly at taskbar client origin (0, 0) and applies its size with <c>SWP_ASYNCWINDOWPOS</c>,
    /// preventing negative-Y upward drift caused by racing <c>ScreenToClient</c> against a stale <c>GetWindowRect</c> during auto-hide animations
    /// while avoiding cross-process stalls on a hung Explorer thread and preserving "land stable geometry first, then reveal".
    /// </summary>
    public void SetWindowPosition(IntPtr windowHandle, IntPtr taskbarHandle, RECT taskbarRect, int width, int height)
    {
        SetWindowPositionCore(
            windowHandle,
            taskbarHandle,
            width,
            height,
            TryGetClientRect,
            SetWindowPos);
    }

    private static bool TryGetClientRect(IntPtr hWnd, out RECT rect) => GetClientRect(hWnd, out rect);

    internal delegate bool TryGetClientRectDelegate(IntPtr hWnd, out RECT rect);

    internal delegate bool SetWindowPosDelegate(IntPtr hWnd, int hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    internal static bool SetWindowPositionCore(
        IntPtr windowHandle,
        IntPtr taskbarHandle,
        int width,
        int height,
        TryGetClientRectDelegate getClientRect,
        SetWindowPosDelegate setWindowPos)
    {
        if (windowHandle == IntPtr.Zero || taskbarHandle == IntPtr.Zero)
            return false;

        RECT? parentClientRect = getClientRect(taskbarHandle, out var clientRect) ? clientRect : null;
        var bounds = ResolveChildHostBounds(width, height, parentClientRect);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return false;

        return setWindowPos(
            windowHandle,
            0,
            bounds.X,
            bounds.Y,
            bounds.Width,
            bounds.Height,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
    }

    internal static (int X, int Y, int Width, int Height) ResolveChildHostBounds(
        int requestedWidth,
        int requestedHeight,
        RECT? parentClientRect)
    {
        int width = requestedWidth;
        int height = requestedHeight;
        if (parentClientRect is { } client)
        {
            int clientWidth = client.Right - client.Left;
            int clientHeight = client.Bottom - client.Top;
            if (clientWidth > 0 && clientHeight > 0)
            {
                width = clientWidth;
                height = clientHeight;
            }
        }

        if (width <= 0 || height <= 0)
            return (0, 0, 0, 0);

        return (0, 0, width, height);
    }

    /// <summary>
    /// 合并给定物理矩形并转移 GDI 区域所有权给窗口，以限制任务栏子窗口的可交互范围。
    /// 调用 <c>SetWindowRgn</c> 时显式传 <c>bRedraw = false</c> 再异步失效本窗口客户区，避免跨进程同步迫使 <c>Shell_TrayWnd</c> 重绘导致任务栏死锁；
    /// 若 GDI 区域构造失败，绝不以 <see cref="IntPtr.Zero"/> 解除裁剪（否则透明全宽窗口会拦截整条任务栏点击），而是回退到 0×0 空区域。
    /// Combines the physical rectangles and transfers the resulting GDI region to the window to constrain its interactive area.
    /// Passes <c>bRedraw = false</c> to <c>SetWindowRgn</c> followed by non-blocking local invalidation so cross-process parent redraws cannot deadlock <c>Shell_TrayWnd</c>;
    /// never clears clipping with <see cref="IntPtr.Zero"/> on failure (which would make the full-width transparent window block all taskbar clicks),
    /// instead falling back safely to an empty 0x0 region.
    /// </summary>
    public bool ApplyInputRegion(IntPtr windowHandle, IReadOnlyList<RECT> rects)
    {
        return ApplyInputRegionCore(
            windowHandle,
            rects,
            CreateRectRgn,
            CombineRgn,
            SetWindowRgn,
            DeleteObject,
            InvalidateWindowNonBlocking);
    }

    private static void InvalidateWindowNonBlocking(IntPtr windowHandle) =>
        InvalidateRect(windowHandle, IntPtr.Zero, false);

    internal static bool ApplyInputRegionCore(
        IntPtr windowHandle,
        IReadOnlyList<RECT> rects,
        Func<int, int, int, int, IntPtr> createRectRgn,
        Func<IntPtr, IntPtr, IntPtr, int, int> combineRgn,
        Func<IntPtr, IntPtr, bool, bool> setWindowRgn,
        Func<IntPtr, bool> deleteObject,
        Action<IntPtr>? invalidateWindow = null)
    {
        if (windowHandle == IntPtr.Zero)
            return false;

        IntPtr rgn = createRectRgn(0, 0, 0, 0);
        if (rgn == IntPtr.Zero)
            return false;

        foreach (var r in rects)
        {
            // skip empty rects
            if (r.Right <= r.Left || r.Bottom <= r.Top)
                continue;

            IntPtr newRgn = createRectRgn(r.Left, r.Top, r.Right, r.Bottom);
            if (newRgn == IntPtr.Zero)
                goto on_error;

            if (combineRgn(rgn, rgn, newRgn, RGN_OR) == 0)
            {
                deleteObject(newRgn);
                goto on_error;
            }

            deleteObject(newRgn);
        }

        if (!setWindowRgn(windowHandle, rgn, false))
            goto on_error;

        invalidateWindow?.Invoke(windowHandle);
        return true;

    on_error:
        // Regions not transferred to the window must be destroyed manually.
        // Apply an empty 0x0 region instead of IntPtr.Zero so the full-width transparent
        // taskbar host never becomes unclipped and blocks Explorer taskbar clicks on Win10/11.
        deleteObject(rgn);
        IntPtr emptyFallback = createRectRgn(0, 0, 0, 0);
        if (emptyFallback != IntPtr.Zero)
        {
            if (setWindowRgn(windowHandle, emptyFallback, false))
            {
                invalidateWindow?.Invoke(windowHandle);
            }
            else
            {
                deleteObject(emptyFallback);
            }
        }
        return false;
    }
}
