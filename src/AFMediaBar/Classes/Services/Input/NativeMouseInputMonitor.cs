using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Classes.Services;

/// <summary>托盘滚轮事件参数。/ Tray-wheel event arguments.</summary>
public sealed record TrayWheelEventArgs(int Delta, bool IsShiftDown, bool IsLeftButtonDown, bool IsRightButtonDown)
{
    internal long LeftPressId { get; init; }
    internal long RightPressId { get; init; }
}

/// <summary>全局左键事件的屏幕坐标。/ Screen coordinates for a global left-button event.</summary>
public sealed record NativeMouseButtonEventArgs(int ScreenX, int ScreenY);

/// <summary>
/// 通过低级鼠标钩子监听托盘滚轮和全局左键，不拦截系统输入。
/// Watches tray-wheel and global left-button input without consuming system input.
/// </summary>
public sealed class NativeMouseInputMonitor : IDisposable
{
    private readonly ShellTrayIconService _trayIcon;
    private readonly NativeMethods.LowLevelMouseProc _callback;
    private readonly Dispatcher _dispatcher;
    private readonly object _lifecycleGate = new();
    private readonly ManualResetEventSlim _messageLoopReady = new(false);
    private Thread? _hookThread;
    private uint _hookThreadId;
    private IntPtr _hook;
    private volatile bool _disposed;
    // The low bit records whether the current press is held. The upper bits identify the press.
    private long _leftButtonState;
    private long _rightButtonState;

    /// <summary>创建全局鼠标监听器。/ Creates the global mouse monitor.</summary>
    public NativeMouseInputMonitor(ShellTrayIconService trayIcon)
    {
        _trayIcon = trayIcon;
        _callback = OnMouseEvent;
        _dispatcher = Application.Current.Dispatcher;
    }

    public event EventHandler<TrayWheelEventArgs>? WheelChanged;
    public event EventHandler<NativeMouseButtonEventArgs>? LeftButtonPressed;

    /// <summary>鼠标左键当前是否按住（钩子线程维护的物理状态）。 / Whether the left button is currently held, as tracked by the hook thread.</summary>
    public bool IsLeftButtonDown => (Volatile.Read(ref _leftButtonState) & 1) != 0;

    internal long LastLeftButtonPressId => Volatile.Read(ref _leftButtonState) >> 1;

    internal long ActiveLeftButtonPressId
    {
        get
        {
            long state = Volatile.Read(ref _leftButtonState);
            return (state & 1) != 0 ? state >> 1 : 0;
        }
    }

    /// <summary>鼠标右键当前是否按住。 / Whether the right button is currently held.</summary>
    public bool IsRightButtonDown => (Volatile.Read(ref _rightButtonState) & 1) != 0;

    internal long LastRightButtonPressId => Volatile.Read(ref _rightButtonState) >> 1;

    /// <summary>
    /// Shift 当前是否按住。组合键可能是 Shift，而托盘图标与任务栏窗口都不接收键盘事件，因此这里直接读物理键状态。
    /// Whether Shift is currently held. The chord key can be Shift, and neither the tray icon nor the taskbar window receives key
    /// events, so the physical key state is read directly.
    /// </summary>
    public bool IsShiftDown => (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;

    /// <summary>
    /// 指针当前是否停在托盘图标上。悬停状态只能由这里判断：托盘图标是 Shell 图标，
    /// 它的悬停提示不会在指针离开时通知我们，Win32 调用也留在本服务里。
    /// Whether the pointer currently sits on the tray icon. Only this service can judge that: the icon belongs to the Shell, its
    /// hover bubble never tells us when the pointer left, and Win32 calls stay inside this service.
    /// </summary>
    public bool IsPointerOverTray() =>
        _trayIcon.TryGetBounds(out var bounds) &&
        NativeMethods.GetCursorPos(out var point) &&
        bounds.Contains(point.X, point.Y);

    /// <summary>安装低级鼠标钩子。/ Installs the low-level mouse hook.</summary>
    public void Start()
    {
        lock (_lifecycleGate)
        {
            if (_disposed || _hookThread is not null)
            {
                return;
            }

            // A WH_MOUSE_LL callback is dispatched to the thread that installed it. Installing
            // on the WPF thread makes all system mouse input wait while startup is mounting the
            // taskbar window and initializing media services, which causes the visible freeze.
            _hookThread = new Thread(RunHookMessageLoop)
            {
                IsBackground = true,
                Name = "AFMediaBar.MouseHook"
            };
            _hookThread.Start();
        }
    }

    private void RunHookMessageLoop()
    {
        try
        {
            _hookThreadId = NativeMethods.GetCurrentThreadId();
            // PostThreadMessage requires the destination thread to have created its queue.
            NativeMethods.PeekMessage(out _, IntPtr.Zero, 0, 0, NativeMethods.PM_NOREMOVE);
            if (_disposed)
            {
                _messageLoopReady.Set();
                return;
            }

            _hook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_MOUSE_LL,
                _callback,
                NativeMethods.GetModuleHandle(null),
                0);
            _messageLoopReady.Set();
            if (_hook == IntPtr.Zero)
            {
                Debug.WriteLine($"[NativeMouseInputMonitor] Hook failed: {Marshal.GetLastWin32Error()}");
                return;
            }

            while (NativeMethods.GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessage(ref message);
            }
        }
        finally
        {
            var hook = Interlocked.Exchange(ref _hook, IntPtr.Zero);
            if (hook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(hook);
            }

            _hookThreadId = 0;
        }
    }

