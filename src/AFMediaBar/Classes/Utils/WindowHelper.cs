// Window helpers, ported from FluentFlyout
// (https://github.com/ManualDinosaur/FluentFlyout, GPL-3.0-or-later).
using System.Windows.Interop;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Utils;

/// <summary>
/// 提供窗口激活和可见性相关的 Win32 适配操作。
/// Provides Win32 adapters for window activation and visibility behavior.
/// </summary>
public static class WindowHelper
{
    // Routed mouse events may originate from an inline (Run/Span) inside the lyric TextBlock.
    internal static DependencyObject? GetInputParent(DependencyObject source) => source switch
    {
        ContentElement content => ContentOperations.GetParent(content) ?? (content as FrameworkContentElement)?.Parent,
        System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D => System.Windows.Media.VisualTreeHelper.GetParent(source),
        _ => LogicalTreeHelper.GetParent(source)
    };

    /// <summary>设置窗口不激活样式。/ Sets the no-activate window style.</summary>
    public static void SetNoActivate(Window window) // prevent window from stealing focus
    {
        window.ShowActivated = false;

        void ApplyNoActivateStyle()
        {
            var helper = new WindowInteropHelper(window);
            if (helper.Handle == IntPtr.Zero)
                return;

            SetWindowLong(helper.Handle, GWL_EXSTYLE, GetWindowLong(helper.Handle, GWL_EXSTYLE) | WS_EX_NOACTIVATE);
            if (HwndSource.FromHwnd(helper.Handle) is { } source)
                source.DpiChanged += OnPassiveWindowDpiChanged;
        }

        window.SourceInitialized += (sender, e) => ApplyNoActivateStyle();
        ApplyNoActivateStyle();
    }

    // WPF applies the suggested rectangle during WM_DPICHANGED using its own nested
    // SetWindowPos without SWP_NOACTIVATE. WS_EX_NOACTIVATE and WINDOWPOSCHANGING alone
    // do not stop that second call. Veto only this HWND on this UI thread for one dispatch.
    internal static void MarkCardAsToolWindow(nint handle)
    {
        const int toolWindow = 0x80;
        if (handle != 0) SetWindowLong(handle, GWL_EXSTYLE, GetWindowLong(handle, GWL_EXSTYLE) | toolWindow);
    }

    internal static bool GuardDpiActivation(bool noActivate, bool inactive) => noActivate || inactive;

    internal static void OnPassiveWindowDpiChanged(object? sender, HwndDpiChangedEventArgs e)
    {
        if (sender is not HwndSource source || source.IsDisposed || source.Dispatcher.HasShutdownStarted)
            return;
        nint target = source.Handle;
        bool Guard() => GuardDpiActivation((GetWindowLong(target, GWL_EXSTYLE) & WS_EX_NOACTIVATE) != 0,
            source.RootVisual is Window { IsActive: false });
        if (target == 0 || !Guard())
            return;

        const int whCbt = 5;
        HookProc callback = (code, window, data) => IsPassiveActivation(code, window, target) &&
            Guard()
            ? 1 : CallNextHookEx(0, code, window, data);
        nint hook = 0;

        void Release()
        {
            var pending = Interlocked.Exchange(ref hook, 0);
            if (pending != 0)
                UnhookWindowsHookEx(pending);
            GC.KeepAlive(callback);
        }

        // Queue cleanup first. The dispatcher runs it before processing another input.
        var cleanup = source.Dispatcher.InvokeAsync(Release, DispatcherPriority.Send);
        cleanup.Aborted += (_, _) => Release();
        if (cleanup.Status == DispatcherOperationStatus.Pending)
            hook = SetWindowsHookEx(whCbt, callback, 0, GetCurrentThreadId());
    }

    internal static bool IsPassiveActivation(int code, nint window, nint target)
    {
        const int hcbtActivate = 5;
        return code == hcbtActivate && target != 0 && window == target;
    }

    /// <summary>
    /// 临时切换分层窗口的鼠标穿透；任务栏移动期间使用它，避免子窗口抢走 Explorer 的边缘触发与显隐输入。
    /// Temporarily toggles mouse transparency for a layered window; taskbar motion uses it so the child cannot steal Explorer's
    /// edge-trigger and reveal/hide input.
    /// </summary>
    public static void SetInputTransparent(Window window, bool transparent)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;

        var style = GetWindowLong(handle, GWL_EXSTYLE);
        var next = transparent ? style | WS_EX_TRANSPARENT : style & ~WS_EX_TRANSPARENT;
        if (next != style)
            SetWindowLong(handle, GWL_EXSTYLE, next);
    }

    /// <summary>通过 Win32 显示或隐藏窗口。/ Shows or hides a window through Win32.</summary>
    public static void SetVisibility(Window window, bool visible) // show/hide without the WPF Visibility delay
    {
        var handle = new WindowInteropHelper(window).Handle;
        SetWindowPos(handle, 0, 0, 0, 0, 0,
            (uint)(SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | (visible ? SWP_SHOWWINDOW : SWP_HIDEWINDOW)));
    }
}
