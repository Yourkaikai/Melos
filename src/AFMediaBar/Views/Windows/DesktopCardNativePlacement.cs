using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Views.Windows;

// WM_DPICHANGED can synchronously replace the rectangle in a move across displays.
// Once the HWND has adopted its new scale, correct that substitution at most once.
internal static class DesktopCardNativePlacement
{
    internal static bool Apply(nint handle, Rect bounds, bool topmost = false, bool show = false)
    {
        if (handle == 0 || bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return false;
        int x = (int)Math.Round(bounds.X), y = (int)Math.Round(bounds.Y);
        int width = Math.Max(1, (int)Math.Round(bounds.Width));
        int height = Math.Max(1, (int)Math.Round(bounds.Height));
        uint flags = NativeMethods.SWP_NOACTIVATE;
        if (!topmost) flags |= NativeMethods.SWP_NOZORDER;
        if (show) flags |= NativeMethods.SWP_SHOWWINDOW;
        if (!NativeMethods.SetWindowPos(handle, topmost ? -1 : 0, x, y, width, height, flags))
            return false;
        if (!NativeMethods.GetWindowRect(handle, out var actual)) return false;
        if (actual.Left == x && actual.Top == y && actual.Right - x == width && actual.Bottom - y == height)
            return true;
        return NativeMethods.SetWindowPos(handle, 0, x, y, width, height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }
}
