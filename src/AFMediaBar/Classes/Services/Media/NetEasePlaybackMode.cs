using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Accessibility;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using static AFMediaBar.Classes.Services.NetEaseClientFavorite;

namespace AFMediaBar.Classes.Services;

internal static class NetEasePlaybackMode
{
    public static Task<MediaRepeatMode> ReadAsync() =>
        Task.Run(() => FindButton(keepButton: false)?.Mode ?? MediaRepeatMode.Unavailable);

    public static Task<bool> CycleAsync() => Task.Run(async () =>
    {
        if (FindButton(keepButton: true) is not { } before)
            return false;
        try
        {
            before.Button?.accDoDefaultAction(0);
        }
        catch (COMException)
        {
            // Repainting the CEF button can disconnect the object during dispatch.
            // A second press would change the mode a second time.
        }
        catch (Exception ex) when (ex is InvalidComObjectException or NotImplementedException or NotSupportedException or
                                   InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            ReleaseAccessible(before.Button);
        }
        for (int attempt = 0; attempt < 3; attempt++)
        {
            await Task.Delay(130).ConfigureAwait(false);
            if (FindButton(keepButton: false) is { } after && after.Host == before.Host && after.Mode != before.Mode)
                return true;
        }
        return await ConfirmMinimizedChangeAsync(before).ConfigureAwait(false);
    });

    private sealed record ModeButton(nint Host, int ProcessId, IAccessible? Button, MediaRepeatMode Mode);

    // A minimized CEF renderer can keep an old accessibility tree indefinitely.
    // Only an explicit mode click may request a fresh frame, after the single
    // native button press. Ordinary panel polling never changes the window.
    private static async Task<bool> ConfirmMinimizedChangeAsync(ModeButton before)
    {
        const int extendedStyle = -20;
        const int layered = 0x80000;
        if (!NativeMethods.IsIconic(before.Host) || !OwnsHost(before))
            return false;
        var style = NativeMethods.GetWindowLong(before.Host, extendedStyle);
        var wasLayered = (style & layered) != 0;
        uint color = 0, flags = 0;
        byte alpha = 0;
        if (wasLayered && !GetLayeredWindowAttributes(before.Host, out color, out alpha, out flags))
            return false;

        var placement = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(before.Host, ref placement))
            return false;
        if (!wasLayered)
        {
            NativeMethods.SetWindowLong(before.Host, extendedStyle, style | layered);
            if ((NativeMethods.GetWindowLong(before.Host, extendedStyle) & layered) == 0)
                return false;
        }

        var restored = false;
        var userActivatedPlayer = false;
        try
        {
            if (!SetLayeredWindowAttributes(before.Host, 0, 0, 2) || !NativeMethods.IsIconic(before.Host))
                return false;
            DwmFlush();
            NativeMethods.ShowWindow(before.Host, 4); // SW_SHOWNOACTIVATE
            restored = true;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                await Task.Delay(75).ConfigureAwait(false);
                userActivatedPlayer |= IsPlayerForeground(before.ProcessId);
                if (FindButton(keepButton: false) is { } after && after.Host == before.Host && after.Mode != before.Mode)
                    return true;
            }
            return false;
        }
        finally
        {
            if (OwnsHost(before))
            {
                // Only a user bringing Cloud Music forward overrides its original
                // minimized state. Switching to another app still leaves it minimized.
                if (restored && !NativeMethods.IsIconic(before.Host) && !userActivatedPlayer &&
                    !IsPlayerForeground(before.ProcessId))
                {
                    placement.ShowCommand = 7; // SW_SHOWMINNOACTIVE, retaining the original restore bounds/flags.
                    if (!SetWindowPlacement(before.Host, ref placement))
                        NativeMethods.ShowWindow(before.Host, 7);
                    DwmFlush();
                }
                if (wasLayered)
                    SetLayeredWindowAttributes(before.Host, color, alpha, flags);
                else
                    NativeMethods.SetWindowLong(before.Host, extendedStyle,
                        NativeMethods.GetWindowLong(before.Host, extendedStyle) & ~layered);
            }
        }
    }

    private static bool OwnsHost(ModeButton before) =>
        NativeMethods.FindWindow(NetEaseMediaProvider.NetEaseWindowClass, null) == before.Host &&
        NativeMethods.GetWindowThreadProcessId(before.Host, out var pid) != 0 && pid == before.ProcessId;

    private static bool IsPlayerForeground(int pid) =>
        NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out var activePid) != 0 &&
        activePid == pid;

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Length, Flags, ShowCommand;
        public int MinX, MinY, MaxX, MaxY;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(nint window, ref WindowPlacement placement);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPlacement(nint window, ref WindowPlacement placement);
    [DllImport("user32.dll")]
    private static extern bool GetLayeredWindowAttributes(nint window, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);
    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    private static ModeButton? FindButton(bool keepButton)
    {
        try
        {
            var host = NativeMethods.FindWindow(NetEaseMediaProvider.NetEaseWindowClass, null);
            if (host == 0 || NativeMethods.GetWindowThreadProcessId(host, out var pid) == 0)
                return null;
            using var player = Process.GetProcessById(pid);
            if (!player.ProcessName.Equals("cloudmusic", StringComparison.OrdinalIgnoreCase))
                return null;

            var iid = typeof(IAccessible).GUID;
            foreach (var hwnd in Renderers(host, pid))
            {
                var acquired = new List<IAccessible>();
                IAccessible? preserved = null;
                try
                {
                    if (AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out var document) != 0 ||
                        document is null)
                        continue;
                    acquired.Add(document);

                    // The mode button is in the footer's transport strip next to 'pre'.
                    // Search from the end of the tree to avoid traversing the playlist.
                    var previous = Descendants(document, 18, CancellationToken.None, acquired).Take(420)
                        .FirstOrDefault(node => Role(node) == 43 && Name(node) == "pre");
                    if (previous?.accParent is not IAccessible transport)
                        continue;
                    acquired.Add(transport);
                    foreach (var button in Descendants(transport, 2, CancellationToken.None, acquired).Where(node => Role(node) == 43))
                    {
                        var mode = ModeFromIcon(Name(button));
                        if (mode == MediaRepeatMode.Unavailable)
                            continue;
                        var image = Descendants(button, 3, CancellationToken.None, acquired).FirstOrDefault(node => Role(node) == 40);
                        if (image is not null && ModeFromIcon(Name(image)) == mode)
                        {
                            preserved = keepButton ? button : null;
                            return new ModeButton(host, pid, preserved, mode);
                        }
                    }
                }
                finally
                {
                    ReleaseAccessibles(acquired, preserved);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or NotImplementedException or
                                   NotSupportedException or InvalidOperationException or Win32Exception or
                                   ArgumentException or UnauthorizedAccessException)
        {
            // The client may be closing or rebuilding its playback surface.
        }
        return null;
    }

    internal static MediaRepeatMode ModeFromIcon(string icon) => icon switch
    {
        "order" => MediaRepeatMode.Off,
        "loop" => MediaRepeatMode.All,
        "singleloop" => MediaRepeatMode.One,
        "shuffle" => MediaRepeatMode.Shuffle,
        _ => MediaRepeatMode.Unavailable
    };
}
