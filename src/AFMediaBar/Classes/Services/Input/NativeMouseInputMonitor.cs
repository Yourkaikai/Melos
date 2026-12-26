using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services.Audio;

namespace AFMediaBar.Classes.Services;

/// <summary>托盘滚轮事件参数。/ Tray-wheel event arguments.</summary>
public sealed record TrayWheelEventArgs(int Delta, bool IsShiftDown, bool IsLeftButtonDown, bool IsRightButtonDown)
{
    internal long LeftPressId { get; init; }
    internal long RightPressId { get; init; }
    internal AudioInteractionService.VolumeContext? VolumeContext { get; init; }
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
    private readonly NativeMethods.HookProc _callback;
    private readonly Dispatcher _dispatcher;
    private readonly object _lifecycleGate = new();
    private readonly ManualResetEventSlim _messageLoopReady = new(false);
    private Thread? _hookThread;
    private uint _hookThreadId;
    private IntPtr _hook;
    private volatile bool _disposed;
    private const uint RefreshHook = 0x8000 + 185;
    private void QueueHookRefresh()
    {
        var id = Volatile.Read(ref _hookThreadId);
        if (!_disposed && id != 0) NativeMethods.PostThreadMessage(id, RefreshHook, UIntPtr.Zero, IntPtr.Zero);
    }

    private static long ReadButton(long value, int key) =>
        (value & 1) != 0 && (NativeMethods.GetAsyncKeyState(key) & 0x8000) == 0 ? value & ~1L : value;
    // The low bit records whether the current press is held. The upper bits identify the press.
    private long _leftButtonState;
    private long _rightButtonState;
    internal TrayWheelDispatch TrayWheel { get; }

    /// <summary>创建全局鼠标监听器。/ Creates the global mouse monitor.</summary>
    public NativeMouseInputMonitor(ShellTrayIconService trayIcon)
    {
        _trayIcon = trayIcon;
        _callback = OnMouseEvent;
        _dispatcher = Application.Current.Dispatcher;
        TrayWheel = new(trayIcon.Bounds, () => IsShiftDown, Post, e => WheelChanged?.Invoke(this, e));
    }

    public event EventHandler<TrayWheelEventArgs>? WheelChanged;
    public event EventHandler<NativeMouseButtonEventArgs>? LeftButtonPressed;

    /// <summary>鼠标左键当前是否按住（钩子线程维护的物理状态）。 / Whether the left button is currently held, as tracked by the hook thread.</summary>
    public bool IsLeftButtonDown => (ReadButton(Volatile.Read(ref _leftButtonState), 1) & 1) != 0;

    internal long LastLeftButtonPressId => Volatile.Read(ref _leftButtonState) >> 1;

    internal long ActiveLeftButtonPressId
    {
        get
        {
            long state = ReadButton(Volatile.Read(ref _leftButtonState), 1);
            return (state & 1) != 0 ? state >> 1 : 0;
        }
    }

    /// <summary>鼠标右键当前是否按住。 / Whether the right button is currently held.</summary>
    public bool IsRightButtonDown => (ReadButton(Volatile.Read(ref _rightButtonState), 2) & 1) != 0;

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
    public async ValueTask<bool> IsPointerOverTrayAsync()
    {
        var area = await _trayIcon.ReadInteractionBoundsAsync(out var version);
        return !_disposed && area is { } bounds && _trayIcon.Bounds.IsCurrent(version) &&
            NativeMethods.GetCursorPos(out var point) && bounds.Contains(point.X, point.Y);
    }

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
            ProcessMemoryTrimmer.LongCollection += QueueHookRefresh;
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
                if (message.Message == RefreshHook && !_disposed)
                {
                    var fresh = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _callback,
                        NativeMethods.GetModuleHandle(null), 0);
                    if (fresh != IntPtr.Zero)
                        NativeMethods.UnhookWindowsHookEx(Interlocked.Exchange(ref _hook, fresh));
                    continue;
                }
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

                    case NativeMethods.WM_MOUSEHWHEEL when IsShiftDown:
                case NativeMethods.WM_MOUSEWHEEL:
                    {
                        if (WheelChanged is null)
                            break;

                        var data = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                        TrayWheel.Observe(data.Point.X, data.Point.Y, unchecked((short)(data.MouseData >> 16)),
                            ReadButton(Volatile.Read(ref _leftButtonState), 1), ReadButton(Volatile.Read(ref _rightButtonState), 2));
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

        ProcessMemoryTrimmer.LongCollection -= QueueHookRefresh;
        TrayWheel.Stop();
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
