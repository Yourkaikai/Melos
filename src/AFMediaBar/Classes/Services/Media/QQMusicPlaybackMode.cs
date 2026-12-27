using System.Runtime.InteropServices;
using System.Text;
using Accessibility;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal static class QQMusicPlaybackMode
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly int[] ModeGroupPath = [1, 0, 0, 4, 0, 2, 0];

    public static async Task<MediaRepeatMode> ReadAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(() => Read(FindPlayer(out _))).ConfigureAwait(false); }
        finally { Gate.Release(); }
    }

    public static async Task<bool> CycleAsync(Func<bool> stillSelected)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(() => CycleCoreAsync(stillSelected)).ConfigureAwait(false); }
        finally { Gate.Release(); }
    }

    private static async Task<bool> CycleCoreAsync(Func<bool> stillSelected)
    {
        var window = FindPlayer(out int pid);
        var current = Read(window);
        if (!stillSelected()) return false;
        var singleChoice = current == MediaRepeatMode.One
            ? await QQMusicPlaybackModeMenu.NextAfterSingleAsync(window, pid).ConfigureAwait(false)
            : MediaRepeatMode.Unavailable;
        var next = NextMode(current, singleChoice);
        var argument = next switch
        {
            MediaRepeatMode.One => "1",
            MediaRepeatMode.Off => "2",
            MediaRepeatMode.All => "3",
            MediaRepeatMode.Shuffle => "4",
            MediaRepeatMode.Radar => "5",
            _ => null
        };
        if (argument is null) return false;

        var dispatched = await QQMusicTransport.TryLaunchAsync("/playmode", argument,
                p => p.Id == pid && BackgroundPlayerWindow.Owns(window, pid) && Read(window) == current && stillSelected())
            .ConfigureAwait(false);
        if (dispatched is null) return false;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (attempt != 0) await Task.Delay(80).ConfigureAwait(false);
            NativeMethods.GetWindowThreadProcessId(window, out int owner);
            if (owner != pid) return false;
            if (!stillSelected()) return false;
            if (Read(window) == next) return true;
        }
        return false;
    }

    internal static MediaRepeatMode NextMode(MediaRepeatMode current, MediaRepeatMode singleChoice) => current switch
    {
        MediaRepeatMode.Off => MediaRepeatMode.All,
        MediaRepeatMode.All or MediaRepeatMode.Radar => MediaRepeatMode.One,
        MediaRepeatMode.One when singleChoice == MediaRepeatMode.Radar => MediaRepeatMode.Radar,
        // QQ 22.82 ignores shuffle before writing anything in a radio queue.
        // If the menu is unavailable, keep the ordinary queue's existing cycle.
        MediaRepeatMode.One => MediaRepeatMode.Shuffle,
        MediaRepeatMode.Shuffle => MediaRepeatMode.Off,
        _ => MediaRepeatMode.Unavailable
    };

    internal static nint FindPlayer(out int pid)
    {
        // The title is shared by QQ's daemon and main player, even in the tray. Other
        // TXGuiFoundation windows in this process host the queue, lyrics and tooltips.
        pid = 0;
        const string daemonClass = "QQMusic_Daemon_Wnd";
        var daemon = NativeMethods.FindWindow(daemonClass, null);
        if (daemon == 0 || NativeMethods.FindWindowEx(0, daemon, daemonClass, null) != 0) return 0;
        NativeMethods.GetWindowThreadProcessId(daemon, out pid);
        if (!PlayerWindowAccess.CanControl(pid)) return 0;
        var caption = new StringBuilder(512);
        if (GetWindowText(daemon, caption, caption.Capacity) is not (> 0 and < 511)) return 0;
        string title = caption.ToString();
        nint match = 0, candidate = 0;
        while ((candidate = NativeMethods.FindWindowEx(0, candidate, "TXGuiFoundation", title)) != 0)
        {
            NativeMethods.GetWindowThreadProcessId(candidate, out int owner);
            if (owner != pid) continue;
            if (match != 0) return 0;
            match = candidate;
        }
        return match;
    }

    private static MediaRepeatMode Read(nint hwnd)
    {
        if (!BackgroundPlayerWindow.Responsive(hwnd)) return MediaRepeatMode.Unavailable;
        var iid = typeof(IAccessible).GUID;
        IAccessible? node = null;
        try
        {
            if (AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out node) != 0 || node is null)
                return MediaRepeatMode.Unavailable;

            // QQ 22.82 exposes one push button per mode, stacked in a group. Taking
            // this route avoids scanning hundreds of playlist items on every refresh.
            // Validate the group's contents before interpreting visibility as selection.
            var child = new object[1];
            foreach (var index in ModeGroupPath)
            {
                if (AccessibleChildren(node, index, 1, child, out int count) < 0 || count != 1 ||
                    child[0] is not IAccessible next) return MediaRepeatMode.Unavailable;
                Marshal.ReleaseComObject(node);
                node = next;
            }
            if (node.accChildCount != 5) return MediaRepeatMode.Unavailable;
            var children = new object[5];
            try
            {
                if (AccessibleChildren(node, 0, children.Length, children, out int count) < 0 || count != children.Length)
                    return MediaRepeatMode.Unavailable;
                var buttons = new (string? Name, int State)[children.Length];
                for (int i = 0; i < children.Length; i++)
                {
                    var provider = children[i] as IAccessible ?? node;
                    int id = children[i] switch { IAccessible => 0, int childId when childId > 0 => childId, _ => -1 };
                    if (id < 0) return MediaRepeatMode.Unavailable;
                    if (provider.get_accRole(id) is not 43 || provider.get_accState(id) is not int state)
                        return MediaRepeatMode.Unavailable;
                    buttons[i] = (provider.get_accName(id), state);
                }
                return ResolveButtons(buttons);
            }
            finally
            {
                foreach (var item in children.OfType<IAccessible>()) Marshal.ReleaseComObject(item);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidCastException or
                                          NotImplementedException or UnauthorizedAccessException or ArgumentException)
        {
            return MediaRepeatMode.Unavailable;
        }
        finally { if (node != null) Marshal.ReleaseComObject(node); }
    }

    internal static MediaRepeatMode ResolveButtons(IReadOnlyList<(string? Name, int State)> buttons)
    {
        if (buttons.Count != 5) return MediaRepeatMode.Unavailable;
        var seen = new HashSet<MediaRepeatMode>();
        var selected = MediaRepeatMode.Unavailable;
        foreach (var (name, state) in buttons)
        {
            var mode = name switch
            {
                "顺序播放" => MediaRepeatMode.Off,
                "列表循环" => MediaRepeatMode.All,
                "单曲循环" => MediaRepeatMode.One,
                "随机播放" => MediaRepeatMode.Shuffle,
                "雷达播放" => MediaRepeatMode.Radar,
                _ => MediaRepeatMode.Unavailable
            };
            if (mode == MediaRepeatMode.Unavailable || !seen.Add(mode)) return MediaRepeatMode.Unavailable;
            if ((state & 0x8000) != 0) continue; // STATE_SYSTEM_INVISIBLE
            if (selected != MediaRepeatMode.Unavailable || (state & 1) != 0) return MediaRepeatMode.Unavailable;
            selected = mode;
        }
        return selected;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int capacity);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint hwnd, uint objectId, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible container, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int received);
}
