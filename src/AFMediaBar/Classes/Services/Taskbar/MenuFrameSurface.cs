using System.Runtime.InteropServices;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 只读子窗，仅由临时显示进程的原生消息线程创建和销毁。
/// One disabled child on the disposable display process's native message thread.
/// </summary>
internal sealed class MenuFrameSurface : IDisposable
{
    private const string ClassName = "Melos.InPlaceFrame";
    private const int WS_DISABLED = 0x08000000;
    private const int WS_EX_NOPARENTNOTIFY = 0x04, WS_EX_LAYERED = 0x80000;
    private const uint WM_MOUSEACTIVATE = 0x21, WM_NCHITTEST = 0x84, WM_NCDESTROY = 0x82, WM_QUIT = 0x12;
    private const int MA_NOACTIVATE = 3, HTTRANSPARENT = -1;
    private const uint ULW_ALPHA = 2;
    private readonly nint _instance = GetModuleHandle(null);
    private readonly Procedure _procedure;
    private readonly MenuFrameCursor _cursor = new();
    internal void UpdateCursor(MenuFrame frame) => _cursor.Update(_window, frame);
    private nint _window;
    private bool _registered, _destroyed;

    internal MenuFrameFailure Failure { get; private set; } = MenuFrameFailure.Unknown;

    private bool Fail(MenuFrameFailure step)
    {
        Failure = step;
        return false;
    }

    internal MenuFrameSurface() => _procedure = Handle;