    private IntPtr OnMouseEvent(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0)
            {
                // 先按消息号做 O(1) 过滤，让 1000 Hz 的 WM_MOUSEMOVE 零封送直接放行。
                // Filter wParam message IDs in O(1) first so 1000 Hz WM_MOUSEMOVE exits with zero struct marshaling.
                var message = unchecked((int)wParam.ToInt64());
                switch (message)
                {
                    case NativeMethods.WM_LBUTTONUP:
                        Volatile.Write(ref _leftButtonState, _leftButtonState & ~1L);
                        break;

                    case NativeMethods.WM_RBUTTONDOWN:
                        Volatile.Write(ref _rightButtonState, (_rightButtonState | 1) + 2);
                        break;

                    case NativeMethods.WM_RBUTTONUP:
                        Volatile.Write(ref _rightButtonState, _rightButtonState & ~1L);
                        break;

                    case NativeMethods.WM_LBUTTONDOWN:
                    {
                        var data = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                        Volatile.Write(ref _leftButtonState, (_leftButtonState | 1) + 2);
                        if (LeftButtonPressed is not null)
                        {
                            var screenX = data.Point.X;
                            var screenY = data.Point.Y;
                            Post(() => LeftButtonPressed?.Invoke(
                                this,
                                new NativeMouseButtonEventArgs(screenX, screenY)));
                        }

                        break;
                    }

                    case NativeMethods.WM_MOUSEWHEEL:
                    {
                        if (WheelChanged is null)
                            break;

                        var data = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                        var screenX = data.Point.X;
                        var screenY = data.Point.Y;
                        // 在钩子线程先用带短 TTL 缓存的托盘边界做命中过滤，避免普通页面滚动高频分配闭包并唤醒 UI Dispatcher。
                        // Hit-test cached tray bounds on the hook thread first so normal desktop scrolling neither allocates closures nor wakes the UI Dispatcher.
                        if (!_trayIcon.TryGetBounds(out var bounds) || !bounds.Contains(screenX, screenY))
                            break;

                        var delta = unchecked((short)(data.MouseData >> 16));
                        var isShiftDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;
                        var isLeftButtonDown = IsLeftButtonDown;
                        var isRightButtonDown = IsRightButtonDown;
                        var leftPressId = LastLeftButtonPressId;
                        var rightPressId = LastRightButtonPressId;
                        Post(() => WheelChanged?.Invoke(this, new TrayWheelEventArgs(
                            delta,
                            isShiftDown,
                            isLeftButtonDown,
                            isRightButtonDown)
                        {
                            LeftPressId = leftPressId,
                            RightPressId = rightPressId
                        }));
                        break;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"[NativeMouseInputMonitor] Callback failed: {exception}");
        }
        finally
        {
            // 钩子只观察托盘图标命中，任何路径都必须继续传递输入。
            // The hook only observes tray hits; every path must forward the input.
        }

        return NativeMethods.CallNextHookEx(_hook, code, wParam, lParam);
    }

    private void Post(Action callback)
    {
        if (_disposed || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _dispatcher.BeginInvoke(callback, DispatcherPriority.Input);
    }

    /// <summary>移除鼠标钩子并清理事件。/ Removes the mouse hook and clears events.</summary>
    public void Dispose()
    {
        Thread? hookThread;
        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            hookThread = _hookThread;
        }

        if (hookThread is not null)
        {
            _messageLoopReady.Wait(TimeSpan.FromSeconds(1));
            var threadId = _hookThreadId;
            if (threadId != 0)
            {
                NativeMethods.PostThreadMessage(
                    threadId,
                    NativeMethods.WM_QUIT,
                    UIntPtr.Zero,
                    IntPtr.Zero);
            }

            hookThread.Join(TimeSpan.FromSeconds(1));
        }

        WheelChanged = null;
        LeftButtonPressed = null;
    }
}
