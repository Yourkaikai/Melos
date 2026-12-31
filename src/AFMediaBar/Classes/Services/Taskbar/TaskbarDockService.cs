// Taskbar docking engine, ported from FluentFlyout
// (https://github.com/ManualDinosaur/FluentFlyout, GPL-3.0-or-later).
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using AFMediaBar.Classes.Utils;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 让本进程独立窗口跟随指定显示器的任务栏，只让胶囊区域接收输入。
/// Tracks a monitor's taskbar with a process-local popup and a bounded input region.
///
/// ⚠️ 注意 Note:
/// 此服务移植自 FluentFlyout (GPL-3.0-or-later)，包含复杂的 Win32 API 调用和多监视器处理。
/// This service is ported from FluentFlyout (GPL-3.0-or-later), contains complex Win32 API calls and multi-monitor handling.
/// </summary>
public class TaskbarDockService : ITaskbarDockService
{
    // Even one shell-owned or reparented window would join Explorer's input queue
    // to every surface on our dispatcher. The tray is only a reference for placement.
    private const uint WM_NULL = 0x0000;
    private const uint SMTO_BLOCK = 0x0001;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const int WS_EX_NOPARENTNOTIFY = 0x00000004;
    private const uint GW_OWNER = 4;
    private const int ToolWindow = 0x80; // WS_EX_TOOLWINDOW
    private const uint Previous = 3; // GW_HWNDPREV
    private const int Topmost = 0x08; // WS_EX_TOPMOST
    private const int MaxSkippedWindows = 6;
    private const int UnappliedOrder = -1; // SetWindowPos succeeded but the tray is still above us.
    // Invisible tooltip/IME windows can outnumber the insertion attempts by far.
    // Bound the read-only walk separately from the expensive placement budget.
    private const int MaxOrderDepth = 48;

    [DllImport("user32.dll", EntryPoint = "SetWindowPos", ExactSpelling = true, SetLastError = true)]
    private static extern bool PositionPopup(nint window, nint after, int x, int y, int width, int height, uint flags);

    private const uint PopupPositionFlags = SWP_NOACTIVATE | 0x0200; // SWP_NOOWNERZORDER

    // BUG-1402: Start/Search can temporarily move the tray to a different
    // shell band without changing WS_EX_TOPMOST. Only observe this transition.
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal delegate bool BandReader(nint window, out uint band);

    private static readonly BandReader? ReadBand = ResolveBandReader();

    private static BandReader? ResolveBandReader()
    {
        // Borrow the already loaded system module. Older systems can lack this
        // optional export and continue using the normal placement checks.
        var module = GetModuleHandle("user32.dll");
        return module != 0 && NativeLibrary.TryGetExport(module, "GetWindowBand", out var address)
            ? Marshal.GetDelegateForFunctionPointer<BandReader>(address) : null;
    }

    internal static bool IsTrayElevatedBand(nint tray, nint child = 0) =>
        DetectShellBand(tray, child, ReadBand);

    internal static uint ObservedBand(nint window) =>
        window != 0 && ReadBand != null && ReadBand(window, out uint band) && band <= 99 ? band : 0;

    internal static bool DetectShellBand(nint tray, nint child, BandReader? read)
    {
        // The identifiers are categories, not priorities. A desktop popup cannot
        // follow the tray into a system band, regardless of which flyout did it.
        return tray != 0 && read != null && read(tray, out uint trayBand) && trayBand is not (0 or DesktopBand) &&
            (child == 0 || (read(child, out uint childBand) && childBand == DesktopBand));
    }

    private const uint DesktopBand = 1;

    // BUG-1409: a tooltip or input surface can be the tray's immediate
    // predecessor even though no ordinary popup can insert behind that HWND.
    // Never infer a boundary from WS_EX_TOPMOST, a failed read or a stale HWND.
    private static bool IsDesktopBoundary(DockBinding binding, nint anchor, BandReader? read) =>
        anchor != 0 && anchor != binding.Child && anchor != binding.Tray && read != null &&
        read(anchor, out uint other) && other is not (0 or DesktopBand) &&
        read(binding.Child, out uint child) && child == DesktopBand &&
        read(binding.Tray, out uint tray) && tray == DesktopBand;

