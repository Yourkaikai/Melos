using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal sealed record KuwoPlayerReading(string Title, string Artist, bool? Playing);

internal static class KuwoClientControls
{
    private const string WindowClass = "kwmusicmaindlg";
    private const string CaptionMarker = "酷我音乐 ";

    internal static KuwoPlayerReading? Read(CancellationToken token) =>
        FindCurrent(token) is { } current
            ? current.Track with { Playing = KuwoFooter.Read(current.Window)?.Playing }
            : null;

    internal static bool Invoke(MediaTransportCommand command, MediaSnapshot expected, CancellationToken token)
    {
        var current = FindCurrent(token);
        if (current is not { } player || !Matches(player.Track, expected) ||
            KuwoFooter.Read(player.Window) is not { } footer) return false;
        if (command == MediaTransportCommand.Play && footer.Playing ||
            command == MediaTransportCommand.Pause && !footer.Playing) return true;
        var point = command switch
        {
            MediaTransportCommand.Previous => footer.Previous,
            MediaTransportCommand.Next => footer.Next,
            MediaTransportCommand.TogglePlayPause or MediaTransportCommand.Play or MediaTransportCommand.Pause => footer.Play,
            _ => default
        };
        if (point.IsEmpty || !IsCurrent(player.Window, expected, token) || !KuwoFooter.Click(player.Window, point)) return false;
        bool skip = command is MediaTransportCommand.Previous or MediaTransportCommand.Next;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if (token.WaitHandle.WaitOne(160)) token.ThrowIfCancellationRequested();
            if (FindCurrent(token) is not { } after || after.Window != player.Window) return false;
            bool same = Matches(after.Track, expected);
            if (skip && !same) return true;
            if (!skip && (!same || KuwoFooter.Read(after.Window)?.Playing == !footer.Playing)) return same;
        }
        return false;
    }

    internal static bool Matches(KuwoPlayerReading track, MediaSnapshot expected) =>
        string.Equals(track.Title, expected.Title, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(track.Artist, expected.Artist, StringComparison.OrdinalIgnoreCase);

    internal static bool IsCurrent(nint window, MediaSnapshot expected, CancellationToken token) =>
        FindCurrent(token) is { } current && current.Window == window && Matches(current.Track, expected);

    internal static (nint Window, KuwoPlayerReading Track)? FindCurrent(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var window = NativeMethods.FindWindow(WindowClass, null);
        if (window == 0 || NativeMethods.GetWindowThreadProcessId(window, out var pid) == 0) return null;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.ProcessName.Equals("kwmusic", StringComparison.OrdinalIgnoreCase)) return null;
        }
        catch (Exception e) when (e is ArgumentException or Win32Exception or InvalidOperationException) { return null; }

        var caption = new StringBuilder(1024);
        if (GetWindowText(window, caption, caption.Capacity) == 0 || ParseCaption(caption.ToString()) is not { } track)
            return null;
        return (window, track);
    }

    internal static KuwoPlayerReading? ParseCaption(string caption)
    {
        // The native player cycles every character of “酷我音乐 歌名-歌手-” through its window title.
        if (caption.Length <= CaptionMarker.Length + 2) return null;
        var ring = string.Concat(caption, caption);
        int start = ring.IndexOf(CaptionMarker, StringComparison.Ordinal);
        if (start < 0 || start >= caption.Length) return null;
        int nextMarker = ring.IndexOf(CaptionMarker, start + CaptionMarker.Length, StringComparison.Ordinal);
        if (nextMarker >= 0 && nextMarker < start + caption.Length) return null;

        var fields = ring.AsSpan(start + CaptionMarker.Length, caption.Length - CaptionMarker.Length);
        if (fields[^1] != '-') return null;
        fields = fields[..^1];
        int separator = fields.IndexOf('-');
        if (separator < 1) return null;
        // The caption has no escaping. Preserve ambiguous names (e.g. Jay-Z) together.
        if (fields[(separator + 1)..].Contains('-')) return new(fields.ToString(), string.Empty, null);
        var title = fields[..separator].Trim();
        if (title.IsEmpty) return null;
        return new KuwoPlayerReading(title.ToString(), fields[(separator + 1)..].Trim().ToString(), null);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder caption, int capacity);

}

