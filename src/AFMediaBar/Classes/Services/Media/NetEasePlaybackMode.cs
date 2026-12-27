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
    public static Task<MediaRepeatMode> ReadAsync() => Task.Run(async () =>
    {
        if (!TryGetPlayer(out var host, out var pid)) return MediaRepeatMode.Unavailable;
        return (await FindButtonAsync(host, pid, 0, keepButton: false).ConfigureAwait(false))?.Mode
            ?? MediaRepeatMode.Unavailable;
    });

    public static Task<bool> CycleAsync(Func<bool> stillSelected) => Task.Run(async () =>
    {
        if (!TryGetPlayer(out var host, out var pid)) return false;
        return await NetEaseProgress.WithModeRendererAsync(host, pid, stillSelected, async (renderer, ready) =>
        {
            var before = await FindButtonAsync(host, pid, renderer, keepButton: true).ConfigureAwait(false);
            if (before?.Button is null) return false;
            try
            {
                if (!ready() || !BackgroundPlayerWindow.Owns(before.Renderer, pid)) return false;
                before.Button.accDoDefaultAction(0);
            }
            catch (COMException)
            {
                // CEF can disconnect the object while dispatching. Only read back, never press twice.
            }
            catch (Exception ex) when (IsUnavailable(ex)) { return false; }
            finally { ReleaseAccessible(before.Button); }

            var attempts = NativeMethods.IsIconic(host) ? 7 : 3;
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                await Task.Delay(130).ConfigureAwait(false);
                if (!ready()) return false;
                var after = FindButton(before.Renderer, pid, keepButton: false, out _);
                if (after is not null && after.Mode != before.Mode) return true;
            }
            return false;
        }).ConfigureAwait(false);
    });

    private sealed record ModeButton(nint Renderer, IAccessible? Button, MediaRepeatMode Mode);

    private static bool IsUnavailable(Exception ex) => ex is COMException or InvalidComObjectException or InvalidCastException or
        NotImplementedException or NotSupportedException or InvalidOperationException or Win32Exception or
        ArgumentException or UnauthorizedAccessException;

    private static bool TryGetPlayer(out nint host, out int pid)
    {
        host = NetEaseTransport.FindPrimaryHost();
        pid = 0;
        if (host == 0 || NativeMethods.GetWindowThreadProcessId(host, out pid) == 0) return false;
        try
        {
            using var player = Process.GetProcessById(pid);
            return player.ProcessName.Equals("cloudmusic", StringComparison.OrdinalIgnoreCase) &&
                   PlayerWindowAccess.CanControl(pid) && BackgroundPlayerWindow.Responsive(host, pid);
        }
        catch (Exception ex) when (IsUnavailable(ex)) { return false; }
    }

    private static async Task<ModeButton?> FindButtonAsync(nint host, int pid, nint attached, bool keepButton)
    {
        IEnumerable<nint> renderers = attached == 0 ? Renderers(host, pid) : [attached];
        foreach (var renderer in renderers)
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (!BackgroundPlayerWindow.Owns(host, pid)) return null;
                var button = FindButton(renderer, pid, keepButton, out var cold);
                if (button is not null) return button;
                if (!cold || attempt == 2) break;
                await Task.Delay(NetEaseProgress.ColdStartRetryDelayMs).ConfigureAwait(false);
            }
        }
        return null;
    }

    private static ModeButton? FindButton(nint renderer, int pid, bool keepButton, out bool cold)
    {
        cold = false;
        if (!BackgroundPlayerWindow.Responsive(renderer, pid)) return null;
        var acquired = new List<IAccessible>();
        IAccessible? preserved = null;
        try
        {
            var iid = typeof(IAccessible).GUID;
            if (AccessibleObjectFromWindow(renderer, unchecked((uint)-4), ref iid, out var document) != 0 ||
                document is null) return null;
            acquired.Add(document);
            if (document.accChildCount <= 0)
            {
                cold = true;
                NetEaseProgress.WakeEmptyDocument(renderer, document, acquired);
                return null;
            }

            // Walk backwards from the footer, never resolve a mode from playlist text.
            var anchor = Descendants(document, 18, CancellationToken.None, acquired).Take(900)
                .FirstOrDefault(node => NetEaseTransport.IsTransportButtonRole(Role(node)) &&
                    NetEaseTransport.ClassifyTransportButton(Name(node)) is
                        NetEaseTransportButtonKind.Previous or NetEaseTransportButtonKind.Next);
            if (anchor?.accParent is not IAccessible transport) return null;
            acquired.Add(transport);
            if (TryFindModeButtonInContainer(transport, 2, acquired, keepButton, out var mode, out preserved))
                return new ModeButton(renderer, preserved, mode);

            if (transport.accParent is not IAccessible stripParent) return null;
            acquired.Add(stripParent);
            if (TryFindModeButtonInContainer(stripParent, 3, acquired, keepButton, out mode, out preserved))
                return new ModeButton(renderer, preserved, mode);
        }
        catch (Exception ex) when (IsUnavailable(ex)) { }
        finally { ReleaseAccessibles(acquired, preserved); }
        return null;
    }

    private static bool TryFindModeButtonInContainer(
        IAccessible container,
        int depth,
        List<IAccessible> acquired,
        bool keepButton,
        out MediaRepeatMode resolvedMode,
        out IAccessible? preservedButton)
    {
        resolvedMode = MediaRepeatMode.Unavailable;
        preservedButton = null;

        foreach (var button in Descendants(container, depth, CancellationToken.None, acquired).Take(96)
            .Where(node => NetEaseTransport.IsTransportButtonRole(Role(node))))
        {
            var buttonName = Name(button);
            var image = Descendants(button, 3, CancellationToken.None, acquired).FirstOrDefault(node => Role(node) == 40);
            var imageName = image is null ? null : Name(image);
            var mode = ResolveMode(buttonName, imageName);
            if (mode == MediaRepeatMode.Unavailable)
                continue;

            resolvedMode = mode;
            preservedButton = keepButton ? button : null;
            return true;
        }

        return false;
    }

    internal static MediaRepeatMode ResolveMode(string? buttonName, string? imageName)
    {
        var primary = ModeFromIcon(buttonName ?? string.Empty);
        var secondary = ModeFromIcon(imageName ?? string.Empty);
        if (primary != MediaRepeatMode.Unavailable && secondary != MediaRepeatMode.Unavailable)
            return primary == secondary ? primary : MediaRepeatMode.Unavailable;

        return primary != MediaRepeatMode.Unavailable ? primary : secondary;
    }

    internal static MediaRepeatMode ModeFromIcon(string icon)
    {
        var trimmed = icon?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return MediaRepeatMode.Unavailable;

        var firstToken = trimmed.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)[0];
        var byToken = ParseExactModeToken(trimmed);
        if (byToken != MediaRepeatMode.Unavailable)
            return byToken;

        if (!string.Equals(firstToken, trimmed, StringComparison.Ordinal))
        {
            var byFirst = ParseExactModeToken(firstToken);
            if (byFirst != MediaRepeatMode.Unavailable)
                return byFirst;
        }

        if (trimmed.Contains("单曲循环", StringComparison.Ordinal) || trimmed.Contains("單曲循環", StringComparison.Ordinal))
            return MediaRepeatMode.One;
        if (trimmed.Contains("列表循环", StringComparison.Ordinal) || trimmed.Contains("列表循環", StringComparison.Ordinal))
            return MediaRepeatMode.All;
        if (trimmed.Contains("随机播放", StringComparison.Ordinal) || trimmed.Contains("隨機播放", StringComparison.Ordinal))
            return MediaRepeatMode.Shuffle;
        if (trimmed.Contains("顺序播放", StringComparison.Ordinal) || trimmed.Contains("順序播放", StringComparison.Ordinal))
            return MediaRepeatMode.Off;
        if (trimmed.Contains("心动模式", StringComparison.Ordinal) || trimmed.Contains("心動模式", StringComparison.Ordinal))
            return MediaRepeatMode.Radar;

        return MediaRepeatMode.Unavailable;
    }

    private static MediaRepeatMode ParseExactModeToken(string token) => token.ToLowerInvariant() switch
    {
        "order" or "sequential" or "顺序播放" or "順序播放" => MediaRepeatMode.Off,
        "loop" or "listloop" or "list_loop" or "列表循环" or "列表循環" => MediaRepeatMode.All,
        "singleloop" or "single_loop" or "single" or "单曲循环" or "單曲循環" => MediaRepeatMode.One,
        "shuffle" or "random" or "随机播放" or "隨機播放" => MediaRepeatMode.Shuffle,
        "heartbeat" or "intelligence" or "radar" or "心动模式" or "心動模式" => MediaRepeatMode.Radar,
        _ => MediaRepeatMode.Unavailable
    };
}
