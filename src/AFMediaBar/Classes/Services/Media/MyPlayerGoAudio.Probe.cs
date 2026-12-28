using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace AFMediaBar.Classes.Services;

internal static partial class MyPlayerGoAudio
{
    // controller.go passes the GUI PID and a monotonically increasing session sequence.
    // Never use MyPlayerGO's thumbnail server or a generic mpv pipe.
    internal static bool IsPlaybackPipe(string name, uint pid)
    {
        string prefix = $"myplayergo-mpv-{pid}";
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return false;
        if (name.Length == prefix.Length) return true;
        var tail = name.AsSpan(prefix.Length);
        return tail.Length > 1 && tail[0] == '-' && tail[1] != '0' &&
            long.TryParse(tail[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var sequence) && sequence > 0;
    }

    private static async Task<Evidence> ProbeAsync(string title, CancellationToken token,
        Action<JsonElement>? onVerifiedTags = null)
    {
        token.ThrowIfCancellationRequested();
        var pid = FindPlayer(out var children);
        if (pid == 0) return Evidence.Rejected;
        if (children.Count == 0) return Evidence.Unavailable;
        string? name = null;
        bool connected = false;
        try
        {
            foreach (var path in Directory.EnumerateFiles(@"\\.\pipe\", $"myplayergo-mpv-{pid}*"))
            {
                token.ThrowIfCancellationRequested();
                var candidate = Path.GetFileName(path);
                if (!IsPlaybackPipe(candidate, pid)) continue;
                if (name != null) return Evidence.Rejected;
                name = candidate;
            }
            if (name == null) return Evidence.Unavailable;
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
                TokenImpersonationLevel.Anonymous);
            await pipe.ConnectAsync(80, token).ConfigureAwait(false);
            connected = true;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) || !children.Contains(server))
                return Evidence.Rejected;
            return await ReadAsync(pipe, title, token, onVerifiedTags).ConfigureAwait(false) ? Evidence.Audio : Evidence.Rejected;
        }
        catch (UnauthorizedAccessException) when (!connected) { return Evidence.Unavailable; }
        catch (Exception ex) when (ex is IOException or TimeoutException or JsonException)
        {
            return Evidence.Rejected;
        }
    }

    // One batch. Never transmit the SMTC title, request a file path, or issue any transport command.
    private static readonly byte[] Query = """
        {"command":["get_property","media-title"],"request_id":1}
        {"command":["get_property","metadata/by-key/title"],"request_id":2}
        {"command":["get_property","track-list"],"request_id":3}
        {"command":["get_property","media-title"],"request_id":4}

        """u8.ToArray();

    // Only the selected recording's lyric lookup asks for tags. Keeping the classification
    // request separate means a corrupt or oversized lyrics field cannot hide a valid player.
    private static readonly byte[] LyricsQuery = """
        {"command":["get_property","media-title"],"request_id":1}
        {"command":["get_property","metadata"],"request_id":2}
        {"command":["get_property","track-list"],"request_id":3}
        {"command":["get_property","media-title"],"request_id":4}

        """u8.ToArray();

    internal static async Task<bool> ReadAsync(Stream stream, string expected, CancellationToken token,
        Action<JsonElement>? onVerifiedTags = null)
    {
        await stream.WriteAsync(onVerifiedTags is null ? Query : LyricsQuery, token).ConfigureAwait(false);
        var buffer = new byte[65536];
        int end = 0, start = 0, next = 1;
        string? title = null, tag = null;
        JsonElement tags = default;
        while (end < buffer.Length)
        {
            int count = await stream.ReadAsync(buffer.AsMemory(end), token).ConfigureAwait(false);
            if (count == 0) return false;
            int at = end;
            end += count;
            for (; at < end; at++)
            {
                if (buffer[at] != '\n') continue;
                using var doc = JsonDocument.Parse(buffer.AsMemory(start, at - start), new() { MaxDepth = 16 });
                start = at + 1;
                var reply = doc.RootElement;
                if (reply.ValueKind != JsonValueKind.Object) return false;
                if (reply.TryGetProperty("event", out var evt))
                {
                    if (evt.GetString() is "start-file" or "end-file" or "file-loaded" or "idle" or "shutdown")
                        return false;
                    continue;
                }
                if (!reply.TryGetProperty("request_id", out var id) || !id.TryGetInt32(out int key) ||
                    key != next++ || !reply.TryGetProperty("error", out var error)) return false;
                if (error.GetString() != "success")
                {
                    if (key == 2) continue; // Untagged files do not have metadata/by-key/title.
                    return false;
                }
                if (!reply.TryGetProperty("data", out var data)) return false;
                switch (key)
                {
                    case 1:
                        title = data.GetString();
                        if (string.IsNullOrWhiteSpace(title)) return false;
                        break;
                    case 2:
                        if (onVerifiedTags is null) tag = data.GetString();
                        else if (data.ValueKind == JsonValueKind.Object)
                        {
                            tags = data.Clone();
                            tag = TagValue(tags, "title");
                        }
                        break;
                    case 3: if (!AudioTracks(data)) return false; break;
                    case 4:
                        if (token.IsCancellationRequested || title != data.GetString() ||
                            !(SameTitle(expected, title) || SameTitle(expected, tag))) return false;
                        if (tags.ValueKind == JsonValueKind.Object) onVerifiedTags?.Invoke(tags);
                        return true;
                }
            }
            if (start > 0)
            {
                buffer.AsSpan(start, end - start).CopyTo(buffer);
                end -= start;
                start = 0;
            }
            else if (end == buffer.Length && buffer.Length < 256 * 1024)
                Array.Resize(ref buffer, buffer.Length * 2);
        }
        return false;
    }

    internal static bool IsOwnedAudioProcess(uint processId) =>
        processId != 0 && FindPlayer(out var children) != 0 && children.Contains(processId);

    // A single snapshot binds the named pipe to an mpv.exe child of one same-session MyPlayerGO.
    private static unsafe uint FindPlayer(out HashSet<uint> children)
    {
        children = [];
        if (!ProcessIdToSessionId((uint)Environment.ProcessId, out uint session)) return 0;
        using var snapshot = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
        ProcessEntry item = new() { Size = (uint)sizeof(ProcessEntry) };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref item)) return 0;
        uint player = 0;
        List<(uint Id, uint Parent)> candidates = [];
        do
        {
            var span = new ReadOnlySpan<char>(item.Name, 260);
            int length = span.IndexOf('\0');
            if (length != "mpv.exe".Length && length != "MyPlayerGO.exe".Length) continue;
            var name = span[..length];
            if (name.Equals("MyPlayerGO.exe", StringComparison.OrdinalIgnoreCase))
            {
                if (!ProcessIdToSessionId(item.Id, out uint current)) return 0;
                if (current != session) continue;
                if (player != 0) return 0;
                player = item.Id;
            }
            else if (name.Equals("mpv.exe", StringComparison.OrdinalIgnoreCase))
                candidates.Add((item.Id, item.Parent));
        } while (Process32NextW(snapshot, ref item));
        if (Marshal.GetLastPInvokeError() != 18 /* ERROR_NO_MORE_FILES */ || player == 0) return 0;
        foreach (var (id, parent) in candidates)
            if (parent == player) children.Add(id);
        return player;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nuint DefaultHeap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        public fixed char Name[260];
    }

    [DllImport("kernel32.dll")]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")]
    private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
}
