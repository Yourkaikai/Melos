using System.Runtime.InteropServices;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Classes.Services;

internal enum SettingsActivation { Inactive, Local, Foreground }

/// <summary>
/// SetParent 可能让多个进程共享焦点。只检查当前 UI 线程看到的外部窗口，不枚举桌面上的其他程序。
/// SetParent can share focus across processes. Check only foreign windows in this UI thread's input queue.
/// </summary>
internal readonly record struct SettingsActivationGuard(
    SettingsActivationGuard.Target Active, SettingsActivationGuard.Target Focus, nint Foreground)
{
    internal readonly record struct Target(nint Handle, uint ThreadId, int ProcessId)
    {
        internal bool Foreign => Handle != 0 && ProcessId != Environment.ProcessId;

        internal static Target Read(nint handle)
        {
            if (handle == 0) return default;
            uint thread = NativeMethods.GetWindowThreadProcessId(handle, out int process);
            return new(handle, thread, process);
        }

        internal bool Responsive() => !Foreign || (ThreadId != 0 && this == Read(Handle) &&
            TaskbarDockService.IsTargetWindowResponsive(Handle));
    }

    // 共享队列中，WPF 的 IsActive 不等于已取得系统前台。退出确认需要两者都成立。
    // WPF can be locally active without winning the foreground. Exit confirmation needs both.
    internal static SettingsActivation AfterActivation(bool active, bool activated, nint window, nint foreground) =>
        !active || window == 0 ? SettingsActivation.Inactive :
        activated && window == foreground ? SettingsActivation.Foreground : SettingsActivation.Local;

    internal static SettingsActivationGuard? Capture()
    {
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(NativeMethods.GetCurrentThreadId(), ref info)) return null;
        var active = Target.Read(info.Active);
        var focus = info.Focus == info.Active ? active : Target.Read(info.Focus);
        return active.Foreign || focus.Foreign ? new(active, focus, NativeMethods.GetForegroundWindow()) : null;
    }

    internal bool IsHung => (Focus.Foreign && IsHungAppWindow(Focus.Handle)) ||
        (Active != Focus && Active.Foreign && IsHungAppWindow(Active.Handle));

    internal bool Responsive() => Focus.Responsive() && (Focus == Active || Active.Responsive());

    // 新卡住的窗口可能尚未被系统标记。后台短测并仅给短时忙碌一次重试，绝不稍后无条件抢回焦点。
    // Newly blocked windows can predate the OS hung flag. Probe off the STA and allow only one bounded retry.
    internal static async Task<bool> CanActivateAsync(Func<bool> current, Func<bool> responsive, Func<bool>? fresh = null)
    {
        long start = Environment.TickCount64;
        bool InTime() => Environment.TickCount64 - start <= 500;
        bool Valid() => InTime() && current() && InTime();
        if (!Valid()) return false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            bool answered = await Task.Run(responsive);
            // BUG-1448. Even the last HWND/host check can outlive a good reply.
            // Include it in both budgets, then refresh once for the same click.
            if (!Valid()) return false;
            if (answered && fresh?.Invoke() != false) return true;
            if (!answered && attempt == 0)
            {
                await Task.Delay(130);
                if (!Valid()) return false;
            }
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public NativeMethods.RECT CaretRect;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool IsHungAppWindow(nint handle);
}
