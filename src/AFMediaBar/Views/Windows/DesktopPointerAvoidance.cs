using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Views.Windows;

// WPF opacity can lag input by a compositor frame. Yield native hit testing
// immediately, then wait for the pointer to leave the original window bounds.
// Restoring on MouseLeave would repeatedly hide and reveal the same player.
internal sealed class DesktopPointerAvoidance
{
    internal event Action<bool>? HiddenChanged;
    private Window? _hidden;
    private DispatcherTimer? _timer;
    internal bool IsHidden => _hidden != null;

    private static bool Enabled => SettingsManager.Current.Interaction.AvoidPointerOnDesktop &&
        (NativeMethods.GetAsyncKeyState(0x11) & 0x8000) == 0; // Ctrl also recovers an already hidden player.

    internal bool TryHide(Window player)
    {
        if (IsHidden || !Enabled || !player.IsVisible || player.Opacity != 1 ||
            Mouse.Captured != null || Mouse.LeftButton != MouseButtonState.Released ||
            Mouse.RightButton != MouseButtonState.Released || Mouse.MiddleButton != MouseButtonState.Released)
            return false;

        var handle = new WindowInteropHelper(player).Handle;
        if (handle == 0) return false;
        int style = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
        if ((style & NativeMethods.WS_EX_TRANSPARENT) != 0) return false;
        NativeMethods.SetWindowLong(handle, NativeMethods.GWL_EXSTYLE, style | NativeMethods.WS_EX_TRANSPARENT);
        _hidden = player;
        _timer ??= new DispatcherTimer(DispatcherPriority.Background, player.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(80)
        };
        _timer.Tick += CheckPointer;
        _timer.Start();
        player.Opacity = 0;
        HiddenChanged?.Invoke(true);
        return true;
    }

    private void CheckPointer(object? sender, EventArgs args)
    {
        if (_hidden is not { } player) return;
        if (Enabled && player.IsVisible && player.WindowState == WindowState.Normal &&
            NativeMethods.GetCursorPos(out var cursor) &&
            NativeMethods.GetWindowRect(new WindowInteropHelper(player).Handle, out var bounds) &&
            ContainsPointer(bounds, cursor))
            return;
        Restore();
    }

    internal static bool ContainsPointer(NativeMethods.RECT bounds, NativeMethods.POINT cursor) =>
        cursor.X >= bounds.Left && cursor.X < bounds.Right && cursor.Y >= bounds.Top && cursor.Y < bounds.Bottom;

    internal void Restore()
    {
        if (_hidden is not { } player) return;
        _hidden = null;
        _timer!.Stop();
        _timer.Tick -= CheckPointer;
        var handle = new WindowInteropHelper(player).Handle;
        if (handle == 0) return;
        int style = NativeMethods.GetWindowLong(handle, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(handle, NativeMethods.GWL_EXSTYLE, style & ~NativeMethods.WS_EX_TRANSPARENT);
        player.Opacity = 1;
        HiddenChanged?.Invoke(false);
    }
}
