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

    /// <summary>系统设置变更广播消息（含任务栏对齐与工作区变更）。/ System settings change broadcast (includes taskbar alignment and work-area updates).</summary>
    internal const int WmSettingChange = 0x001A;

    /// <summary>工作区变更参数标识（任务栏停靠边缘或尺寸变更时触发）。/ Work-area parameter flag broadcast when taskbar edge or size changes.</summary>
    internal const int SpiSetWorkArea = 0x002F;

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
