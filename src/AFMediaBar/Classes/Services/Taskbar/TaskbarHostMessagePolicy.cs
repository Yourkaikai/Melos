using System.Windows.Automation.Provider;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 集中定义任务栏宿主应暂停环境敏感布局和吞掉的窗口消息。
/// Centralizes messages that taskbar hosts use to pause environment-sensitive layout or stop propagation.
/// </summary>
public static class TaskbarHostMessagePolicy
{
    private const int ObjIdClient = -4;

    // At 240 Hz two frames cover just 8 ms. Bound both time and work during Shell activation.
    internal const int DockFrameWindowMs = 48;
    internal const int DockFrameLimit = 12;

    internal static bool CanRecheckDock(bool visible, TaskbarDockService.DockBinding? awaitingOrder,
        TaskbarDockService.DockBinding current) => visible || awaitingOrder == current;

    // BUG-833: the mouse event can precede Shell's raise. Keep the existing
    // six checks and 288 ms animation tail but sample early frames first.
    internal static TimeSpan DockOrderDelay(int remaining) => TimeSpan.FromMilliseconds(remaining switch
    {
        6 => 8,
        5 => 16,
        4 => 24,
        3 => 48,
        2 => 80,
        1 => 112,
        _ => throw new ArgumentOutOfRangeException(nameof(remaining))
    });

    // A top-level tray is a child of the desktop for accessibility events. Raising it
    // can report only a reorder of the desktop's client, with no event on the tray.
    internal static bool IsDesktopReorder(uint type, nint hwnd, int objectId, int childId) =>
        type == NativeMethods.EVENT_OBJECT_REORDER && objectId == ObjIdClient && childId == 0 &&
        hwnd != 0 && hwnd == NativeMethods.GetDesktopWindow();

    // The permanent hook already handles the tray thread. Reject late notifications
    // from an expired check or a binding replaced during Explorer recovery.
    internal static bool IsCrossThreadDockReorder(nint hook, nint activeHook, uint eventThread,
        TaskbarDockService.DockBinding? pressed, TaskbarDockService.DockBinding current) =>
        hook != 0 && hook == activeHook && pressed == current &&
        eventThread != 0 && eventThread != current.ThreadId;

    // Focus may belong to a child button. A repaint/reorder of that button
    // alone is not evidence that the tray's top-level Z order changed.
    internal static bool IsDockOrderEvent(uint type, bool tray, bool focusedChild) =>
        tray && type is NativeMethods.EVENT_SYSTEM_FOREGROUND or NativeMethods.EVENT_OBJECT_SHOW or
            NativeMethods.EVENT_OBJECT_REORDER or NativeMethods.EVENT_OBJECT_FOCUS ||
        focusedChild && type == NativeMethods.EVENT_OBJECT_FOCUS;

    // Shell buttons can be added, removed or regrouped without moving the tray itself.
    // Ignore focus, selection and progress changes inside the same WinEvent range.
    internal static bool IsLayoutEvent(uint type, int objectId) =>
        (objectId == NativeMethods.OBJID_WINDOW &&
         type is NativeMethods.EVENT_OBJECT_SHOW or NativeMethods.EVENT_OBJECT_HIDE or
             NativeMethods.EVENT_OBJECT_REORDER or NativeMethods.EVENT_OBJECT_LOCATIONCHANGE) ||
        (objectId == ObjIdClient && type == NativeMethods.EVENT_OBJECT_REORDER);

    internal static bool IsClassicSearchOrWeather(ReadOnlySpan<char> className) =>
        className is "TrayDummySearchControl" or "DynamicContent2";

    internal static bool IsLayoutChildClass(string className) => IsClassicSearchOrWeather(className) || className is
        "Start" or "TrayNotifyWnd" or "WorkerW" or "ClockButton" or "ReBarWindow32" or "MSTaskSwWClass" or "MSTaskListWClass" or
        "TrayButton" or "Button" or "ToolbarWindow32" or "Windows.UI.Composition.DesktopWindowContentBridge";

