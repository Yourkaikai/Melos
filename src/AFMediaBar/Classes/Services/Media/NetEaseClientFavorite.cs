using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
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
    internal static Task<bool?> ReadAsync(MediaSnapshot snapshot, CancellationToken token) =>
        PlayerWindowAccess.ReadBoundedAsync<bool?>(NetEaseProgress.Gate, async limited =>
            (await ReadHeartAsync(snapshot, limited, keepButton: false).ConfigureAwait(false))?.Liked,
            token, TimeSpan.FromSeconds(3));

    internal static Task<bool?> SetAsync(MediaSnapshot snapshot, bool liked, CancellationToken parent) =>
        PlayerWindowAccess.ReadBoundedAsync<bool?>(NetEaseProgress.Gate, async token =>
            {
                var heart = await ReadHeartAsync(snapshot, token, keepButton: true).ConfigureAwait(false);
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
                    catch (UnauthorizedAccessException)
                    {
                        return null;
                    }
                    catch (Exception error) when (error is COMException or InvalidComObjectException or InvalidCastException)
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
                    if (await ReadHeartAsync(snapshot, token, keepButton: false).ConfigureAwait(false) is not { } next || next.Liked != liked)
                        continue;
                    if (next.IconLiked == liked && heart.IconLiked != liked)
                        return liked;
                    if (next.Library is { } current && (heart.Library is not { } previous ||
                        (current.SongId == previous.SongId && current.Playlist == previous.Playlist &&
                         current.UpdatedAt > previous.UpdatedAt)))
                        return liked;
                }
                return null;
            }, parent, TimeSpan.FromSeconds(7));

    private sealed record Heart(IAccessible? Button, bool IconLiked, LibraryState? Library)
    {
        internal bool Liked => Library?.Liked ?? IconLiked;
    }

    private sealed record LibraryState(long SongId, string Playlist, long UpdatedAt, bool Liked);

    private static async Task<Heart?> ReadHeartAsync(MediaSnapshot snapshot, CancellationToken token, bool keepButton)
    {
        if (!snapshot.IsConnected ||
            !MediaSourceKindPolicy.MatchesSourceId(snapshot.SourceId, MediaSourceKindPolicy.NetEaseIdFragments) ||
            string.IsNullOrWhiteSpace(snapshot.Title))
            return null;

        try
        {
            var host = NetEaseTransport.FindPrimaryHost();
            if (host == 0 || NativeMethods.GetWindowThreadProcessId(host, out var pid) == 0)
                return null;
            using var player = Process.GetProcessById(pid);
            if (!player.ProcessName.Equals("cloudmusic", StringComparison.OrdinalIgnoreCase) ||
                !PlayerWindowAccess.CanControl(pid) || !BackgroundPlayerWindow.Responsive(host, pid))
                return null;

            foreach (var hwnd in Renderers(host, pid))
            {
                for (var wakeAttempt = 0; wakeAttempt < 2; wakeAttempt++)
                {
                    token.ThrowIfCancellationRequested();
                    var acquired = new List<IAccessible>();
                    IAccessible? preserved = null;
                    var needsColdStartRetry = false;
                    try
                    {
                        var iid = typeof(IAccessible).GUID;
                        if (AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out var document) != 0 ||
                            document is null)
                            break;
                        acquired.Add(document);

                        // Chromium CEF disables its accessibility tree until the first MSAA query triggers an async wake-up.
                        if (wakeAttempt == 0 && document.accChildCount <= 0)
                        {
                            NetEaseProgress.WakeEmptyDocument(hwnd, document, acquired);
                            needsColdStartRetry = true;
                            continue;
                        }

                        // The player footer is near the end of the document. Search from that end
                        // so a long playlist or settings page does not have to be traversed.
                        foreach (var button in Descendants(document, 18, token, acquired).Take(1200).Where(node =>
                            Role(node) == ButtonRole && LikedIcon(Name(node).Split(' ', 2)[0]) is not null))
                        {
                        if (button.accParent is not IAccessible track)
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
                            LibraryState? library = null;
                            try { library = ReadLibrary(snapshot, player.StartTime); }
                            catch (Exception error) when (error is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
                            {
                                // Optional playlist corroboration can be unavailable for an elevated client.
                            }
                            var result = new Heart(keepButton ? button : null, liked.Value, library);
                            preserved = result.Button;
                            return result;
                        }
                        }
                        break;
                    }
                    finally
                    {
                        ReleaseAccessibles(acquired, preserved);
                        if (needsColdStartRetry)
                        {
                            await Task.Delay(350, token).ConfigureAwait(false);
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or InvalidCastException or
                                   InvalidOperationException or Win32Exception or ArgumentException or UnauthorizedAccessException)
        {
            // The player may be closing or CEF may have replaced the current track.
        }
        return null;
    }

    // The minimized renderer can continue to expose the old icon after NetEase has
    // updated the account playlist. Only use the user's own, active-session playlist.
    private static int _sqliteUnavailable;

    private static LibraryState? ReadLibrary(MediaSnapshot snapshot, DateTime playerStarted)
    {
        if (Volatile.Read(ref _sqliteUnavailable) != 0) return null;
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Netease", "CloudMusic");
            var database = Path.Combine(directory, "Library", "webdb.dat");
            var songId = ResolveSongId(Path.Combine(directory, "webdata", "file"), snapshot);
            if (songId is null || !File.Exists(database) || !PlayerLocalFile.SafeDatabase(database))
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
                        THEN 0 ELSE -1 END, substr(json_extract(latest,'$.id'),1,64), substr(json_extract(latest,'$.updateTime'),1,64) FROM lists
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
                                   InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            if (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException &&
                Interlocked.Exchange(ref _sqliteUnavailable, 1) == 0)
                AppLogService.Current?.Warn("NetEaseClientFavorite", $"Optional SQLite reader disabled ({ex.GetType().Name}).");
            return null;
        }
    }

    // 录音标识只否决冲突，不能单独决定收藏目标。 / A numeric recording ID can veto a mismatch, never select a song by itself.
    internal static bool AcceptsSongId(MediaSnapshot snapshot, long candidate) =>
        candidate > 0 && (!long.TryParse(snapshot.NetEaseRecordingId, NumberStyles.None, CultureInfo.InvariantCulture,
            out var known) || known <= 0 || candidate == known);

    internal static long? ResolveSongId(string directory, MediaSnapshot snapshot)
    {
        try
        {
            long? matchedId = null;
            foreach (var file in new[] { "playingList", "fmPlay" })
            {
                var path = Path.Combine(directory, file);
                if (!File.Exists(path))
                    continue;
                using var stream = PlayerLocalFile.Open(path);
                using var json = JsonDocument.Parse(stream);
                var playlist = file == "playingList";
                if (json.RootElement.ValueKind != JsonValueKind.Object ||
                    !json.RootElement.TryGetProperty(playlist ? "list" : "queue", out var tracks) ||
                    tracks.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var item in tracks.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var song = item;
                    if (playlist && (!item.TryGetProperty("track", out song) || song.ValueKind != JsonValueKind.Object ||
                        !song.TryGetProperty("name", out var trackName) || trackName.ValueKind != JsonValueKind.String))
                    {
                        if (!item.TryGetProperty("localTrack", out var local) || local.ValueKind != JsonValueKind.Object)
                            continue;
                        song = local.TryGetProperty("origin", out var origin) && origin.ValueKind == JsonValueKind.Object
                            ? origin : local;
                    }
                    if (!song.TryGetProperty("name", out var title) || title.ValueKind != JsonValueKind.String ||
                        !Players.NetEaseTrackMetadataReader.TitlesDescribeTheSameTrack(snapshot.Title, title.GetString()))
                        continue;
                    string names = song.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array
                        ? string.Join(',', artists.EnumerateArray().Select(artist =>
                            artist.ValueKind == JsonValueKind.Object && artist.TryGetProperty("name", out var name) &&
                            name.ValueKind == JsonValueKind.String ? name.GetString() : null)) : "";
                    if (string.IsNullOrWhiteSpace(names) && song.TryGetProperty("creator", out var creator) &&
                        creator.ValueKind == JsonValueKind.Object && creator.TryGetProperty("nickname", out var nick) &&
                        nick.ValueKind == JsonValueKind.String) names = nick.GetString() ?? "";
                    if (!SameArtist(names, snapshot.Artist) ||
                        (!song.TryGetProperty("id", out var identifier) && !item.TryGetProperty("id", out identifier)) ||
                        !long.TryParse(identifier.ToString(), out long id) || !AcceptsSongId(snapshot, id) ||
                        (string.IsNullOrWhiteSpace(names) && !string.Equals(snapshot.NetEaseRecordingId,
                            id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)))
                        continue;
                    if (song.TryGetProperty("album", out var album) && album.ValueKind == JsonValueKind.Object &&
                        album.TryGetProperty("name", out var label) && label.ValueKind == JsonValueKind.String &&
                        RecordingAlbum.Conflicts(snapshot.LyricsAlbum, label.GetString()))
                        continue;
                    if (matchedId.HasValue && matchedId != id)
                        return null;
                    matchedId = id;
                }
            }
            return matchedId;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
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

    private static readonly HashSet<string> TrackBadgeNoise = new(StringComparer.OrdinalIgnoreCase)
    {
        "-", "/", "·", "VIP", "SQ", "Hi-Res", "无损", "极高", "超清母带", "高清臻音", "沉浸环绕声", "原唱", "MV", "MV>", "本地", "本地音乐", "云盘"
    };

    private static bool IsTrackBadge(string token) => TrackBadgeNoise.Contains(token.Trim().Trim('[', ']', '【', '】'));

    private static bool MatchesDisplayedTitle(string displayedTitle, string expectedTitle) =>
        displayedTitle.Equals(expectedTitle, StringComparison.OrdinalIgnoreCase) ||
        (displayedTitle.StartsWith(expectedTitle, StringComparison.OrdinalIgnoreCase) &&
         displayedTitle.Length > expectedTitle.Length &&
         displayedTitle[expectedTitle.Length] is ' ' or '(' or '（');

    /// <summary>
    /// 校验网易云底部栏提取出的文本节点序列是否对应当前曲目：兼容 3.1.x 多歌手拆分成多个 Text 节点以及 VIP/音质徽章。
    /// Verifies extracted NetEase footer text tokens against the active track, handling 3.1.x split multi-artist nodes and quality badges.
    /// </summary>
    internal static bool MatchesTrackLabels(IReadOnlyList<string> textTokens, string expectedTitle, string expectedArtist)
    {
        var title = expectedTitle?.Trim() ?? string.Empty;
        var artist = expectedArtist?.Trim() ?? string.Empty;
        if (textTokens.Count < 2 || title.Length == 0 || artist.Length == 0)
            return false;

        var meaningful = textTokens
            .Select(t => t.Trim())
            .Where(t => t.Length > 0 && (!IsTrackBadge(t) || t.Equals(title, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (meaningful.Length < 2 || !MatchesDisplayedTitle(meaningful[0], title))
            return false;

        var artistCandidates = meaningful.Skip(1).ToArray();
        var joinedArtists = string.Join('/', artistCandidates);
        return SameArtist(joinedArtists, artist) ||
            (artistCandidates.Length > 1 && SameArtist(string.Concat(artistCandidates), artist));
    }

    internal static bool MatchesTrackLabels(string[][] groups, string title, string artist)
    {
        var expectedTitle = title?.Trim() ?? string.Empty;
        var expectedArtist = artist?.Trim() ?? string.Empty;
        if (expectedArtist.Length == 0)
            return groups.Length == 1 && expectedTitle.Length != 0 &&
                string.Equals(string.Concat(groups[0]).Trim(), expectedTitle, StringComparison.OrdinalIgnoreCase);
        if (groups.Length < 2 || expectedTitle.Length == 0)
            return false;

        var displayedTitle = string.Concat(groups[0]).Trim();
        if (!MatchesDisplayedTitle(displayedTitle, expectedTitle) &&
            !MatchesDisplayedTitle(string.Concat(groups[0].Where(label => !IsTrackBadge(label))).Trim(), expectedTitle))
            return false;
        if (SameArtist(string.Join("/", groups.Skip(1).Select(group => string.Concat(group))), expectedArtist))
            return true;
        var labels = groups.Skip(1).SelectMany(group => group).Select(label => label.Trim()).Where(label => label.Length > 0).ToArray();
        if (SameArtist(string.Join('/', labels), expectedArtist))
            return true;
        // The footer can put quality badges in separate text nodes alongside the credits.
        var credits = labels.Where(label => !IsTrackBadge(label)).ToArray();
        return SameArtist(string.Join("/", credits), expectedArtist) ||
            (credits.Length > 1 && SameArtist(string.Concat(credits), expectedArtist));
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