    internal bool CreateHidden(MenuFrame frame)
    {
        var windowClass = new WindowClass
        {
            Instance = _instance,
            ProcedurePointer = Marshal.GetFunctionPointerForDelegate(_procedure),
            Name = ClassName
        };
        _registered = RegisterClassW(ref windowClass) != 0;
        if (!_registered || !MenuFrameHost.CanReserve(frame)) return false;

        // BUG-1461. A new child is only created while the tray is on the ordinary
        // desktop. It has no bitmap, no input and no visible area. No WPF parent.
        _window = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOPARENTNOTIFY | WS_EX_NOACTIVATE,
            ClassName, null, WS_CHILD | WS_DISABLED, 0, 0, 0, 0, frame.Tray, 0, _instance, 0);
        if (_window == 0) return Fail(Marshal.GetLastPInvokeError() == 5
            ? MenuFrameFailure.CreateDenied : MenuFrameFailure.Create);
        return (!_destroyed && GetParent(_window) == frame.Tray && !IsWindowVisible(_window)) ||
            Fail(MenuFrameFailure.InitialBounds);
    }

    internal bool Paint(MenuFrame frame, POINT origin, byte[] pixels)
    {
        Failure = MenuFrameFailure.Unknown;
        if (_destroyed || _window == 0 || GetParent(_window) != frame.Tray || IsWindowVisible(_window) ||
            !SetWindowPos(_window, 0, origin.X, origin.Y, frame.Width, frame.Height,
                SWP_NOACTIVATE | SWP_NOZORDER | SWP_NOSENDCHANGING) || !AtOriginalPixels(frame))
            return Fail(MenuFrameFailure.InitialBounds);
        if (!Upload(frame.Width, frame.Height, pixels)) return Fail(MenuFrameFailure.Paint);
        return AtOriginalPixels(frame) || Fail(MenuFrameFailure.PaintBounds);
    }

    internal bool Refresh(MenuFrame frame, byte[] pixels)
    {
        Failure = MenuFrameFailure.Unknown;
        if (!frame.IsRefresh || !frame.IsValid || pixels is null || pixels.Length != frame.ByteCount)
            return Fail(MenuFrameFailure.Paint);
        if (!IsAt(frame)) return Fail(MenuFrameFailure.DisplayBounds);
        if (!Upload(frame.Width, frame.Height, pixels)) return Fail(MenuFrameFailure.Paint);
        return IsAt(frame) || Fail(MenuFrameFailure.PaintBounds);
    }

    private bool Upload(int width, int height, byte[] pixels)
    {
        var info = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32, biCompression = BI_RGB
            }
        };
        nint dc = CreateCompatibleDC(0);
        if (dc == 0) return false;
        nint bitmap = 0, previous = 0;
        try
        {
            bitmap = CreateDIBSection(dc, ref info, DIB_RGB_COLORS, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0) return false;
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            previous = SelectObject(dc, bitmap);
            if (previous == 0 || previous == -1) return false;
            var size = new POINT { X = width, Y = height };
            var src = default(POINT);
            var blend = new Blend { ConstantAlpha = 255, AlphaFormat = 1 };
            // Null destination keeps the already checked parent-client origin.
            return UpdateLayeredWindow(_window, 0, 0, ref size, dc, ref src, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            if (previous != 0 && previous != -1) SelectObject(dc, previous);
            if (bitmap != 0) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    internal bool Hide()
    {
        _cursor.Reset();
        // Discard the retained compositor pixels before acknowledging withdrawal.
        return !_destroyed && _window != 0 &&
            SetWindowPos(_window, 0, 0, 0, 0, 0, SWP_HIDEWINDOW | SWP_NOACTIVATE |
                SWP_NOZORDER | SWP_NOMOVE | SWP_NOSIZE | SWP_NOSENDCHANGING) &&
            !IsWindowVisible(_window) && Upload(1, 1, [0, 0, 0, 0]);
    }

    internal bool Show(MenuFrame frame)
    {
        if (!AtOriginalPixels(frame) || !MenuFrameHost.StillCovered(frame)) return Fail(MenuFrameFailure.Uncovered);
        if (!SetWindowPos(_window, 0, 0, 0, 0, 0,
                SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOSENDCHANGING | SWP_NOMOVE | SWP_NOSIZE))
            return Fail(MenuFrameFailure.Show);
        return IsAt(frame) || Fail(MenuFrameFailure.DisplayBounds);
    }

    private bool AtOriginalPixels(MenuFrame frame) =>
        !_destroyed && _window != 0 && GetParent(_window) == frame.Tray &&
        GetWindowRect(_window, out var bounds) && bounds.Equals(frame.Paint);

    internal bool IsAt(MenuFrame frame) => AtOriginalPixels(frame) && IsWindowVisible(_window);

    internal bool Pump()
    {
        for (int i = 0; i < 32 && !_destroyed && PeekMessage(out var message, 0, 0, 0, 1); ++i)
        {
            if (message.Message == WM_QUIT) return false;
            DispatchMessage(ref message);
        }
        return !_destroyed;
    }

    private nint Handle(nint hwnd, uint message, nuint w, nint l)
    {
        if (message == WM_MOUSEACTIVATE) return MA_NOACTIVATE;
        if (message == WM_NCHITTEST) return HTTRANSPARENT;
        if (message == MenuFrameCursor.Reply)
        {
            _cursor.Answer(l, (nint)w);
            return 0;
        }
        if (message == WM_NCDESTROY) _destroyed = true;
        return DefWindowProcW(hwnd, message, w, l);
    }

    public void Dispose()
    {
        _cursor.Reset();
        if (!_destroyed && _window != 0) DestroyWindow(_window);
        _window = 0;
        if (_registered) UnregisterClassW(ClassName, _instance);
        _registered = false;
        GC.KeepAlive(_procedure);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint Procedure(nint hwnd, uint message, nuint w, nint l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        internal uint Style;
        internal nint ProcedurePointer;
        internal int ClassBytes, WindowBytes;
        internal nint Instance, Icon, Cursor, Background, Menu;
        internal string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blend
    {
        internal byte Operation, Flags, ConstantAlpha, AlphaFormat;
    }

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassW(ref WindowClass windowClass);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClassW(string name, nint instance);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(int exStyle, string className, string? name, int style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint DefWindowProcW(nint hwnd, uint message, nuint w, nint l);
    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(nint hwnd, nint dst, nint position, ref POINT size,
        nint dc, ref POINT origin, uint key, ref Blend blend, uint flags);
}
