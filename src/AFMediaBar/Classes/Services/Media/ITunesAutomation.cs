using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using AFMediaBar.Classes.Interop;
using System.Runtime.InteropServices;
using System.Windows.Media;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 仅访问当前 Windows 会话中已运行的 iTunes。所有自动化对象限于一次后台调用。
/// Talks to a running desktop iTunes in this session. No automation object outlives its worker call.
/// </summary>
internal static class ITunesAutomation
{
    internal const string Source = "iTunes.exe";
    internal delegate bool Connect(Func<bool> valid, Func<object, string, bool> action);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int GetActiveObject(in Guid clsid, IntPtr reserved,
        [MarshalAs(UnmanagedType.IUnknown)] out object? instance);

    // The iTunes.Application ProgID is not a prerequisite for reaching the running
    // object or a registered local class factory. Never activate an in-process DLL.
    internal static readonly Guid ApplicationClass = new("DC0C2640-1415-4644-875C-6F4D769839BA");
    private static readonly Guid DispatchInterface = new("00020400-0000-0000-C000-000000000046");
    private const uint LocalServer = 4;
    private const int ObjectUnavailable = unchecked((int)0x800401E3);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid,
        [MarshalAs(UnmanagedType.IDispatch)] out object? instance);

    internal static bool WithRunningPlayer(Func<bool> valid, Func<object, string, bool> action)
    {
        using var current = Process.GetCurrentProcess();
        var processes = Process.GetProcessesByName("iTunes");
        try
        {
            var candidates = processes.Where(p => p.SessionId == current.SessionId &&
                PlayerWindowAccess.CreationTime(p.Id) > 0).Take(2).ToArray();
            return candidates is [var process] && WithPlayer(process, ApplicationClass, valid, action);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or
            UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(nint window);

    internal static bool CanActivate(string className, bool enabled, bool hung) =>
        enabled && !hung && string.Equals(className, "iTunes", StringComparison.OrdinalIgnoreCase);

    private static nint ActiveApplicationWindow(Process process)
    {
        // MainWindowHandle ignores hidden tray windows and may return a modal
        // dialog during library shutdown. Require one enabled iTunes main HWND.
        var pid = process.Id;
        nint main = 0;
        bool ambiguous = false;
        var name = new StringBuilder(256);
        NativeMethods.EnumWindows((window, _) =>
        {
            if (!BackgroundPlayerWindow.Owns(window, pid) ||
                NativeMethods.GetClassName(window, name, name.Capacity) <= 0) return true;
            var cls = name.ToString();
            if (cls == "#32770" && NativeMethods.IsWindowVisible(window))
            {
                ambiguous = true;
                return false;
            }
            if (!CanActivate(cls, IsWindowEnabled(window), IsHungAppWindow(window))) return true;
            if (main != 0)
            {
                ambiguous = true;
                return false;
            }
            main = window;
            return true;
        }, 0);
        return !ambiguous && main != 0 && BackgroundPlayerWindow.Responsive(main, pid) && IsWindowEnabled(main)
            ? main : 0;
    }

    // A ROT lookup can outlive the request. Never start a fresh activation for a retired poll.
    internal static bool CanUseLocalServer(Func<bool> valid, Func<nint> window, Func<bool> idle)
    {
        if (!valid()) return false;
        var main = window();
        return main != 0 && idle() && window() == main && valid();
    }

    internal static bool WithPlayer(Process process, Guid clsid, Func<bool> valid, Func<object, string, bool> action)
    {
        var created = PlayerWindowAccess.CreationTime(process.Id);
        if (created == 0 || !valid()) return false;
        object? app = null;
        try
        {
            var instance = $"{process.Id}/{created}";
            int hr = GetActiveObject(in clsid, IntPtr.Zero, out app);
            if (hr == ObjectUnavailable)
            {
                // Some editions only expose a class factory. Do not start a player during discovery.
                // Refuse a replacement dialog even when the original process still owns it.
                if (!PlayerWindowAccess.CanControl(process.Id) ||
                    !CanUseLocalServer(() => valid() && PlayerWindowAccess.CreationTime(process.Id) == created,
                        () => ActiveApplicationWindow(process), () => process.WaitForInputIdle(0)))
                    return false;
                hr = CoCreateInstance(in clsid, IntPtr.Zero, LocalServer, in DispatchInterface, out app);
            }
            Marshal.ThrowExceptionForHR(hr);
            return app is not null && PlayerWindowAccess.CreationTime(process.Id) == created && valid() && action(app, instance);
        }
        finally { Release(app); }
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    // Late binding avoids a client-side Apple interop assembly. The player itself
    // can still require its registered type library to serve IDispatch requests.
    private static object? Invoke(object owner, string member, BindingFlags flags, params object[] args) =>
        owner.GetType().InvokeMember(member, flags | BindingFlags.Instance | BindingFlags.Public,
            null, owner, args, CultureInfo.InvariantCulture);

    private static object? Get(object owner, string name) => Invoke(owner, name, BindingFlags.GetProperty);
    private static object? Optional(object owner, string name)
    {
        try { return Get(owner, name) is { } value && value is not DBNull ? value : null; }
        catch (Exception ex) when (MemberUnavailable(ex)) { return null; }
    }

    private static bool MemberUnavailable(Exception ex) =>
        ex is MissingMemberException or COMException or TargetInvocationException;

    private static int Number(object? value) => Convert.ToInt32(value, CultureInfo.InvariantCulture);
    private static string Text(object? value) => (value as string)?.Trim() ?? string.Empty;

    private readonly record struct Song(string Id, string Title, string Artist, string Album, int Duration)
    {
        internal bool Matches(MediaSnapshot? sample) => sample is not null &&
            sample.ITunesRecordingId == Id && sample.Title == Title && sample.Artist == Artist &&
            sample.LyricsAlbum == Album && sample.Duration == Duration;
    }

    private static Song Identify(object track, string instance)
    {
        int databaseId = Number(Optional(track, "TrackDatabaseID"));
        int trackId = Number(Optional(track, "TrackID"));
        int playlistId = Number(Optional(track, "PlaylistID"));
        return new($"{instance}/{databaseId}/{playlistId}/{trackId}", Text(Get(track, "Name")),
            Text(Optional(track, "Artist")), Text(Optional(track, "Album")),
            Math.Max(0, Number(Optional(track, "Duration"))));
    }

    private static Song? CurrentSong(object app, string instance)
    {
        var track = Get(app, "CurrentTrack");
        try { return track is null ? null : Identify(track, instance); }
        finally { Release(track); }
    }

    internal static MediaSnapshot? Read(object app, string instance, MediaSnapshot? previous, Func<bool> valid,
        bool retryCover = false)
    {
        var track = Get(app, "CurrentTrack");
        try
        {
            if (track is null || !valid()) return null;
            var song = Identify(track, instance);
            if (song.Title.Length == 0) return null;
            var playing = Number(Optional(app, "PlayerState")) is 1 or 2 or 3;
            var mode = PlaylistMode(app, null);
            var ms = Optional(app, "PlayerPositionMS");
            var seconds = ms is null ? Optional(app, "PlayerPosition") : null;
            var time = DateTimeOffset.UtcNow;
            var position = ms is null ? Number(seconds) : Number(ms) / 1000d;
            if (!valid()) return null;
            var cover = song.Matches(previous) && !retryCover ? previous!.Artwork : ReadCover(track);
            // Artwork export and a slow playlist can span a track change. Discard the entire mixed read.
            if (!valid() || CurrentSong(app, instance) != song) return null;
            return MediaSnapshot.Disconnected with
            {
                IsConnected = true, IsPlaying = playing, CanPlayPause = true, CanSkipNext = true, CanSkipPrevious = true,
                SourceId = Source, SourceName = "iTunes", Title = song.Title, Artist = song.Artist, LyricsAlbum = song.Album,
                ITunesRecordingId = song.Id, Artwork = cover, TimelineUpdatedAt = time,
                Duration = song.Duration, Position = Math.Clamp(position, 0, song.Duration),
                CanSeek = song.Duration > 0 && (ms is not null || seconds is not null) && position >= 0,
                RepeatMode = mode, CanChangeRepeat = mode != MediaRepeatMode.Unavailable
            };
        }
        finally { Release(track); }
    }

    private static ImageSource? ReadCover(object track)
    {
        object? collection = null, art = null;
        string? path = null;
        try
        {
            collection = Optional(track, "Artwork");
            if (collection is null || Number(Get(collection, "Count")) < 1) return null;
            art = Invoke(collection, "Item", BindingFlags.GetProperty, 1);
            if (art is null) return null;
            var suffix = Number(Optional(art, "Format")) switch { 2 => ".png", 3 => ".bmp", _ => ".jpg" };
            path = Path.Combine(Path.GetTempPath(), $"melos-itunes-{Guid.NewGuid():N}{suffix}");
            Invoke(art, "SaveArtworkToFile", BindingFlags.InvokeMethod, path);
            return new FileInfo(path).Length is > 0 and <= 12 * 1024 * 1024
                ? ArtworkLoader.DecodeThumbnailBytes(File.ReadAllBytes(path), 0, updateCurrentHash: false, CancellationToken.None).Image
                : null;
        }
        catch (Exception ex) when (MemberUnavailable(ex) || ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            if (path is not null)
            {
                try { File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            Release(art);
            Release(collection);
        }
    }

    internal static bool Transport(object app, MediaTransportCommand command, Func<bool> valid)
    {
        var method = command switch
        {
            MediaTransportCommand.Play => "Play",
            MediaTransportCommand.Pause => "Pause",
            MediaTransportCommand.TogglePlayPause => "PlayPause",
            MediaTransportCommand.Previous => "PreviousTrack",
            MediaTransportCommand.Next => "NextTrack",
            _ => null
        };
        if (method is null || !valid()) return false;
        Invoke(app, method, BindingFlags.InvokeMethod);
        return true;
    }

    internal static bool Seek(object app, string instance, MediaSnapshot expected, double seconds, Func<bool> valid)
    {
        if (!expected.CanSeek || !double.IsFinite(seconds) || seconds < 0 || seconds > expected.Duration) return false;
        var milliseconds = seconds <= int.MaxValue / 1000d && Optional(app, "PlayerPositionMS") is not null;
        if (CurrentSong(app, instance) is not { } song || !song.Matches(expected) || !valid()) return false;
        Invoke(app, milliseconds ? "PlayerPositionMS" : "PlayerPosition", BindingFlags.SetProperty,
            (int)Math.Round(milliseconds ? seconds * 1000 : seconds, MidpointRounding.AwayFromZero));
        return valid() && CurrentSong(app, instance) == song;
    }

    internal static bool CycleMode(object app, string instance, MediaSnapshot expected, Func<bool> valid) =>
        PlaylistMode(app, () => CurrentSong(app, instance) is { } song && song.Matches(expected) && valid())
            != MediaRepeatMode.Unavailable;

    // The player exposes repeat and shuffle independently. Only change fields the active playlist permits.
    private static MediaRepeatMode PlaylistMode(object app, Func<bool>? change)
    {
        object? playlist = null;
        try
        {
            playlist = Optional(app, "CurrentPlaylist");
            if (playlist is null) return MediaRepeatMode.Unavailable;
            bool repeat = CanSet("CanSetSongRepeat"), shuffle = CanSet("CanSetShuffle");
            if (!repeat && !shuffle) return MediaRepeatMode.Unavailable;
            var random = shuffle && Get(playlist, "Shuffle") is true;
            var loop = repeat ? Number(Get(playlist, "SongRepeat")) : 0;
            var mode = random ? MediaRepeatMode.Shuffle :
                loop switch { 1 => MediaRepeatMode.One, 2 => MediaRepeatMode.All, _ => MediaRepeatMode.Off };
            if (change is null) return mode;
            if (random || !repeat)
                return Set("Shuffle", !random) ? mode : MediaRepeatMode.Unavailable;
            int next = loop switch { 0 => 2, 2 => 1, _ => 0 };
            if (!Set("SongRepeat", next)) return MediaRepeatMode.Unavailable;
            if (next == 0 && shuffle && !Set("Shuffle", true)) return MediaRepeatMode.Unavailable;
            return mode;

            bool CanSet(string method)
            {
                try { return Invoke(app, method, BindingFlags.InvokeMethod | BindingFlags.GetProperty, playlist) is true; }
                catch (Exception ex) when (MemberUnavailable(ex)) { return false; }
            }
            bool Set(string name, object value)
            {
                if (!change()) return false;
                Invoke(playlist, name, BindingFlags.SetProperty, value);
                return Equals(Get(playlist, name), value);
            }
        }
        catch (Exception ex) when (MemberUnavailable(ex)) { return MediaRepeatMode.Unavailable; }
        finally { Release(playlist); }
    }
}