    // Follow the tray's actual Z order, including when Explorer yields to a fullscreen
    // application. Do not pin the capsule above Start, flyouts or other topmost windows.
    internal static bool AlignIndependent(DockBinding binding, RECT area, bool move) =>
        AlignIndependent(binding, area, move, out _);

    internal static bool AlignIndependent(DockBinding binding, RECT area, bool move, out bool orderMismatch) =>
        AlignIndependentCore(binding, area, move, ReadBand, out orderMismatch);

    internal static bool AlignIndependentCore(DockBinding binding, RECT area, bool move, BandReader? read, out bool orderMismatch)
    {
        orderMismatch = false;
        if (move && (area.Right <= area.Left || area.Bottom <= area.Top)) return false;
        // BUG-1380: another raise can occur inside WM_WINDOWPOSCHANGED. Read back
        // the result and take at most one fresh anchor, without repeating a resize.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!binding.IsCurrent || !IsWindowVisible(binding.Tray) ||
                DetectShellBand(binding.Tray, binding.Child, read) || WindowAbove(binding.Tray) is not { } after)
                return false;
            bool top = (GetWindowLong(binding.Tray, GWL_EXSTYLE) & Topmost) != 0;
            bool wasTop = (GetWindowLong(binding.Child, GWL_EXSTYLE) & Topmost) != 0;
            // Reusing the confirmed order avoids a second move back below a
            // restricted neighbor on the very next animation frame.
            bool aligned = top == wasTop && (after == binding.Child ||
                (after != 0 && HasConfirmedOrder(binding, read)));
            orderMismatch |= !aligned;
            if (aligned && !move) return true;
            bool boundary = !aligned && IsDesktopBoundary(binding, after, read);
            if (boundary && (WindowAbove(binding.Tray) != after ||
                ((GetWindowLong(binding.Tray, GWL_EXSTYLE) & Topmost) != 0) != top ||
                !IsDesktopBoundary(binding, after, read))) continue;
            if (after == 0 || after == binding.Child || boundary || (!top && (GetWindowLong(after, GWL_EXSTYLE) & Topmost) != 0))
                after = top ? -1 : wasTop ? -2 : 0; // HWND_TOPMOST / HWND_NOTOPMOST / HWND_TOP
            if (DetectShellBand(binding.Tray, binding.Child, read)) return false;
            if (!PositionPopup(binding.Child, after, area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top,
                PopupPositionFlags | (aligned ? SWP_NOZORDER : 0) | (move ? 0 : SWP_NOMOVE | SWP_NOSIZE)))
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == 1400 && attempt == 0) continue; // the flyout vanished, read a fresh predecessor
                return TryPositionWithoutNeighbor(binding, area, move, after, error, read);
            }
            if (DetectShellBand(binding.Tray, binding.Child, read)) return false;
            if (HasConfirmedOrder(binding, read)) return true;
            orderMismatch = true;
            // A native success can leave the popup in the topmost group after
            // Explorer has returned to normal. Yield before retrying the anchor.
            if (!top && wasTop && (GetWindowLong(binding.Child, GWL_EXSTYLE) & Topmost) != 0)
                return TryDemoteAndAlign(binding, default, false, after, UnappliedOrder, read);
            // BUG-1396: the shell can accept an insert-after request yet leave
            // us below the tray, even for a visible window above the work area.
            // Keep the first retry for real overlaps; never cross a covering menu.
            if (attempt == 0 && after != 0 && after != -1 && after != -2 && after != binding.Child &&
                GetWindow(binding.Tray, Previous) == after &&
                GetWindowRect(binding.Tray, out var tray) && IsClearOfTray(after, tray))
                return TryAlignPastFlyout(binding, after, default, move: false, read);
            move = false;
        }
        return false;
    }

    internal static bool HasConfirmedOrder(DockBinding binding) => HasConfirmedOrder(binding, ReadBand);

    private static bool HasConfirmedOrder(DockBinding binding, BandReader? read)
    {
        if (!binding.IsCurrent || !IsWindowVisible(binding.Tray) || !SameDockBand(binding) ||
            DetectShellBand(binding.Tray, binding.Child, read)) return false;
        nint above = GetWindow(binding.Tray, Previous);
        if (above == binding.Child) return true;
        // A safe fallback can leave hidden or clipped windows between the two.
        if (!GetWindowRect(binding.Tray, out var tray)) return false;
        int visible = 0;
        for (int i = 0; i < MaxOrderDepth && above != 0; i++)
        {
            if (!IsWindow(above) || IsDesktopBoundary(binding, above, read) || (!IsHiddenNeighbor(above) &&
                (++visible > MaxSkippedWindows || !IsClearOfTray(above, tray)))) return false;
            above = GetWindow(above, Previous);
            if (above == binding.Child) return true;
        }
        return false;
    }

    // BUG-685: a foreign predecessor can deny SetWindowPos or disappear between the two calls.
    // The shell's next ordinary order check can retry. Never promote over a game or a flyout here.
    internal static bool TryPositionWithoutNeighbor(DockBinding binding, RECT area, bool move, nint after, int error) =>
        TryPositionWithoutNeighbor(binding, area, move, after, error, ReadBand);

    private static bool TryPositionWithoutNeighbor(DockBinding binding, RECT area, bool move, nint after, int error, BandReader? read)
    {
        const int accessDenied = 5, invalidWindowHandle = 1400;
        if (error is not (accessDenied or invalidWindowHandle) || after == 0 || after == -1 || after == -2 ||
            after == binding.Child || after == binding.Tray || !binding.IsCurrent || !IsWindowVisible(binding.Tray) ||
            DetectShellBand(binding.Tray, binding.Child, read) ||
            (move && (area.Right <= area.Left || area.Bottom <= area.Top)))
            return false;

        bool demote = (GetWindowLong(binding.Child, GWL_EXSTYLE) & Topmost) != 0 &&
                      (GetWindowLong(binding.Tray, GWL_EXSTYLE) & Topmost) == 0;
        if (demote) return TryDemoteAndAlign(binding, area, move, after, error, read);

        // A protected or disappearing flyout can remain immediately before the tray.
        // Only skip a confirmed non-overlapping reference, never a visible menu on the tray.
        if (error == accessDenied && TryAlignPastFlyout(binding, after, area, move, read))
            return true;

        // A move can still be committed without touching Z order. An order-only
        // repair of a visible popup must not claim success if the tray still covers it.
        return move && PositionPopup(binding.Child, 0, area.Left, area.Top,
            area.Right - area.Left, area.Bottom - area.Top, PopupPositionFlags | SWP_NOZORDER) &&
            binding.IsCurrent && IsWindowVisible(binding.Tray);
    }

    private static bool TryDemoteAndAlign(DockBinding binding, RECT area, bool move, nint after, int error, BandReader? read)
    {
        // BUG-1390: HWND_NOTOPMOST can jump ahead of a normal menu. Yield
        // first, then re-read the tray and insert below its current neighbor.
        bool NormalTray() => binding.IsCurrent && IsWindowVisible(binding.Tray) &&
            !DetectShellBand(binding.Tray, binding.Child, read) &&
            (GetWindowLong(binding.Tray, GWL_EXSTYLE) & Topmost) == 0;
        const int bottom = 1;
        if (!NormalTray() || !PositionPopup(binding.Child, bottom, area.Left, area.Top,
                area.Right - area.Left, area.Bottom - area.Top,
                PopupPositionFlags | (move ? 0 : SWP_NOMOVE | SWP_NOSIZE)) ||
            !NormalTray() || !SameDockBand(binding) || WindowAbove(binding.Tray) is not { } current)
            return false;

        if (current == binding.Child) return true;
        bool boundary = IsDesktopBoundary(binding, current, read);
        if (current == after && error != UnappliedOrder && !boundary)
            return error == 5 && TryAlignPastFlyout(binding, after, default, move: false, read);

        // An ignored cross-group insert may work now that demotion is proven.
        // Never insert behind a topmost anchor in the normal group.
        var anchor = current != 0 && ((GetWindowLong(current, GWL_EXSTYLE) & Topmost) != 0 || boundary) ? 0 : current;
        return NormalTray() && WindowAbove(binding.Tray) == current &&
            (!boundary || IsDesktopBoundary(binding, current, read)) &&
            PositionPopup(binding.Child, anchor, 0, 0, 0, 0, PopupPositionFlags | SWP_NOMOVE | SWP_NOSIZE) &&
            HasConfirmedOrder(binding, read);
    }

    private static bool IsHiddenNeighbor(nint window) =>
        !IsWindowVisible(window) || TaskbarOccupiedAreaProbe.IsWindowCloaked(window);

    internal static bool IsClearOfTray(nint rejected, RECT tray)
    {
        if (tray.Right <= tray.Left || tray.Bottom <= tray.Top || !IsWindow(rejected)) return false;
        if (IsHiddenNeighbor(rejected)) return true;
        if (!GetWindowRect(rejected, out var outer)) return false;
        if (Outside(outer, tray)) return true;

        // BUG-1378: GetWindowRect includes clipped margins and maximized resize borders.
        // A real overlap, even away from today's capsule, still blocks promotion.
        if (DisplayMonitorService.TryReadWindowClip(rejected, outer, out var clip, out bool hasRegion))
            return Outside(clip, tray);
        // A restored, resizable window can also have invisible sizing margins.
        // Require a stable, contained DWM frame with zero overlap in both reads.
        int style = GetWindowLong(rejected, GWL_STYLE);
        return CanCheckFrame(style, hasRegion, IsIconic(rejected)) &&
            DwmGetWindowAttribute(rejected, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT frame, Marshal.SizeOf<RECT>()) == 0 &&
            IsMaximizedFrameClear(outer, frame, tray) && GetWindowLong(rejected, GWL_STYLE) == style &&
            GetWindowRect(rejected, out var current) && current.Equals(outer) &&
            GetWindowRgnBox(rejected, out _) == 0 &&
            DwmGetWindowAttribute(rejected, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT again, Marshal.SizeOf<RECT>()) == 0 &&
            again.Equals(frame);
    }

    private static bool Outside(RECT rect, RECT tray) =>
        rect.Left >= tray.Right || rect.Right <= tray.Left || rect.Top >= tray.Bottom || rect.Bottom <= tray.Top;

    internal static bool CanCheckFrame(int style, bool hasRegion, bool iconic) =>
        !hasRegion && !iconic && (style & (0x01000000 | 0x00040000)) != 0; // WS_MAXIMIZE or WS_THICKFRAME

    internal static bool IsMaximizedFrameClear(RECT outer, RECT frame, RECT tray) =>
        frame.Right > frame.Left && frame.Bottom > frame.Top &&
        frame.Left >= outer.Left && frame.Top >= outer.Top &&
        frame.Right <= outer.Right && frame.Bottom <= outer.Bottom && Outside(frame, tray);

    internal static bool IsTopmost(nint handle) => (GetWindowLong(handle, GWL_EXSTYLE) & Topmost) != 0;

    internal static bool SameDockBand(DockBinding binding) => IsTopmost(binding.Child) == IsTopmost(binding.Tray);

    private static bool TryAlignPastFlyout(DockBinding binding, nint rejected, RECT area, bool move, BandReader? read)
    {
        if (!GetWindowRect(binding.Tray, out var tray)) return false;
        // Lyrics can expand after placement. Keep the whole tray clear of visible overlays.
        int band = GetWindowLong(binding.Tray, GWL_EXSTYLE) & Topmost;
        // HWND_TOP cannot undo topmost. Require a confirmed demotion first.
        if (band == 0 && (GetWindowLong(binding.Child, GWL_EXSTYLE) & Topmost) != 0) return false;
        bool StillCurrent() => binding.IsCurrent && IsWindowVisible(binding.Tray) &&
            !DetectShellBand(binding.Tray, binding.Child, read) &&
            GetWindow(binding.Tray, Previous) == rejected && (GetWindowLong(binding.Tray, GWL_EXSTYLE) & Topmost) == band;

        int Place(nint anchor)
        {
            if (!StillCurrent() || !GetWindowRect(binding.Tray, out var current) || !current.Equals(tray))
                return 1400;
            if (anchor == binding.Child && !move) return 0;
            uint flags = PopupPositionFlags | (move ? 0 : SWP_NOMOVE | SWP_NOSIZE);
            if (anchor == binding.Child) flags |= SWP_NOZORDER;
            if (!PositionPopup(binding.Child, anchor, area.Left, area.Top,
                    area.Right - area.Left, area.Bottom - area.Top, flags))
                return Math.Max(1, Marshal.GetLastPInvokeError());
            move = false; // Geometry is committed. Subsequent attempts can only repair order.
            if (HasConfirmedOrder(binding, read)) return 0;
            return StillCurrent() ? UnappliedOrder : 1400;
        }

        return AlignPastClearWindows(rejected, binding.Tray, band != 0,
            h => WindowAbove(h) ?? binding.Tray, h => (GetWindowLong(h, GWL_EXSTYLE) & Topmost) == band,
            h => IsClearOfTray(h, tray), Place, h => h != binding.Child && IsHiddenNeighbor(h),
            h => IsDesktopBoundary(binding, h, read)) && HasConfirmedOrder(binding, read);
    }

    // Denied ShellHost/Start/Search references can be stacked. A visible overlap
    // is an absolute stop: never jump straight to TOPMOST past that surface.
    internal static bool AlignPastClearWindows(nint rejected, nint tray, bool topmost,
        Func<nint, nint> previous, Func<nint, bool> sameBand, Func<nint, bool> clear, Func<nint, int> place,
        Func<nint, bool>? hidden = null, Func<nint, bool>? outsideBand = null)
    {
        const int accessDenied = 5;
        Span<nint> skipped = stackalloc nint[MaxOrderDepth];
        int attempts = 0;
        for (int i = 0; i < skipped.Length && attempts < MaxSkippedWindows; i++)
        {
            if (rejected == 0 || rejected == tray || outsideBand?.Invoke(rejected) == true ||
                !sameBand(rejected) || !clear(rejected)) return false;
            skipped[i] = rejected;
            nint anchor = previous(rejected);
            if (anchor == tray || skipped[..(i + 1)].Contains(anchor)) return false;
            // One run of hidden windows needs just one request. Stop below
            // the next visible window, even if it is another shell surface.
            bool boundary = anchor != 0 && outsideBand?.Invoke(anchor) == true;
            if (anchor != 0 && !boundary && sameBand(anchor) && hidden?.Invoke(anchor) == true)
            {
                rejected = anchor;
                continue;
            }
            // Windows can expand or become visible during the walk. Revalidate
            // the full chain before crossing it, including hidden neighbors.
            for (int j = 0; j <= i; j++)
                if (outsideBand?.Invoke(skipped[j]) == true || !sameBand(skipped[j]) || !clear(skipped[j]) ||
                    previous(skipped[j]) != (j == i ? anchor : skipped[j + 1]))
                    return false;
            // A normal window must stay below the topmost band.
            if (boundary)
                return outsideBand!(anchor) && place(topmost ? -1 : 0) == 0;
            if (anchor == 0 || !sameBand(anchor))
                return (anchor == 0 || !topmost) && place(topmost ? -1 : 0) == 0;
            attempts++;
            int error = place(anchor);
            if (error is not (accessDenied or UnappliedOrder)) return error == 0;
            rejected = anchor;
        }
        return false;
    }

    private readonly IDisplayMonitorService _displayMonitorService;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint command);

    internal static nint? WindowAbove(nint window)
    {
        var above = GetWindow(window, Previous);
        return above == 0 && Marshal.GetLastPInvokeError() != 0 ? null : above;
    }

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

    internal static bool IsTargetWindowResponsive(IntPtr handle) =>
        handle != IntPtr.Zero &&
        IsWindow(handle) &&
        SendMessageTimeout(
            handle,
            WM_NULL,
            UIntPtr.Zero,
            IntPtr.Zero,
            SMTO_ABORTIFHUNG | SMTO_BLOCK,
            TaskbarRecoveryPolicy.ExplorerResponsiveTimeoutMs,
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

        bool Matches(IntPtr hwnd, bool main)
        {
            var owner = TryGetTaskbarRect(hwnd, out var rect)
                ? TaskbarMonitorPolicy.ResolveOwner(monitors, rect, main)
                : null;
            return string.Equals(owner?.DeviceId ?? MonitorUtil.GetMonitor(hwnd).deviceId,
                selectedMonitor.DeviceId, StringComparison.OrdinalIgnoreCase);
        }

        if (monitors.Count == 1 || mainHwnd != IntPtr.Zero && Matches(mainHwnd, true))
            return mainHwnd;

        isMainTaskbarSelected = false;
        if (monitors.Count == 2)
        {
            var hwnd = FindWindow("Shell_SecondaryTrayWnd", null);
            if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && Matches(hwnd, false))
                return hwnd;
        }

        // 多于两个监视器：枚举所有窗口以查找属于选定监视器的 Shell_SecondaryTrayWnd
        // More than two monitors: enumerate all windows to find the Shell_SecondaryTrayWnd
        // that belongs to the selected monitor.

        IntPtr secondHwnd = IntPtr.Zero;
        StringBuilder className = new(256); // 256 是最大类名长度 256 is the maximum class name length
        IntPtr CheckWindowClass(IntPtr wnd)
        {
            if (!IsWindowVisible(wnd) || GetClassName(wnd, className, className.Capacity) == 0)
                return IntPtr.Zero;
            if (className.ToString() == "Shell_SecondaryTrayWnd" && Matches(wnd, false))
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

        // An existing secondary display may temporarily lack a tray. Its host
        // must not rebind to the primary host's window during shell recovery.
        return selectedMonitor.IsPrimary ? mainHwnd : IntPtr.Zero;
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

    /// <inheritdoc />
    public Rect GetTaskbarMonitorBounds(IntPtr taskbarHandle, RECT rect)
    {
        var monitors = _displayMonitorService.GetMonitors();
        if (monitors.Count == 1)
            return monitors[0].MonitorArea;
        var name = new StringBuilder(64);
        GetClassName(taskbarHandle, name, name.Capacity);
        bool? main = name.ToString() switch
        {
            "Shell_TrayWnd" => true,
            "Shell_SecondaryTrayWnd" => false,
            _ => null
        };
        return TaskbarMonitorPolicy.ResolveOwner(monitors, rect, main)?.MonitorArea ??
               MonitorUtil.GetMonitor(taskbarHandle).monitorArea;
    }

    /// <summary>
    /// 只读本屏几何，Explorer 重建期间不在界面线程等待主任务栏。
    /// Use local geometry only. Never wait on the primary shell while Explorer rebuilds a tray.
    /// </summary>
    public TaskbarEdge GetTaskbarEdge(IntPtr taskbarHandle) =>
        TryGetTaskbarRect(taskbarHandle, out var rect)
            ? ResolveEdge(rect, GetTaskbarMonitorBounds(taskbarHandle, rect))
            : TaskbarEdge.Bottom;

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

    /// <summary>
    /// 根据任务栏停靠边缘判断其是否为左右侧竖向任务栏。
    /// Determines whether the taskbar is docked vertically from its resolved screen edge.
    /// </summary>
    public bool IsTaskbarVertical(IntPtr taskbarHandle) =>
        GetTaskbarEdge(taskbarHandle) is TaskbarEdge.Left or TaskbarEdge.Right;

    /// <inheritdoc />
    public async Task<bool> DockWindowAsync(IntPtr windowHandle, IntPtr taskbarHandle, Func<bool> canAttach)
    {
        uint thread = GetCurrentThreadId();
        if (windowHandle == IntPtr.Zero || windowHandle == taskbarHandle || taskbarHandle == IntPtr.Zero ||
            GetWindowThreadProcessId(windowHandle, out int process) != thread || process != Environment.ProcessId ||
            !canAttach())
            return false;

        var target = DockBinding.Capture(windowHandle, taskbarHandle);
        if (target.ThreadId == 0 || !target.HasLocalOwner || (GetWindowLong(windowHandle, GWL_STYLE) & WS_CHILD) != 0)
            return false;

        bool Current() => canAttach() && GetWindowThreadProcessId(windowHandle, out int pid) == thread &&
            pid == process && target == DockBinding.Capture(windowHandle, taskbarHandle) &&
            (GetWindowLong(windowHandle, GWL_STYLE) & WS_CHILD) == 0;

        // Only the liveness probe leaves the owning dispatcher.
        if (target.ThreadId == GetCurrentThreadId())
            return Current() && CommitDock(target, Current);

        var dispatcher = Dispatcher.CurrentDispatcher;
        long? reply = await Task.Run<long?>(() => IsTargetWindowResponsive(target.Tray)
            ? Environment.TickCount64 : null).ConfigureAwait(false);
        if (!reply.HasValue || dispatcher.HasShutdownStarted)
            return false;

        bool Fresh() => Current() && TaskbarRecoveryPolicy.FreshReply(reply, Environment.TickCount64);
        bool changed = false;
        var operation = dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            if (Fresh())
                changed = CommitDock(target, Fresh);
        }));
        try
        {
            await operation.Task.ConfigureAwait(false);
            return changed;
        }
        catch (TaskCanceledException) when (operation.Status == DispatcherOperationStatus.Aborted)
        {
            return false;
        }
    }

    private bool CommitDock(DockBinding binding, Func<bool> stillCurrent)
    {
        var windowHandle = binding.Child;
        // Never position a taskbar-wide popup until its native input region is empty.
        if (!ApplyInputRegion(windowHandle, []) || !stillCurrent())
            return false;

        int style = GetWindowLong(windowHandle, GWL_STYLE);
        int exStyle = GetWindowLong(windowHandle, GWL_EXSTYLE);
        SetWindowLong(windowHandle, GWL_EXSTYLE, exStyle | PopupGuards);
        // Style changes can synchronously re-enter WPF and retire this request.
        if (stillCurrent())
        {
            SetWindowLong(windowHandle, GWL_STYLE, style | WS_POPUP);
            if (stillCurrent() && binding.IsCurrent)
                return true;
        }

        SetWindowLong(windowHandle, GWL_EXSTYLE, exStyle);
        SetWindowLong(windowHandle, GWL_STYLE, style);
        return false;
    }

    private const int PopupGuards = WS_EX_NOPARENTNOTIFY | WS_EX_NOACTIVATE | ToolWindow;

    internal readonly record struct DockBinding(IntPtr Child, IntPtr Tray, IntPtr Owner, uint ThreadId, int ProcessId)
    {
        internal static DockBinding Capture(IntPtr child, IntPtr tray) =>
            new(child, tray, GetWindow(child, GW_OWNER), GetWindowThreadProcessId(tray, out int process), process);

        internal bool HasLocalOwner
        {
            get
            {
                uint thread = GetWindowThreadProcessId(Child, out int pid);
                // WPF may use its own hidden, unowned top-level window for ShowInTaskbar=false.
                return thread != 0 && pid == Environment.ProcessId &&
                    (Owner == 0 || (Owner != Tray && GetWindowThreadProcessId(Owner, out int other) == thread &&
                        pid == other && (GetWindowLong(Owner, GWL_STYLE) & WS_CHILD) == 0 &&
                        GetWindow(Owner, GW_OWNER) == IntPtr.Zero));
            }
        }

        internal bool IsCurrent => Child != IntPtr.Zero && Child != Tray && ThreadId != 0 &&
            this == Capture(Child, Tray) && HasLocalOwner &&
            (GetWindowLong(Child, GWL_STYLE) & (WS_POPUP | WS_CHILD)) == WS_POPUP &&
            (GetWindowLong(Child, GWL_EXSTYLE) & PopupGuards) == PopupGuards;

        internal Task<long?> GetResponseTickAsync(CancellationToken token)
        {
            var target = this;
            return Task.Run<long?>(() => target.IsCurrent && IsTargetWindowResponsive(target.Tray)
                ? Environment.TickCount64 : null, token);
        }
    }

    /// <summary>
    /// 合并给定物理矩形并转移 GDI 区域所有权给窗口，以限制任务栏胶囊窗口的可交互范围。
    /// 调用 <c>SetWindowRgn</c> 时显式传 <c>bRedraw = false</c> 再异步失效本窗口客户区，避免跨进程同步迫使 <c>Shell_TrayWnd</c> 重绘导致任务栏死锁；
    /// 若 GDI 区域构造失败，绝不以 <see cref="IntPtr.Zero"/> 解除裁剪（否则透明全宽窗口会拦截整条任务栏点击），而是回退到 0×0 空区域。
    /// Combines the physical rectangles and transfers the resulting GDI region to the window to constrain its interactive area.
    /// Passes <c>bRedraw = false</c> to <c>SetWindowRgn</c> followed by non-blocking local invalidation so cross-process parent redraws cannot deadlock <c>Shell_TrayWnd</c>;
    /// never clears clipping with <see cref="IntPtr.Zero"/> on failure (which would make the full-width transparent window block all taskbar clicks),
    /// instead falling back safely to an empty 0x0 region.
    /// </summary>
    public bool ApplyInputRegion(IntPtr windowHandle, IReadOnlyList<RECT> rects)
    {
        using var operation = new UiFreezeWatchdog.Operation("Taskbar.Region");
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
