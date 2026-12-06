using System.Runtime.InteropServices;
using Accessibility;
using AFMediaBar.Classes.Interop;
using static AFMediaBar.Classes.Services.BackgroundPlayerWindow;
using static AFMediaBar.Classes.Services.NetEaseClientFavorite;

namespace AFMediaBar.Classes.Services;

internal static class NetEaseProgress
{
    private static readonly SemaphoreSlim Gate = new(1);

    internal static bool CanSeek(int processId)
    {
        var host = NativeMethods.FindWindow(NetEaseMediaProvider.NetEaseWindowClass, null);
        return Owns(host, processId) && !NativeMethods.IsIconic(host);
    }

    internal static bool IsMainWindowForeground(int processId)
    {
        var foreground = NativeMethods.GetForegroundWindow();
        return Owns(foreground, processId) &&
            foreground == NativeMethods.FindWindow(NetEaseMediaProvider.NetEaseWindowClass, null);
    }

    internal static async Task<bool?> TrySeekAsync(int processId, double fraction, Func<bool> stillSelected)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(() => SeekAsync(processId, fraction, stillSelected)).ConfigureAwait(false); }
        finally { Gate.Release(); }
    }

    private static async Task<bool?> SeekAsync(int processId, double fraction, Func<bool> stillSelected)
    {
        var host = NativeMethods.FindWindow(NetEaseMediaProvider.NetEaseWindowClass, null);
        // Restoring an iconic NetEase main window can activate a CEF-owned window.
        // Its notification-area mode keeps a separate, non-iconic host.
        if (!Owns(host, processId) || NativeMethods.IsIconic(host) || !stillSelected()) return null;
        using var background = TryOpen(host, processId);
        if (background is null) return null;
        if (!background.NeedsLayout) return Click(host, processId, fraction, stillSelected);

        for (var attempt = 0; attempt < 4; attempt++)
        {
            await Task.Delay(75).ConfigureAwait(false);
            if (!Owns(host, processId) || !stillSelected()) return null;
            if (Click(host, processId, fraction, stillSelected) is not { } result) continue;
            // CEF handles the click after the native window procedure returns.
            if (result) await Task.Delay(200).ConfigureAwait(false);
            return result;
        }
        return null;
    }

    private static bool? Click(nint host, int processId, double fraction, Func<bool> stillSelected)
    {
        var previousDpi = SetThreadDpiAwarenessContext(-4); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
        try
        {
            var iid = typeof(IAccessible).GUID;
            foreach (var renderer in Renderers(host, processId))
            {
                var acquired = new List<IAccessible>();
                try
                {
                    if (!Owns(renderer, processId) || !NativeMethods.IsWindowVisible(renderer) ||
                        AccessibleObjectFromWindow(renderer, unchecked((uint)-4), ref iid, out var document) != 0 ||
                        document is null || !GetClientRect(renderer, out var client)) continue;
                    acquired.Add(document);
                    var bar = Descendants(document, 18, CancellationToken.None, acquired).Take(420)
                        .FirstOrDefault(node => Role(node) == 20 && Name(node) == "播放进度调节");
                    if (bar is null) continue;

                    document.accLocation(out int left, out int top, out _, out _, 0);
                    bar.accLocation(out int barLeft, out int barTop, out int width, out int height, 0);
                    var x = barLeft - left;
                    var y = barTop - top + height / 2;
                    if (width < 100 || height <= 0 || x < 0 || x + width > client.Right + 2 || y < 0 || y >= client.Bottom)
                        continue;

                    if (!stillSelected() || !Owns(renderer, processId)) return null;
                    // Keep endpoint clicks just inside the track's hit area.
                    var position = Math.Clamp(x + 1 + (int)Math.Round((width - 1) * fraction), x + 1,
                        Math.Min(x + width, client.Right) - 1);
                    var down = SendPointer(renderer, 0x201, 1, position, y);
                    var up = SendPointer(renderer, 0x202, 0, position, y);
                    return down && up;
                }
                finally
                {
                    ReleaseAccessibles(acquired);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidOperationException or
                                   NotSupportedException or ArgumentException or UnauthorizedAccessException)
        {
            // The renderer can be rebuilt while a command is being prepared.
        }
        finally
        {
            if (previousDpi != 0) SetThreadDpiAwarenessContext(previousDpi);
        }
        return null;
    }

}
