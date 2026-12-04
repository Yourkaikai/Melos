using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Accessibility;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal sealed record KugouClientState(double Position, double Duration, DateTimeOffset UpdatedAt, MediaRepeatMode RepeatMode);

internal static class KugouClientControls
{
    private const string WindowClass = "kugou_ui";
    private const string WindowSuffix = " - 酷狗音乐";
    private const int SliderRole = 51;
    private const int LinkRole = 30;
    private const int TextRole = 41;
    private const int ButtonRole = 43;
    private static readonly SemaphoreSlim Access = new(1, 1);

    private sealed record PlayerView(nint Handle, int ProcessId, KugouClientState State, IAccessible? ModeButton);

    internal static bool IsSource(string? sourceId) =>
        string.Equals(sourceId, "kugou", StringComparison.OrdinalIgnoreCase);

    internal static async Task<KugouClientState?> ReadAsync(MediaSnapshot snapshot, CancellationToken token)
    {
        if (!IsPlayable(snapshot) || !Access.Wait(0, token))
            return null;

        try
        {
            return await Task.Run(() => ReadPlayer(snapshot, token)?.State, token).ConfigureAwait(false);
        }
        finally
        {
            Access.Release();
        }
    }

    internal static async Task<bool?> CycleModeAsync(MediaSnapshot snapshot, CancellationToken token)
    {
        if (!IsPlayable(snapshot) || !await Access.WaitAsync(TimeSpan.FromMilliseconds(800), token).ConfigureAwait(false))
            return null;

        try
        {
            return await Task.Run(async () =>
            {
                var before = ReadPlayer(snapshot, token);
                if (before?.ModeButton is null || FindModeMenu(before.ProcessId) != 0 ||
                    !MatchesCaption(ReadCaption(before.Handle), snapshot.Title, snapshot.Artist))
                    return (bool?)null;

                var (requestedMode, menuLabel) = before.State.RepeatMode switch
                {
                    MediaRepeatMode.All => (MediaRepeatMode.Shuffle, "随机播放"),
                    MediaRepeatMode.Shuffle => (MediaRepeatMode.One, "单曲循环"),
                    MediaRepeatMode.One => (MediaRepeatMode.Once, "单曲播放"),
                    MediaRepeatMode.Once => (MediaRepeatMode.Off, "顺序播放"),
                    _ => (MediaRepeatMode.All, "列表循环")
                };
                try
                {
                    token.ThrowIfCancellationRequested();
                    before.ModeButton.accDoDefaultAction(0);
                    for (var attempt = 0; attempt < 4; attempt++)
                    {
                        await Task.Delay(100, token).ConfigureAwait(false);
                        var menu = FindModeMenu(before.ProcessId);
                        if (menu == 0 || OpenAccessibility(menu) is not { } popup)
                            continue;
                        var matches = Children(popup).SelectMany(Children).Where(item =>
                            Role(item) == ButtonRole && Name(item) == menuLabel && (Convert.ToInt32(item.get_accState(0)) & 1) == 0)
                            .Take(2).ToArray();
                        if (matches.Length != 1 || !MatchesCaption(ReadCaption(before.Handle), snapshot.Title, snapshot.Artist))
                            return false;

                        token.ThrowIfCancellationRequested();
                        try { matches[0].accDoDefaultAction(0); }
                        catch (COMException)
                        {
                            // An invoked menu item can close its own accessibility object before the call returns.
                        }
                        for (var check = 0; check < 3; check++)
                        {
                            await Task.Delay(120, token).ConfigureAwait(false);
                            if (ReadPlayer(snapshot, token) is { } after && after.Handle == before.Handle &&
                                after.State.RepeatMode == requestedMode)
                                return true;
                        }
                        return false;
                    }
                }
                catch (Exception error) when (IsAccessibilityFailure(error))
                {
                    return false;
                }
                return false;
            }, token).ConfigureAwait(false);
        }
        finally
        {
            Access.Release();
        }
    }

    private static bool IsPlayable(MediaSnapshot snapshot) =>
        snapshot.IsConnected && IsSource(snapshot.SourceId) && !string.IsNullOrWhiteSpace(snapshot.Title);

    private static PlayerView? ReadPlayer(MediaSnapshot snapshot, CancellationToken token)
    {
        try
        {
            var (hwnd, processId) = FindWindow(snapshot);
            if (hwnd == 0 || OpenAccessibility(hwnd) is not { } root)
                return null;

            var footer = FindFooter(root, 3, token);
            if (footer is null)
                return null;

            var groups = Children(footer);
            var modeButton = groups.SelectMany(Children).Select(Children)
                .Where(items => items.Any(item => Role(item) == SliderRole && Name(item) == "音量"))
                .SelectMany(items => items).FirstOrDefault(item => Role(item) == ButtonRole && ReadMode(Name(item)) != MediaRepeatMode.Unavailable);
            foreach (var group in groups)
            {
                token.ThrowIfCancellationRequested();
                // The title and clock share the same now-playing group. Other tracks in the open page are outside it.
                var items = Children(group).SelectMany(Children).ToArray();
                if (!HasTrack(items, snapshot))
                    continue;

                foreach (var candidate in items.SelectMany(Children))
                {
                    if (Role(candidate) == TextRole && TryReadClock(Name(candidate), out var position, out var duration) &&
                        MatchesCaption(ReadCaption(hwnd), snapshot.Title, snapshot.Artist))
                        return new PlayerView(hwnd, processId, new KugouClientState(position, duration,
                            DateTimeOffset.UtcNow, modeButton is null ? MediaRepeatMode.Unavailable : ReadMode(Name(modeButton))), modeButton);
                }
            }
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
            // Client shutdown and page replacement can invalidate accessibility objects between reads.
        }
        return null;
    }

