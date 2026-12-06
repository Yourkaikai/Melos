using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Accessibility;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal static class NetEaseClientFavorite
{
    private const int ButtonRole = 43;
    private const int ImageRole = 40;
    private const int TextRole = 41;
    private const string RendererClass = "Chrome_RenderWidgetHostHWND";
    private const string WidgetClass = "Chrome_WidgetWin_0";
    private static readonly SemaphoreSlim WriteGate = new(1, 1);

    internal static Task<bool?> ReadAsync(MediaSnapshot snapshot, CancellationToken token) =>
        Task.Run(() => ReadHeart(snapshot, token, keepButton: false)?.Liked, token);

    internal static async Task<bool?> SetAsync(MediaSnapshot snapshot, bool liked, CancellationToken token)
    {
        await WriteGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run<bool?>(async () =>
            {
                var heart = ReadHeart(snapshot, token, keepButton: true);
                if (heart is null)
                    return null;
                try
                {
                    if (heart.Liked == liked)
                        return heart.Liked;

                    token.ThrowIfCancellationRequested();
                    try
                    {
                        heart.Button?.accDoDefaultAction(0);
                    }
                    catch (COMException)
                    {
                        // CEF may replace the button before the accessibility call returns.
                        // Check the new button without dispatching another toggle.
                    }
                }
                finally
                {
                    ReleaseAccessible(heart.Button);
                }

                for (var attempt = 0; attempt < 24; attempt++)
                {
                    await Task.Delay(200, token).ConfigureAwait(false);
                    if (ReadHeart(snapshot, token, keepButton: false) is not { } next || next.Liked != liked)
                        continue;
                    if (next.IconLiked == liked && heart.IconLiked != liked)
                        return liked;
                    if (next.Library is { } current && (heart.Library is not { } previous ||
                        (current.SongId == previous.SongId && current.Playlist == previous.Playlist &&
                         current.UpdatedAt > previous.UpdatedAt)))
                        return liked;
                }
                return null;
            }, token).ConfigureAwait(false);
        }
        finally
        {
            WriteGate.Release();
        }
    }

    private sealed record Heart(IAccessible? Button, bool IconLiked, LibraryState? Library)
    {
        internal bool Liked => Library?.Liked ?? IconLiked;
    }

    private sealed record LibraryState(long SongId, string Playlist, long UpdatedAt, bool Liked);

    private static Heart? ReadHeart(MediaSnapshot snapshot, CancellationToken token, bool keepButton)
    {
        if (!snapshot.IsConnected ||
            !MediaSourceKindPolicy.MatchesSourceId(snapshot.SourceId, MediaSourceKindPolicy.NetEaseIdFragments) ||
            string.IsNullOrWhiteSpace(snapshot.Title) || string.IsNullOrWhiteSpace(snapshot.Artist))
            return null;

        try
        {
            var host = NativeMethods.FindWindow(NetEaseMediaProvider.NetEaseWindowClass, null);
            if (host == 0 || NativeMethods.GetWindowThreadProcessId(host, out var pid) == 0)
                return null;
            using var player = Process.GetProcessById(pid);
            if (!player.ProcessName.Equals("cloudmusic", StringComparison.OrdinalIgnoreCase))
                return null;

            foreach (var hwnd in Renderers(host, pid))
            {
                token.ThrowIfCancellationRequested();
                var acquired = new List<IAccessible>();
                IAccessible? preserved = null;
                try
                {
                    var iid = typeof(IAccessible).GUID;
                    if (AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out var document) != 0 ||
                        document is null)
                        continue;
                    acquired.Add(document);

                    // The player footer is near the end of the document. Search from that end
                    // so a long playlist or settings page does not have to be traversed.
                    var button = Descendants(document, 18, token, acquired).Take(420).FirstOrDefault(node =>
                        Role(node) == ButtonRole && LikedIcon(Name(node).Split(' ', 2)[0]) is not null);
                    if (button?.accParent is not IAccessible track)
                        continue;
                    acquired.Add(track);
                    var textGroups = Children(track, acquired).TakeWhile(child => Role(child) != ButtonRole)
                        .Select(child => Descendants(child, 5, token, acquired).Where(node => Role(node) == TextRole)
                            .Select(Name).Reverse().ToArray())
                        .Where(group => group.Any(value => !string.IsNullOrWhiteSpace(value))).ToArray();
                    if (!MatchesTrackLabels(textGroups, snapshot.Title, snapshot.Artist))
                        continue;

                    var icon = Descendants(button, 3, token, acquired).FirstOrDefault(node => Role(node) == ImageRole);
                    var liked = icon is null ? null : LikedIcon(Name(icon));
                    if (liked.HasValue && liked == LikedIcon(Name(button).Split(' ', 2)[0]))
                    {
                        preserved = keepButton ? button : null;
                        return new Heart(preserved, liked.Value, ReadLibrary(snapshot, player.StartTime));
                    }
                }
                finally
                {
                    ReleaseAccessibles(acquired, preserved);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or
                                   InvalidOperationException or Win32Exception or ArgumentException)
        {
            // The player may be closing or CEF may have replaced the current track.
        }
        return null;
    }

    // The minimized renderer can continue to expose the old icon after NetEase has
    // updated the account playlist. Only use the user's own, active-session playlist.
    private static LibraryState? ReadLibrary(MediaSnapshot snapshot, DateTime playerStarted)
    {
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Netease", "CloudMusic");
            var database = Path.Combine(directory, "Library", "webdb.dat");
            var songId = ResolveSongId(Path.Combine(directory, "webdata", "file"), snapshot);
            if (songId is null || !File.Exists(database))
                return null;
            var opened = sqlite3_open_v2(database, out var connection, 1 /* SQLITE_OPEN_READONLY */, 0);
            try
            {
                if (opened != 0)
                    return null;
                var sessionStart = new DateTimeOffset(playerStarted).ToUnixTimeMilliseconds();
                // A positive entry identifies the song directly. For a negative, compare
                // every *other* song to an independently complete, counted playlist.
                // A warmed fragment (for example two tracks from a 349-song list) cannot pass.
                var sql = $$"""
                    WITH account AS (
                        SELECT json_extract(resource.jsonStr, '$.data.starPlaylistId') AS star,
                               json_extract(host.jsonStr, '$.data.uid') AS uid,
                               json_extract(resource.jsonStr, '$.data.createPlaylist') AS created
                        FROM persistentModel resource, persistentModel host
                        WHERE resource.uniKey='async:hostResource' AND host.uniKey='host'
                    ), lists AS (
                        SELECT p.jsonStr AS latest, json_extract(page.jsonStr, '$.data.entities."' || a.star || '"') AS detail
                        FROM account a JOIN playlistTrackIds p ON p.id=a.star
                        LEFT JOIN persistentModel page ON page.uniKey='page:playlist'
                        WHERE json_extract(p.jsonStr,'$.updateTime') >= {{sessionStart}}
                          AND EXISTS (SELECT 1 FROM json_each(a.created) WHERE
                              json_extract(value,'$.id')=a.star AND json_extract(value,'$.specialType')=5
                              AND json_extract(value,'$.userId')=a.uid)
                    ), currentIds AS (
                        SELECT CAST(json_extract(value,'$.id') AS TEXT) AS id FROM lists, json_each(latest,'$.trackIds')
                    ), detailedIds AS (
                        SELECT CAST(json_extract(value,'$.id') AS TEXT) AS id FROM lists, json_each(detail,'$.trackIds')
                    )
                    SELECT CASE
                        WHEN EXISTS (SELECT 1 FROM currentIds WHERE id='{{songId}}') THEN 1
                        WHEN json_extract(detail,'$.trackCount')=json_array_length(detail,'$.trackIds')
                          AND json_type(latest,'$.trackIds')='array'
                          AND json_extract(latest,'$.updateTime') >= json_extract(detail,'$.updateTime')
                          AND NOT EXISTS (SELECT id FROM currentIds WHERE id<>'{{songId}}' EXCEPT SELECT id FROM detailedIds)
                          AND NOT EXISTS (SELECT id FROM detailedIds WHERE id<>'{{songId}}' EXCEPT SELECT id FROM currentIds)
                        THEN 0 ELSE -1 END, json_extract(latest,'$.id'), json_extract(latest,'$.updateTime') FROM lists
                    """;
                LibraryState? result = null;
                int ReadResult(nint context, int count, nint values, nint names)
                {
                    string? Column(int index) => Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(values, index * IntPtr.Size));
                    var state = Column(0);
                    if (state is "1" or "0" && Column(1) is { Length: > 0 } playlist &&
                        long.TryParse(Column(2), out var revision))
                        result = new LibraryState(songId.Value, playlist, revision, state == "1");
                    return 0;
                }

                return sqlite3_exec(connection, sql, ReadResult, 0, 0) == 0 ? result : null;
            }
            finally
            {
                if (connection != 0)
                    sqlite3_close(connection);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                   InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static long? ResolveSongId(string directory, MediaSnapshot snapshot)
    {
        long? matchedId = null;
        foreach (var file in new[] { "playingList", "fmPlay" })
        {
            var path = Path.Combine(directory, file);
            if (!File.Exists(path))
                continue;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var json = JsonDocument.Parse(stream);
            var playlist = file == "playingList";
            if (!json.RootElement.TryGetProperty(playlist ? "list" : "queue", out var tracks) ||
                tracks.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var item in tracks.EnumerateArray())
            {
                var song = item;
                if (playlist && !item.TryGetProperty("track", out song))
                    continue;
                if (song.ValueKind != JsonValueKind.Object || !song.TryGetProperty("name", out var title) ||
                    !string.Equals(title.GetString(), snapshot.Title.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    !song.TryGetProperty("artists", out var artists) || artists.ValueKind != JsonValueKind.Array)
                    continue;
                var names = string.Join(',', artists.EnumerateArray().Select(artist =>
                    artist.TryGetProperty("name", out var name) ? name.GetString() : null));
                if (!SameArtist(names, snapshot.Artist) || !item.TryGetProperty("id", out var identifier) ||
                    !long.TryParse(identifier.ToString(), out long id) || id <= 0)
                    continue;
                if (matchedId.HasValue && matchedId != id)
                    return null;
                matchedId = id;
            }
        }
        return matchedId;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SqliteRow(nint context, int columns, nint values, nint names);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string file,
        out nint connection, int flags, nint vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(nint connection, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
        SqliteRow callback, nint context, nint error);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(nint connection);

    // When minimized, Cloud Music reparents the same render HWND into its hidden
    // top-level Chrome widget. Its MSAA document stays live in both placements.
    internal static IEnumerable<nint> Renderers(nint host, int pid)
    {
        var cef = NativeMethods.FindWindowEx(host, 0, "CefBrowserWindow", null);
        var embedded = cef == 0 ? 0 : NativeMethods.FindWindowEx(cef, 0, WidgetClass, null);
        var visible = embedded == 0 ? 0 : NativeMethods.FindWindowEx(embedded, 0, RendererClass, null);
        if (visible != 0)
            yield return visible;

        nint widget = 0;
        while ((widget = NativeMethods.FindWindowEx(0, widget, WidgetClass, null)) != 0)
        {
            NativeMethods.GetWindowThreadProcessId(widget, out var owner);
            if (owner != pid)
                continue;
            var hidden = NativeMethods.FindWindowEx(widget, 0, RendererClass, null);
            if (hidden != 0)
                yield return hidden;
        }
    }

    internal static bool? LikedIcon(string name) => name switch
    {
        "like_number" => false,
        "likenumber_red" => true,
        _ => null
    };

    internal static bool MatchesTrackLabels(string[][] groups, string title, string artist)
    {
        if (groups.Length < 2 ||
            !string.Concat(groups[0]).Trim().Equals(title.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        if (SameArtist(string.Join("/", groups.Skip(1).Select(group => string.Concat(group))), artist)) return true;
        var labels = groups.Skip(1).SelectMany(group => group).Select(label => label.Trim()).ToArray();
        if (SameArtist(string.Join('/', labels), artist)) return true;
        // The footer can put quality badges in separate text nodes alongside the credits.
        var credits = labels.Where(label => label is not ("VIP" or "SQ" or "Hi-Res" or "无损" or "超清母带" or "高清臻音" or "MV"));
        return SameArtist(string.Join("/", credits), artist);
    }

    internal static bool SameArtist(string displayed, string expected)
    {
        // CEF uses slashes between artists. The memory provider joins the same artists with commas.
        char[] separators = ['/', ',', '、', '，', ';'];
        const StringSplitOptions options = StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries;
        return displayed.Split(separators, options).SequenceEqual(expected.Split(separators, options),
            StringComparer.OrdinalIgnoreCase);
    }

    internal static int Role(IAccessible node) => Convert.ToInt32(node.get_accRole(0));
    internal static string Name(IAccessible node) => node.get_accName(0) ?? string.Empty;

    internal static IEnumerable<IAccessible> Descendants(IAccessible node, int depth, CancellationToken token,
        ICollection<IAccessible>? acquired = null)
    {
        token.ThrowIfCancellationRequested();
        yield return node;
        if (depth == 0)
            yield break;
        foreach (var child in Children(node, acquired).Reverse())
        foreach (var descendant in Descendants(child, depth - 1, token, acquired))
            yield return descendant;
    }

    private static IEnumerable<IAccessible> Children(IAccessible node, ICollection<IAccessible>? acquired)
    {
        int count = Math.Min(node.accChildCount, 512);
        if (count <= 0)
            return [];
        var children = new object[count];
        if (AccessibleChildren(node, 0, count, children, out var received) < 0)
            return [];
        var items = children.Take(received).OfType<IAccessible>().ToArray();
        if (acquired is not null)
        {
            foreach (var item in items)
                acquired.Add(item);
        }
        return items;
    }

    internal static void ReleaseAccessibles(IEnumerable<IAccessible> acquired, IAccessible? preserve = null)
    {
        var skippedPreserved = false;
        foreach (var item in acquired)
        {
            if (preserve is not null && !skippedPreserved && ReferenceEquals(item, preserve))
            {
                skippedPreserved = true;
                continue;
            }

            ReleaseAccessible(item);
        }
    }

    internal static void ReleaseAccessible(IAccessible? item)
    {
        if (item is null)
            return;
        try
        {
            if (Marshal.IsComObject(item))
                Marshal.ReleaseComObject(item);
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidOperationException or ArgumentException)
        {
        }
    }

    [DllImport("oleacc.dll")]
    internal static extern int AccessibleObjectFromWindow(nint hwnd, uint objectId, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible container, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int received);
}