    /// <summary>系统设置变更广播消息（含任务栏对齐与工作区变更）。/ System settings change broadcast (includes taskbar alignment and work-area updates).</summary>
    internal const int WmSettingChange = 0x001A;

    /// <summary>工作区变更参数标识（任务栏停靠边缘或尺寸变更时触发）。/ Work-area parameter flag broadcast when taskbar edge or size changes.</summary>
    internal const int SpiSetWorkArea = 0x002F;

    /// <summary>应用激活态变更消息（wParam == 0 表示切换到其他应用）。/ Application activation state message (wParam == 0 indicates deactivation to another app).</summary>
    internal const int WmActivateApp = 0x001C;

    /// <summary>系统取消模态/拖动捕获消息。/ System message requesting cancellation of active modal state or mouse capture.</summary>
    internal const int WmCancelMode = 0x001F;

    /// <summary>鼠标捕获变更通知消息。/ Mouse capture change notification message.</summary>
    internal const int WmCaptureChanged = 0x0215;

    /// <summary>鼠标点击激活查询消息。/ Mouse-click activation query message.</summary>
    internal const int WmMouseActivate = 0x0021;

    /// <summary>不激活窗口且保留鼠标消息的返回值。/ Return value that prevents activation while preserving the mouse message.</summary>
    internal const int MaNoActivate = 3;

    /// <summary>判断消息是否要求立刻取消正在进行的任务栏拖动并释放鼠标捕获。/ Determines whether a message requires immediate cancellation of an active taskbar drag and mouse capture release.</summary>
    public static bool ShouldCancelDrag(int message) => message is WmCancelMode or WmCaptureChanged;

    /// <summary>
    /// 在系统取消操作、捕获转移或应用失去激活时释放控件的鼠标捕获。
    /// Release pointer capture when input is cancelled, transferred or deactivated.
    /// </summary>
    public static bool ShouldReleasePointerCapture(int message, nint wParam) =>
        message is WmCancelMode or WmCaptureChanged || (message == WmActivateApp && wParam == nint.Zero);

    /// <summary>
    /// 点击独立胶囊时保留原窗口的焦点。
    /// Keep focus with the active application when pressing the independent popup.
    /// </summary>
    public static bool ShouldPreventMouseActivation(int message) => message == WmMouseActivate;

    /// <summary>判断消息是否表示 DPI 或显示环境正在变化。/ Determines whether a message represents a DPI or display-environment change.</summary>
    public static bool IsEnvironmentChange(int message) =>
        message is NativeMethods.WM_DPICHANGED or NativeMethods.WM_DPICHANGED_AFTERPARENT or NativeMethods.WM_DISPLAYCHANGE;

    /// <summary>
    /// 判断 <c>WM_SETTINGCHANGE</c> 是否涉及任务栏设置（如 Win11 居中/靠左切换、任务栏停靠边缘或工作区变更）。
    /// Determines whether a <c>WM_SETTINGCHANGE</c> message affects taskbar placement (such as Win11 TaskbarAl toggle, taskbar edge, or work-area change).
    /// </summary>
    public static bool IsTaskbarSettingChange(int message, nint wParam, string? settingName)
    {
        if (message != WmSettingChange)
            return false;

        return unchecked((int)wParam) == SpiSetWorkArea ||
               string.Equals(settingName, "TraySettings", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>判断消息是否应由任务栏宿主拦截。/ Determines whether a message should be intercepted by the taskbar host.</summary>
    public static bool ShouldSuppressPropagation(int message, nint lParam)
    {
        if (message == NativeMethods.WM_GETOBJECT)
        {
            // Object IDs occupy the low DWORD even when a 64-bit caller zero-extends lParam.
            int objectId = unchecked((int)lParam);
            return objectId != AutomationInteropProvider.RootObjectId && objectId != ObjIdClient;
        }

        return message is NativeMethods.WM_SHOWWINDOW or NativeMethods.WM_WINDOWPOSCHANGING or
            NativeMethods.WM_NCCALCSIZE or NativeMethods.WM_IME_SETCONTEXT or NativeMethods.WM_IME_NOTIFY;
    }
}
