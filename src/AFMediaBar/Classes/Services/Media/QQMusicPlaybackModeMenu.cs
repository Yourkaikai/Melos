using System.Runtime.InteropServices;
using System.Windows.Automation;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using static AFMediaBar.Classes.Services.BackgroundPlayerWindow;

namespace AFMediaBar.Classes.Services;

internal static class QQMusicPlaybackModeMenu
{
    // Both queue types call their selected mode 单曲循环. Only QQ's current
    // menu distinguishes the radar queue from the ordinary four-mode queue.
    internal static async Task<MediaRepeatMode> NextAfterSingleAsync(nint player, int pid)
    {
        if (!Owns(player, pid) || !PlayerWindowAccess.CanControl(pid)) return MediaRepeatMode.Unavailable;
        nint opened = 0;
        bool addedLayer = false, clicked = false;
        const int layered = 0x80000;
        BackgroundPlayerWindow? background = null;
        try
        {
            var existing = FindMenu(player, pid);
            if (existing != 0) return ReadChoices(existing);

            background = TryOpen(player, pid);
            if (background == null) return MediaRepeatMode.Unavailable;
            if (background.NeedsLayout)
            {
                if (!background.NotifyLayoutVisible()) return MediaRepeatMode.Unavailable;
                await Task.Delay(150).ConfigureAwait(false);
            }
            // QQ's song-detail view slides its transport buttons outside the window
            // when idle. A local mouse move reveals them without moving the cursor.
            if (!RevealControls(player, pid)) return MediaRepeatMode.Unavailable;
            await Task.Delay(240).ConfigureAwait(false);
            existing = FindMenu(player, pid);
            if (existing != 0) return ReadChoices(existing);
            if (!OpenFromSingleButton(player, pid)) return MediaRepeatMode.Unavailable;
            clicked = true;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                opened = FindMenu(player, pid);
                if (opened != 0)
                {
                    var style = NativeMethods.GetWindowLong(opened, -20);
                    if ((style & layered) == 0)
                    {
                        NativeMethods.SetWindowLong(opened, -20, style | layered);
                        addedLayer = true;
                        SetLayeredWindowAttributes(opened, 0, 0, 2);
                    }
                    return ReadChoices(opened);
                }
                await Task.Delay(15).ConfigureAwait(false);
            }
            return MediaRepeatMode.Unavailable;
        }
        catch (Exception ex) when (ex is COMException or ElementNotAvailableException or
                                   InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            return MediaRepeatMode.Unavailable;
        }
        finally
        {
            try
            {
                if (clicked && opened == 0) opened = FindMenu(player, pid);
                if (opened != 0 && IsPlayerMenu(opened, player, pid))
                {
                    NativeMethods.ShowWindow(opened, 0);
                    if (addedLayer && IsPlayerMenu(opened, player, pid))
                        NativeMethods.SetWindowLong(opened, -20, NativeMethods.GetWindowLong(opened, -20) & ~layered);
                }
            }
            finally { background?.Dispose(); }
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetWindowDpiAwarenessContext(nint window);

    internal static bool RevealControls(nint player, int pid)
    {
        var dpi = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(player));
        try
        {
            return Owns(player, pid) && GetClientRect(player, out var rect) && rect.Right > 0 && rect.Bottom > 20 &&
                   SendPointer(player, 0x200, 0, rect.Right / 2, rect.Bottom - 20);
        }
        finally { if (dpi != 0) SetThreadDpiAwarenessContext(dpi); }
    }

    private static bool OpenFromSingleButton(nint player, int pid)
    {
        var dpi = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(player));
        try
        {
            var buttons = AutomationElement.FromHandle(player).FindAll(TreeScope.Descendants,
                new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.NameProperty, "单曲循环")));
            if (buttons.Count != 1 || !buttons[0].Current.IsEnabled) return false;
            var bounds = buttons[0].Current.BoundingRectangle;
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return false;
            var point = new NativeMethods.POINT
            {
                X = (int)(bounds.Left + bounds.Width / 2),
                Y = (int)(bounds.Top + bounds.Height / 2)
            };
            if (!Owns(player, pid) || !NativeMethods.ScreenToClient(player, ref point) ||
                !GetClientRect(player, out var rect) || point.X < 0 || point.X >= rect.Right ||
                point.Y < 0 || point.Y >= rect.Bottom) return false;
            return SendPointer(player, 0x200, 0, point.X, point.Y) &&
                   SendPointer(player, 0x201, 1, point.X, point.Y) &&
                   SendPointer(player, 0x202, 0, point.X, point.Y);
        }
        finally { if (dpi != 0) SetThreadDpiAwarenessContext(dpi); }
    }

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(nint window, uint key, byte alpha, int flags);

    private static nint FindMenu(nint player, int pid)
    {
        nint candidate = 0;
        while ((candidate = NativeMethods.FindWindowEx(0, candidate, null, "播放模式选择")) != 0)
            if (NativeMethods.IsWindowVisible(candidate) && IsPlayerMenu(candidate, player, pid)) return candidate;
        return 0;
    }

    private static bool IsPlayerMenu(nint menu, nint player, int pid) =>
        Owns(menu, pid) && GetWindow(menu, 4) == player; // GW_OWNER

    private static MediaRepeatMode ReadChoices(nint menu)
    {
        var texts = AutomationElement.FromHandle(menu).FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
        return NextFromLabels(texts.Cast<AutomationElement>().Select(text => text.Current.Name));
    }

    internal static MediaRepeatMode NextFromLabels(IEnumerable<string> labels)
    {
        var modes = labels.Where(label => label is "雷达播放" or "列表循环" or "顺序播放" or "随机播放" or "单曲循环")
            .ToHashSet(StringComparer.Ordinal);
        if (modes.SetEquals(["雷达播放", "单曲循环"])) return MediaRepeatMode.Radar;
        if (modes.SetEquals(["随机播放", "顺序播放", "单曲循环", "列表循环"])) return MediaRepeatMode.Shuffle;
        return MediaRepeatMode.Unavailable;
    }

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);
}
