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
        var attempts = NativeMethods.IsIconic(before.Host) ? 7 : 3;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            await Task.Delay(130).ConfigureAwait(false);
            if (FindButton(keepButton: false) is { } after && after.Host == before.Host && after.Mode != before.Mode)
                return true;
        }
        // A minimized renderer can report the old mode until its next repaint.
        // Leave the client's window in place and let the next panel refresh read it.
        return false;
    });

    private sealed record ModeButton(nint Host, IAccessible? Button, MediaRepeatMode Mode);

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
                for (var wakeAttempt = 0; wakeAttempt < 2; wakeAttempt++)
                {
                    var acquired = new List<IAccessible>();
                    IAccessible? preserved = null;
                    var needsColdStartRetry = false;
                    try
                    {
                        if (AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out var document) != 0 ||
                            document is null)
                            break;
                        acquired.Add(document);

                        if (wakeAttempt == 0 && document.accChildCount <= 0)
                        {
                            needsColdStartRetry = true;
                            continue;
                        }

                        // The mode button is in the footer's transport strip next to 'pre'.
                        // Search from the end of the tree to avoid traversing the playlist.
                        var previous = Descendants(document, 18, CancellationToken.None, acquired).Take(420)
                            .FirstOrDefault(node => Role(node) == 43 && Name(node) == "pre");
                        if (previous?.accParent is not IAccessible transport)
                            break;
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
                                return new ModeButton(host, preserved, mode);
                            }
                        }
                        break;
                    }
                    finally
                    {
                        ReleaseAccessibles(acquired, preserved);
                        if (needsColdStartRetry)
                        {
                            Thread.Sleep(350);
                        }
                    }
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
