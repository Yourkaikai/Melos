using System.Runtime.InteropServices;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Classes.Services;

internal sealed class BackgroundPlayerWindow(nint window, int processId, int temporaryStyle, int restoreCommand) : IDisposable
{
    private const int ExtendedStyle = -20;
    private const int Layered = 0x80000;
    private const int NoActivate = 0x08000000;

    internal bool NeedsLayout => temporaryStyle != 0;

    internal static BackgroundPlayerWindow? TryOpen(nint window, int processId)
    {
        if (!Owns(window, processId) || !IsWindowEnabled(window)) return null;

        var visible = NativeMethods.IsWindowVisible(window);
        if (visible && !NativeMethods.IsIconic(window)) return new(window, processId, 0, 0);

        // The player may report geometry but drop pointer messages while minimized.
        // Resume its window layout with a transparent, nonactivated window.
        var style = NativeMethods.GetWindowLong(window, ExtendedStyle);
        if ((style & Layered) != 0) return null;
        var changes = Layered | (NoActivate & ~style);
        NativeMethods.SetWindowLong(window, ExtendedStyle, style | changes);
        if ((NativeMethods.GetWindowLong(window, ExtendedStyle) & changes) != changes ||
            !SetLayeredWindowAttributes(window, 0, 0, 2))
        {
            NativeMethods.SetWindowLong(window, ExtendedStyle, style);
            return null;
        }
        DwmFlush();
        NativeMethods.ShowWindow(window, 4); // SW_SHOWNOACTIVATE
        return new(window, processId, changes, visible ? 7 : 0); // SW_SHOWMINNOACTIVE / SW_HIDE
    }

    public void Dispose()
    {
        if (temporaryStyle == 0 || !Owns(window, processId)) return;
        if (!Owns(NativeMethods.GetForegroundWindow(), processId))
        {
            NativeMethods.ShowWindow(window, restoreCommand);
            DwmFlush();
        }
        NativeMethods.SetWindowLong(window, ExtendedStyle,
            NativeMethods.GetWindowLong(window, ExtendedStyle) & ~temporaryStyle);
    }

    internal static bool Owns(nint window, int processId) => window != 0 && processId > 0 &&
        NativeMethods.GetWindowThreadProcessId(window, out var owner) != 0 && owner == processId;

    internal static bool SendPointer(nint window, uint message, nint buttons, int x, int y)
    {
        nint point = (ushort)x | (y << 16);
        return SendMessageTimeoutW(window, message, buttons, point, 2, 300, out _) != 0;
    }

    [DllImport("user32.dll")]
    internal static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")]
    internal static extern bool GetClientRect(nint window, out NativeMethods.RECT rect);
    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nint word, nint point, uint flags,
        uint timeout, out nint result);
    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}