    private static bool IsAccessibilityFailure(Exception error) => error is COMException or InvalidComObjectException or
        InvalidOperationException or ArgumentException or Win32Exception or NotImplementedException;

    private static IAccessible? OpenAccessibility(nint hwnd)
    {
        var iid = typeof(IAccessible).GUID;
        return NetEaseClientFavorite.AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out var value) == 0
            ? value : null;
    }

    private static bool HasTrack(IAccessible[] group, MediaSnapshot snapshot)
    {
        var title = group.SelectMany(Children).Any(item =>
            Role(item) == LinkRole && string.Equals(Name(item), snapshot.Title.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!title)
            return false;

        return string.IsNullOrWhiteSpace(snapshot.Artist) || group.Any(item => Role(item) == LinkRole &&
            NetEaseClientFavorite.SameArtist(Name(item), snapshot.Artist));
    }

    private static IAccessible? FindFooter(IAccessible node, int depth, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var children = Children(node);
        if (children.Any(child => Role(child) == SliderRole && Name(child) == "进度"))
            return node;
        if (depth == 0)
            return null;

        foreach (var child in children.Reverse())
        {
            if (Role(child) is ButtonRole or LinkRole or SliderRole or TextRole || Name(child) == "内嵌页")
                continue;
            if (FindFooter(child, depth - 1, token) is { } footer)
                return footer;
        }
        return null;
    }

    private static IAccessible[] Children(IAccessible node)
    {
        var count = Math.Min(node.accChildCount, 96);
        if (count <= 0)
            return [];
        var buffer = new object[count];
        return AccessibleChildren(node, 0, count, buffer, out var received) < 0
            ? [] : buffer.Take(received).OfType<IAccessible>().ToArray();
    }

    private static int Role(IAccessible node) => Convert.ToInt32(node.get_accRole(0), CultureInfo.InvariantCulture);
    private static string Name(IAccessible node) => node.get_accName(0) ?? string.Empty;

    private static (nint Window, int ProcessId) FindWindow(MediaSnapshot snapshot)
    {
        nint match = 0;
        var processId = 0;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            var className = new StringBuilder(32);
            if (NativeMethods.GetClassName(hwnd, className, className.Capacity) == 0 || className.ToString() != WindowClass ||
                !MatchesCaption(ReadCaption(hwnd), snapshot.Title, snapshot.Artist) ||
                NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0)
                return true;

            try
            {
                using var process = Process.GetProcessById(pid);
                if (!process.ProcessName.Equals("KuGou", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return true;
            }
            if (match == 0)
            {
                match = hwnd;
                processId = pid;
                return true;
            }
            match = 0;
            return false;
        }, 0);
        return (match, processId);
    }

    private static nint FindModeMenu(int processId)
    {
        nint menu = 0;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0 ||
                pid != processId || ReadCaption(hwnd) != "播放模式")
                return true;
            menu = hwnd;
            return false;
        }, 0);
        return menu;
    }

    private static MediaRepeatMode ReadMode(string name) => name switch
    {
        "顺序播放" => MediaRepeatMode.Off,
        "单曲播放" => MediaRepeatMode.Once,
        "列表循环" => MediaRepeatMode.All,
        "单曲循环" => MediaRepeatMode.One,
        "随机播放" => MediaRepeatMode.Shuffle,
        _ => MediaRepeatMode.Unavailable
    };

    internal static bool MatchesCaption(string caption, string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(title))
            return false;

        return string.Equals(caption.Trim(), title.Trim() + WindowSuffix, StringComparison.OrdinalIgnoreCase) ||
               (!string.IsNullOrWhiteSpace(artist) && string.Equals(caption.Trim(),
                   title.Trim() + " - " + artist.Trim() + WindowSuffix, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool TryReadClock(string clock, out double position, out double duration)
    {
        position = duration = 0;
        var values = clock.Split('/', StringSplitOptions.TrimEntries);
        if (values.Length != 2 || !TryReadTime(values[0], out var left) || !TryReadTime(values[1], out var right) ||
            right <= 0 || left > right)
            return false;

        (position, duration) = (left, right);
        return true;
    }

    private static bool TryReadTime(string raw, out double seconds)
    {
        seconds = 0;
        var fields = raw.Split(':');
        if (fields.Length is not (2 or 3))
            return false;
        for (var index = 0; index < fields.Length; index++)
        {
            if (!int.TryParse(fields[index], NumberStyles.None, CultureInfo.InvariantCulture, out var part) ||
                part < 0 || (index > 0 && part >= 60))
                return false;
            seconds = seconds * 60 + part;
        }
        return true;
    }

    private static string ReadCaption(nint hwnd)
    {
        var value = new StringBuilder(512);
        GetWindowText(hwnd, value, value.Capacity);
        return value.ToString();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder output, int length);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible container, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int received);
}
